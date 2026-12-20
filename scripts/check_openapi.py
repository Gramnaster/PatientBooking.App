#!/usr/bin/env python3
"""Deterministic OpenAPI 3.2 contract verifier for PatientBooking.App.

Enforces:
1. Pure LF line endings, valid OpenAPI 3.2 JSON, and non-empty document info.
2. Optional committed-sync check ensuring build-generated spec matches HEAD.
3. Description completeness for every operation, parameter, request body,
   response, component schema, and schema property.
4. Deterministic breaking-change diffing against a baseline file or git ref,
   failing on any breaking change not explicitly listed in the approval file.
"""

from __future__ import annotations

import argparse
import json
import subprocess
import sys
from pathlib import Path
from typing import Any

HTTP_METHODS = ("get", "put", "post", "delete", "patch", "options", "head", "trace")


def _non_empty(value: Any) -> bool:
    return isinstance(value, str) and bool(value.strip())


def _canonical_json(obj: Any) -> str:
    return json.dumps(obj, sort_keys=True, separators=(",", ":"), ensure_ascii=False)


def _schema_signature(schema: Any) -> dict[str, Any]:
    """Extract comparable structural type traits of a JSON/OpenAPI schema."""
    if not isinstance(schema, dict):
        return {}
    sig: dict[str, Any] = {}
    if "$ref" in schema:
        sig["$ref"] = schema["$ref"]
    if "type" in schema:
        t = schema["type"]
        sig["type"] = sorted(t) if isinstance(t, list) else t
    if "format" in schema:
        sig["format"] = schema["format"]
    if "items" in schema:
        sig["items"] = _schema_signature(schema["items"])
    if "enum" in schema and isinstance(schema["enum"], list):
        sig["enum"] = list(schema["enum"])
    return sig


def _load_json_file(path: Path) -> tuple[dict[str, Any], bytes]:
    raw = path.read_bytes()
    data = json.loads(raw.decode("utf-8"))
    if not isinstance(data, dict):
        raise ValueError(f"{path} must contain a JSON object.")
    return data, raw


def _git_show_file(repo_root: Path, git_ref: str, rel_posix_path: str) -> dict[str, Any] | None:
    proc = subprocess.run(
        ["git", "show", f"{git_ref}:{rel_posix_path}"],
        cwd=str(repo_root),
        capture_output=True,
        check=False,
    )
    if proc.returncode != 0:
        return None
    data = json.loads(proc.stdout.decode("utf-8"))
    if not isinstance(data, dict):
        raise ValueError(f"{git_ref}:{rel_posix_path} is not a JSON object.")
    return data


def load_approved_ids(path: Path | None) -> set[str]:
    if path is None or not path.exists():
        return set()
    data = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(data, dict) or data.get("schema_version") != 1:
        raise ValueError(f"Invalid approval manifest {path}: expected schema_version=1.")
    entries = data.get("approved", [])
    if not isinstance(entries, list):
        raise ValueError(f"Invalid approval manifest {path}: 'approved' must be a list.")
    approved: set[str] = set()
    for idx, entry in enumerate(entries):
        if not isinstance(entry, dict) or not _non_empty(entry.get("id")) or not _non_empty(entry.get("reason")):
            raise ValueError(f"Invalid approval entry #{idx} in {path}: requires non-empty 'id' and 'reason'.")
        approved.add(str(entry["id"]).strip())
    return approved


def check_structure_and_descriptions(doc: dict[str, Any]) -> tuple[list[str], int, int]:
    errors: list[str] = []

    version = doc.get("openapi")
    if not isinstance(version, str) or not version.startswith("3.2."):
        errors.append(f"structure: expected OpenAPI 3.2.x, found {version!r}")

    info = doc.get("info")
    if not isinstance(info, dict):
        errors.append("structure: missing info object")
    else:
        for field in ("title", "version", "description"):
            if not _non_empty(info.get(field)):
                errors.append(f"missing-description: info.{field}")

    paths = doc.get("paths")
    op_count = 0
    if not isinstance(paths, dict) or not paths:
        errors.append("structure: paths object is missing or empty")
    else:
        for path_key in sorted(paths.keys()):
            path_item = paths[path_key]
            if not isinstance(path_item, dict):
                continue
            for method in HTTP_METHODS:
                op = path_item.get(method)
                if not isinstance(op, dict):
                    continue
                op_count += 1
                op_label = f"{method.upper()} {path_key}"
                if not _non_empty(op.get("operationId")):
                    errors.append(f"missing-metadata: {op_label} missing operationId")
                if not _non_empty(op.get("summary")):
                    errors.append(f"missing-description: {op_label} missing summary")
                if not _non_empty(op.get("description")):
                    errors.append(f"missing-description: {op_label} missing description")

                for param in op.get("parameters", []):
                    if not isinstance(param, dict):
                        continue
                    pname = param.get("name", "?")
                    pin = param.get("in", "?")
                    if not _non_empty(param.get("description")):
                        errors.append(f"missing-description: {op_label} param {pin}:{pname}")

                req_body = op.get("requestBody")
                if isinstance(req_body, dict) and not _non_empty(req_body.get("description")):
                    errors.append(f"missing-description: {op_label} requestBody")

                responses = op.get("responses")
                if not isinstance(responses, dict) or not responses:
                    errors.append(f"missing-metadata: {op_label} missing responses")
                else:
                    for status_code in sorted(responses.keys()):
                        resp = responses[status_code]
                        if isinstance(resp, dict) and not _non_empty(resp.get("description")):
                            errors.append(f"missing-description: {op_label} response {status_code}")

    schemas = doc.get("components", {}).get("schemas", {})
    schema_count = 0
    if not isinstance(schemas, dict):
        errors.append("structure: components.schemas must be an object")
    else:
        for schema_name in sorted(schemas.keys()):
            schema = schemas[schema_name]
            if not isinstance(schema, dict):
                continue
            schema_count += 1
            if not _non_empty(schema.get("description")):
                errors.append(f"missing-description: schema {schema_name}")
            props = schema.get("properties")
            if isinstance(props, dict):
                for prop_name in sorted(props.keys()):
                    prop = props[prop_name]
                    if isinstance(prop, dict) and not _non_empty(prop.get("description")):
                        errors.append(f"missing-description: schema {schema_name}.{prop_name}")

    return errors, op_count, schema_count


def _index_operations(doc: dict[str, Any]) -> dict[tuple[str, str], dict[str, Any]]:
    ops: dict[tuple[str, str], dict[str, Any]] = {}
    paths = doc.get("paths", {})
    if not isinstance(paths, dict):
        return ops
    for path_key, path_item in paths.items():
        if not isinstance(path_item, dict):
            continue
        for method in HTTP_METHODS:
            op = path_item.get(method)
            if isinstance(op, dict):
                ops[(method.upper(), path_key)] = op
    return ops


def _index_params(op: dict[str, Any]) -> dict[tuple[str, str], dict[str, Any]]:
    out: dict[tuple[str, str], dict[str, Any]] = {}
    for p in op.get("parameters", []):
        if isinstance(p, dict) and "in" in p and "name" in p:
            out[(str(p["in"]), str(p["name"]))] = p
    return out


def diff_breaking_changes(baseline: dict[str, Any], current: dict[str, Any]) -> list[tuple[str, str]]:
    """Return sorted list of (deterministic_id, human_message) breaking changes."""
    findings: list[tuple[str, str]] = []

    base_schemes = set((baseline.get("components") or {}).get("securitySchemes", {}).keys())
    curr_schemes = set((current.get("components") or {}).get("securitySchemes", {}).keys())
    for removed_scheme in sorted(base_schemes - curr_schemes):
        findings.append((
            f"removed-security-scheme:{removed_scheme}",
            f"Security scheme '{removed_scheme}' was removed.",
        ))

    base_ops = _index_operations(baseline)
    curr_ops = _index_operations(current)

    for (method, path_key) in sorted(base_ops.keys()):
        op_label = f"{method} {path_key}"
        if (method, path_key) not in curr_ops:
            findings.append((
                f"removed-operation:{op_label}",
                f"Operation {op_label} was removed.",
            ))
            continue

        b_op = base_ops[(method, path_key)]
        c_op = curr_ops[(method, path_key)]

        b_id = b_op.get("operationId")
        c_id = c_op.get("operationId")
        if b_id != c_id:
            findings.append((
                f"changed-operation-id:{op_label}",
                f"Operation {op_label} operationId changed from {b_id!r} to {c_id!r}.",
            ))

        # Security tightening: previously anonymous operation now requires auth
        b_sec = b_op.get("security") or []
        c_sec = c_op.get("security") or []
        if not b_sec and c_sec:
            findings.append((
                f"added-security-requirement:{op_label}",
                f"Operation {op_label} added security requirement where previously anonymous.",
            ))

        # Parameters
        b_params = _index_params(b_op)
        c_params = _index_params(c_op)
        for key in sorted(b_params.keys()):
            pin, pname = key
            if key not in c_params:
                findings.append((
                    f"removed-param:{op_label}:{pin}:{pname}",
                    f"Operation {op_label} removed parameter {pin}:{pname}.",
                ))
                continue
            bp = b_params[key]
            cp = c_params[key]
            if not bool(bp.get("required")) and bool(cp.get("required")):
                findings.append((
                    f"param-became-required:{op_label}:{pin}:{pname}",
                    f"Operation {op_label} parameter {pin}:{pname} became required.",
                ))
            b_sig = _schema_signature(bp.get("schema"))
            c_sig = _schema_signature(cp.get("schema"))
            if b_sig != c_sig:
                findings.append((
                    f"param-type-changed:{op_label}:{pin}:{pname}",
                    f"Operation {op_label} parameter {pin}:{pname} schema changed from {b_sig} to {c_sig}.",
                ))

        for key in sorted(set(c_params.keys()) - set(b_params.keys())):
            pin, pname = key
            if bool(c_params[key].get("required")):
                findings.append((
                    f"added-required-param:{op_label}:{pin}:{pname}",
                    f"Operation {op_label} added new required parameter {pin}:{pname}.",
                ))

        # Request body
        b_req = b_op.get("requestBody")
        c_req = c_op.get("requestBody")
        if b_req is None and isinstance(c_req, dict) and bool(c_req.get("required")):
            findings.append((
                f"request-body-became-required:{op_label}",
                f"Operation {op_label} added a required request body.",
            ))
        elif isinstance(b_req, dict):
            if not isinstance(c_req, dict):
                findings.append((
                    f"removed-request-body:{op_label}",
                    f"Operation {op_label} removed its request body.",
                ))
            else:
                if not bool(b_req.get("required")) and bool(c_req.get("required")):
                    findings.append((
                        f"request-body-became-required:{op_label}",
                        f"Operation {op_label} request body became required.",
                    ))
                b_media = set((b_req.get("content") or {}).keys())
                c_media = set((c_req.get("content") or {}).keys())
                for media in sorted(b_media - c_media):
                    findings.append((
                        f"removed-request-media-type:{op_label}:{media}",
                        f"Operation {op_label} removed request media type '{media}'.",
                    ))
                for media in sorted(b_media & c_media):
                    bs = _schema_signature((b_req["content"][media] or {}).get("schema"))
                    cs = _schema_signature((c_req["content"][media] or {}).get("schema"))
                    if bs != cs:
                        findings.append((
                            f"changed-request-schema:{op_label}:{media}",
                            f"Operation {op_label} request schema for '{media}' changed from {bs} to {cs}.",
                        ))

        # 2xx success responses
        b_resps = b_op.get("responses") or {}
        c_resps = c_op.get("responses") or {}
        for status in sorted(k for k in b_resps.keys() if str(k).startswith("2")):
            if status not in c_resps:
                findings.append((
                    f"removed-success-response:{op_label}:{status}",
                    f"Operation {op_label} removed {status} success response.",
                ))
                continue
            b_rm = set(((b_resps[status] or {}).get("content") or {}).keys())
            c_rm = set(((c_resps[status] or {}).get("content") or {}).keys())
            for media in sorted(b_rm - c_rm):
                findings.append((
                    f"removed-response-media-type:{op_label}:{status}:{media}",
                    f"Operation {op_label} response {status} removed media type '{media}'.",
                ))
            for media in sorted(b_rm & c_rm):
                bs = _schema_signature((b_resps[status]["content"][media] or {}).get("schema"))
                cs = _schema_signature((c_resps[status]["content"][media] or {}).get("schema"))
                if bs != cs:
                    findings.append((
                        f"changed-response-schema:{op_label}:{status}:{media}",
                        f"Operation {op_label} response {status} schema for '{media}' changed from {bs} to {cs}.",
                    ))

    # Component schemas
    b_schemas = (baseline.get("components") or {}).get("schemas") or {}
    c_schemas = (current.get("components") or {}).get("schemas") or {}
    for sname in sorted(b_schemas.keys()):
        if sname not in c_schemas:
            findings.append((
                f"removed-schema:{sname}",
                f"Component schema '{sname}' was removed.",
            ))
            continue

        bs = b_schemas[sname]
        cs = c_schemas[sname]
        if not isinstance(bs, dict) or not isinstance(cs, dict):
            continue

        # Enum narrowing
        if isinstance(bs.get("enum"), list):
            b_enum = list(bs["enum"])
            c_enum = list(cs.get("enum") or [])
            for val in b_enum:
                if val not in c_enum:
                    findings.append((
                        f"removed-enum-value:{sname}:{val}",
                        f"Schema '{sname}' removed enum value {val!r}.",
                    ))

        # Properties & required
        b_props = bs.get("properties") or {}
        c_props = cs.get("properties") or {}
        b_req_set = set(bs.get("required") or [])
        c_req_set = set(cs.get("required") or [])

        for pname in sorted(b_props.keys()):
            if pname not in c_props:
                findings.append((
                    f"removed-schema-property:{sname}.{pname}",
                    f"Schema '{sname}' removed property '{pname}'.",
                ))
                continue
            b_sig = _schema_signature(b_props[pname])
            c_sig = _schema_signature(c_props[pname])
            if b_sig != c_sig:
                findings.append((
                    f"changed-property-type:{sname}.{pname}",
                    f"Schema '{sname}.{pname}' changed type/signature from {b_sig} to {c_sig}.",
                ))

        for new_req in sorted(c_req_set - b_req_set):
            findings.append((
                f"added-required-property:{sname}.{new_req}",
                f"Schema '{sname}' added required property '{new_req}'.",
            ))

    findings.sort(key=lambda item: item[0])
    return findings


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Verify PatientBooking OpenAPI 3.2 contract.")
    parser.add_argument("--spec", default="docs/openapi/v1.json", help="Path to OpenAPI JSON file.")
    parser.add_argument("--baseline", help="Explicit baseline OpenAPI JSON file for breaking diff check.")
    parser.add_argument("--baseline-git-ref", help="Git ref to load baseline OpenAPI JSON from.")
    parser.add_argument(
        "--require-baseline",
        action="store_true",
        help="Fail if --baseline-git-ref does not contain the spec file.",
    )
    parser.add_argument(
        "--check-committed-sync",
        action="store_true",
        help="Fail if working-tree spec differs from HEAD's committed spec.",
    )
    parser.add_argument(
        "--approved",
        default="docs/openapi/approved-breaking-changes.json",
        help="Path to approved breaking-change manifest JSON.",
    )
    parser.add_argument("--repo-root", help="Repository root directory (defaults to script parent's parent).")
    args = parser.parse_args(argv)

    repo_root = Path(args.repo_root).resolve() if args.repo_root else Path(__file__).resolve().parents[1]
    spec_path = Path(args.spec)
    if not spec_path.is_absolute():
        spec_path = (repo_root / spec_path).resolve()

    if not spec_path.exists():
        print(f"OPENAPI CHECK FAILED: spec file not found: {spec_path}", file=sys.stderr)
        return 1

    try:
        current_doc, raw_bytes = _load_json_file(spec_path)
    except Exception as exc:
        print(f"OPENAPI CHECK FAILED: could not parse {spec_path}: {exc}", file=sys.stderr)
        return 1

    failures: list[str] = []

    if b"\r" in raw_bytes:
        failures.append(f"line-endings: {spec_path} contains CR/CRLF bytes; pure LF is required.")

    desc_errors, op_count, schema_count = check_structure_and_descriptions(current_doc)
    failures.extend(desc_errors)

    try:
        rel_posix = spec_path.relative_to(repo_root).as_posix()
    except ValueError:
        rel_posix = None

    if args.check_committed_sync:
        if rel_posix is None:
            failures.append(f"committed-sync: spec {spec_path} is outside repo root {repo_root}.")
        else:
            committed_doc = _git_show_file(repo_root, "HEAD", rel_posix)
            if committed_doc is None:
                print(f"INFO: {rel_posix} is not committed in HEAD yet; skipping committed-sync check.")
            elif _canonical_json(committed_doc) != _canonical_json(current_doc):
                failures.append(
                    f"committed-sync: {rel_posix} differs from HEAD. Rebuild and commit the updated OpenAPI document."
                )

    baseline_doc: dict[str, Any] | None = None
    baseline_label = ""
    if args.baseline:
        base_path = Path(args.baseline)
        if not base_path.is_absolute():
            base_path = (repo_root / base_path).resolve()
        if not base_path.exists():
            failures.append(f"baseline: file not found: {base_path}")
        else:
            baseline_doc, _ = _load_json_file(base_path)
            baseline_label = str(base_path)
    elif args.baseline_git_ref:
        if rel_posix is None:
            failures.append(f"baseline: spec {spec_path} is outside repo root {repo_root}.")
        else:
            baseline_doc = _git_show_file(repo_root, args.baseline_git_ref, rel_posix)
            baseline_label = f"{args.baseline_git_ref}:{rel_posix}"
            if baseline_doc is None:
                if args.require_baseline:
                    failures.append(f"baseline: {baseline_label} not found in git history.")
                else:
                    print(f"INFO: {baseline_label} not found in git history; skipping breaking-change diff.")

    approved_path = Path(args.approved) if args.approved else None
    if approved_path is not None and not approved_path.is_absolute():
        approved_path = (repo_root / approved_path).resolve()

    try:
        approved_ids = load_approved_ids(approved_path)
    except Exception as exc:
        failures.append(f"approved-manifest: {exc}")
        approved_ids = set()

    approved_used = 0
    if baseline_doc is not None:
        breaking = diff_breaking_changes(baseline_doc, current_doc)
        for finding_id, message in breaking:
            if finding_id in approved_ids:
                approved_used += 1
            else:
                failures.append(f"unapproved-breaking-change [{finding_id}]: {message}")

    if failures:
        print(f"OPENAPI CHECK FAILED ({len(failures)} issue(s)):")
        for item in failures:
            print(f"  - {item}")
        return 1

    extra = f", baseline={baseline_label}, approved_breaking={approved_used}" if baseline_doc is not None else ""
    print(f"OPENAPI CHECK PASSED (openapi={current_doc.get('openapi')}, operations={op_count}, schemas={schema_count}{extra}).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
