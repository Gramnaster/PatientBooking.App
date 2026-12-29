# Load rig

A local Compose stack (project `patientbooking-perf`) plus three `k6` scripts. Results describe the dev PC that ran
them, not the 2 vCPU VPS. Never run it on the VPS.

## Run

```sh
export API_IMAGE=ghcr.io/gramnaster/patientbooking-api@sha256:<digest>   # or a locally built tag
python perf/run.py --smoke            # about one minute of load
python perf/run.py                    # all three scripts, about five and a half minutes each
python perf/run.py clinic-reads       # one script
```

It needs Docker and Python, and refuses to start with under 6 GiB of free RAM unless `--force`. Secrets are generated
in memory per run. The stack and its volumes are removed afterwards. The API listens on `127.0.0.1:18480`
(`PERF_API_PORT` changes it) and the network uses `172.31.247.0/24`. `PERF_API_CPUS=2` limits the API to the VPS's
CPU count. Memory limits match the root `docker-compose.yml`.

Each script runs idle, steady, burst and drain. `DURATION_IDLE`, `DURATION_STEADY`, `DURATION_BURST`,
`DURATION_DRAIN` (seconds), `VUS_STEADY`, `VUS_BURST`, `RATE_STEADY` and `RATE_BURST` (reads only) override the
defaults. Keep VUs at 250 or less, and a whole script under 15 minutes.

## Results

`perf/results/<timestamp>/` holds `summary.md`, `summary.json` and the raw `k6` output.

| Number | Meaning |
|---|---|
| requests, /s | All HTTP requests, averaged over all four phases, so lower than the steady rate |
| 5xx, 429 | Server errors and rate-limit rejections. Any one fails the run. |
| checks | Share of assertions that passed. 0.99 or less fails. |
| dropped iterations | Reads `k6` could not start on time, so the target rate was not reached |
| p50, p95, p99 | Latency per class. Cached clinic reads fail at p95 of 10 ms or more; the rest are only recorded. |
| hub_push_latency | Create request sent to the caller's own `BookingStateChanged` received |
| SQL per request | `pg_stat_statements` calls and time divided by requests. Includes background polling. |
| Outbox peak, drain | Unsent rows in both outboxes, and seconds from the end of the burst until there are none |
| Memory | `docker stats` peak per phase. API, PostgreSQL, RabbitMQ, Valkey and Kafka over 2.5 GiB in steady fails, and so does a missing, restarted or OOM-killed container. |

`k6` and `smtp4dev` are not counted in the five-service total.
