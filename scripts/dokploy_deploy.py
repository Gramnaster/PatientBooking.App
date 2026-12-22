#!/usr/bin/env python3
"""Deploy a digest-pinned API image through Dokploy's API, then smoke-test it.

Flow: validate inputs, read the Dokploy compose environment, set API_IMAGE in it (every other
line preserved byte for byte), verify the write, trigger the deploy, poll until the new
deployment finishes, then probe the public endpoints.

Security rules this script keeps:
- The Dokploy API key is read from an environment variable, never from argv, and only ever sent
  in the x-api-key header to the validated Dokploy origin.
- HTTP redirects are never followed, so the key cannot be forwarded to another host.
- Response bodies, the Dokploy environment, and the key are never printed. Errors carry only
  HTTP status codes, exception class names, API endpoint names, failure stages, and attempt counts.
- An empty or unrecognizable environment aborts before any write, so a bad read cannot wipe the
  secrets stored in Dokploy.

Exit codes: 0 deployed and smoke-tested, 1 deploy or smoke failure, 2 invalid input.
"""

from __future__ import annotations

import argparse
import http.client
import json
import math
import os
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from collections.abc import Callable, Mapping, Sequence
from datetime import datetime, timezone
from typing import Any

IMAGE_REF_PATTERN = re.compile(r"ghcr\.io/gramnaster/patientbooking-api@sha256:[0-9a-f]{64}")
COMPOSE_ID_PATTERN = re.compile(r"[A-Za-z0-9_-]{1,64}")
ENV_MARKER_PATTERN = re.compile(r"^[ \t]*POSTGRES_USER=", re.MULTILINE)
API_IMAGE_LINE_PATTERN = re.compile(r"^[ \t]*(?:export[ \t]+)?API_IMAGE[ \t]*=")
API_KEY_PATTERN = re.compile(r"[\x21-\x7e]+")

DEFAULT_TIMEOUT_SECONDS = 300
DEFAULT_SMOKE_TIMEOUT_SECONDS = 180
REQUEST_TIMEOUT_SECONDS = 30
GET_MAX_ATTEMPTS = 3
GET_RETRY_BACKOFF_SECONDS = 2.0
MAX_RESPONSE_BYTES = 16 * 1024 * 1024
SMOKE_BACKOFF_START_SECONDS = 2.0
SMOKE_BACKOFF_MAX_SECONDS = 15.0
POLL_INTERVAL_SECONDS = 5.0

FAILED_DEPLOYMENT_STATUSES = frozenset({"error", "cancelled"})
FAIL_FAST_SMOKE_STATUSES = frozenset({301, 302, 303, 307, 308, 401, 403})


class ConfigError(Exception):
    """Invalid input; exit code 2."""


class DeployError(Exception):
    """Deploy or smoke failure with a message that is safe to print; exit code 1."""


class TransportError(DeployError):
    """Transient transport failure (timeout, reset, DNS) safe to retry on read-only GETs."""


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):  # noqa: ANN001
        return None


# An empty ProxyHandler ignores HTTP(S)_PROXY, so the API key never travels through an env proxy.
_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}), _NoRedirect)


def validate_image_ref(image_ref: str) -> str:
    if not IMAGE_REF_PATTERN.fullmatch(image_ref):
        raise ConfigError(
            "image ref must be ghcr.io/gramnaster/patientbooking-api@sha256:<64 lowercase hex>; "
            "tags are not accepted"
        )
    return image_ref


def validate_compose_id(compose_id: str) -> str:
    if not COMPOSE_ID_PATTERN.fullmatch(compose_id):
        raise ConfigError("compose id must be 1 to 64 letters, digits, '-' or '_'")
    return compose_id


def normalize_origin(url: str, *, label: str, allow_insecure_http: bool) -> str:
    """Return the URL without a trailing slash; require https unless explicitly relaxed."""
    try:
        parsed = urllib.parse.urlsplit(url.strip())
        _ = parsed.port  # raises ValueError for a malformed or out-of-range port
    except ValueError:
        # Fixed text only: the URL itself can be a secret and must not reach a traceback.
        raise ConfigError(f"{label} is not a valid URL") from None
    allowed = {"https", "http"} if allow_insecure_http else {"https"}
    if parsed.scheme not in allowed:
        raise ConfigError(f"{label} must use https://")
    if not parsed.hostname:
        raise ConfigError(f"{label} has no host")
    if parsed.username is not None or parsed.password is not None:
        raise ConfigError(f"{label} must not contain credentials")
    if parsed.query or parsed.fragment:
        raise ConfigError(f"{label} must not contain a query or fragment")
    return urllib.parse.urlunsplit((parsed.scheme, parsed.netloc, parsed.path.rstrip("/"), "", ""))


def _line_ending(line: str) -> str:
    return line[len(line.rstrip("\r\n")) :]


def build_updated_env(env: object, image_ref: str) -> str:
    """Set API_IMAGE in a Dokploy dotenv string, keeping every other line and its ending as it was."""
    if not isinstance(env, str) or not env.strip():
        raise DeployError("Dokploy returned an empty environment; refusing to overwrite it")
    if not ENV_MARKER_PATTERN.search(env):
        raise DeployError(
            "Dokploy environment has no POSTGRES_USER= line; refusing to overwrite it"
        )
    # Each element keeps its own terminator, so mixed CRLF/LF files never merge neighbouring lines.
    lines = re.findall(r"[^\n]*\n|[^\n]+", env)
    result: list[str] = []
    replaced = False
    for line in lines:
        if API_IMAGE_LINE_PATTERN.match(line):
            if not replaced:
                result.append(f"API_IMAGE={image_ref}{_line_ending(line)}")
                replaced = True
            continue
        result.append(line)
    if not replaced:
        newline = "\r\n" if "\r\n" in env else "\n"
        while result and not result[-1].strip():
            result.pop()
        if result and not _line_ending(result[-1]):
            result[-1] += newline
        result.append(f"API_IMAGE={image_ref}{newline}")
    return "".join(result)


def _env_without_api_image(env: object) -> list[str] | None:
    if not isinstance(env, str):
        return None
    lines = [line.rstrip("\r") for line in env.split("\n")]
    lines = [line for line in lines if not API_IMAGE_LINE_PATTERN.match(line)]
    while lines and not lines[-1].strip():
        lines.pop()
    return lines


def _api_image_values(env: object) -> list[str]:
    if not isinstance(env, str):
        return []
    return [
        line.rstrip("\r").split("=", 1)[1]
        for line in env.split("\n")
        if API_IMAGE_LINE_PATTERN.match(line)
    ]


def _http(
    method: str,
    url: str,
    *,
    headers: Mapping[str, str] | None = None,
    body: object | None = None,
    timeout: float = REQUEST_TIMEOUT_SECONDS,
) -> tuple[int, bytes]:
    """One request, no redirects. Transport failures raise TransportError with only a class name and stage."""
    data = None if body is None else json.dumps(body).encode("utf-8")
    request_headers = {"Accept": "application/json", **(headers or {})}
    if data is not None:
        request_headers["Content-Type"] = "application/json"
    request = urllib.request.Request(url, data=data, method=method, headers=request_headers)
    try:
        with _OPENER.open(request, timeout=timeout) as response:
            payload = response.read(MAX_RESPONSE_BYTES + 1)
            if len(payload) > MAX_RESPONSE_BYTES:
                raise DeployError("response exceeded the size limit")
            return response.status, payload
    except urllib.error.HTTPError as error:
        status = error.code
        error.close()
        return status, b""
    except (urllib.error.URLError, http.client.HTTPException, OSError, ValueError) as error:
        # Class name only: ValueError text can echo a header value, which includes the API key.
        reason = error.reason if isinstance(error, urllib.error.URLError) else error
        # urllib wraps connect, TLS, and send errors in URLError; response errors arrive unwrapped.
        # A POST that failed while waiting for the response may already have been applied.
        before_response = isinstance(error, (urllib.error.URLError, ValueError))
        stage = "connecting or sending" if before_response else "waiting for the response"
        raise TransportError(f"request failed ({type(reason).__name__}) while {stage}") from None


class DokployClient:
    def __init__(
        self,
        base_url: str,
        api_key: str,
        timeout: float = REQUEST_TIMEOUT_SECONDS,
        sleep: Callable[[float], None] = time.sleep,
    ):
        self._base_url = base_url
        self._headers = {"x-api-key": api_key}
        self._timeout = timeout
        self._sleep = sleep

    def _call(
        self,
        method: str,
        path: str,
        *,
        params: Mapping[str, str] | None = None,
        body: object | None = None,
        retry_transport: bool = False,
    ) -> Any:
        query = f"?{urllib.parse.urlencode(params)}" if params else ""
        max_attempts = GET_MAX_ATTEMPTS if (retry_transport and method == "GET") else 1
        delay = GET_RETRY_BACKOFF_SECONDS
        for attempt in range(1, max_attempts + 1):
            try:
                status, payload = _http(
                    method,
                    f"{self._base_url}/api/{path}{query}",
                    headers=self._headers,
                    body=body,
                    timeout=self._timeout,
                )
                break
            except TransportError as error:
                if attempt >= max_attempts:
                    raise TransportError(
                        f"Dokploy {method} {path}: {error}, attempt {attempt} of {max_attempts}"
                    ) from None
                self._sleep(delay)
                delay *= 2
        if not 200 <= status < 300:
            raise DeployError(f"Dokploy {method} {path} returned HTTP {status}")
        if not payload.strip():
            return None
        try:
            return json.loads(payload)
        except ValueError:
            raise DeployError(f"Dokploy {method} {path} returned invalid JSON") from None

    def get_compose_env(self, compose_id: str) -> object:
        compose = self._call(
            "GET", "compose.one", params={"composeId": compose_id}, retry_transport=True
        )
        if not isinstance(compose, dict):
            raise DeployError("Dokploy compose.one returned an unexpected shape")
        return compose.get("env")

    def update_env(self, compose_id: str, env: str) -> None:
        self._call("POST", "compose.saveEnvironment", body={"composeId": compose_id, "env": env})

    def deployments(self, compose_id: str, *, retry_transport: bool = False) -> list[dict[str, Any]]:
        result = self._call(
            "GET",
            "deployment.allByCompose",
            params={"composeId": compose_id},
            retry_transport=retry_transport,
        )
        if not isinstance(result, list):
            raise DeployError("Dokploy deployment.allByCompose returned an unexpected shape")
        return [item for item in result if isinstance(item, dict)]

    def deploy(self, compose_id: str) -> None:
        self._call("POST", "compose.deploy", body={"composeId": compose_id})


def _deployment_ids(deployments: Sequence[Mapping[str, Any]]) -> set[str]:
    return {d["deploymentId"] for d in deployments if isinstance(d.get("deploymentId"), str)}


def wait_for_deployment(
    client: DokployClient,
    compose_id: str,
    known_ids: set[str],
    *,
    timeout_seconds: float,
    poll_interval: float,
    sleep: Callable[[float], None],
    clock: Callable[[], float],
) -> None:
    deadline = clock() + timeout_seconds
    last_poll_error = ""
    while True:
        try:
            listed = client.deployments(compose_id)
        except DeployError as error:
            # A blip while Dokploy restarts containers must not abort a deploy that is still running.
            last_poll_error = str(error)
            listed = []
        fresh = [
            d
            for d in listed
            if isinstance(d.get("deploymentId"), str) and d["deploymentId"] not in known_ids
        ]
        if fresh:
            newest = max(fresh, key=_created_at)
            status = newest.get("status")
            if status == "done":
                return
            if status in FAILED_DEPLOYMENT_STATUSES:
                raise DeployError(f"Dokploy deployment ended with status '{status}'")
        if clock() >= deadline:
            suffix = f" (last poll error: {last_poll_error})" if last_poll_error else ""
            raise DeployError(f"deployment did not finish within {timeout_seconds:g} seconds{suffix}")
        sleep(poll_interval)


def _created_at(deployment: Mapping[str, Any]) -> float:
    """Epoch seconds for ordering; a string compare misorders mixed fractional-second timestamps."""
    raw = deployment.get("createdAt")
    if not isinstance(raw, str):
        return 0.0
    try:
        parsed = datetime.fromisoformat(raw.replace("Z", "+00:00"))
    except ValueError:
        return 0.0
    return (parsed if parsed.tzinfo else parsed.replace(tzinfo=timezone.utc)).timestamp()


def _check_openapi(payload: bytes) -> str | None:
    try:
        document = json.loads(payload)
    except ValueError:
        return "body is not valid JSON"
    version = document.get("openapi") if isinstance(document, dict) else None
    if not isinstance(version, str) or not version.startswith("3.2"):
        return "openapi field does not start with 3.2"
    return None


SMOKE_CHECKS: tuple[tuple[str, Callable[[bytes], str | None] | None], ...] = (
    ("/health/live", None),
    ("/health/ready", None),
    ("/api/clinic", None),
    ("/openapi/v1.json", _check_openapi),
)


def run_smoke_checks(
    base_url: str,
    *,
    timeout_seconds: float,
    sleep: Callable[[float], None],
    clock: Callable[[], float],
) -> None:
    """Probe each endpoint with exponential backoff, so a starting Kestrel or Traefik can settle."""
    deadline = clock() + timeout_seconds
    for path, validate in SMOKE_CHECKS:
        delay = SMOKE_BACKOFF_START_SECONDS
        attempts = 0
        while True:
            attempts += 1
            failure = _probe(base_url, path, validate)
            if failure is None:
                print(f"smoke ok: GET {path}", flush=True)
                break
            if clock() + delay >= deadline:
                raise DeployError(f"smoke check GET {path} failed after {attempts} attempt(s): {failure}")
            sleep(delay)
            delay = min(delay * 2, SMOKE_BACKOFF_MAX_SECONDS)


def _probe(base_url: str, path: str, validate: Callable[[bytes], str | None] | None) -> str | None:
    try:
        status, payload = _http("GET", f"{base_url}{path}")
    except DeployError as error:
        return str(error)
    if status in FAIL_FAST_SMOKE_STATUSES:
        # Redirects and auth walls on public endpoints mean a wrong target, not a stack still starting.
        raise DeployError(f"smoke check GET {path} got HTTP {status}; wrong target?")
    if status != 200:
        return f"HTTP {status}"
    return validate(payload) if validate else None


def deploy(
    *,
    dokploy_url: str,
    api_key: str,
    compose_id: str,
    image_ref: str,
    smoke_base_url: str,
    timeout_seconds: float,
    smoke_timeout_seconds: float = DEFAULT_SMOKE_TIMEOUT_SECONDS,
    poll_interval: float = POLL_INTERVAL_SECONDS,
    sleep: Callable[[float], None] = time.sleep,
    clock: Callable[[], float] = time.monotonic,
) -> None:
    client = DokployClient(dokploy_url, api_key, sleep=sleep)

    original_env = client.get_compose_env(compose_id)
    updated_env = build_updated_env(original_env, image_ref)
    previous = _api_image_values(original_env)
    # dotenv semantics: the last assignment wins, and the value may be quoted.
    previous_ref = previous[-1].strip().strip("'\"") if previous else ""
    if IMAGE_REF_PATTERN.fullmatch(previous_ref):
        print(f"previous API_IMAGE: {previous_ref}", flush=True)

    if updated_env != original_env:
        client.update_env(compose_id, updated_env)
        _verify_env_write(client, compose_id, original_env, image_ref)
    print(f"API_IMAGE set to {image_ref}", flush=True)

    known_ids = _deployment_ids(client.deployments(compose_id, retry_transport=True))
    client.deploy(compose_id)
    print("deploy triggered, waiting for Dokploy", flush=True)
    wait_for_deployment(
        client,
        compose_id,
        known_ids,
        timeout_seconds=timeout_seconds,
        poll_interval=poll_interval,
        sleep=sleep,
        clock=clock,
    )
    print("Dokploy deployment done, running smoke checks", flush=True)
    run_smoke_checks(smoke_base_url, timeout_seconds=smoke_timeout_seconds, sleep=sleep, clock=clock)


def _verify_env_write(client: DokployClient, compose_id: str, original: object, image_ref: str) -> None:
    """Read the environment back; if another writer or a bad update changed it, restore and abort."""
    after = client.get_compose_env(compose_id)
    if _env_without_api_image(after) == _env_without_api_image(original) and _api_image_values(
        after
    ) == [image_ref]:
        return
    restored = False
    if isinstance(original, str) and original.strip():
        try:
            client.update_env(compose_id, original)
            restored = client.get_compose_env(compose_id) == original
        except DeployError:
            pass
    outcome = (
        "the original environment was restored"
        if restored
        else "restore the environment manually in the Dokploy UI"
    )
    raise DeployError(f"Dokploy environment did not match after the update; {outcome}")


def _parse_args(argv: Sequence[str], environ: Mapping[str, str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawTextHelpFormatter, allow_abbrev=False
    )
    parser.add_argument("--dokploy-url", default=environ.get("DOKPLOY_URL"))
    parser.add_argument(
        "--api-key-env",
        default="DOKPLOY_API_KEY",
        help="name of the environment variable that holds the Dokploy API key",
    )
    parser.add_argument("--compose-id", default=environ.get("DOKPLOY_COMPOSE_ID"))
    parser.add_argument("--image-ref", default=environ.get("API_IMAGE"))
    parser.add_argument("--smoke-base-url", default=environ.get("DEPLOY_BASE_URL"))
    parser.add_argument("--timeout-seconds", type=float, default=DEFAULT_TIMEOUT_SECONDS)
    parser.add_argument("--smoke-timeout-seconds", type=float, default=DEFAULT_SMOKE_TIMEOUT_SECONDS)
    parser.add_argument(
        "--allow-insecure-http",
        action="store_true",
        help="accept http:// URLs; for local unit tests only",
    )
    return parser.parse_args(argv)


def main(
    argv: Sequence[str] | None = None,
    environ: Mapping[str, str] | None = None,
    *,
    sleep: Callable[[float], None] = time.sleep,
    clock: Callable[[], float] = time.monotonic,
    poll_interval: float = POLL_INTERVAL_SECONDS,
) -> int:
    environ = os.environ if environ is None else environ
    try:
        args = _parse_args(sys.argv[1:] if argv is None else argv, environ)
        for name, value in (
            ("--dokploy-url / DOKPLOY_URL", args.dokploy_url),
            ("--compose-id / DOKPLOY_COMPOSE_ID", args.compose_id),
            ("--image-ref / API_IMAGE", args.image_ref),
            ("--smoke-base-url / DEPLOY_BASE_URL", args.smoke_base_url),
        ):
            if not value or not value.strip():
                raise ConfigError(f"{name} is required")
        for timeout in (args.timeout_seconds, args.smoke_timeout_seconds):
            if not math.isfinite(timeout) or timeout <= 0:
                raise ConfigError("timeouts must be finite and positive")
        api_key = environ.get(args.api_key_env, "").strip()
        if not api_key:
            raise ConfigError(f"environment variable {args.api_key_env} is empty or unset")
        if not API_KEY_PATTERN.fullmatch(api_key):
            raise ConfigError(f"environment variable {args.api_key_env} holds characters not valid in a header")
        dokploy_url = normalize_origin(
            args.dokploy_url, label="Dokploy URL", allow_insecure_http=args.allow_insecure_http
        )
        smoke_base_url = normalize_origin(
            args.smoke_base_url, label="smoke base URL", allow_insecure_http=args.allow_insecure_http
        )
        image_ref = validate_image_ref(args.image_ref.strip())
        compose_id = validate_compose_id(args.compose_id.strip())
    except ConfigError as error:
        print(f"error: {error}", file=sys.stderr)
        return 2

    try:
        deploy(
            dokploy_url=dokploy_url,
            api_key=api_key,
            compose_id=compose_id,
            image_ref=image_ref,
            smoke_base_url=smoke_base_url,
            timeout_seconds=args.timeout_seconds,
            smoke_timeout_seconds=args.smoke_timeout_seconds,
            poll_interval=poll_interval,
            sleep=sleep,
            clock=clock,
        )
    except DeployError as error:
        print(f"deploy failed: {error}", file=sys.stderr)
        return 1
    except Exception as error:  # noqa: BLE001 - top-level boundary; a traceback could echo secrets
        print(f"deploy failed: unexpected {type(error).__name__}", file=sys.stderr)
        return 1
    print("deploy and smoke checks passed", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
