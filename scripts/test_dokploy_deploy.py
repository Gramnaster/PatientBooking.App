#!/usr/bin/env python3
"""Unit tests for scripts/dokploy_deploy.py, run against an in-process mock Dokploy server."""

from __future__ import annotations

import contextlib
import io
import json
import socket
import sys
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

SCRIPTS_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(SCRIPTS_DIR))
import dokploy_deploy as dd  # noqa: E402

DIGEST = "ghcr.io/gramnaster/patientbooking-api@sha256:" + "a" * 64
OLD_DIGEST = "ghcr.io/gramnaster/patientbooking-api@sha256:" + "b" * 64
API_KEY = "test-api-key-SECRET-123"
COMPOSE_ID = "compose_abc-1"
SECRET_ENV = (
    "POSTGRES_USER=pguser\n"
    "POSTGRES_PASSWORD=hunter2-DO-NOT-LEAK\n"
    "RABBITMQ_PASSWORD=rabbit-DO-NOT-LEAK\n"
    "JWT_KEY=jwt-DO-NOT-LEAK\n"
)
LEAKABLE = ("hunter2-DO-NOT-LEAK", "rabbit-DO-NOT-LEAK", "jwt-DO-NOT-LEAK", API_KEY)


class FakeClock:
    """Deterministic time: sleeping advances the clock and nothing really waits."""

    def __init__(self) -> None:
        self.now = 0.0

    def clock(self) -> float:
        return self.now

    def sleep(self, seconds: float) -> None:
        self.now += seconds


class MockDokploy:
    """Mutable server state shared with the request handler."""

    def __init__(self) -> None:
        self.env: object = SECRET_ENV
        self.requests: list[tuple[str, str, dict[str, str], object]] = []
        self.deployments_before = [
            {"deploymentId": "old-1", "status": "done", "createdAt": "2026-01-01T00:00:00Z"}
        ]
        # One entry per post-deploy poll; the last entry repeats forever.
        self.deployment_sequence: list[str] = ["running", "done"]
        self.polls_after_deploy = 0
        self.deployed = False
        self.ignore_update = False
        self.smoke_status: dict[str, list[int]] = {}
        self.openapi_version = "3.2.0"
        self.redirect_to: str | None = None
        # Number of post-deploy deployment polls that answer 503 before the list is served.
        self.poll_failures = 0

    def record(self, method: str, path: str, headers: dict[str, str], body: object) -> None:
        self.requests.append((method, path, headers, body))

    def paths(self) -> list[str]:
        return [f"{m} {p}" for m, p, _, _ in self.requests]

    def smoke_next(self, path: str) -> int:
        queue = self.smoke_status.get(path)
        if not queue:
            return 200
        return queue.pop(0) if len(queue) > 1 else queue[0]


def _is_dokploy_path(path: str) -> bool:
    return path.startswith(("/api/compose.", "/api/deployment."))


def is_dokploy_request(request_path: str) -> bool:
    return _is_dokploy_path(urlsplit(request_path).path)


def _make_handler(state: MockDokploy) -> type[BaseHTTPRequestHandler]:
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: object) -> None:  # noqa: A002
            return

        def _send(self, status: int, payload: object | None = None) -> None:
            data = b"" if payload is None else json.dumps(payload).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def _body(self) -> object:
            length = int(self.headers.get("Content-Length") or 0)
            return json.loads(self.rfile.read(length)) if length else None

        def do_GET(self) -> None:  # noqa: N802
            parts = urlsplit(self.path)
            headers = {k.lower(): v for k, v in self.headers.items()}
            state.record("GET", self.path, headers, None)
            if state.redirect_to and _is_dokploy_path(parts.path):
                self.send_response(302)
                self.send_header("Location", state.redirect_to)
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            if _is_dokploy_path(parts.path):
                if headers.get("x-api-key") != API_KEY:
                    self._send(401)
                    return
                query = parse_qs(parts.query)
                if query.get("composeId") != [COMPOSE_ID]:
                    self._send(404)
                    return
                if parts.path == "/api/compose.one":
                    self._send(200, {"composeId": COMPOSE_ID, "env": state.env})
                elif parts.path == "/api/deployment.allByCompose":
                    if state.deployed and state.poll_failures > 0:
                        state.poll_failures -= 1
                        self._send(503)
                        return
                    self._send(200, self._deployments())
                else:
                    self._send(404)
                return
            self._smoke(parts.path)

        def do_POST(self) -> None:  # noqa: N802
            parts = urlsplit(self.path)
            headers = {k.lower(): v for k, v in self.headers.items()}
            body = self._body()
            state.record("POST", self.path, headers, body)
            if headers.get("x-api-key") != API_KEY:
                self._send(401)
                return
            if parts.path == "/api/compose.saveEnvironment" and isinstance(body, dict):
                if body.get("composeId") == COMPOSE_ID and not state.ignore_update:
                    state.env = body.get("env")
                self._send(200, True)
            elif parts.path == "/api/compose.deploy":
                state.deployed = True
                self._send(200, {"ok": True})
            else:
                self._send(404)

        def _deployments(self) -> list[dict[str, str]]:
            if not state.deployed:
                return list(state.deployments_before)
            index = min(state.polls_after_deploy, len(state.deployment_sequence) - 1)
            state.polls_after_deploy += 1
            fresh = {
                "deploymentId": "new-1",
                "status": state.deployment_sequence[index],
                "createdAt": "2026-12-21T00:00:00Z",
            }
            return [*state.deployments_before, fresh]

        def _smoke(self, path: str) -> None:
            status = state.smoke_next(path)
            if status != 200:
                self._send(status)
            elif path == "/openapi/v1.json":
                self._send(200, {"openapi": state.openapi_version})
            else:
                self._send(200, {"status": "ok"})

    return Handler


class ServerCase(unittest.TestCase):
    def setUp(self) -> None:
        self.state = MockDokploy()
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), _make_handler(self.state))
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.url = f"http://127.0.0.1:{self.server.server_address[1]}"
        self.fake = FakeClock()

    def tearDown(self) -> None:
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=5)

    def run_main(
        self, extra_env: dict[str, str] | None = None, extra_args: list[str] | None = None
    ) -> tuple[int, str, str]:
        environ = {
            "DOKPLOY_URL": self.url,
            "DOKPLOY_API_KEY": API_KEY,
            "DOKPLOY_COMPOSE_ID": COMPOSE_ID,
            "API_IMAGE": DIGEST,
            "DEPLOY_BASE_URL": self.url,
        }
        environ.update(extra_env or {})
        argv = ["--allow-insecure-http", "--timeout-seconds", "60", "--smoke-timeout-seconds", "60"]
        argv += extra_args or []
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = dd.main(
                argv,
                environ,
                sleep=self.fake.sleep,
                clock=self.fake.clock,
                poll_interval=1.0,
            )
        return code, out.getvalue(), err.getvalue()

    def assert_no_leak(self, *streams: str) -> None:
        for stream in streams:
            for secret in LEAKABLE:
                self.assertNotIn(secret, stream)

    def posts(self, path: str) -> list[object]:
        return [b for m, p, _, b in self.state.requests if m == "POST" and p == path]


class ImageRefTests(unittest.TestCase):
    def test_validate_image_ref_accepts_digest(self) -> None:
        self.assertEqual(dd.validate_image_ref(DIGEST), DIGEST)

    def test_validate_image_ref_rejects_non_digest_forms(self) -> None:
        bad = [
            "ghcr.io/gramnaster/patientbooking-api:latest",
            "ghcr.io/gramnaster/patientbooking-api:sha-abc1234",
            "ghcr.io/gramnaster/patientbooking-api",
            "ghcr.io/gramnaster/patientbooking-api@sha256:" + "A" * 64,
            "ghcr.io/gramnaster/patientbooking-api@sha256:" + "a" * 63,
            "ghcr.io/gramnaster/patientbooking-api@sha256:" + "a" * 65,
            "ghcr.io/other/patientbooking-api@sha256:" + "a" * 64,
            "docker.io/gramnaster/patientbooking-api@sha256:" + "a" * 64,
            DIGEST + "\n",
            DIGEST + " extra",
            "",
        ]
        for ref in bad:
            with self.subTest(ref=ref), self.assertRaises(dd.ConfigError):
                dd.validate_image_ref(ref)

    def test_validate_compose_id_rejects_path_and_query_characters(self) -> None:
        for value in ("a/b", "a?b=c", "a b", "", "x" * 65, "id\n"):
            with self.subTest(value=value), self.assertRaises(dd.ConfigError):
                dd.validate_compose_id(value)
        self.assertEqual(dd.validate_compose_id("abc_DEF-123"), "abc_DEF-123")


class UrlTests(unittest.TestCase):
    def test_http_rejected_without_flag(self) -> None:
        with self.assertRaises(dd.ConfigError):
            dd.normalize_origin("http://dokploy.example.com", label="x", allow_insecure_http=False)

    def test_http_accepted_with_flag(self) -> None:
        self.assertEqual(
            dd.normalize_origin("http://127.0.0.1:9", label="x", allow_insecure_http=True),
            "http://127.0.0.1:9",
        )

    def test_https_trailing_slash_trimmed(self) -> None:
        self.assertEqual(
            dd.normalize_origin("https://d.example.com/", label="x", allow_insecure_http=False),
            "https://d.example.com",
        )

    def test_rejects_credentials_query_fragment_and_other_schemes(self) -> None:
        for url in (
            "https://user:pw@d.example.com",
            "https://user@d.example.com",
            "https://d.example.com/?a=b",
            "https://d.example.com/#frag",
            "ftp://d.example.com",
            "https://",
            "d.example.com",
            "https://[bad-host",
            "https://d.example.com:99999",
        ):
            with self.subTest(url=url), self.assertRaises(dd.ConfigError):
                dd.normalize_origin(url, label="x", allow_insecure_http=False)


class BuildUpdatedEnvTests(unittest.TestCase):
    def test_appends_when_absent_and_preserves_every_line(self) -> None:
        updated = dd.build_updated_env(SECRET_ENV, DIGEST)
        self.assertEqual(updated, SECRET_ENV + f"API_IMAGE={DIGEST}\n")

    def test_replaces_existing_in_place(self) -> None:
        env = f"POSTGRES_USER=u\nAPI_IMAGE={OLD_DIGEST}\nJWT_KEY=k\n"
        self.assertEqual(
            dd.build_updated_env(env, DIGEST),
            f"POSTGRES_USER=u\nAPI_IMAGE={DIGEST}\nJWT_KEY=k\n",
        )

    def test_drops_duplicate_api_image_lines(self) -> None:
        env = f"POSTGRES_USER=u\nAPI_IMAGE=one\nAPI_IMAGE=two\nJWT_KEY=k\n"
        updated = dd.build_updated_env(env, DIGEST)
        self.assertEqual(updated.count("API_IMAGE="), 1)
        self.assertIn("JWT_KEY=k", updated)

    def test_preserves_crlf(self) -> None:
        env = "POSTGRES_USER=u\r\nJWT_KEY=k\r\n"
        self.assertEqual(
            dd.build_updated_env(env, DIGEST), f"POSTGRES_USER=u\r\nJWT_KEY=k\r\nAPI_IMAGE={DIGEST}\r\n"
        )

    def test_mixed_line_endings_never_merge_neighbouring_lines(self) -> None:
        env = f"POSTGRES_USER=u\nAPI_IMAGE={OLD_DIGEST}\r\nJWT_KEY=k\nOTHER=1\r\n"
        self.assertEqual(
            dd.build_updated_env(env, DIGEST),
            f"POSTGRES_USER=u\nAPI_IMAGE={DIGEST}\r\nJWT_KEY=k\nOTHER=1\r\n",
        )

    def test_replaces_export_and_spaced_api_image_lines(self) -> None:
        env = f"POSTGRES_USER=u\nexport API_IMAGE = {OLD_DIGEST}\n  API_IMAGE=two\nJWT_KEY=k\n"
        updated = dd.build_updated_env(env, DIGEST)
        self.assertEqual(updated, f"POSTGRES_USER=u\nAPI_IMAGE={DIGEST}\nJWT_KEY=k\n")

    def test_handles_env_without_trailing_newline(self) -> None:
        updated = dd.build_updated_env("POSTGRES_USER=u\nJWT_KEY=k", DIGEST)
        self.assertEqual(updated, f"POSTGRES_USER=u\nJWT_KEY=k\nAPI_IMAGE={DIGEST}\n")

    def test_idempotent(self) -> None:
        once = dd.build_updated_env(SECRET_ENV, DIGEST)
        self.assertEqual(dd.build_updated_env(once, DIGEST), once)

    def test_fails_closed_on_empty_or_non_string(self) -> None:
        for env in (None, "", "   \n", 5, {"a": 1}):
            with self.subTest(env=env), self.assertRaises(dd.DeployError):
                dd.build_updated_env(env, DIGEST)

    def test_fails_closed_without_postgres_user_marker(self) -> None:
        with self.assertRaises(dd.DeployError):
            dd.build_updated_env("JWT_KEY=k\nOTHER=1\n", DIGEST)

    def test_marker_must_be_a_line_start(self) -> None:
        with self.assertRaises(dd.DeployError):
            dd.build_updated_env("# note POSTGRES_USER=x\n", DIGEST)


class EndToEndTests(ServerCase):
    def test_success_preserves_secrets_and_orders_calls(self) -> None:
        code, out, err = self.run_main()

        self.assertEqual(code, 0, msg=err)
        self.assertEqual(self.posts("/api/compose.saveEnvironment"), [
            {"composeId": COMPOSE_ID, "env": SECRET_ENV + f"API_IMAGE={DIGEST}\n"}
        ])
        paths = self.state.paths()
        update_index = paths.index("POST /api/compose.saveEnvironment")
        deploy_index = paths.index("POST /api/compose.deploy")
        self.assertLess(update_index, deploy_index)
        self.assertEqual(len(self.posts("/api/compose.deploy")), 1)
        self.assertIn("deploy and smoke checks passed", out)
        self.assert_no_leak(out, err)

    def test_every_dokploy_request_sends_the_key_header_only_to_the_origin(self) -> None:
        self.run_main()
        for method, path, headers, _ in self.state.requests:
            if is_dokploy_request(path):
                self.assertEqual(headers.get("x-api-key"), API_KEY, msg=f"{method} {path}")
            else:
                self.assertNotIn("x-api-key", headers, msg=f"{method} {path}")

    def test_prints_previous_digest_for_rollback(self) -> None:
        self.state.env = SECRET_ENV + f"API_IMAGE={OLD_DIGEST}\n"

        code, out, _ = self.run_main()

        self.assertEqual(code, 0)
        self.assertIn(f"previous API_IMAGE: {OLD_DIGEST}", out)

    def test_previous_digest_uses_last_value_and_strips_quotes(self) -> None:
        self.state.env = SECRET_ENV + f"API_IMAGE=first\nAPI_IMAGE=\"{OLD_DIGEST}\"\n"

        code, out, _ = self.run_main()

        self.assertEqual(code, 0)
        self.assertIn(f"previous API_IMAGE: {OLD_DIGEST}", out)

    def test_same_image_skips_env_write_but_still_deploys(self) -> None:
        self.state.env = SECRET_ENV + f"API_IMAGE={DIGEST}\n"

        code, _, _ = self.run_main()

        self.assertEqual(code, 0)
        self.assertEqual(self.posts("/api/compose.saveEnvironment"), [])
        self.assertEqual(len(self.posts("/api/compose.deploy")), 1)

    def test_empty_env_aborts_before_any_write(self) -> None:
        for env in ("", None, "   "):
            with self.subTest(env=env):
                self.state.requests.clear()
                self.state.env = env

                code, out, err = self.run_main()

                self.assertEqual(code, 1)
                self.assertEqual(self.posts("/api/compose.saveEnvironment"), [])
                self.assertEqual(self.posts("/api/compose.deploy"), [])
                self.assertIn("empty environment", err)
                self.assert_no_leak(out, err)

    def test_env_without_marker_aborts_before_any_write(self) -> None:
        self.state.env = "JWT_KEY=jwt-DO-NOT-LEAK\nOTHER=1\n"

        code, out, err = self.run_main()

        self.assertEqual(code, 1)
        self.assertEqual(self.posts("/api/compose.saveEnvironment"), [])
        self.assertEqual(self.posts("/api/compose.deploy"), [])
        self.assert_no_leak(out, err)

    def test_update_ignored_by_server_restores_and_skips_deploy(self) -> None:
        self.state.ignore_update = True

        code, out, err = self.run_main()

        self.assertEqual(code, 1)
        self.assertEqual(self.posts("/api/compose.deploy"), [])
        updates = self.posts("/api/compose.saveEnvironment")
        self.assertEqual(updates[-1], {"composeId": COMPOSE_ID, "env": SECRET_ENV})
        self.assertIn("did not match", err)
        self.assert_no_leak(out, err)

    def test_unauthorized_key_fails_without_leaking(self) -> None:
        other_key = "wrong-key-LEAK-CHECK"
        code, out, err = self.run_main({"DOKPLOY_API_KEY": other_key})

        self.assertEqual(code, 1)
        self.assertIn("HTTP 401", err)
        self.assertNotIn(other_key, out + err)
        self.assertEqual(self.posts("/api/compose.saveEnvironment"), [])
        compose_one_calls = [
            p for m, p, _, _ in self.state.requests if m == "GET" and p.startswith("/api/compose.one")
        ]
        self.assertEqual(len(compose_one_calls), 1)

    def test_transient_transport_error_on_compose_one_retries_and_succeeds(self) -> None:
        real_http = dd._http
        failures_remaining = [2]

        def flaky_http(method: str, url: str, **kwargs: object) -> tuple[int, bytes]:
            if method == "GET" and "/api/compose.one" in url and failures_remaining[0] > 0:
                failures_remaining[0] -= 1
                raise dd.TransportError("request failed (TimeoutError)")
            return real_http(method, url, **kwargs)

        dd._http = flaky_http
        try:
            code, out, err = self.run_main()
        finally:
            dd._http = real_http

        self.assertEqual(code, 0, msg=err)
        self.assertEqual(failures_remaining[0], 0)
        self.assertIn("deploy and smoke checks passed", out)
        self.assert_no_leak(out, err)

    def test_transport_error_on_post_deploy_never_retries(self) -> None:
        real_http = dd._http
        deploy_attempts = [0]

        def failing_deploy(method: str, url: str, **kwargs: object) -> tuple[int, bytes]:
            if method == "POST" and "/api/compose.deploy" in url:
                deploy_attempts[0] += 1
                raise dd.TransportError("request failed (TimeoutError)")
            return real_http(method, url, **kwargs)

        dd._http = failing_deploy
        try:
            code, out, err = self.run_main()
        finally:
            dd._http = real_http

        self.assertEqual(code, 1)
        self.assertEqual(deploy_attempts[0], 1)
        self.assertIn(
            "Dokploy POST compose.deploy: request failed (TimeoutError), attempt 1 of 1", err
        )
        self.assert_no_leak(out, err)


class PollingTests(ServerCase):
    def test_running_then_done_succeeds(self) -> None:
        self.state.deployment_sequence = ["running", "running", "done"]

        code, _, err = self.run_main()

        self.assertEqual(code, 0, msg=err)
        self.assertGreaterEqual(self.state.polls_after_deploy, 3)

    def test_error_status_fails_and_skips_smoke(self) -> None:
        self.state.deployment_sequence = ["running", "error"]

        code, _, err = self.run_main()

        self.assertEqual(code, 1)
        self.assertIn("status 'error'", err)
        self.assertNotIn("GET /health/live", self.state.paths())

    def test_cancelled_status_fails(self) -> None:
        self.state.deployment_sequence = ["cancelled"]

        code, _, err = self.run_main()

        self.assertEqual(code, 1)
        self.assertIn("status 'cancelled'", err)

    def test_stuck_running_times_out(self) -> None:
        self.state.deployment_sequence = ["running"]

        code, _, err = self.run_main(extra_args=["--timeout-seconds", "10"])

        self.assertEqual(code, 1)
        self.assertIn("did not finish within 10 seconds", err)
        self.assertNotIn("GET /health/live", self.state.paths())

    def test_transient_poll_errors_are_tolerated(self) -> None:
        self.state.poll_failures = 2

        code, _, err = self.run_main()

        self.assertEqual(code, 0, msg=err)

    def test_persistent_poll_errors_report_the_last_error_on_timeout(self) -> None:
        self.state.poll_failures = 10_000

        code, _, err = self.run_main(extra_args=["--timeout-seconds", "5"])

        self.assertEqual(code, 1)
        self.assertIn("did not finish within 5 seconds", err)
        self.assertIn("last poll error", err)

    def test_created_at_orders_mixed_fractional_timestamps(self) -> None:
        plain = {"createdAt": "2026-12-21T00:00:00Z"}
        fractional = {"createdAt": "2026-12-21T00:00:00.5Z"}
        offset = {"createdAt": "2026-12-21T01:00:00+01:00"}

        self.assertGreater(dd._created_at(fractional), dd._created_at(plain))
        self.assertEqual(dd._created_at(offset), dd._created_at(plain))
        self.assertEqual(dd._created_at({"createdAt": 5}), 0.0)
        self.assertEqual(dd._created_at({"createdAt": "not a date"}), 0.0)

    def test_old_done_deployment_is_not_mistaken_for_the_new_one(self) -> None:
        # Only the pre-existing "done" row exists: the new deployment never appears.
        self.state.deployment_sequence = ["running"]
        self.state.deployments_before = [
            {"deploymentId": "old-1", "status": "done", "createdAt": "2026-01-01T00:00:00Z"}
        ]

        code, _, err = self.run_main(extra_args=["--timeout-seconds", "5"])

        self.assertEqual(code, 1)
        self.assertIn("did not finish", err)


class SmokeTests(ServerCase):
    def test_all_four_endpoints_are_probed(self) -> None:
        self.run_main()

        probed = [f"{m} {p}" for m, p, _, _ in self.state.requests if not is_dokploy_request(p)]
        self.assertEqual(
            probed,
            [
                "GET /health/live",
                "GET /health/ready",
                "GET /api/clinic",
                "GET /openapi/v1.json",
            ],
        )

    def test_persistent_503_fails(self) -> None:
        self.state.smoke_status["/health/ready"] = [503]

        code, _, err = self.run_main(extra_args=["--smoke-timeout-seconds", "20"])

        self.assertEqual(code, 1)
        self.assertIn("smoke check GET /health/ready failed", err)
        self.assertIn("HTTP 503", err)

    def test_transient_503_then_200_passes(self) -> None:
        self.state.smoke_status["/health/ready"] = [503, 503, 200]

        code, out, err = self.run_main()

        self.assertEqual(code, 0, msg=err)
        self.assertIn("smoke ok: GET /health/ready", out)

    def test_openapi_31_fails(self) -> None:
        self.state.openapi_version = "3.1.0"

        code, _, err = self.run_main(extra_args=["--smoke-timeout-seconds", "10"])

        self.assertEqual(code, 1)
        self.assertIn("openapi field does not start with 3.2", err)

    def test_clinic_401_fails(self) -> None:
        self.state.smoke_status["/api/clinic"] = [401]

        code, _, err = self.run_main(extra_args=["--smoke-timeout-seconds", "10"])

        self.assertEqual(code, 1)
        self.assertIn("GET /api/clinic got HTTP 401", err)

    def assert_fails_fast(self, status: int) -> None:
        self.state.smoke_status = {"/health/live": [status]}

        code, _, err = self.run_main()

        self.assertEqual(code, 1)
        self.assertIn(f"GET /health/live got HTTP {status}; wrong target?", err)
        live = [p for m, p, _, _ in self.state.requests if p == "/health/live"]
        self.assertEqual(len(live), 1)

    def test_redirect_fails_fast_without_retrying(self) -> None:
        self.assert_fails_fast(302)

    def test_forbidden_fails_fast_without_retrying(self) -> None:
        self.assert_fails_fast(403)


class RedirectTests(ServerCase):
    def test_redirect_from_dokploy_is_not_followed(self) -> None:
        other = MockDokploy()
        other_server = ThreadingHTTPServer(("127.0.0.1", 0), _make_handler(other))
        thread = threading.Thread(target=other_server.serve_forever, daemon=True)
        thread.start()
        self.addCleanup(thread.join, 5)
        self.addCleanup(other_server.server_close)
        self.addCleanup(other_server.shutdown)
        self.state.redirect_to = f"http://127.0.0.1:{other_server.server_address[1]}/steal"

        code, out, err = self.run_main()

        self.assertEqual(code, 1)
        self.assertEqual(other.requests, [])
        self.assertIn("HTTP 302", err)
        self.assert_no_leak(out, err)


class TransportFailureTests(unittest.TestCase):
    def test_connection_refused_reports_class_name_only(self) -> None:
        server = ThreadingHTTPServer(("127.0.0.1", 0), BaseHTTPRequestHandler)
        port = server.server_address[1]
        server.server_close()
        fake = FakeClock()
        environ = {
            "DOKPLOY_URL": f"http://127.0.0.1:{port}",
            "DOKPLOY_API_KEY": API_KEY,
            "DOKPLOY_COMPOSE_ID": COMPOSE_ID,
            "API_IMAGE": DIGEST,
            "DEPLOY_BASE_URL": f"http://127.0.0.1:{port}",
        }
        out, err = io.StringIO(), io.StringIO()

        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = dd.main(["--allow-insecure-http"], environ, sleep=fake.sleep, clock=fake.clock)

        self.assertEqual(code, 1)
        self.assertIn("Dokploy GET compose.one: request failed (", err.getvalue())
        self.assertIn("while connecting or sending, attempt 3 of 3", err.getvalue())
        self.assertNotIn(API_KEY, out.getvalue() + err.getvalue())
        self.assertNotIn(COMPOSE_ID, err.getvalue())
        self.assertNotIn(str(port), err.getvalue())

    def silent_server_port(self) -> int:
        """A listener whose backlog completes TCP connects but that never sends a byte."""
        listener = socket.create_server(("127.0.0.1", 0))
        self.addCleanup(listener.close)
        return listener.getsockname()[1]

    def test_response_timeout_names_the_response_stage(self) -> None:
        port = self.silent_server_port()

        with self.assertRaises(dd.TransportError) as raised:
            dd._http("POST", f"http://127.0.0.1:{port}/x", body={"a": 1}, timeout=0.2)

        self.assertEqual(
            str(raised.exception), "request failed (TimeoutError) while waiting for the response"
        )

    def test_timeout_before_the_request_is_sent_names_the_connect_stage(self) -> None:
        # The TLS handshake never completes, so the HTTP request is never sent.
        port = self.silent_server_port()

        with self.assertRaises(dd.TransportError) as raised:
            dd._http("GET", f"https://127.0.0.1:{port}/x", timeout=0.2)

        self.assertEqual(
            str(raised.exception), "request failed (TimeoutError) while connecting or sending"
        )

    def test_invalid_header_never_echoes_its_value(self) -> None:
        port = self.silent_server_port()

        with self.assertRaises(dd.TransportError) as raised:
            dd._http(
                "GET",
                f"http://127.0.0.1:{port}/x",
                headers={"x-api-key": f"{API_KEY}\nx"},
                timeout=0.2,
            )

        self.assertEqual(
            str(raised.exception), "request failed (ValueError) while connecting or sending"
        )


class CliInputTests(unittest.TestCase):
    def base_environ(self) -> dict[str, str]:
        return {
            "DOKPLOY_URL": "https://dokploy.example.com",
            "DOKPLOY_API_KEY": API_KEY,
            "DOKPLOY_COMPOSE_ID": COMPOSE_ID,
            "API_IMAGE": DIGEST,
            "DEPLOY_BASE_URL": "https://staging.example.com",
        }

    def run_cli(self, environ: dict[str, str], argv: list[str] | None = None) -> tuple[int, str]:
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = dd.main(argv or [], environ, sleep=lambda _: None, clock=FakeClock().clock)
        self.assertNotIn(API_KEY, out.getvalue() + err.getvalue())
        return code, err.getvalue()

    def test_missing_api_key_is_exit_2(self) -> None:
        environ = self.base_environ()
        del environ["DOKPLOY_API_KEY"]
        code, err = self.run_cli(environ)
        self.assertEqual(code, 2)
        self.assertIn("DOKPLOY_API_KEY", err)

    def test_blank_api_key_is_exit_2(self) -> None:
        environ = self.base_environ()
        environ["DOKPLOY_API_KEY"] = "   "
        self.assertEqual(self.run_cli(environ)[0], 2)

    def test_api_key_with_header_injection_characters_is_exit_2(self) -> None:
        environ = self.base_environ()
        environ["DOKPLOY_API_KEY"] = "abc\r\nX-Evil: 1"
        self.assertEqual(self.run_cli(environ)[0], 2)

    def test_http_dokploy_url_is_exit_2_without_flag(self) -> None:
        environ = self.base_environ()
        environ["DOKPLOY_URL"] = "http://dokploy.example.com"
        code, err = self.run_cli(environ)
        self.assertEqual(code, 2)
        self.assertIn("https", err)

    def test_http_smoke_url_is_exit_2_without_flag(self) -> None:
        environ = self.base_environ()
        environ["DEPLOY_BASE_URL"] = "http://staging.example.com"
        self.assertEqual(self.run_cli(environ)[0], 2)

    def test_tag_image_is_exit_2(self) -> None:
        environ = self.base_environ()
        environ["API_IMAGE"] = "ghcr.io/gramnaster/patientbooking-api:latest"
        code, err = self.run_cli(environ)
        self.assertEqual(code, 2)
        self.assertIn("tags are not accepted", err)

    def test_missing_required_values_are_exit_2(self) -> None:
        for name in ("DOKPLOY_URL", "DOKPLOY_COMPOSE_ID", "API_IMAGE", "DEPLOY_BASE_URL"):
            with self.subTest(name=name):
                environ = self.base_environ()
                del environ[name]
                self.assertEqual(self.run_cli(environ)[0], 2)

    def test_non_positive_timeout_is_exit_2(self) -> None:
        self.assertEqual(self.run_cli(self.base_environ(), ["--timeout-seconds", "0"])[0], 2)

    def test_non_finite_timeout_is_exit_2(self) -> None:
        for value in ("nan", "inf"):
            with self.subTest(value=value):
                self.assertEqual(self.run_cli(self.base_environ(), ["--timeout-seconds", value])[0], 2)

    def test_malformed_url_is_exit_2_without_echoing_it(self) -> None:
        environ = self.base_environ()
        environ["DOKPLOY_URL"] = "https://[secret-host"
        code, err = self.run_cli(environ)
        self.assertEqual(code, 2)
        self.assertNotIn("secret-host", err)

    def test_api_key_flag_is_not_accepted(self) -> None:
        with self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()):
            dd.main(["--api-key", API_KEY], self.base_environ())

    def test_custom_api_key_env_name(self) -> None:
        environ = self.base_environ()
        del environ["DOKPLOY_API_KEY"]
        code, err = self.run_cli(environ, ["--api-key-env", "MY_KEY"])
        self.assertEqual(code, 2)
        self.assertIn("MY_KEY", err)


if __name__ == "__main__":
    unittest.main()
