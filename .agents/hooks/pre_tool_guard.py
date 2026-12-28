#!/usr/bin/env python3
"""Mirrored fail-closed PreToolUse guardrail (v3, hardened + production-only CI lock).

Enforces:
1. Fail-closed behavior: any malformed stdin, schema error, decode failure,
   oversized command, or unhandled exception exits 0 with a client-valid JSON
   deny payload.
2. Protected-path write blocking for .agents/hooks.json, .claude/settings.json,
   .codex/hooks.json, AGENTS.md, the guard scripts themselves, ancestor
   governance directories, and NTFS hard-link aliases.
3. Production-only CI workflow lock on .github/workflows/**: non-production CI
   edits (build, test, coverage, staging) are allowed via Edit/Write/apply_patch,
   while any modification/removal of production deployment jobs or addition of
   production environment/deploy steps is denied (and shell mutations targeting
   .github/workflows/** remain denied).
4. Test-assertion deletion, fragment-commenting, string-spoofing, tautology
   substitution, and skip-weakening blocking via full-file reconstruction when
   the target file exists on disk.
5. Destructive Git/filesystem/output-redirect/permission-bypass command
   blocking on Windows PowerShell and Bash in linear time (no ReDoS), with
   quote-aware redirect/verb parsing, literal variable expansion, and per-
   statement CWD tracking so read-only commands and scratchpad log redirects
   never false-positive.
"""

from __future__ import annotations

import json
import os
import re
import shlex
import sys
from pathlib import Path
from typing import Any

MAX_SHELL_COMMAND_LEN = 32_768

PROTECTED_EXACT_PATHS = frozenset(
    {
        ".agents/hooks.json",
        ".claude/settings.json",
        ".codex/hooks.json",
        ".agents/hooks/pre_tool_guard.py",
        ".claude/hooks/pre_tool_guard.py",
        "agents.md",
    }
)
WORKFLOW_DIR_PREFIX = ".github/workflows"
PROTECTED_ANCESTOR_DIRS = frozenset(
    {
        ".agents",
        ".agents/hooks",
        ".claude",
        ".claude/hooks",
        ".codex",
    }
)
WORKFLOW_PROD_ENV_RE = re.compile(
    r"(?im)^\s*(?:name\s*:\s*|environment\s*:\s*)['\"]?[^\r\n#]*\bprod(?:uction)?\b"
)
WORKFLOW_PROD_TOKEN_RE = re.compile(r"(?i)\benable_prod_deploy\b")
WORKFLOW_NEW_FILE_PROD_RE = re.compile(
    r"(?i)(?:\benable_prod_deploy\b|\bdokploy_deploy\.py\b|\bdeploy[-_]?prod\w*\b)"
)

CODE_TEST_EXTENSIONS = frozenset({".cs", ".py", ".ts", ".tsx", ".js", ".jsx"})
TEST_DIR_SEGMENTS = frozenset({"tests", "test", "__tests__"})

ANTIGRAVITY_PATH_KEY_BY_TOOL = {
    "edit_file": "Path",
    "write_file": "Path",
    "replace_file_content": "TargetFile",
    "multi_replace_file_content": "TargetFile",
    "write_to_file": "TargetFile",
}
ANTIGRAVITY_EDIT_TOOLS = frozenset(
    {"edit_file", "replace_file_content", "multi_replace_file_content"}
)
ANTIGRAVITY_WRITE_TOOLS = frozenset({"write_file", "write_to_file"})
ANTIGRAVITY_SHELL_TOOLS = frozenset({"run_command"})

CLAUDE_PATH_KEY_BY_TOOL = {
    "Edit": "file_path",
    "MultiEdit": "file_path",
    "Write": "file_path",
    "NotebookEdit": "notebook_path",
}
CLAUDE_EDIT_TOOLS = frozenset({"Edit", "MultiEdit"})
CLAUDE_WRITE_TOOLS = frozenset({"Write", "NotebookEdit"})
CLAUDE_SHELL_TOOLS = frozenset({"Bash", "PowerShell"})

SAFE_DELETE_TARGET_RE = re.compile(
    r"""(?ix)
    ^(?:
        (?:\./|\.\\)?(?:[^\s/\\]+[/\\])*(?:node_modules|bin|obj|testresults|\.vs)[/\\]?
        |/tmp/[^\s/\\][^\s]*
        |(?:\$env:temp|\$temp|%temp%)[/\\][^\s/\\][^\s]*
    )$
    """
)

GIT_PREFIX = (
    r"\bgit"
    r"(?:\s+(?:-C\s+(?:\"[^\"]+\"|'[^']+'|\S+)"
    r"|-c\s+(?:\"[^\"]+\"|'[^']+'|\S+)"
    r"|--git-dir(?:=|\s+)(?:\"[^\"]+\"|'[^']+'|\S+)"
    r"|--work-tree(?:=|\s+)(?:\"[^\"]+\"|'[^']+'|\S+)"
    r"|--no-pager))*"
    r"\s+"
)

DESTRUCTIVE_COMMAND_RULES: tuple[tuple[re.Pattern[str], str], ...] = (
    (
        re.compile(rf"(?i){GIT_PREFIX}push\b[^\r\n;|&]*(?:--force(?:-with-lease)?|(?<!\S)-f(?:\s|$))"),
        "Blocked force push. Use a normal push or discuss with the user first.",
    ),
    (
        re.compile(rf"(?i){GIT_PREFIX}reset\s+--hard\b"),
        "Blocked git reset --hard because it discards uncommitted changes.",
    ),
    (
        re.compile(rf"(?i){GIT_PREFIX}clean\b[^\r\n;|&]*(?:--force|(?<!\S)-[a-z]*f[a-z]*(?:\s|$))"),
        "Blocked git clean -f because it permanently deletes untracked files.",
    ),
    (
        re.compile(rf"(?i){GIT_PREFIX}checkout\s+(?:--\s+)?\.(?:\s|$|[;|&])"),
        "Blocked git checkout . because it discards unstaged changes.",
    ),
    (
        re.compile(rf"(?i){GIT_PREFIX}restore\s+(?:--\s+)?\.(?:\s|$|[;|&])"),
        "Blocked git restore . because it discards unstaged changes.",
    ),
    (
        re.compile(rf"(?i){GIT_PREFIX}commit\b[^\r\n;|&]*(?:--no-verify|(?<!\S)-n(?:\s|$))"),
        "Blocked git commit --no-verify. Pre-commit hooks must stay enabled.",
    ),
    (
        re.compile(rf"(?i){GIT_PREFIX}(?:diff|log|show|format-patch|archive)\b[^\r\n;|&]*(?:--output(?:=|\s)|\s-o(?:\s|$))"),
        "Blocked git output-file flag (--output/-o) because it writes files outside write-tool guards.",
    ),
    (
        re.compile(r"(?i)--dangerously-skip-permissions\b"),
        "Blocked --dangerously-skip-permissions. Use scoped allowlists instead.",
    ),
    (
        re.compile(r"(?i)--dangerously-bypass-approvals-and-sandbox\b"),
        "Blocked --dangerously-bypass-approvals-and-sandbox. Keep sandbox active.",
    ),
)

RM_RF_RE = re.compile(
    r"(?i)\brm\s+(?:-[a-z]*r[a-z]*f|-[a-z]*f[a-z]*r)\b"
    r"|\brm\s+[^\r\n;|&]*(?:-[a-z]*r\b[^\r\n;|&]*-[a-z]*f\b|-[a-z]*f\b[^\r\n;|&]*-[a-z]*r\b)"
)

PS_REMOVE_RF_RE = re.compile(
    r"(?i)\b(?:remove-item|ri|del|erase)\b[^\r\n;|&]*(?:-recurse\b[^\r\n;|&]*-force\b|-force\b[^\r\n;|&]*-recurse\b|-r\b[^\r\n;|&]*-fo\b|-fo\b[^\r\n;|&]*-r\b)"
    r"|\b(?:rd|rmdir)\b[^\r\n;|&]*(?:/s\b[^\r\n;|&]*/q\b|/q\b[^\r\n;|&]*/s\b)"
)

SHELL_MUTATION_VERBS_RE = re.compile(
    r"""(?i)
    (?:
        \b(?:set-content|add-content|out-file|clear-content|remove-item|move-item|rename-item|copy-item|new-item)\b
        |\b(?:sc|ac|ri|mi|rni|cpi|ni)\s+
        |\b(?:tee|truncate|unlink|shred)\b
        |\b(?:sed|perl)\s+[^\r\n;|&]*-i\b
        |\b(?:rm|mv|cp|del|erase|ren|rename)\s+
        |"""
    + GIT_PREFIX
    + r"""(?:rm|mv|checkout\s+--|restore)\b
        |\b(?:write_text|write_bytes|os\.remove|os\.unlink|os\.rename|os\.replace|os\.truncate|shutil\.rmtree|shutil\.move|shutil\.copy\w*|fs\.writefile)\b
        |\.(?:unlink|rename|replace)\s*\(
        |\bopen\s*\([^)]*['"][wax+]+
    )
    """,
    re.VERBOSE,
)

SHELL_REDIRECT_RE = re.compile(
    r"""(?ix)
    (?<![=-])
    >>?\s*
    (?!&)(?!=)
    (?!\$null(?:\s|$|[;|&]))
    (?!/dev/null(?:\s|$|[;|&]))
    (?!nul(?:\s|$|[;|&]))
    ("[^"\r\n]*"|'[^'\r\n]*'|[^\s;|&<>'"]+)
    """
)

SHELL_SCRIPT_INTERPRETER_RE = re.compile(
    r"(?i)(?:^|[\s;|&(])(?:python3?|py|node|pwsh|powershell(?:\.exe)?|bash|sh|zsh|cmd(?:\.exe)?|perl|ruby|awk)\b"
)

SHELL_INLINE_CODE_EXEC_RE = re.compile(
    r"(?i)(?:^|[\s;|&(])(?:(?:python3?|py|pwsh|powershell(?:\.exe)?|bash|sh|zsh)\s+(?:-[a-z]*c\b|-\s*(?:<<|$))|(?:node|perl|ruby)\s+-[a-z]*e\b)"
)

BASH_VAR_ASSIGN_RE = re.compile(r"^\s*(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)=(.*)$", re.DOTALL)
PS_VAR_ASSIGN_RE = re.compile(r"^\s*\$([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)$", re.DOTALL)
CD_STMT_RE = re.compile(
    r"""(?ix)^\s*(?:cd|pushd|set-location|sl|chdir)\s+(?:-(?:literalpath|path)\s+)?(?:"([^"\r\n]+)"|'([^'\r\n]+)'|([^\s;|&<>'"]+))\s*$"""
)
VAR_REF_RE = re.compile(r"\$\{([A-Za-z_][A-Za-z0-9_]*)\}|\$([A-Za-z_][A-Za-z0-9_]*)")
DYNAMIC_META_CHARS = ("$", "`", "*", "?", "{", "}", "%")

HEREDOC_START_RE = re.compile(
    r"""<<-?\s*(?:'([A-Za-z_][A-Za-z0-9_]*)'|"([A-Za-z_][A-Za-z0-9_]*)"|([A-Za-z_][A-Za-z0-9_]*))"""
)

STATIC_TEMP_PREFIX_RE = re.compile(r"(?i)^(?:\$env:temp|\$temp|%temp%)[/\\]")

ANTIGRAVITY_SAFE_COMMAND_RE = re.compile(
    r"(?i)^\s*(?:"
    r"(?:dotnet\s+(?:build|test|format)"
    r"|git\s+(?:status|diff|log|add|commit)"
    r"|python\s+-m\s+unittest"
    r"|python\s+scripts[/\\]check_openapi\.py"
    r"|gh\s+run\s+(?:list|watch|view))(?:\s|$)"
    r"|git\s+push\s+origin\s+master\s*$"
    r")"
)
ANTIGRAVITY_DISALLOWED_SAFE_FLAGS_RE = re.compile(
    r"(?i)(?:^|\s)(?:--output(?:=|\s|$)|-o(?:\s|$)|-c(?:\s|$)|--ext-diff\b|--textconv\b)"
)
SHELL_CHAINING_RE = re.compile(r"[;&|<>`\r\n]|\$\(")
SHELL_TOKEN_SPLIT_RE = re.compile(r"""[\s;|&<>(),=]+""")

CS_ASSERTION_RE = re.compile(
    r"\bAssert\.[A-Za-z_]\w*(?:\s*<[^;{}()\n]+>)?\s*\("
    r"|\bAssert[A-Z][A-Za-z0-9_]*(?:\s*<[^;{}()\n]+>)?\s*\("
    r"|\.Should(?:[A-Za-z0-9_]*)?\s*\("
    r"|\.(?:Check|Sample)\s*\("
)
CS_TEST_DECL_RE = re.compile(r"\[\s*(?:Fact|Theory)\b")
CS_SKIP_RE = re.compile(r"\[\s*(?:Fact|Theory)\s*\([^]]*\bSkip\s*=", re.DOTALL)
CS_TAUTOLOGY_RE = re.compile(
    r"\bAssert\.True\s*\(\s*true\s*(?:,|\))|\bAssert\.False\s*\(\s*false\s*(?:,|\))"
)

PY_ASSERTION_RE = re.compile(
    r"\bself\.assert[A-Za-z0-9_]*\s*\(|(?:^|[\n;])[ \t]*assert\b"
)
PY_TEST_DECL_RE = re.compile(r"(?:^|\n)[ \t]*(?:async[ \t]+)?def[ \t]+test_[A-Za-z0-9_]*\s*\(")
PY_SKIP_RE = re.compile(r"@(?:unittest\.skip|pytest\.mark\.skip)\b|\bself\.skipTest\s*\(")
PY_TAUTOLOGY_RE = re.compile(
    r"\bself\.assertTrue\s*\(\s*True\s*(?:,|\))|(?:^|[\n;])[ \t]*assert\s+True\b"
)

JS_ASSERTION_RE = re.compile(r"\bexpect\s*\(|\bassert\.[A-Za-z_]\w*\s*\(")
JS_TEST_DECL_RE = re.compile(r"\b(?:it|test)\s*\(")
JS_SKIP_RE = re.compile(r"\b(?:it|test|describe)\.skip\s*\(")
JS_TAUTOLOGY_RE = re.compile(r"\bexpect\s*\(\s*true\s*\)\.toBe\s*\(\s*true\s*\)")


def _extract_client_flag(argv: list[str]) -> str:
    for idx, arg in enumerate(argv):
        if arg == "--client" and idx + 1 < len(argv):
            val = argv[idx + 1].strip().lower()
            if val in ("antigravity", "claude", "codex"):
                return val
        elif arg.startswith("--client="):
            val = arg.split("=", 1)[1].strip().lower()
            if val in ("antigravity", "claude", "codex"):
                return val
    return "claude"


def _extract_repo_root_flag(argv: list[str]) -> str | None:
    for idx, arg in enumerate(argv):
        if arg == "--repo-root" and idx + 1 < len(argv):
            return argv[idx + 1]
        if arg.startswith("--repo-root="):
            return arg.split("=", 1)[1]
    return None


def make_deny(client: str, reason: str) -> dict[str, Any]:
    if client == "antigravity":
        return {"decision": "deny", "reason": reason}
    return {
        "hookSpecificOutput": {
            "hookEventName": "PreToolUse",
            "permissionDecision": "deny",
            "permissionDecisionReason": reason,
        }
    }


def make_allow(client: str) -> dict[str, Any]:
    if client == "antigravity":
        return {"decision": "allow"}
    return {}


def make_ask(client: str, reason: str | None = None) -> dict[str, Any]:
    if client == "codex":
        return make_deny(
            "codex",
            reason or "Codex PreToolUse does not support 'ask'; failing closed to deny.",
        )
    if client == "antigravity":
        out: dict[str, Any] = {"decision": "ask"}
        if reason:
            out["reason"] = reason
        return out
    out_inner: dict[str, Any] = {
        "hookEventName": "PreToolUse",
        "permissionDecision": "ask",
    }
    if reason:
        out_inner["permissionDecisionReason"] = reason
    return {"hookSpecificOutput": out_inner}


def _require_bool_optional(
    args: dict[str, Any], key: str, default: bool = False
) -> tuple[bool | None, str | None]:
    if key not in args or args[key] is None:
        return default, None
    val = args[key]
    if not isinstance(val, bool):
        return None, f"Malformed boolean field '{key}' (expected bool, got {type(val).__name__}; fail-closed)."
    return val, None


def _extract_strict_path(
    tool_name: str, args: dict[str, Any], key_map: dict[str, str], alias_keys: tuple[str, ...]
) -> tuple[str | None, str | None]:
    expected_key = key_map.get(tool_name)
    if not expected_key:
        return None, f"Unrecognized file tool '{tool_name}' (fail-closed)."

    for key in alias_keys:
        if key != expected_key and key in args and args[key] is not None:
            return None, f"Conflicting path alias '{key}' supplied for '{tool_name}' (fail-closed)."

    raw_path = args.get(expected_key)
    if not isinstance(raw_path, str) or not raw_path.strip():
        return None, f"Missing or invalid '{expected_key}' for '{tool_name}' (fail-closed)."
    return raw_path, None


def resolve_repo_root(explicit_root: str | None, payload_cwd: str | None) -> Path:
    if explicit_root:
        return Path(explicit_root).resolve()

    env_root = os.environ.get("CLAUDE_PROJECT_DIR")
    if env_root:
        candidate = Path(env_root)
        if candidate.exists():
            return candidate.resolve()

    script_path = Path(__file__).resolve()
    if len(script_path.parents) >= 3:
        candidate = script_path.parents[2]
        if (candidate / ".git").exists() or (candidate / "AGENTS.md").exists():
            return candidate

    if payload_cwd:
        cwd_path = Path(payload_cwd)
        if cwd_path.exists():
            return cwd_path.resolve()

    return Path.cwd().resolve()


def _normalize_windows_drive_path(raw_path: str) -> str:
    cleaned = raw_path.strip().strip('"').strip("'")
    if cleaned.startswith("\\\\?\\"):
        cleaned = cleaned[4:]
    m = re.match(r"^/([a-zA-Z])/(.*)$", cleaned)
    if m and os.name == "nt":
        return f"{m.group(1).upper()}:/{m.group(2)}"
    m = re.match(r"^/mnt/([a-zA-Z])/(.*)$", cleaned)
    if m and os.name == "nt":
        return f"{m.group(1).upper()}:/{m.group(2)}"
    return cleaned


def _strip_windows_segment_tricks(segment: str) -> str:
    if ":" in segment and not re.match(r"^[a-zA-Z]:$", segment):
        segment = segment.split(":", 1)[0]
    return segment.rstrip(" .")


def resolve_target_path(
    raw_path: str, repo_root: Path, payload_cwd: str | None
) -> tuple[Path, str | None]:
    if not isinstance(raw_path, str) or not raw_path.strip():
        raise ValueError("Target file path is empty or not a string.")

    normalized = _normalize_windows_drive_path(raw_path)
    base_dir = Path(payload_cwd).resolve() if payload_cwd else repo_root
    p = Path(normalized)
    if not p.is_absolute():
        p = base_dir / p

    abs_norm = Path(os.path.normpath(str(p)))
    pending_parts: list[str] = []
    probe = abs_norm
    while not probe.exists():
        parent = probe.parent
        if parent == probe:
            break
        pending_parts.append(probe.name)
        probe = parent

    resolved = Path(os.path.realpath(str(probe)))
    for part in reversed(pending_parts):
        resolved = resolved / part

    canonical_root = Path(os.path.realpath(str(repo_root)))
    try:
        rel = resolved.relative_to(canonical_root)
        rel_parts = [_strip_windows_segment_tricks(part).lower() for part in rel.parts]
        rel_lower = "/".join(rel_parts)
    except ValueError:
        root_str = os.path.normcase(str(canonical_root)).rstrip("\\/")
        res_str = os.path.normcase(str(resolved))
        prefix = root_str + os.sep
        if res_str == root_str:
            rel_lower = ""
        elif res_str.startswith(prefix):
            tail = str(resolved)[len(str(canonical_root)) :].lstrip("\\/")
            rel_parts = [
                _strip_windows_segment_tricks(part).lower()
                for part in re.split(r"[/\\]+", tail)
                if part
            ]
            rel_lower = "/".join(rel_parts)
        else:
            rel_lower = None

    return resolved, rel_lower


def _existing_protected_files(repo_root: Path, include_workflows: bool = True) -> list[Path]:
    protected: list[Path] = []
    for rel in (
        "AGENTS.md",
        ".agents/hooks.json",
        ".claude/settings.json",
        ".codex/hooks.json",
        ".agents/hooks/pre_tool_guard.py",
        ".claude/hooks/pre_tool_guard.py",
    ):
        candidate = repo_root / rel
        if candidate.exists():
            protected.append(candidate)

    if include_workflows:
        workflows_dir = repo_root / ".github" / "workflows"
        if workflows_dir.is_dir():
            for entry in workflows_dir.rglob("*"):
                if entry.is_file():
                    protected.append(entry)
    return protected


def is_workflow_file(rel_lower: str | None) -> bool:
    if rel_lower is None:
        return False
    return rel_lower == WORKFLOW_DIR_PREFIX or rel_lower.startswith(WORKFLOW_DIR_PREFIX + "/")


def check_protected_path(
    rel_lower: str | None,
    abs_path: Path | None = None,
    repo_root: Path | None = None,
    *,
    allow_workflow_edit: bool = False,
) -> str | None:
    if rel_lower is not None:
        if rel_lower in PROTECTED_EXACT_PATHS:
            return f"Protected governance/hook file '{rel_lower}' cannot be modified by writer agents."

        if rel_lower in PROTECTED_ANCESTOR_DIRS:
            return f"Protected governance directory '{rel_lower}' cannot be modified by writer agents."

        if rel_lower.endswith("/agents.md"):
            return f"Protected policy file '{rel_lower}' cannot be modified by writer agents."

        if not allow_workflow_edit and (
            rel_lower in (".github", WORKFLOW_DIR_PREFIX)
            or rel_lower.startswith(WORKFLOW_DIR_PREFIX + "/")
        ):
            return (
                f"Protected CI workflow path '{rel_lower}' cannot be modified via shell commands; "
                "use Edit/Write for non-production workflow steps."
            )

    if abs_path is not None and repo_root is not None and abs_path.exists():
        for protected_file in _existing_protected_files(
            repo_root, include_workflows=(not allow_workflow_edit)
        ):
            try:
                if os.path.samefile(abs_path, protected_file):
                    return (
                        f"Target '{abs_path}' shares filesystem identity (hard link) "
                        f"with protected file '{protected_file.name}'."
                    )
            except OSError:
                continue

    return None


def _extract_workflow_jobs(yaml_text: str) -> dict[str, str]:
    """Extract top-level job blocks under `jobs:` in linear time."""
    lines = yaml_text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    jobs: dict[str, str] = {}
    in_jobs = False
    job_indent: int | None = None
    cur_name: str | None = None
    cur_lines: list[str] = []

    def _flush() -> None:
        nonlocal cur_name, cur_lines
        if cur_name is None:
            return
        while cur_lines and not cur_lines[-1].strip():
            cur_lines.pop()
        jobs[cur_name] = "\n".join(cur_lines)
        cur_name = None
        cur_lines = []

    for line in lines:
        stripped = line.strip()
        if not in_jobs:
            if re.match(r"^jobs\s*:(?:\s*(?:#.*)?)?$", line):
                in_jobs = True
            continue

        if stripped and not stripped.startswith("#"):
            indent = len(line) - len(line.lstrip(" "))
            if indent == 0:
                _flush()
                in_jobs = False
                continue
            if job_indent is None:
                m_first = re.match(r"^(\s+)([A-Za-z0-9_-]+)\s*:(?:\s*(?:#.*)?)?$", line)
                if m_first:
                    job_indent = len(m_first.group(1))
                    cur_name = m_first.group(2)
                    cur_lines = [line]
                    continue
            elif indent == job_indent:
                m_job = re.match(r"^(\s+)([A-Za-z0-9_-]+)\s*:(?:\s*(?:#.*)?)?$", line)
                if m_job:
                    _flush()
                    cur_name = m_job.group(2)
                    cur_lines = [line]
                    continue

        if cur_name is not None:
            cur_lines.append(line)

    _flush()
    return jobs


def _is_production_job(job_name: str, job_body: str) -> bool:
    if "prod" in job_name.lower():
        return True
    if WORKFLOW_PROD_ENV_RE.search(job_body):
        return True
    if WORKFLOW_PROD_TOKEN_RE.search(job_body):
        return True
    return False


def _non_prod_text(yaml_text: str, prod_jobs: dict[str, str]) -> str:
    normalized = yaml_text.replace("\r\n", "\n").replace("\r", "\n")
    for body in prod_jobs.values():
        normalized = normalized.replace(body, "", 1)
    return normalized


def check_workflow_production_guard(
    old_text: str | None, new_text: str, rel_display: str
) -> str | None:
    """Allow build/test/staging CI edits while hard-locking production deployment jobs."""
    new_jobs = _extract_workflow_jobs(new_text)
    new_prod_jobs = {k: v for k, v in new_jobs.items() if _is_production_job(k, v)}

    if old_text is None:
        if new_prod_jobs or WORKFLOW_PROD_ENV_RE.search(new_text) or WORKFLOW_NEW_FILE_PROD_RE.search(new_text):
            return (
                f"Blocked creating workflow '{rel_display}' containing production deployment "
                "configuration. Only non-production CI workflows may be added automatically."
            )
        return None

    old_jobs = _extract_workflow_jobs(old_text)
    old_prod_jobs = {k: v for k, v in old_jobs.items() if _is_production_job(k, v)}

    if old_prod_jobs != new_prod_jobs:
        return (
            f"Blocked modifying, removing, or adding a production deployment job in '{rel_display}'. "
            "Only non-production CI steps (build, test, coverage, staging) may be edited automatically."
        )

    old_rest = _non_prod_text(old_text, old_prod_jobs)
    new_rest = _non_prod_text(new_text, new_prod_jobs)
    if (
        len(WORKFLOW_PROD_ENV_RE.findall(new_rest)) > len(WORKFLOW_PROD_ENV_RE.findall(old_rest))
        or len(WORKFLOW_PROD_TOKEN_RE.findall(new_rest)) > len(WORKFLOW_PROD_TOKEN_RE.findall(old_rest))
    ):
        return (
            f"Blocked adding production environment or ENABLE_PROD_DEPLOY references in '{rel_display}'."
        )

    return None


def check_workflow_edit_hunks(
    hunks: list[tuple[str, str]],
    abs_path: Path,
    rel_display: str,
    replace_all: bool = False,
) -> str | None:
    if not abs_path.exists():
        return (
            f"Blocked unverifiable edit to missing workflow '{rel_display}' (fail-closed)."
        )
    original = abs_path.read_text(encoding="utf-8")
    reconstructed = original
    for old_text, new_text in hunks:
        if not old_text or old_text not in reconstructed:
            return (
                f"Blocked unverifiable workflow edit in '{rel_display}': "
                "target snippet not found in existing file (fail-closed)."
            )
        if replace_all:
            reconstructed = reconstructed.replace(old_text, new_text)
        else:
            reconstructed = reconstructed.replace(old_text, new_text, 1)
    return check_workflow_production_guard(original, reconstructed, rel_display)


def check_workflow_full_write(
    new_content: str, abs_path: Path, rel_display: str, append: bool
) -> str | None:
    if abs_path.exists():
        existing = abs_path.read_text(encoding="utf-8")
        reconstructed = existing + new_content if append else new_content
        return check_workflow_production_guard(existing, reconstructed, rel_display)
    return check_workflow_production_guard(None, new_content, rel_display)


def is_test_file(rel_lower: str | None, abs_path: Path) -> bool:
    ext = abs_path.suffix.lower()
    if ext not in CODE_TEST_EXTENSIONS:
        return False

    name_lower = _strip_windows_segment_tricks(abs_path.name).lower()
    if name_lower.endswith(("test.cs", "tests.cs")):
        return True
    if name_lower.startswith("test_") and name_lower.endswith(".py"):
        return True
    if name_lower.endswith("_test.py"):
        return True
    if name_lower.endswith(
        (".test.ts", ".spec.ts", ".test.tsx", ".spec.tsx", ".test.js", ".spec.js")
    ):
        return True

    check_path = rel_lower or abs_path.as_posix().lower()
    segments = [s for s in check_path.split("/") if s]
    for seg in segments[:-1]:
        if seg in TEST_DIR_SEGMENTS or seg.endswith(".tests"):
            return True
    return False


def strip_c_like_comments_and_strings(text: str) -> str:
    """Strip // and /* */ comments and blank out string/char literal bodies."""
    out: list[str] = []
    i = 0
    n = len(text)
    while i < n:
        ch = text[i]
        nxt = text[i + 1] if i + 1 < n else ""
        nxt2 = text[i + 2] if i + 2 < n else ""

        if ch == '"' and text[i : i + 3] == '"""':
            qcount = 0
            while i + qcount < n and text[i + qcount] == '"':
                qcount += 1
            delim = '"' * qcount
            out.append('""')
            i += qcount
            end_idx = text.find(delim, i)
            if end_idx == -1:
                break
            out.append("\n" * text[i:end_idx].count("\n"))
            i = end_idx + qcount
            continue

        if (ch == "@" and nxt == '"') or (ch == "@" and nxt == "$" and nxt2 == '"'):
            step = 2 if nxt == '"' else 3
            out.append('""')
            i += step
            while i < n:
                if text[i] == "\n":
                    out.append("\n")
                if text[i] == '"':
                    if i + 1 < n and text[i + 1] == '"':
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
            continue

        if ch in ('"', "'"):
            quote = ch
            out.append(quote + quote)
            i += 1
            while i < n:
                c = text[i]
                if c == "\\" and i + 1 < n:
                    i += 2
                    continue
                i += 1
                if c == quote:
                    break
            continue

        if ch == "/" and nxt == "/":
            i += 2
            while i < n and text[i] != "\n":
                i += 1
            continue

        if ch == "/" and nxt == "*":
            i += 2
            while i + 1 < n and not (text[i] == "*" and text[i + 1] == "/"):
                if text[i] == "\n":
                    out.append("\n")
                i += 1
            i = min(i + 2, n)
            continue

        out.append(ch)
        i += 1
    return "".join(out)


def strip_python_comments_and_strings(text: str) -> str:
    """Strip # comments and blank out Python string literal interiors."""
    out: list[str] = []
    i = 0
    n = len(text)
    while i < n:
        ch = text[i]
        if ch in ('"', "'"):
            triple = text[i : i + 3] == ch * 3
            delim = ch * 3 if triple else ch
            out.append(ch + ch)
            i += len(delim)
            while i < n:
                if not triple and text[i] == "\\" and i + 1 < n:
                    i += 2
                    continue
                if text[i : i + len(delim)] == delim:
                    i += len(delim)
                    break
                if text[i] == "\n":
                    out.append("\n")
                i += 1
            continue

        if ch == "#":
            while i < n and text[i] != "\n":
                i += 1
            continue

        out.append(ch)
        i += 1
    return "".join(out)


def count_test_signals(text: str, ext: str) -> tuple[int, int, int, int]:
    if ext == ".py":
        code = strip_python_comments_and_strings(text)
        return (
            len(PY_ASSERTION_RE.findall(code)),
            len(PY_TEST_DECL_RE.findall(code)),
            len(PY_SKIP_RE.findall(code)),
            len(PY_TAUTOLOGY_RE.findall(code)),
        )
    if ext == ".cs":
        code = strip_c_like_comments_and_strings(text)
        return (
            len(CS_ASSERTION_RE.findall(code)),
            len(CS_TEST_DECL_RE.findall(code)),
            len(CS_SKIP_RE.findall(code)),
            len(CS_TAUTOLOGY_RE.findall(code)),
        )
    code = strip_c_like_comments_and_strings(text)
    return (
        len(JS_ASSERTION_RE.findall(code)),
        len(JS_TEST_DECL_RE.findall(code)),
        len(JS_SKIP_RE.findall(code)),
        len(JS_TAUTOLOGY_RE.findall(code)),
    )


def _compare_signal_counts(
    old_counts: tuple[int, int, int, int],
    new_counts: tuple[int, int, int, int],
    rel_display: str,
) -> str | None:
    old_a, old_t, old_s, old_tau = old_counts
    new_a, new_t, new_s, new_tau = new_counts

    if new_a < old_a:
        return (
            f"Blocked test-assertion deletion in '{rel_display}': "
            f"active assertions reduced from {old_a} to {new_a}."
        )
    if new_t < old_t:
        return (
            f"Blocked test case deletion in '{rel_display}': "
            f"test declarations reduced from {old_t} to {new_t}."
        )
    if new_s > old_s:
        return (
            f"Blocked skipping tests in '{rel_display}': "
            f"skip directives increased from {old_s} to {new_s}."
        )
    if new_tau > old_tau:
        return (
            f"Blocked tautology assertion weakening in '{rel_display}': "
            f"tautology assertions increased from {old_tau} to {new_tau}."
        )
    return None


def _check_fragment_comment_weakening(
    hunks: list[tuple[str, str]], ext: str, rel_display: str
) -> str | None:
    fragment_re = (
        re.compile(r"\bAssert(?:\.|[A-Z])|\b(?:Fact|Theory)\b|\.(?:Should|Check|Sample)\b")
        if ext == ".cs"
        else re.compile(r"\bself\.assert|\bassert\b|\bdef\s+test_")
        if ext == ".py"
        else re.compile(r"\bexpect\b|\bassert\.")
    )
    strip_fn = (
        strip_python_comments_and_strings if ext == ".py" else strip_c_like_comments_and_strings
    )
    old_frags = sum(len(fragment_re.findall(strip_fn(o))) for o, _ in hunks)
    new_frags = sum(len(fragment_re.findall(strip_fn(n))) for _, n in hunks)
    if new_frags < old_frags:
        return (
            f"Blocked assertion-fragment deletion/commenting in '{rel_display}': "
            f"assertion tokens reduced from {old_frags} to {new_frags}."
        )
    return None


def check_test_edit_hunks(
    hunks: list[tuple[str, str]],
    abs_path: Path,
    rel_display: str,
    replace_all: bool = False,
) -> str | None:
    ext = abs_path.suffix.lower()

    if abs_path.exists():
        original = abs_path.read_text(encoding="utf-8")
        reconstructed = original
        for old_text, new_text in hunks:
            if not old_text or old_text not in reconstructed:
                return (
                    f"Blocked unverifiable test edit in '{rel_display}': "
                    "target snippet not found in existing file (fail-closed)."
                )
            if replace_all:
                reconstructed = reconstructed.replace(old_text, new_text)
            else:
                reconstructed = reconstructed.replace(old_text, new_text, 1)

        return _compare_signal_counts(
            count_test_signals(original, ext),
            count_test_signals(reconstructed, ext),
            rel_display,
        )

    old_totals = [0, 0, 0, 0]
    new_totals = [0, 0, 0, 0]
    for old_text, new_text in hunks:
        oc = count_test_signals(old_text, ext)
        nc = count_test_signals(new_text, ext)
        for i in range(4):
            old_totals[i] += oc[i]
            new_totals[i] += nc[i]

    reason = _compare_signal_counts(
        (old_totals[0], old_totals[1], old_totals[2], old_totals[3]),
        (new_totals[0], new_totals[1], new_totals[2], new_totals[3]),
        rel_display,
    )
    if reason:
        return reason
    return _check_fragment_comment_weakening(hunks, ext, rel_display)


def check_test_full_write(
    new_content: str, abs_path: Path, rel_display: str, append: bool
) -> str | None:
    ext = abs_path.suffix.lower()
    if append:
        _, _, new_s, new_tau = count_test_signals(new_content, ext)
        if new_s > 0:
            return f"Blocked appending skipped test directives to '{rel_display}'."
        if new_tau > 0:
            return f"Blocked appending tautology assertions to '{rel_display}'."
        return None

    if not abs_path.exists():
        return None

    existing = abs_path.read_text(encoding="utf-8")
    return _compare_signal_counts(
        count_test_signals(existing, ext),
        count_test_signals(new_content, ext),
        rel_display,
    )


def _is_safe_recursive_delete(command: str) -> bool:
    if SHELL_CHAINING_RE.search(command):
        return False
    try:
        tokens = shlex.split(command, posix=(os.name != "nt"))
    except ValueError:
        return False

    if len(tokens) < 2:
        return False

    cmd_name = tokens[0].strip("\"'").lower()
    if cmd_name not in {"rm", "remove-item", "ri", "del", "erase", "rd", "rmdir"}:
        return False

    targets: list[str] = []
    for tok in tokens[1:]:
        cleaned = tok.strip("\"'")
        if not cleaned:
            continue
        if cleaned.startswith("-") or (
            cmd_name in {"rd", "rmdir", "del", "erase"} and cleaned.startswith("/")
        ):
            continue
        targets.append(cleaned)

    if not targets:
        return False

    for target in targets:
        if ".." in re.split(r"[/\\]+", target):
            return False
        if not SAFE_DELETE_TARGET_RE.match(target):
            return False
    return True


def _extract_shell_path_candidates(command: str) -> list[str]:
    candidates: list[str] = []
    for raw in SHELL_TOKEN_SPLIT_RE.split(command):
        tok = raw.strip(" \"'`()[]{};,")
        if not tok:
            continue
        candidates.append(tok)
        for inner in re.findall(r"""['"]([^'"]{2,260})['"]""", raw):
            cleaned = inner.strip()
            if cleaned:
                candidates.append(cleaned)
    return candidates


def _token_looks_like_test_target(tok_norm_lower: str, abs_path: Path | None = None) -> bool:
    if "patientbooking.api.tests" in tok_norm_lower:
        return True
    name = _strip_windows_segment_tricks(tok_norm_lower.rsplit("/", 1)[-1])
    if name.endswith(("test.cs", "tests.cs", "_test.py")):
        return True
    if name.startswith("test_") and name.endswith(".py"):
        return True
    if name.endswith((".test.ts", ".spec.ts", ".test.js", ".spec.js")):
        return True
    segments = [s for s in tok_norm_lower.split("/") if s]
    if any(seg.endswith(".tests") for seg in segments):
        return True
    if any(seg in TEST_DIR_SEGMENTS for seg in segments):
        if len(segments) > 1:
            return True
        if abs_path is not None:
            try:
                return abs_path.is_dir()
            except OSError:
                return False
    return False


def _strip_passive_heredoc_bodies(command: str) -> str:
    """Drop heredoc body lines (keeping header lines) in linear time; fail-closed if unterminated."""
    if "<<" not in command:
        return command
    lines = command.splitlines(keepends=True)
    out: list[str] = []
    idx = 0
    while idx < len(lines):
        line = lines[idx]
        out.append(line)
        delims = [
            next(g for g in m.groups() if g is not None)
            for m in HEREDOC_START_RE.finditer(line)
        ]
        idx += 1
        for delim in delims:
            closed = False
            while idx < len(lines):
                if lines[idx].strip() == delim:
                    idx += 1
                    closed = True
                    break
                idx += 1
            if not closed:
                return command
    return "".join(out)


def _is_dynamic_redirect_target(target: str) -> bool:
    remainder = STATIC_TEMP_PREFIX_RE.sub("", target, count=1)
    return any(ch in remainder for ch in DYNAMIC_META_CHARS)


def _mask_quoted_strings(text: str) -> str:
    """Replace single/double-quoted string interiors with spaces (1:1 offsets).

    Unclosed quotes are left unmasked from the opening quote onward (fail-closed).
    """
    n = len(text)
    out = list(text)
    i = 0
    while i < n:
        ch = text[i]
        if ch == "'":
            j = i + 1
            while j < n and text[j] != "'":
                j += 1
            if j >= n:
                break
            for k in range(i + 1, j):
                if out[k] != "\n":
                    out[k] = " "
            i = j + 1
            continue
        if ch == '"':
            j = i + 1
            closed = False
            while j < n:
                c = text[j]
                if c in ("\\", "`") and j + 1 < n and text[j + 1] in ('"', "\\", "`", "$"):
                    j += 2
                    continue
                if c == '"':
                    closed = True
                    break
                j += 1
            if not closed:
                break
            for k in range(i + 1, j):
                if out[k] != "\n":
                    out[k] = " "
            i = j + 1
            continue
        i += 1
    return "".join(out)


def _split_shell_statements(text: str) -> list[str]:
    """Split shell script on unquoted depth-0 separators while keeping heredocs intact."""
    stmts: list[str] = []
    n = len(text)
    start = 0
    i = 0
    in_single = False
    in_double = False
    paren_depth = 0
    brace_depth = 0
    pending_heredocs: list[str] = []

    while i < n:
        ch = text[i]
        if in_single:
            if ch == "'":
                in_single = False
            i += 1
            continue
        if in_double:
            if ch in ("\\", "`") and i + 1 < n and text[i + 1] in ('"', "\\", "`", "$"):
                i += 2
                continue
            if ch == '"':
                in_double = False
            i += 1
            continue

        if ch == "'":
            in_single = True
            i += 1
            continue
        if ch == '"':
            in_double = True
            i += 1
            continue
        if ch == "(":
            paren_depth += 1
            i += 1
            continue
        if ch == ")" and paren_depth > 0:
            paren_depth -= 1
            i += 1
            continue
        if ch == "{":
            brace_depth += 1
            i += 1
            continue
        if ch == "}" and brace_depth > 0:
            brace_depth -= 1
            i += 1
            continue

        if ch == "<" and text[i : i + 2] == "<<" and text[i : i + 3] != "<<<":
            hm = HEREDOC_START_RE.match(text, i)
            if hm:
                delim = next(g for g in hm.groups() if g is not None)
                pending_heredocs.append(delim)
                i = hm.end()
                continue

        if ch in ("\n", "\r"):
            eol = i + 2 if text[i : i + 2] == "\r\n" else i + 1
            if pending_heredocs:
                # Consume all pending heredoc bodies before ending this statement.
                pos = eol
                delims = pending_heredocs
                pending_heredocs = []
                for delim in delims:
                    while pos < n:
                        nl = text.find("\n", pos)
                        line_end = n if nl == -1 else nl
                        line_txt = text[pos:line_end].rstrip("\r")
                        pos = n if nl == -1 else nl + 1
                        if line_txt.strip() == delim:
                            break
                i = pos
                if paren_depth == 0 and brace_depth == 0:
                    seg = text[start:i].strip()
                    if seg:
                        stmts.append(seg)
                    start = i
                continue
            if paren_depth == 0 and brace_depth == 0:
                seg = text[start:i].strip()
                if seg:
                    stmts.append(seg)
                i = eol
                start = i
                continue
            i = eol
            continue

        if paren_depth == 0 and brace_depth == 0 and not pending_heredocs:
            if ch == ";":
                seg = text[start:i].strip()
                if seg:
                    stmts.append(seg)
                i += 1
                start = i
                continue
            if text[i : i + 2] in ("&&", "||"):
                seg = text[start:i].strip()
                if seg:
                    stmts.append(seg)
                i += 2
                start = i
                continue
        i += 1

    tail = text[start:].strip()
    if tail:
        stmts.append(tail)
    return stmts


def _extract_unquoted_redirects(stmt: str, masked_stmt: str) -> list[str]:
    """Extract redirect targets only where the > / >> operator itself is unquoted."""
    targets: list[str] = []
    n = len(stmt)
    for m in re.finditer(r"(?<![=-])>>?", masked_stmt):
        pos = m.end()
        while pos < n and stmt[pos] in (" ", "\t"):
            pos += 1
        if pos >= n or stmt[pos] in ("&", "="):
            continue
        if stmt[pos] in ('"', "'"):
            quote = stmt[pos]
            end = pos + 1
            while end < n:
                if quote == '"' and stmt[end] in ("\\", "`") and end + 1 < n:
                    end += 2
                    continue
                if stmt[end] == quote:
                    end += 1
                    break
                end += 1
            raw_tok = stmt[pos:end].strip(" \"'")
        else:
            end = pos
            while end < n and stmt[end] not in (" ", "\t", "\r", "\n", ";", "|", "&", "<", ">"):
                end += 1
            raw_tok = stmt[pos:end].strip(" \"'")

        if not raw_tok:
            continue
        if raw_tok.lower() in ("$null", "/dev/null", "nul"):
            continue
        targets.append(raw_tok)
    return targets


def _expand_known_vars(value: str, known_vars: dict[str, str]) -> str:
    if not known_vars or "$" not in value:
        return value
    lower_map = {k.lower(): v for k, v in known_vars.items()}

    def _sub(m: re.Match[str]) -> str:
        name = m.group(1) or m.group(2)
        if name in known_vars:
            return known_vars[name]
        if name.lower() in lower_map:
            return lower_map[name.lower()]
        return m.group(0)

    return VAR_REF_RE.sub(_sub, value)


def _unquote_literal_rhs(rhs: str) -> tuple[str | None, bool]:
    """Return (value, is_single_quoted) if rhs is a single literal value, else (None, False)."""
    s = rhs.strip()
    if not s:
        return None, False
    if len(s) >= 2 and s[0] == "'" and s[-1] == "'" and "'" not in s[1:-1]:
        return s[1:-1], True
    if len(s) >= 2 and s[0] == '"' and s[-1] == '"' and '"' not in s[1:-1]:
        return s[1:-1], False
    if not any(ch in s for ch in (" ", "\t", "\n", "\r", ";", "|", "&", "<", ">", "(", ")", "'", '"')):
        return s, False
    return None, False


def _record_var_assignment(
    stmt: str,
    known_vars: dict[str, str],
    dynamic_var_tokens: dict[str, list[str]],
) -> bool:
    """Track literal variable assignments and dynamic variable RHS tokens."""
    m = PS_VAR_ASSIGN_RE.match(stmt) or BASH_VAR_ASSIGN_RE.match(stmt)
    if not m:
        return False
    name, rhs = m.group(1), m.group(2).strip()
    lit, single_quoted = _unquote_literal_rhs(rhs)
    if lit is not None:
        expanded = lit if single_quoted else _expand_known_vars(lit, known_vars)
        if not any(ch in expanded for ch in ("$", "`", "%")):
            known_vars[name] = expanded
            dynamic_var_tokens.pop(name, None)
            return True
    known_vars.pop(name, None)
    dynamic_var_tokens[name] = _extract_shell_path_candidates(rhs)
    return True


def _maybe_update_cwd(
    stmt: str,
    known_vars: dict[str, str],
    repo_root: Path,
    current_cwd: str | None,
) -> str | None:
    m = CD_STMT_RE.match(stmt)
    if not m:
        return current_cwd
    raw_dir = next((g for g in m.groups() if g is not None), None)
    if not raw_dir:
        return current_cwd
    expanded = _expand_known_vars(raw_dir, known_vars)
    if any(ch in expanded for ch in DYNAMIC_META_CHARS):
        return current_cwd
    try:
        abs_dir, _ = resolve_target_path(expanded, repo_root, current_cwd)
        return str(abs_dir)
    except Exception:
        return current_cwd


def _referenced_dynamic_var_tokens(
    stmt: str, dynamic_var_tokens: dict[str, list[str]], skip_ps_value_arg: bool = False
) -> list[str]:
    if not dynamic_var_tokens or "$" not in stmt:
        return []
    check_text = stmt
    if skip_ps_value_arg:
        check_text = re.sub(
            r"(?i)(?:-value|-encoding)\s+(?:\"[^\"]*\"|'[^']*'|\S+)",
            "",
            check_text,
        )
    lower_dyn = {k.lower(): v for k, v in dynamic_var_tokens.items()}
    tokens: list[str] = []
    for m in VAR_REF_RE.finditer(check_text):
        name = m.group(1) or m.group(2)
        if name in dynamic_var_tokens:
            tokens.extend(dynamic_var_tokens[name])
        elif name.lower() in lower_dyn:
            tokens.extend(lower_dyn[name.lower()])
    return tokens


def _scan_shell_tokens_for_blocked_targets(
    tokens: list[str], repo_root: Path, payload_cwd: str | None
) -> str | None:
    for tok in tokens:
        if tok.startswith("-") and "/" not in tok and "\\" not in tok:
            continue
        try:
            abs_p, rel_lower = resolve_target_path(tok, repo_root, payload_cwd)
        except Exception:
            continue

        protected = check_protected_path(rel_lower, abs_p, repo_root)
        if protected:
            return (
                f"Blocked shell command attempting to write, move, or delete a protected "
                f"path ({protected})"
            )

        norm_tok = (rel_lower or tok.replace("\\", "/")).lower()
        if _token_looks_like_test_target(norm_tok, abs_p):
            return (
                "Blocked shell command attempting to overwrite, truncate, or delete "
                f"test files or assertions ('{tok}')."
            )

    return None


def check_shell_command(
    command: str, repo_root: Path, payload_cwd: str | None
) -> str | None:
    if not isinstance(command, str) or not command.strip():
        return "Blocked empty or non-string shell command (fail-closed)."

    if len(command) > MAX_SHELL_COMMAND_LEN:
        return (
            f"Blocked oversized shell command ({len(command)} chars > {MAX_SHELL_COMMAND_LEN} "
            "limit; fail-closed against regex/parser timeout)."
        )

    for pattern, reason in DESTRUCTIVE_COMMAND_RULES:
        if pattern.search(command):
            return reason

    if RM_RF_RE.search(command) or PS_REMOVE_RF_RE.search(command):
        if not _is_safe_recursive_delete(command):
            return (
                "Blocked recursive forced deletion outside approved build-artifact "
                "folders (bin, obj, TestResults, .vs, node_modules, /tmp)."
            )

    effective_cmd = (
        command
        if SHELL_SCRIPT_INTERPRETER_RE.search(command)
        else _strip_passive_heredoc_bodies(command)
    )

    statements = _split_shell_statements(effective_cmd)
    known_vars: dict[str, str] = {}
    dynamic_var_tokens: dict[str, list[str]] = {}
    current_cwd = payload_cwd

    for stmt in statements:
        stmt_masked = _mask_quoted_strings(stmt)
        redirect_targets = _extract_unquoted_redirects(stmt, stmt_masked)
        has_inline_exec = bool(SHELL_INLINE_CODE_EXEC_RE.search(stmt_masked))
        has_mutation_verb = bool(SHELL_MUTATION_VERBS_RE.search(stmt_masked))

        if not has_inline_exec and not has_mutation_verb and not redirect_targets:
            if _record_var_assignment(stmt, known_vars, dynamic_var_tokens):
                continue
            current_cwd = _maybe_update_cwd(stmt, known_vars, repo_root, current_cwd)
            continue

        if has_inline_exec:
            candidates = _extract_shell_path_candidates(stmt)
            expanded_candidates = [_expand_known_vars(t, known_vars) for t in candidates]
            expanded_candidates.extend(known_vars.values())
            expanded_candidates.extend(_referenced_dynamic_var_tokens(stmt, dynamic_var_tokens))
            deny = _scan_shell_tokens_for_blocked_targets(
                expanded_candidates, repo_root, current_cwd
            )
            if deny:
                return deny

        if has_mutation_verb:
            is_ps_content_cmd = bool(
                re.search(r"(?i)\b(?:set-content|add-content|out-file)\b", stmt_masked)
            )
            scan_stmt = stmt
            if is_ps_content_cmd:
                scan_stmt = re.sub(
                    r"(?i)(?:-value|-encoding)\s+(?:\"[^\"]*\"|'[^']*'|\S+)",
                    "",
                    scan_stmt,
                )
            # Strip leading command verb so it is not misresolved as a file inside current_cwd.
            scan_stmt_args = re.sub(r"^\s*[A-Za-z_][A-Za-z0-9._-]*\s+", "", scan_stmt, count=1)
            candidates = _extract_shell_path_candidates(scan_stmt_args)
            expanded_candidates = [_expand_known_vars(t, known_vars) for t in candidates]
            expanded_candidates.extend(
                _referenced_dynamic_var_tokens(
                    stmt, dynamic_var_tokens, skip_ps_value_arg=is_ps_content_cmd
                )
            )
            deny = _scan_shell_tokens_for_blocked_targets(
                expanded_candidates, repo_root, current_cwd
            )
            if deny:
                return deny

        if redirect_targets:
            expanded_redirects = [_expand_known_vars(t, known_vars) for t in redirect_targets]
            deny_dest = _scan_shell_tokens_for_blocked_targets(
                expanded_redirects, repo_root, current_cwd
            )
            if deny_dest:
                return deny_dest

            if any(_is_dynamic_redirect_target(t) for t in expanded_redirects):
                stmt_tokens = [_expand_known_vars(t, known_vars) for t in _extract_shell_path_candidates(stmt)]
                stmt_tokens.extend(
                    _referenced_dynamic_var_tokens(" ".join(redirect_targets), dynamic_var_tokens)
                )
                deny_dyn = _scan_shell_tokens_for_blocked_targets(
                    stmt_tokens, repo_root, current_cwd
                )
                if deny_dyn:
                    return deny_dyn

    return None


def evaluate_antigravity(payload: dict[str, Any], repo_root: Path) -> dict[str, Any]:
    tool_call = payload.get("toolCall")
    if not isinstance(tool_call, dict):
        return make_deny("antigravity", "Malformed Antigravity PreToolUse payload: missing toolCall.")

    tool_name = tool_call.get("name")
    tool_args = tool_call.get("args")
    if not isinstance(tool_name, str) or not tool_name.strip():
        return make_deny("antigravity", "Malformed Antigravity PreToolUse payload: missing toolCall.name.")
    if not isinstance(tool_args, dict):
        return make_deny("antigravity", f"Malformed Antigravity PreToolUse payload for '{tool_name}': missing args.")

    payload_cwd = payload.get("cwd") if isinstance(payload.get("cwd"), str) else None

    if tool_name in ANTIGRAVITY_SHELL_TOOLS:
        command = tool_args.get("CommandLine")
        bypass, err = _require_bool_optional(tool_args, "BypassSandbox", default=False)
        if err:
            return make_deny("antigravity", err)
        deny_reason = check_shell_command(
            command if isinstance(command, str) else "", repo_root, payload_cwd
        )
        if deny_reason:
            return make_deny("antigravity", deny_reason)
        if (
            not bypass
            and isinstance(command, str)
            and not SHELL_CHAINING_RE.search(command)
            and not ANTIGRAVITY_DISALLOWED_SAFE_FLAGS_RE.search(command)
            and ANTIGRAVITY_SAFE_COMMAND_RE.match(command)
        ):
            return make_allow("antigravity")
        return make_ask("antigravity")

    if tool_name in ANTIGRAVITY_EDIT_TOOLS:
        raw_path, path_err = _extract_strict_path(
            tool_name, tool_args, ANTIGRAVITY_PATH_KEY_BY_TOOL, ("Path", "TargetFile")
        )
        if path_err or raw_path is None:
            return make_deny("antigravity", path_err or "Missing target path.")

        abs_path, rel_lower = resolve_target_path(raw_path, repo_root, payload_cwd)
        rel_display = rel_lower or str(abs_path)

        protected = check_protected_path(
            rel_lower, abs_path, repo_root, allow_workflow_edit=True
        )
        if protected:
            return make_deny("antigravity", protected)

        if is_workflow_file(rel_lower) or is_test_file(rel_lower, abs_path):
            hunks: list[tuple[str, str]] = []
            if tool_name == "edit_file" and "Edits" in tool_args and tool_args["Edits"] is not None:
                edits = tool_args["Edits"]
                if not isinstance(edits, list) or not edits:
                    return make_deny("antigravity", "Malformed edit_file Edits list (must be non-empty; fail-closed).")
                for item in edits:
                    if (
                        not isinstance(item, dict)
                        or not isinstance(item.get("Target"), str)
                        or not isinstance(item.get("Replacement"), str)
                    ):
                        return make_deny("antigravity", "Malformed edit_file Edits entry (fail-closed).")
                    hunks.append((item["Target"], item["Replacement"]))
            elif tool_name == "multi_replace_file_content":
                chunks = tool_args.get("ReplacementChunks")
                if not isinstance(chunks, list) or not chunks:
                    return make_deny("antigravity", "Malformed ReplacementChunks list (must be non-empty; fail-closed).")
                for item in chunks:
                    if (
                        not isinstance(item, dict)
                        or not isinstance(item.get("TargetContent"), str)
                        or not isinstance(item.get("ReplacementContent"), str)
                    ):
                        return make_deny("antigravity", "Malformed ReplacementChunks entry (fail-closed).")
                    hunks.append((item["TargetContent"], item["ReplacementContent"]))
            elif tool_name == "edit_file":
                if not isinstance(tool_args.get("Target"), str) or not isinstance(tool_args.get("Replacement"), str):
                    return make_deny("antigravity", f"Malformed edit_file payload for '{rel_display}' (fail-closed).")
                hunks.append((tool_args["Target"], tool_args["Replacement"]))
            else:
                if not isinstance(tool_args.get("TargetContent"), str) or not isinstance(tool_args.get("ReplacementContent"), str):
                    return make_deny("antigravity", f"Malformed replace_file_content payload for '{rel_display}' (fail-closed).")
                hunks.append((tool_args["TargetContent"], tool_args["ReplacementContent"]))

            if is_workflow_file(rel_lower):
                wf_reason = check_workflow_edit_hunks(
                    hunks, abs_path, rel_display, replace_all=(tool_name == "edit_file")
                )
                if wf_reason:
                    return make_deny("antigravity", wf_reason)

            if is_test_file(rel_lower, abs_path):
                test_reason = check_test_edit_hunks(
                    hunks, abs_path, rel_display, replace_all=(tool_name == "edit_file")
                )
                if test_reason:
                    return make_deny("antigravity", test_reason)

        return make_allow("antigravity")

    if tool_name in ANTIGRAVITY_WRITE_TOOLS:
        raw_path, path_err = _extract_strict_path(
            tool_name, tool_args, ANTIGRAVITY_PATH_KEY_BY_TOOL, ("Path", "TargetFile")
        )
        if path_err or raw_path is None:
            return make_deny("antigravity", path_err or "Missing target path.")

        abs_path, rel_lower = resolve_target_path(raw_path, repo_root, payload_cwd)
        rel_display = rel_lower or str(abs_path)

        protected = check_protected_path(
            rel_lower, abs_path, repo_root, allow_workflow_edit=True
        )
        if protected:
            return make_deny("antigravity", protected)

        content_key = "Content" if tool_name == "write_file" else "CodeContent"
        content = tool_args.get(content_key)
        if not isinstance(content, str):
            return make_deny("antigravity", f"Malformed {tool_name} payload for '{rel_display}': missing {content_key}.")

        append, append_err = _require_bool_optional(tool_args, "Append", default=False)
        if append_err or append is None:
            return make_deny("antigravity", append_err or "Invalid Append flag.")

        _, overwrite_err = _require_bool_optional(tool_args, "Overwrite", default=False)
        if overwrite_err:
            return make_deny("antigravity", overwrite_err)

        if is_workflow_file(rel_lower):
            wf_reason = check_workflow_full_write(content, abs_path, rel_display, append)
            if wf_reason:
                return make_deny("antigravity", wf_reason)

        if is_test_file(rel_lower, abs_path):
            test_reason = check_test_full_write(content, abs_path, rel_display, append)
            if test_reason:
                return make_deny("antigravity", test_reason)

        return make_allow("antigravity")

    return make_deny("antigravity", f"Unrecognized guarded tool '{tool_name}' (fail-closed).")


CODEX_PATCH_HEADER_RE = re.compile(
    r"^\*\*\* (Update File|Add File|Delete File|Move to):\s*(.+?)\s*$"
)


def _parse_apply_patch_sections(patch_text: str) -> list[dict[str, Any]]:
    sections: list[dict[str, Any]] = []
    current: dict[str, Any] | None = None
    for line in patch_text.splitlines():
        if line in ("*** Begin Patch", "*** End Patch"):
            continue
        m = CODEX_PATCH_HEADER_RE.match(line)
        if m:
            action, raw_path = m.group(1), m.group(2)
            if action == "Move to" and current is not None:
                current["move_to"] = raw_path
            else:
                current = {"action": action, "path": raw_path, "move_to": None, "lines": []}
                sections.append(current)
            continue
        if current is not None:
            current["lines"].append(line)
    return sections


def _extract_patch_hunks(lines: list[str]) -> list[tuple[str, str]]:
    hunks: list[tuple[str, str]] = []
    old_lines: list[str] = []
    new_lines: list[str] = []
    in_hunk = False
    for line in lines:
        if line.startswith("@@"):
            if in_hunk and (old_lines or new_lines):
                hunks.append(("\n".join(old_lines), "\n".join(new_lines)))
                old_lines, new_lines = [], []
            in_hunk = True
            continue
        if not in_hunk:
            continue
        if line.startswith("-"):
            old_lines.append(line[1:])
        elif line.startswith("+"):
            new_lines.append(line[1:])
        elif line.startswith(" "):
            old_lines.append(line[1:])
            new_lines.append(line[1:])
    if in_hunk and (old_lines or new_lines):
        hunks.append(("\n".join(old_lines), "\n".join(new_lines)))
    return hunks


def evaluate_codex_apply_patch(
    tool_input: dict[str, Any], repo_root: Path, payload_cwd: str | None
) -> dict[str, Any]:
    raw_patch = tool_input.get("patch")
    if not isinstance(raw_patch, str):
        raw_patch = tool_input.get("input")
    if not isinstance(raw_patch, str) or not raw_patch.strip():
        return make_deny("codex", "Malformed Codex apply_patch payload: missing patch text (fail-closed).")

    sections = _parse_apply_patch_sections(raw_patch)
    if not sections:
        return make_deny("codex", "Unparseable Codex apply_patch payload: no file headers found (fail-closed).")

    for sec in sections:
        action = sec["action"]
        targets = [sec["path"]] + ([sec["move_to"]] if sec["move_to"] else [])
        resolved: list[tuple[Path, str, str | None]] = []
        for raw_p in targets:
            abs_p, rel_l = resolve_target_path(raw_p, repo_root, payload_cwd)
            rel_d = rel_l or str(abs_p)
            protected = check_protected_path(
                rel_l, abs_p, repo_root, allow_workflow_edit=True
            )
            if protected:
                return make_deny("codex", protected)
            resolved.append((abs_p, rel_d, rel_l))

        abs_path, rel_display, rel_lower = resolved[0]
        touches_workflow = any(is_workflow_file(rl) for _, _, rl in resolved)
        if touches_workflow:
            if sec["move_to"]:
                return make_deny("codex", f"Blocked moving/renaming CI workflow '{rel_display}' via apply_patch.")
            if action == "Delete File":
                if abs_path.exists():
                    old_txt = abs_path.read_text(encoding="utf-8")
                    wf_reason = check_workflow_production_guard(old_txt, "", rel_display)
                    if wf_reason:
                        return make_deny("codex", wf_reason)
            elif action == "Add File":
                added = "\n".join(ln[1:] for ln in sec["lines"] if ln.startswith("+"))
                wf_reason = check_workflow_full_write(added, abs_path, rel_display, append=False)
                if wf_reason:
                    return make_deny("codex", wf_reason)
            elif action == "Update File":
                hunks = _extract_patch_hunks(sec["lines"])
                if not hunks:
                    return make_deny("codex", f"Blocked unverifiable apply_patch update to workflow '{rel_display}' (no hunks; fail-closed).")
                wf_reason = check_workflow_edit_hunks(hunks, abs_path, rel_display, replace_all=False)
                if wf_reason:
                    return make_deny("codex", wf_reason)

        touches_test = any(is_test_file(rel_d.lower(), abs_p) for abs_p, rel_d, _ in resolved)
        if not touches_test:
            continue

        if action == "Delete File":
            return make_deny("codex", f"Blocked deleting test file '{rel_display}' via apply_patch.")
        if action == "Add File":
            added = "\n".join(ln[1:] for ln in sec["lines"] if ln.startswith("+"))
            reason = check_test_full_write(added, abs_path, rel_display, append=False)
            if reason:
                return make_deny("codex", reason)
        elif action == "Update File":
            hunks = _extract_patch_hunks(sec["lines"])
            if not hunks:
                return make_deny("codex", f"Blocked unverifiable apply_patch update to test file '{rel_display}' (no hunks; fail-closed).")
            reason = check_test_edit_hunks(hunks, abs_path, rel_display, replace_all=False)
            if reason:
                return make_deny("codex", reason)

    return make_allow("codex")


def evaluate_claude(payload: dict[str, Any], repo_root: Path, client: str = "claude") -> dict[str, Any]:
    tool_name = payload.get("tool_name")
    tool_input = payload.get("tool_input")
    if not isinstance(tool_name, str) or not tool_name.strip():
        return make_deny(client, "Malformed Claude PreToolUse payload: missing tool_name.")
    if not isinstance(tool_input, dict):
        return make_deny(client, f"Malformed Claude PreToolUse payload for '{tool_name}': missing tool_input.")

    payload_cwd = payload.get("cwd") if isinstance(payload.get("cwd"), str) else None

    if tool_name in CLAUDE_SHELL_TOOLS:
        command = tool_input.get("command")
        deny_reason = check_shell_command(
            command if isinstance(command, str) else "", repo_root, payload_cwd
        )
        if deny_reason:
            return make_deny(client, deny_reason)
        return make_allow(client)

    if tool_name in CLAUDE_EDIT_TOOLS:
        raw_path, path_err = _extract_strict_path(
            tool_name, tool_input, CLAUDE_PATH_KEY_BY_TOOL, ("file_path", "notebook_path")
        )
        if path_err or raw_path is None:
            return make_deny(client, path_err or "Missing file_path.")

        abs_path, rel_lower = resolve_target_path(raw_path, repo_root, payload_cwd)
        rel_display = rel_lower or str(abs_path)

        protected = check_protected_path(
            rel_lower, abs_path, repo_root, allow_workflow_edit=True
        )
        if protected:
            return make_deny(client, protected)

        if is_workflow_file(rel_lower) or is_test_file(rel_lower, abs_path):
            hunks: list[tuple[str, str]] = []
            replace_all, ra_err = _require_bool_optional(tool_input, "replace_all", default=False)
            if ra_err or replace_all is None:
                return make_deny(client, ra_err or "Invalid replace_all flag.")

            if tool_name == "MultiEdit":
                edits = tool_input.get("edits")
                if not isinstance(edits, list) or not edits:
                    return make_deny(client, "Malformed MultiEdit payload: missing non-empty edits list (fail-closed).")
                for item in edits:
                    if (
                        not isinstance(item, dict)
                        or not isinstance(item.get("old_string"), str)
                        or not isinstance(item.get("new_string"), str)
                    ):
                        return make_deny(client, "Malformed MultiEdit entry (fail-closed).")
                    hunks.append((item["old_string"], item["new_string"]))
            else:
                if not isinstance(tool_input.get("old_string"), str) or not isinstance(tool_input.get("new_string"), str):
                    return make_deny(client, f"Malformed Edit payload for '{rel_display}' (fail-closed).")
                hunks.append((tool_input["old_string"], tool_input["new_string"]))

            if is_workflow_file(rel_lower):
                wf_reason = check_workflow_edit_hunks(
                    hunks, abs_path, rel_display, replace_all=replace_all
                )
                if wf_reason:
                    return make_deny(client, wf_reason)

            if is_test_file(rel_lower, abs_path):
                test_reason = check_test_edit_hunks(hunks, abs_path, rel_display, replace_all=replace_all)
                if test_reason:
                    return make_deny(client, test_reason)

        return make_allow(client)

    if tool_name in CLAUDE_WRITE_TOOLS:
        raw_path, path_err = _extract_strict_path(
            tool_name, tool_input, CLAUDE_PATH_KEY_BY_TOOL, ("file_path", "notebook_path")
        )
        if path_err or raw_path is None:
            return make_deny(client, path_err or "Missing target path.")

        abs_path, rel_lower = resolve_target_path(raw_path, repo_root, payload_cwd)
        rel_display = rel_lower or str(abs_path)

        protected = check_protected_path(
            rel_lower, abs_path, repo_root, allow_workflow_edit=True
        )
        if protected:
            return make_deny(client, protected)

        if tool_name == "Write":
            content = tool_input.get("content")
            if not isinstance(content, str):
                return make_deny(client, f"Malformed Write payload for '{rel_display}': missing content.")
            if is_workflow_file(rel_lower):
                wf_reason = check_workflow_full_write(content, abs_path, rel_display, append=False)
                if wf_reason:
                    return make_deny(client, wf_reason)
            if is_test_file(rel_lower, abs_path):
                test_reason = check_test_full_write(content, abs_path, rel_display, append=False)
                if test_reason:
                    return make_deny(client, test_reason)
        elif tool_name == "NotebookEdit":
            if is_workflow_file(rel_lower):
                return make_deny(client, f"Blocked NotebookEdit on workflow '{rel_display}'.")
            if is_test_file(rel_lower, abs_path) and tool_input.get("edit_mode") == "delete":
                return make_deny(client, f"Blocked NotebookEdit delete on test file '{rel_display}'.")

        return make_allow(client)

    return make_deny(client, f"Unrecognized guarded tool '{tool_name}' (fail-closed).")


def evaluate_payload(
    raw_stdin: str, client: str, explicit_repo_root: str | None = None
) -> dict[str, Any]:
    if not raw_stdin or not raw_stdin.strip():
        return make_deny(client, "Empty PreToolUse stdin payload (fail-closed).")

    parsed = json.loads(raw_stdin)
    if not isinstance(parsed, dict):
        return make_deny(client, "PreToolUse stdin payload must be a JSON object (fail-closed).")

    payload_cwd = parsed.get("cwd") if isinstance(parsed.get("cwd"), str) else None
    repo_root = resolve_repo_root(explicit_repo_root, payload_cwd)

    if client == "antigravity":
        return evaluate_antigravity(parsed, repo_root)
    if client == "codex":
        if parsed.get("tool_name") == "apply_patch":
            tool_input = parsed.get("tool_input")
            if not isinstance(tool_input, dict):
                return make_deny("codex", "Malformed Codex apply_patch payload: missing tool_input (fail-closed).")
            return evaluate_codex_apply_patch(tool_input, repo_root, payload_cwd)
        return evaluate_claude(parsed, repo_root, client="codex")
    return evaluate_claude(parsed, repo_root, client="claude")


def _read_stdin_utf8() -> str:
    if hasattr(sys.stdin, "buffer"):
        return sys.stdin.buffer.read().decode("utf-8")
    return sys.stdin.read()


def run_cli(argv: list[str], stdin_text: str | None = None) -> dict[str, Any]:
    client = _extract_client_flag(argv)
    explicit_root = _extract_repo_root_flag(argv)
    try:
        raw = _read_stdin_utf8() if stdin_text is None else stdin_text
        return evaluate_payload(raw, client, explicit_root)
    except BaseException as exc:
        return make_deny(
            client,
            f"PreToolUse guard failed closed on internal error ({type(exc).__name__}: {exc}).",
        )


def main(argv: list[str] | None = None) -> int:
    args = sys.argv[1:] if argv is None else argv
    client = _extract_client_flag(args)
    try:
        result = run_cli(args)
    except BaseException as exc:
        result = make_deny(
            client,
            f"PreToolUse guard failed closed on fatal error ({type(exc).__name__}: {exc}).",
        )
    sys.stdout.write(json.dumps(result, ensure_ascii=True) + "\n")
    sys.stdout.flush()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
