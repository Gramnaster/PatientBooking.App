#!/usr/bin/env python3
"""Start the perf stack, seed it, run the k6 scripts, record the numbers, and tear it down."""

import argparse
import base64
import ctypes
import json
import os
import re
import secrets
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

PERF = Path(__file__).resolve().parent
COMPOSE = ["docker", "compose", "-p", "patientbooking-perf", "-f", str(PERF / "compose.yaml")]
SCRIPTS = ["clinic-reads", "booking-lifecycle", "signalr-fanout"]
CORE_SERVICES = ["api", "postgres", "rabbitmq", "valkey", "kafka"]
MEMORY_BUDGET_MIB = 2.5 * 1024
MINIMUM_FREE_GIB = 6
DRAIN_TIMEOUT_S = 300
# The pause k6/lib.js leaves between phases.
PHASE_GAP_S = 6
# Every statement the rig sends carries this marker, so it can be left out of the SQL figures.
PROBE = "/* perf-probe */"
PENDING_SQL = (
    f'SELECT {PROBE} (SELECT count(*) FROM "OutboxMessages" WHERE "DispatchedAtUtc" IS NULL)'
    ' + (SELECT count(*) FROM "EmailOutboxMessages" WHERE "DispatchedAtUtc" IS NULL AND "ExpiredAtUtc" IS NULL)'
)

address_counter = 0


def free_memory_gib():
    if os.name == "nt":

        class MemoryStatus(ctypes.Structure):
            _fields_ = [("length", ctypes.c_ulong), ("load", ctypes.c_ulong)] + [
                (name, ctypes.c_ulonglong)
                for name in ("total", "available", "page_total", "page_free", "virtual", "virtual_free", "extended")
            ]

        status = MemoryStatus()
        status.length = ctypes.sizeof(status)
        ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status))
        return status.available / 1024**3
    for line in Path("/proc/meminfo").read_text().splitlines():
        if line.startswith("MemAvailable:"):
            return int(line.split()[1]) / 1024**2
    raise RuntimeError("Cannot read free memory")


def create_environment(args):
    password = lambda: secrets.token_hex(16)
    key = lambda: base64.b64encode(secrets.token_bytes(32)).decode()
    env = dict(os.environ)
    env.update(
        API_IMAGE=args.image,
        POSTGRES_USER="perf",
        POSTGRES_PASSWORD=password(),
        RABBITMQ_USER="perf",
        RABBITMQ_PASSWORD=password(),
        VALKEY_PASSWORD=password(),
        JWT_SETTINGS_KEY=key(),
        LOOKUP_PROTECTION_KEY=key(),
        ADMIN_SEED_EMAIL="perf-admin@patientbooking.test",
        ADMIN_SEED_PASSWORD=password(),
        PATIENT_PASSWORD=password(),
        EMPLOYEE_PASSWORD=password(),
        PATIENTS=str(20 if args.smoke else 120),
        EMPLOYEES=str(3 if args.smoke else 12),
        SMOKE="1" if args.smoke else "",
    )
    return env


def compose(env, *arguments, check=True, capture=False):
    return subprocess.run(
        COMPOSE + list(arguments), env=env, check=check, capture_output=capture, text=True, encoding="utf-8"
    )


def psql(env, sql):
    result = compose(
        env,
        "exec", "-T", "postgres",
        "psql", "-X", "-q", "-t", "-A", "-v", "ON_ERROR_STOP=1", "-U", env["POSTGRES_USER"], "-d", "PatientBookingDb",
        "-c", sql,
        capture=True,
    )
    return result.stdout.strip()


def base_url(env):
    return f"http://127.0.0.1:{env.get('PERF_API_PORT', '18480')}"


def post(env, path, body, token=None):
    global address_counter
    address_counter += 1
    headers = {
        "Content-Type": "application/json",
        # One address per request, so seeding never meets the per-address limiter.
        "X-Forwarded-For": f"19.0.{address_counter >> 8 & 255}.{address_counter & 255}",
        "X-Forwarded-Proto": "https",
    }
    if token:
        headers["Authorization"] = f"Bearer {token}"
    request = urllib.request.Request(base_url(env) + path, json.dumps(body).encode(), headers)
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        # The status and path only: a response body could echo what was sent.
        raise RuntimeError(f"POST {path} returned {error.code}") from None


def wait_until_ready(env, timeout=120):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            with urllib.request.urlopen(base_url(env) + "/health/ready", timeout=5):
                return
        except OSError:
            time.sleep(1)
    raise RuntimeError("The API did not become ready")


def wait_for_drain(env):
    deadline = time.monotonic() + DRAIN_TIMEOUT_S
    while time.monotonic() < deadline:
        if psql(env, PENDING_SQL) == "0":
            return time.time()
        time.sleep(1)
    return None


def seed(env):
    token = post(
        env, "/api/Auth/login", {"email": env["ADMIN_SEED_EMAIL"], "password": env["ADMIN_SEED_PASSWORD"]}
    )["token"]
    clinic_id = post(env, "/api/Clinic", {"name": "Perf Clinic", "address": "1 Load Way"}, token)["id"]
    for index in range(int(env["EMPLOYEES"])):
        post(
            env,
            "/api/Employees",
            {
                "email": f"perf-employee-{index}@patientbooking.test",
                "password": env["EMPLOYEE_PASSWORD"],
                "firstName": "Perf",
                "lastName": "Employee",
                "clinicId": clinic_id,
            },
            token,
        )
    ids = []
    for index in range(int(env["PATIENTS"])):
        user_id = post(
            env,
            "/api/Auth/register",
            {
                "email": f"perf-patient-{index}@patientbooking.test",
                "password": env["PATIENT_PASSWORD"],
                "firstName": "Perf",
                "lastName": "Patient",
            },
        )["id"]
        if not re.fullmatch(r"[0-9A-Za-z-]+", user_id):
            raise RuntimeError("Unexpected user id format")
        ids.append(f"'{user_id}'")
    psql(env, f'UPDATE {PROBE} "AspNetUsers" SET "EmailConfirmed" = true WHERE "Id" IN ({",".join(ids)})')
    env["CLINIC_ID"] = str(clinic_id)


def to_mib(text):
    value, unit = re.fullmatch(r"([\d.]+)\s*([A-Za-z]+)", text.strip()).groups()
    factors = {"B": 1 / 1024**2, "KiB": 1 / 1024, "MiB": 1, "GiB": 1024, "kB": 1000 / 1024**2,
               "MB": 1000**2 / 1024**2, "GB": 1000**3 / 1024**2}
    return float(value) * factors[unit]


def project_containers(env):
    """Container id to service name, for this project only."""
    output = compose(env, "ps", "--format", "json", capture=True).stdout.strip()
    rows = json.loads(output) if output.startswith("[") else [json.loads(line) for line in output.splitlines()]
    return {row["ID"][:12]: row["Service"] for row in rows if row["Service"] != "k6"}


def sample(env, containers, stop, samples):
    while not stop.is_set():
        try:
            output = subprocess.run(
                ["docker", "stats", "--no-stream", "--format", "{{json .}}", *containers],
                capture_output=True, text=True, encoding="utf-8", check=True,
            ).stdout
            memory = {}
            for line in output.splitlines():
                row = json.loads(line)
                used = to_mib(row["MemUsage"].split("/")[0])
                # A stopped container reports 0 B, which is a missing reading.
                if used:
                    memory[containers[row["ID"][:12]]] = used
            samples.append({"time": time.time(), "memoryMiB": memory, "pending": int(psql(env, PENDING_SQL))})
        except (subprocess.CalledProcessError, ValueError, KeyError, AttributeError) as error:
            samples.append({"time": time.time(), "error": type(error).__name__})
        stop.wait(1)


def values(metrics, name):
    metric = metrics.get(name, {})
    return metric.get("values", metric)


def memory_figures(samples, start, end):
    rows = [s["memoryMiB"] for s in samples if "memoryMiB" in s and start <= s["time"] < end]
    if not rows:
        return None
    services = sorted({service for row in rows for service in row})
    return {
        "samples": len(rows),
        "incompleteSamples": sum(any(s not in row for s in CORE_SERVICES) for row in rows),
        "peakMiB": {service: round(max(row.get(service, 0) for row in rows), 1) for service in services},
        "fiveServicePeakMiB": round(max(sum(row.get(s, 0) for s in CORE_SERVICES) for row in rows), 1),
    }


def drain_after(samples, burst_end, drained_at):
    """Seconds from the scheduled end of the burst until both outboxes stayed empty."""
    after = [s for s in samples if "pending" in s and s["time"] >= burst_end]
    if not after:
        return None
    busy = [index for index, s in enumerate(after) if s["pending"]]
    if not busy:
        return 0.0
    empty = after[busy[-1] + 1]["time"] if busy[-1] + 1 < len(after) else drained_at
    return round(empty - burst_end, 1)


def container_problems(containers):
    """Core services that are gone, stopped, OOM-killed or restarted."""
    ids = {service: container for container, service in containers.items()}
    state = "{{.State.Running}} {{.State.OOMKilled}} {{.RestartCount}}"
    problems = []
    for service in CORE_SERVICES:
        result = None
        if service in ids:
            result = subprocess.run(
                ["docker", "inspect", "--format", state, ids[service]], capture_output=True, text=True, encoding="utf-8"
            )
        if result is None or result.returncode != 0:
            problems.append(f"{service} container is missing")
            continue
        running, oom_killed, restarts = result.stdout.split()
        if running != "true" or oom_killed != "false" or restarts != "0":
            problems.append(f"{service}: running {running}, OOM-killed {oom_killed}, restarts {restarts}")
    return problems


def sql_figures(env):
    where = "WHERE query NOT LIKE '%perf-probe%' AND query NOT LIKE '%pg_stat_statements%'"
    totals = json.loads(psql(
        env,
        f"SELECT {PROBE} json_build_object('calls', coalesce(sum(calls), 0), 'milliseconds',"
        f" coalesce(sum(total_exec_time), 0)) FROM pg_stat_statements {where}",
    ))
    top = json.loads(psql(
        env,
        f"SELECT {PROBE} coalesce(json_agg(t), '[]') FROM (SELECT calls, round(total_exec_time::numeric, 2) AS ms,"
        f" rows, left(query, 300) AS query FROM pg_stat_statements {where}"
        " ORDER BY total_exec_time DESC LIMIT 10) t",
    ))
    return totals, top


def run_script(env, name, containers, results):
    print(f"Running {name}...", flush=True)
    wait_for_drain(env)
    psql(env, f"SELECT {PROBE} pg_stat_statements_reset()")
    samples, stop = [], threading.Event()
    sampler = threading.Thread(target=sample, args=(env, containers, stop, samples), daemon=True)
    sampler.start()
    try:
        exit_code = compose(
            env, "run", "--rm", "-T", "-e", f"PHASE_GAP_S={PHASE_GAP_S}", "k6", "run", "--quiet", f"/scripts/{name}.js",
            check=False,
        ).returncode
        drained_at = wait_for_drain(env)
    finally:
        stop.set()
        sampler.join(timeout=60)
    totals, top = sql_figures(env)

    summary_path = results / f"k6-{name}.json"
    metrics = json.loads(summary_path.read_text(encoding="utf-8"))["metrics"] if summary_path.exists() else {}
    starts = {}
    for phase in ("idle", "steady", "burst", "drain"):
        start = values(metrics, f"phase_{phase}_ms").get("min")
        if start:
            starts[phase] = start / 1000
    ordered = sorted(starts.items(), key=lambda item: item[1])
    ends = [start for _, start in ordered[1:]] + [float("inf")]
    memory = {phase: memory_figures(samples, start, end) for (phase, start), end in zip(ordered, ends)}

    drain_seconds = None
    if "drain" in starts and drained_at:
        drain_seconds = drain_after(samples, starts["drain"] - PHASE_GAP_S, drained_at)

    requests = values(metrics, "http_reqs")
    durations = {
        key: {stat: round(value, 2) for stat, value in values(metrics, key).items() if isinstance(value, (int, float))}
        for key in metrics
        if key.startswith(("http_req_duration", "hub_push_latency"))
    }
    failed = [
        f"{metric} {expression}"
        for metric, data in metrics.items()
        for expression, result in data.get("thresholds", {}).items()
        if not (result.get("ok") if isinstance(result, dict) else result)
    ]
    steady = memory.get("steady")
    if steady is None:
        failed.append("no steady memory samples")
    elif steady["fiveServicePeakMiB"] > MEMORY_BUDGET_MIB:
        failed.append("five-service steady memory over 2.5 GiB")
    if steady and steady["incompleteSamples"]:
        failed.append(f"{steady['incompleteSamples']} steady memory samples miss a core service")
    if drained_at is None:
        failed.append(f"outboxes not drained after {DRAIN_TIMEOUT_S} s")
    if exit_code != 0:
        failed.append(f"k6 exit code {exit_code}")

    count = requests.get("count", 0)
    return {
        "script": name,
        "failed": failed,
        "requests": count,
        "requestsPerSecond": round(requests.get("rate", 0), 1),
        "serverErrors": values(metrics, "server_errors").get("count", 0),
        "rateLimited": values(metrics, "rate_limited").get("count", 0),
        "checkRate": values(metrics, "checks").get("rate", values(metrics, "checks").get("value")),
        "droppedIterations": values(metrics, "dropped_iterations").get("count", 0),
        "hubEvents": values(metrics, "hub_events").get("count"),
        "durationsMs": durations,
        "sqlCalls": totals["calls"],
        "sqlCallsPerRequest": round(totals["calls"] / count, 2) if count else None,
        "sqlMsPerRequest": round(totals["milliseconds"] / count, 3) if count else None,
        "topSql": top,
        "outboxPendingPeak": max((s.get("pending", 0) for s in samples), default=0),
        "outboxDrainSeconds": drain_seconds,
        "memory": memory,
        "samples": samples,
    }


def markdown(report):
    lines = [
        f"# Perf run {report['timestamp']}",
        "",
        f"Image `{report['image']}`{' (smoke)' if report['smoke'] else ''}. Numbers describe the dev PC, not the VPS.",
        *[f"- Failed: {reason}" for reason in report["failed"]],
    ]
    for run in report["runs"]:
        lines += [
            "",
            f"## {run['script']}: {'PASS' if not run['failed'] else 'FAIL'}",
            "",
            *[f"- Failed: {reason}" for reason in run["failed"]],
            f"- {run['requests']} requests, {run['requestsPerSecond']}/s over the whole run",
            f"- 5xx {run['serverErrors']}, 429 {run['rateLimited']}, checks {run['checkRate']},"
            f" dropped iterations {run['droppedIterations']}",
            f"- SQL per request {run['sqlCallsPerRequest']} calls, {run['sqlMsPerRequest']} ms (background polls included)",
            f"- Outbox peak {run['outboxPendingPeak']} rows, drained {run['outboxDrainSeconds']} s after the burst",
        ]
        for name, stats in run["durationsMs"].items():
            lines.append(f"- {name}: p50 {stats.get('med')}, p95 {stats.get('p(95)')}, p99 {stats.get('p(99)')} ms")
        for phase, figures in run["memory"].items():
            if figures:
                peaks = ", ".join(f"{service} {value}" for service, value in figures["peakMiB"].items())
                lines.append(f"- Memory {phase}: five services {figures['fiveServicePeakMiB']} MiB peak ({peaks})")
    return "\n".join(lines) + "\n"


def write_report(results, report):
    (results / "summary.json").write_text(json.dumps(report, indent=2), encoding="utf-8", newline="\n")
    (results / "summary.md").write_text(markdown(report), encoding="utf-8", newline="\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("script", nargs="?", default="all", choices=["all", *SCRIPTS])
    parser.add_argument("--image", default=os.environ.get("API_IMAGE"), help="API image (default: $API_IMAGE)")
    parser.add_argument("--smoke", action="store_true", help="about one minute of load in total")
    parser.add_argument("--force", action="store_true", help=f"run with under {MINIMUM_FREE_GIB} GiB of free RAM")
    args = parser.parse_args()
    if not args.image:
        parser.error("set API_IMAGE or pass --image")
    free = free_memory_gib()
    if free < MINIMUM_FREE_GIB and not args.force:
        parser.error(f"{free:.1f} GiB of RAM is free, need {MINIMUM_FREE_GIB} (--force overrides)")

    timestamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    results = PERF / "results" / timestamp
    results.mkdir(parents=True)
    env = create_environment(args)
    env["PERF_RESULTS_DIR"] = str(results)
    report = {
        "timestamp": timestamp,
        "image": args.image,
        "smoke": args.smoke,
        "freeGiBAtStart": round(free, 1),
        "failed": [],
        "runs": [],
    }

    run_failed = False
    try:
        compose(env, "up", "-d", "--wait", "postgres", "rabbitmq", "valkey", "kafka", "smtp4dev")
        compose(env, "run", "--rm", "-T", "migrator")
        compose(env, "up", "-d", "api")
        wait_until_ready(env)
        psql(env, f"CREATE {PROBE} EXTENSION IF NOT EXISTS pg_stat_statements")
        seed(env)
        containers = project_containers(env)
        for name in SCRIPTS if args.script == "all" else [args.script]:
            report["runs"].append(run_script(env, name, containers, results))
            write_report(results, report)
        report["failed"] = container_problems(containers)
        write_report(results, report)
    except subprocess.CalledProcessError as error:
        # The command line can hold SQL, so only the exit code and the tool's own message are printed.
        print(f"A docker command failed with exit code {error.returncode}. {(error.stderr or '')[-2000:]}", file=sys.stderr)
        run_failed = True
    finally:
        down = compose(env, "--profile", "load", "--profile", "tools", "down", "-v", "--remove-orphans", check=False)
        if down.returncode != 0:
            print(
                f"Teardown failed with exit code {down.returncode}. Remove the patientbooking-perf project by hand.",
                file=sys.stderr,
            )

    if run_failed:
        return 1
    print(f"Results: {results}")
    for reason in report["failed"]:
        print(f"Failed: {reason}", file=sys.stderr)
    failed = report["failed"] or any(run["failed"] for run in report["runs"]) or down.returncode != 0
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
