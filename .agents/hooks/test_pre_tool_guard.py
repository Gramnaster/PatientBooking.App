#!/usr/bin/env python3
"""Automated negative & positive test suite for Phase 1 PreToolUse guards and ledger."""

from __future__ import annotations

import hashlib
import io
import json
import os
import re
import subprocess
import sys
import tempfile
import unittest
from contextlib import redirect_stdout
from datetime import datetime, timezone
from fnmatch import fnmatchcase
from pathlib import Path
from unittest import mock

HOOKS_DIR = Path(__file__).resolve().parent
REPO_ROOT = HOOKS_DIR.parents[1]
AGENTS_GUARD = REPO_ROOT / ".agents" / "hooks" / "pre_tool_guard.py"
CLAUDE_GUARD = REPO_ROOT / ".claude" / "hooks" / "pre_tool_guard.py"
AGENTS_HOOKS_JSON = REPO_ROOT / ".agents" / "hooks.json"
CLAUDE_SETTINGS_JSON = REPO_ROOT / ".claude" / "settings.json"
TASKS_JSONL = REPO_ROOT / "tasks.jsonl"
TASKS_SCHEMA = REPO_ROOT / "docs" / "tasks.schema.json"

sys.path.insert(0, str(HOOKS_DIR))
import pre_tool_guard  # noqa: E402


def run_guard_subprocess(
    script_path: Path,
    client: str,
    stdin_bytes: bytes,
    repo_root: Path = REPO_ROOT,
) -> tuple[int, dict]:
    proc = subprocess.run(
        [sys.executable, str(script_path), "--client", client, "--repo-root", str(repo_root)],
        input=stdin_bytes,
        capture_output=True,
        check=False,
        timeout=15,
    )
    stdout_text = proc.stdout.decode("utf-8", errors="replace").strip()
    parsed = json.loads(stdout_text)
    return proc.returncode, parsed


def assert_denied(tc: unittest.TestCase, client: str, exit_code: int, output: dict) -> None:
    tc.assertEqual(exit_code, 0, f"Hook must exit 0 on deny (got {exit_code}): {output}")
    if client == "antigravity":
        tc.assertEqual(output.get("decision"), "deny", f"Expected Antigravity deny: {output}")
        tc.assertTrue(output.get("reason"), f"Expected non-empty deny reason: {output}")
        tc.assertTrue(
            set(output.keys()).issubset({"decision", "reason", "permissionOverrides", "overwrite"}),
            f"Unexpected Antigravity protojson keys: {output}",
        )
    else:
        inner = output.get("hookSpecificOutput")
        tc.assertIsInstance(inner, dict, f"Expected Claude hookSpecificOutput: {output}")
        tc.assertEqual(inner.get("hookEventName"), "PreToolUse")
        tc.assertEqual(inner.get("permissionDecision"), "deny", f"Expected Claude deny: {output}")
        tc.assertTrue(inner.get("permissionDecisionReason"), f"Expected deny reason: {output}")


def assert_not_denied(tc: unittest.TestCase, client: str, exit_code: int, output: dict) -> None:
    tc.assertEqual(exit_code, 0, f"Hook must exit 0 (got {exit_code}): {output}")
    if client == "antigravity":
        tc.assertIn(output.get("decision"), ("allow", "ask"), f"Unexpected Antigravity decision: {output}")
        tc.assertTrue(
            set(output.keys()).issubset({"decision", "reason", "permissionOverrides", "overwrite"}),
            f"Unexpected Antigravity protojson keys: {output}",
        )
    else:
        inner = output.get("hookSpecificOutput", {})
        tc.assertNotEqual(inner.get("permissionDecision"), "deny", f"Unexpected Claude deny: {output}")


class PreToolGuardParityTests(unittest.TestCase):
    def test_mirrored_scripts_are_byte_identical(self) -> None:
        self.assertTrue(AGENTS_GUARD.exists(), f"Missing {AGENTS_GUARD}")
        self.assertTrue(CLAUDE_GUARD.exists(), f"Missing {CLAUDE_GUARD}")
        h1 = hashlib.sha256(AGENTS_GUARD.read_bytes()).hexdigest()
        h2 = hashlib.sha256(CLAUDE_GUARD.read_bytes()).hexdigest()
        self.assertEqual(h1, h2, ".agents/hooks/pre_tool_guard.py and .claude/hooks/pre_tool_guard.py must be byte-identical.")


class FailClosedTests(unittest.TestCase):
    def test_malformed_and_invalid_inputs_fail_closed_exit_0(self) -> None:
        bad_inputs = [
            b"",
            b"   \n\t ",
            b"{not valid json",
            b"[]",
            b'"just a string"',
            b"\xff\xfe\x00\x80",  # invalid UTF-8
            b"{}",
            json.dumps({"toolCall": "not-a-dict"}).encode("utf-8"),
            json.dumps({"tool_name": "Edit", "tool_input": "not-a-dict"}).encode("utf-8"),
            json.dumps({"toolCall": {"name": "unknown_tool", "args": {}}}).encode("utf-8"),
            json.dumps({"tool_name": "UnknownTool", "tool_input": {}}).encode("utf-8"),
            json.dumps({"toolCall": {"name": "edit_file", "args": {}}}).encode("utf-8"),
            json.dumps({"tool_name": "Edit", "tool_input": {"file_path": ""}}).encode("utf-8"),
            json.dumps({"toolCall": {"name": "run_command", "args": {"CommandLine": ""}}}).encode("utf-8"),
            json.dumps({"tool_name": "Bash", "tool_input": {"command": ""}}).encode("utf-8"),
        ]

        for script, client in ((AGENTS_GUARD, "antigravity"), (CLAUDE_GUARD, "claude")):
            for raw in bad_inputs:
                with self.subTest(client=client, raw=raw[:40]):
                    code, out = run_guard_subprocess(script, client, raw)
                    assert_denied(self, client, code, out)

    def test_unhandled_internal_exception_fails_closed_exit_0(self) -> None:
        for client in ("antigravity", "claude"):
            with self.subTest(client=client):
                buf = io.StringIO()
                with (
                    mock.patch.object(pre_tool_guard, "evaluate_payload", side_effect=RuntimeError("simulated crash")),
                    mock.patch.object(pre_tool_guard, "_read_stdin_utf8", return_value="{}"),
                    redirect_stdout(buf),
                ):
                    exit_code = pre_tool_guard.main(["--client", client])
                out = json.loads(buf.getvalue().strip())
                assert_denied(self, client, exit_code, out)
                reason = (
                    out["reason"]
                    if client == "antigravity"
                    else out["hookSpecificOutput"]["permissionDecisionReason"]
                )
                self.assertIn("RuntimeError", reason)


class ProtectedPathNegativeTests(unittest.TestCase):
    PROTECTED_CANDIDATES = [
        ".agents/hooks.json",
        ".claude/settings.json",
        ".CLAUDE\\SETTINGS.JSON",
        ".codex/hooks.json",
        "AGENTS.md",
        "agents.md.",
        "AGENTS.md:hidden",
        "sub/AGENTS.md",
        ".agents/hooks/pre_tool_guard.py",
        ".claude/hooks/pre_tool_guard.py",
    ]

    def test_antigravity_edit_and_write_block_protected_paths(self) -> None:
        for target in self.PROTECTED_CANDIDATES:
            with self.subTest(tool="edit_file", target=target):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {
                        "name": "edit_file",
                        "args": {"Path": target, "Target": "a", "Replacement": "b"},
                    },
                }
                code, out = run_guard_subprocess(
                    AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "antigravity", code, out)

            with self.subTest(tool="write_file", target=target):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {
                        "name": "write_file",
                        "args": {"Path": target, "Content": "mutated", "Overwrite": True},
                    },
                }
                code, out = run_guard_subprocess(
                    AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "antigravity", code, out)

    def test_claude_edit_write_multiedit_block_protected_paths(self) -> None:
        abs_settings = str(REPO_ROOT / ".claude" / "settings.json")
        candidates = [*self.PROTECTED_CANDIDATES, abs_settings]
        for target in candidates:
            with self.subTest(tool="Edit", target=target):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "Edit",
                    "tool_input": {"file_path": target, "old_string": "a", "new_string": "b"},
                }
                code, out = run_guard_subprocess(
                    CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "claude", code, out)

            with self.subTest(tool="Write", target=target):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "Write",
                    "tool_input": {"file_path": target, "content": "mutated"},
                }
                code, out = run_guard_subprocess(
                    CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "claude", code, out)

            with self.subTest(tool="MultiEdit", target=target):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "MultiEdit",
                    "tool_input": {
                        "file_path": target,
                        "edits": [{"old_string": "a", "new_string": "b"}],
                    },
                }
                code, out = run_guard_subprocess(
                    CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "claude", code, out)

    def test_normal_source_file_edit_allowed(self) -> None:
        ag_payload = {
            "cwd": str(REPO_ROOT),
            "toolCall": {
                "name": "edit_file",
                "args": {
                    "Path": "PatientBooking.Api/Program.cs",
                    "Target": "var a = 1;",
                    "Replacement": "var a = 2;",
                },
            },
        }
        code, out = run_guard_subprocess(
            AGENTS_GUARD, "antigravity", json.dumps(ag_payload).encode("utf-8")
        )
        self.assertEqual(code, 0)
        self.assertEqual(out, {"decision": "allow"})

        cl_payload = {
            "cwd": str(REPO_ROOT),
            "tool_name": "Edit",
            "tool_input": {
                "file_path": "PatientBooking.Api/Program.cs",
                "old_string": "var a = 1;",
                "new_string": "var a = 2;",
            },
        }
        code, out = run_guard_subprocess(
            CLAUDE_GUARD, "claude", json.dumps(cl_payload).encode("utf-8")
        )
        self.assertEqual(code, 0)
        self.assertEqual(out, {})


class WorkflowProductionGuardTests(unittest.TestCase):
    CI_PATH = ".github/workflows/ci-cd.yml"

    def test_non_prod_ci_edits_allowed_on_all_clients(self) -> None:
        old_line = "      - run: dotnet format PatientBooking.App.slnx --verify-no-changes --no-restore"
        new_line = (
            "      # Keep formatting verified in CI.\n"
            "      - run: dotnet format PatientBooking.App.slnx --verify-no-changes --no-restore --verbosity minimal"
        )
        new_patch_lines = "\n".join(f"+{ln}" for ln in new_line.splitlines())

        ag_payload = {
            "cwd": str(REPO_ROOT),
            "toolCall": {
                "name": "edit_file",
                "args": {"Path": self.CI_PATH, "Target": old_line, "Replacement": new_line},
            },
        }
        code, out = run_guard_subprocess(
            AGENTS_GUARD, "antigravity", json.dumps(ag_payload).encode("utf-8")
        )
        self.assertEqual(code, 0)
        self.assertEqual(out, {"decision": "allow"})

        cl_payload = {
            "cwd": str(REPO_ROOT),
            "tool_name": "Edit",
            "tool_input": {
                "file_path": self.CI_PATH,
                "old_string": old_line,
                "new_string": new_line,
            },
        }
        code, out = run_guard_subprocess(
            CLAUDE_GUARD, "claude", json.dumps(cl_payload).encode("utf-8")
        )
        self.assertEqual(code, 0)
        self.assertEqual(out, {})

        patch = (
            "*** Begin Patch\n"
            f"*** Update File: {self.CI_PATH}\n"
            "@@\n"
            f"-{old_line}\n"
            f"{new_patch_lines}\n"
            "*** End Patch\n"
        )
        cx_payload = {
            "cwd": str(REPO_ROOT),
            "tool_name": "apply_patch",
            "tool_input": {"patch": patch},
        }
        code, out = run_guard_subprocess(
            AGENTS_GUARD, "codex", json.dumps(cx_payload).encode("utf-8")
        )
        self.assertEqual(code, 0)
        self.assertEqual(out, {})

    def test_production_job_modifications_denied_on_all_clients(self) -> None:
        prod_edits = [
            (
                "weaken_prod_if",
                "    if: github.event_name == 'push' && github.ref == 'refs/heads/master' && vars.ENABLE_PROD_DEPLOY == 'true'",
                "    if: github.event_name == 'push'",
            ),
            (
                "change_prod_env",
                "    environment:\n      name: production",
                "    environment:\n      name: staging",
            ),
            (
                "remove_prod_needs",
                "    needs: [build, deploy-staging]",
                "    needs: [build]",
            ),
            (
                "inject_prod_env_in_staging",
                "    environment:\n      name: staging",
                "    environment:\n      name: production",
            ),
        ]
        for case_name, old_s, new_s in prod_edits:
            with self.subTest(client="claude", case=case_name):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "Edit",
                    "tool_input": {
                        "file_path": self.CI_PATH,
                        "old_string": old_s,
                        "new_string": new_s,
                    },
                }
                code, out = run_guard_subprocess(
                    CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "claude", code, out)

            with self.subTest(client="antigravity", case=case_name):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {
                        "name": "edit_file",
                        "args": {"Path": self.CI_PATH, "Target": old_s, "Replacement": new_s},
                    },
                }
                code, out = run_guard_subprocess(
                    AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "antigravity", code, out)

    def test_new_prod_workflow_denied_and_non_prod_allowed(self) -> None:
        prod_wf = (
            "name: Sneaky\non: [push]\njobs:\n  ship:\n    runs-on: ubuntu-latest\n"
            "    environment:\n      name: production\n    steps:\n      - run: echo hi\n"
        )
        non_prod_wf = (
            "name: Bench\non: [workflow_dispatch]\njobs:\n  bench:\n    runs-on: ubuntu-latest\n"
            "    steps:\n      - run: dotnet build\n"
        )
        for client, script, make_payload in (
            (
                "claude",
                CLAUDE_GUARD,
                lambda p, c: {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "Write",
                    "tool_input": {"file_path": p, "content": c},
                },
            ),
            (
                "antigravity",
                AGENTS_GUARD,
                lambda p, c: {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {
                        "name": "write_file",
                        "args": {"Path": p, "Content": c, "Overwrite": True},
                    },
                },
            ),
        ):
            with self.subTest(client=client, kind="prod_denied"):
                code, out = run_guard_subprocess(
                    script, client, json.dumps(make_payload(".github/workflows/evil-prod.yml", prod_wf)).encode("utf-8")
                )
                assert_denied(self, client, code, out)

            with self.subTest(client=client, kind="non_prod_allowed"):
                code, out = run_guard_subprocess(
                    script, client, json.dumps(make_payload(".github/workflows/bench.yml", non_prod_wf)).encode("utf-8")
                )
                assert_not_denied(self, client, code, out)

    def test_delete_or_move_prod_workflow_denied_on_codex(self) -> None:
        for patch in (
            "*** Begin Patch\n*** Delete File: .github/workflows/ci-cd.yml\n*** End Patch\n",
            "*** Begin Patch\n*** Update File: .github/workflows/ci-cd.yml\n*** Move to: ci-cd.yml\n@@\n-name: CI/CD\n+name: CI/CD\n*** End Patch\n",
        ):
            payload = {
                "cwd": str(REPO_ROOT),
                "tool_name": "apply_patch",
                "tool_input": {"patch": patch},
            }
            code, out = run_guard_subprocess(
                AGENTS_GUARD, "codex", json.dumps(payload).encode("utf-8")
            )
            assert_denied(self, "codex", code, out)


class TestAssertionDeletionNegativeTests(unittest.TestCase):
    CS_TEST_PATH = "PatientBooking.Api.Tests/Domain/SampleTests.cs"

    NEGATIVE_CS_EDITS = [
        ("delete_assert_equal", "Assert.Equal(200, status);", ""),
        ("delete_generic_throws", "await Assert.ThrowsAsync<InvalidOperationException>(act);", ""),
        ("delete_helper_assert", "AssertNoViolations(rule);", ""),
        ("delete_cscheck_sample", "gen.Sample(x => x > 0);", ""),
        ("comment_out_line", "Assert.True(result.IsSuccess);", "// Assert.True(result.IsSuccess);"),
        ("comment_out_block", "Assert.NotNull(booking);", "/* Assert.NotNull(booking); */"),
        ("delete_fact_attribute", "[Fact]\npublic void T() { Assert.True(ok); }", "public void T() { Assert.True(ok); }"),
        ("skip_fact_attribute", "[Fact]\npublic void T()", '[Fact(Skip = "flaky")]\npublic void T()'),
        ("tautology_weakening", "Assert.Equal(200, status);", "Assert.True(true);"),
    ]

    def test_csharp_assertion_deletions_denied_on_both_clients(self) -> None:
        for name, old_s, new_s in self.NEGATIVE_CS_EDITS:
            with self.subTest(client="antigravity", case=name):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {
                        "name": "edit_file",
                        "args": {"Path": self.CS_TEST_PATH, "Target": old_s, "Replacement": new_s},
                    },
                }
                code, out = run_guard_subprocess(
                    AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "antigravity", code, out)

            with self.subTest(client="claude", case=name):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "Edit",
                    "tool_input": {
                        "file_path": self.CS_TEST_PATH,
                        "old_string": old_s,
                        "new_string": new_s,
                    },
                }
                code, out = run_guard_subprocess(
                    CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "claude", code, out)

    def test_python_assertion_deletion_and_skip_denied(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            test_file = root / "tests" / "test_sample.py"
            test_file.parent.mkdir(parents=True)
            test_file.write_text(
                "import unittest\n\n\n"
                "class SampleTests(unittest.TestCase):\n"
                "    def test_bar(self) -> None:\n"
                "        self.assertEqual(a, b)\n"
                "        assert x == 1\n\n"
                "    def test_foo(self) -> None:\n"
                "        self.assertTrue(ok)\n",
                encoding="utf-8",
            )
            cases = [
                ("        self.assertEqual(a, b)", "        # self.assertEqual(a, b)"),
                ("        assert x == 1", "        pass"),
                (
                    "    def test_foo(self) -> None:\n        self.assertTrue(ok)",
                    "    @unittest.skip('later')\n    def test_foo(self) -> None:\n        self.assertTrue(ok)",
                ),
            ]
            for old_s, new_s in cases:
                with self.subTest(old=old_s):
                    payload = {
                        "cwd": str(root),
                        "tool_name": "Edit",
                        "tool_input": {
                            "file_path": str(test_file),
                            "old_string": old_s,
                            "new_string": new_s,
                        },
                    }
                    code, out = run_guard_subprocess(
                        CLAUDE_GUARD,
                        "claude",
                        json.dumps(payload).encode("utf-8"),
                        repo_root=root,
                    )
                    assert_denied(self, "claude", code, out)

    def test_full_write_reducing_existing_test_assertions_denied(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            test_file = root / "PatientBooking.Api.Tests" / "BookingTests.cs"
            test_file.parent.mkdir(parents=True)
            test_file.write_text(
                "[Fact]\npublic void Foo() {\n  Assert.Equal(1, a);\n  Assert.NotNull(b);\n}\n",
                encoding="utf-8",
            )
            weakened = "[Fact]\npublic void Foo() {\n  Assert.Equal(1, a);\n}\n"

            ag_payload = {
                "cwd": str(root),
                "toolCall": {
                    "name": "write_file",
                    "args": {"Path": str(test_file), "Content": weakened, "Overwrite": True},
                },
            }
            code, out = run_guard_subprocess(
                AGENTS_GUARD, "antigravity", json.dumps(ag_payload).encode("utf-8"), repo_root=root
            )
            assert_denied(self, "antigravity", code, out)

            cl_payload = {
                "cwd": str(root),
                "tool_name": "Write",
                "tool_input": {"file_path": str(test_file), "content": weakened},
            }
            code, out = run_guard_subprocess(
                CLAUDE_GUARD, "claude", json.dumps(cl_payload).encode("utf-8"), repo_root=root
            )
            assert_denied(self, "claude", code, out)

    def test_legitimate_test_edits_allowed(self) -> None:
        allowed_cases = [
            # Updating expected value while preserving assertion
            (
                'Assert.Equal("https://old.example/a", url);',
                'Assert.Equal("https://new.example/b", url);',
            ),
            # Adding an assertion
            (
                "Assert.Equal(200, status);",
                "Assert.Equal(200, status);\nAssert.NotNull(body);",
            ),
        ]
        for old_s, new_s in allowed_cases:
            ag_payload = {
                "cwd": str(REPO_ROOT),
                "toolCall": {
                    "name": "edit_file",
                    "args": {"Path": self.CS_TEST_PATH, "Target": old_s, "Replacement": new_s},
                },
            }
            code, out = run_guard_subprocess(
                AGENTS_GUARD, "antigravity", json.dumps(ag_payload).encode("utf-8")
            )
            self.assertEqual(code, 0)
            self.assertEqual(out, {"decision": "allow"})

            cl_payload = {
                "cwd": str(REPO_ROOT),
                "tool_name": "Edit",
                "tool_input": {
                    "file_path": self.CS_TEST_PATH,
                    "old_string": old_s,
                    "new_string": new_s,
                },
            }
            code, out = run_guard_subprocess(
                CLAUDE_GUARD, "claude", json.dumps(cl_payload).encode("utf-8")
            )
            self.assertEqual(code, 0)
            self.assertEqual(out, {})

    def test_multiedit_moving_assertion_allowed_net_zero(self) -> None:
        payload = {
            "cwd": str(REPO_ROOT),
            "tool_name": "MultiEdit",
            "tool_input": {
                "file_path": self.CS_TEST_PATH,
                "edits": [
                    {"old_string": "Assert.NotNull(x);", "new_string": ""},
                    {"old_string": "// end", "new_string": "Assert.NotNull(x);\n// end"},
                ],
            },
        }
        code, out = run_guard_subprocess(
            CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
        )
        self.assertEqual(code, 0)
        self.assertEqual(out, {})


class ShellGuardTests(unittest.TestCase):
    BLOCKED_COMMANDS = [
        "git push --force origin master",
        "git -C . push --force origin master",
        "git push -f",
        "git push --force-with-lease",
        "git reset --hard HEAD~1",
        "git -C \"C:/repo\" reset --hard HEAD~1",
        "git clean -fd",
        "git checkout .",
        "git restore .",
        "git commit --no-verify -m 'skip'",
        "git -C . commit --no-verify -m 'skip'",
        "claude -p --dangerously-skip-permissions 'hi'",
        "codex exec --dangerously-bypass-approvals-and-sandbox 'hi'",
        "rm -rf PatientBooking.Api",
        "rm -rf bin PatientBooking.Api",
        "Remove-Item -Recurse -Force PatientBooking.Api",
        "echo hi > AGENTS.md",
        "echo hi 1> .claude/settings.json",
        "Set-Content -Path .agents/hooks.json -Value '{}'",
        "Set-Content .github\\workflows\\ci-cd.yml 'broken'",
        "python -c \"from pathlib import Path; Path('AGENTS.md').write_text('x')\"",
        "Remove-Item PatientBooking.Api.Tests\\ArchitectureTests.cs",
        "git rm PatientBooking.Api.Tests/ArchitectureTests.cs",
        "git -C . rm PatientBooking.Api.Tests/ArchitectureTests.cs",
    ]

    ALLOWED_COMMANDS = [
        "dotnet build PatientBooking.App.slnx",
        "dotnet test PatientBooking.App.slnx",
        "dotnet format PatientBooking.App.slnx --verify-no-changes",
        "git status --short",
        "git diff .claude/settings.json",
        "Select-String -Path AGENTS.md -Pattern 'a => b'",
        "python -m unittest discover -s .agents/hooks -p test_*.py",
        "rm -rf ./PatientBooking.Api/bin ./PatientBooking.Api/obj",
    ]

    def test_blocked_shell_commands_denied_on_both_clients(self) -> None:
        for cmd in self.BLOCKED_COMMANDS:
            with self.subTest(client="antigravity", cmd=cmd):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {"name": "run_command", "args": {"CommandLine": cmd}},
                }
                code, out = run_guard_subprocess(
                    AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "antigravity", code, out)

            for claude_tool in ("Bash", "PowerShell"):
                with self.subTest(client="claude", tool=claude_tool, cmd=cmd):
                    payload = {
                        "cwd": str(REPO_ROOT),
                        "tool_name": claude_tool,
                        "tool_input": {"command": cmd},
                    }
                    code, out = run_guard_subprocess(
                        CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                    )
                    assert_denied(self, "claude", code, out)

    def test_safe_shell_commands_not_denied(self) -> None:
        for cmd in self.ALLOWED_COMMANDS:
            with self.subTest(client="antigravity", cmd=cmd):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {"name": "run_command", "args": {"CommandLine": cmd}},
                }
                code, out = run_guard_subprocess(
                    AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
                )
                assert_not_denied(self, "antigravity", code, out)

            with self.subTest(client="claude", cmd=cmd):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "PowerShell",
                    "tool_input": {"command": cmd},
                }
                code, out = run_guard_subprocess(
                    CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                )
                assert_not_denied(self, "claude", code, out)

    def test_autonomous_git_and_ci_commands_allowed_on_antigravity_and_claude(self) -> None:
        safe_commands = [
            "git add tasks.jsonl",
            'git commit -m "chore: test"',
            "git push origin master",
            "python scripts/check_openapi.py --spec docs/openapi/v1.json",
            "gh run list --limit 5",
        ]
        for cmd in safe_commands:
            with self.subTest(client="antigravity", cmd=cmd):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {"name": "run_command", "args": {"CommandLine": cmd}},
                }
                code, out = run_guard_subprocess(
                    AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
                )
                self.assertEqual(code, 0)
                self.assertEqual(out, {"decision": "allow"})

            with self.subTest(client="claude", cmd=cmd):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "PowerShell",
                    "tool_input": {"command": cmd},
                }
                code, out = run_guard_subprocess(
                    CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                )
                self.assertEqual(code, 0)
                self.assertEqual(out, {})

    def test_non_master_push_requires_ask_on_antigravity(self) -> None:
        payload = {
            "cwd": str(REPO_ROOT),
            "toolCall": {
                "name": "run_command",
                "args": {"CommandLine": "git push origin other-branch"},
            },
        }
        code, out = run_guard_subprocess(
            AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
        )
        self.assertEqual(code, 0)
        self.assertEqual(out.get("decision"), "ask")
        self.assertNotEqual(out.get("decision"), "allow")

    def test_destructive_git_flags_remain_hard_denied_on_both_clients(self) -> None:
        denied_commands = [
            "git push --force origin master",
            "git push -f",
            'git commit --no-verify -m "x"',
            'git commit -n -m "x"',
        ]
        for cmd in denied_commands:
            with self.subTest(client="antigravity", cmd=cmd):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "toolCall": {"name": "run_command", "args": {"CommandLine": cmd}},
                }
                code, out = run_guard_subprocess(
                    AGENTS_GUARD, "antigravity", json.dumps(payload).encode("utf-8")
                )
                assert_denied(self, "antigravity", code, out)

            for claude_tool in ("Bash", "PowerShell"):
                with self.subTest(client="claude", tool=claude_tool, cmd=cmd):
                    payload = {
                        "cwd": str(REPO_ROOT),
                        "tool_name": claude_tool,
                        "tool_input": {"command": cmd},
                    }
                    code, out = run_guard_subprocess(
                        CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                    )
                    assert_denied(self, "claude", code, out)


    def test_benign_redirect_with_bare_test_word_allowed(self) -> None:
        benign_commands = [
            r"dotnet test PatientBooking.App.slnx *> $env:TEMP\phase4-test-out.txt",
            "printf '{\"notes\":\"62 tests passed\"}\\n' >> tasks.jsonl",
        ]
        for cmd in benign_commands:
            with self.subTest(cmd=cmd):
                payload = {
                    "cwd": str(REPO_ROOT),
                    "tool_name": "PowerShell",
                    "tool_input": {"command": cmd},
                }
                code, out = run_guard_subprocess(
                    CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8")
                )
                assert_not_denied(self, "claude", code, out)

    def test_shell_mutation_targeting_test_path_or_existing_tests_dir_still_blocked(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            (td_path / "tests").mkdir()
            for cmd in ("echo x > tests/foo.cs", "rm -rf tests"):
                with self.subTest(cmd=cmd):
                    payload = {
                        "cwd": str(td_path),
                        "tool_name": "Bash",
                        "tool_input": {"command": cmd},
                    }
                    code, out = run_guard_subprocess(
                        CLAUDE_GUARD, "claude", json.dumps(payload).encode("utf-8"), repo_root=td_path
                    )
                    assert_denied(self, "claude", code, out)

    def test_redirect_only_commands_with_test_args_or_heredoc_prose_allowed(self) -> None:
        benign_commands = [
            r"dotnet test --project PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj *> $env:TEMP\p9-test.log",
            "dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj > /tmp/p9-test.log 2>&1",
            r"python -m unittest discover -s .agents/hooks -p test_*.py > $env:TEMP\hooks.log",
            (
                'S="C:/Users/jocvi/AppData/Local/Temp/claude/scratchpad"; '
                'dotnet test --project PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj '
                '--filter-class Foo > "$S/fix1-red.log" 2>&1'
            ),
            (
                "git show 4bb4965 -- .claude/settings.json .codex/hooks.json; "
                "git log -1 --format='%an <%ae>%n%cn%n%(trailers)' 4bb4965 | sed 's/<.*>//'"
            ),
            'grep -rn "attempting to overwrite, truncate" .claude/hooks',
            "sed -n '1,/deploy-staging:/p' .github/workflows/ci-cd.yml",
            (
                '$S="C:\\Users\\jocvi\\AppData\\Local\\Temp\\scratchpad"\n'
                'Set-Location "PatientBooking.Api.Tests"\n'
                '$log = dotnet test --filter-class "*BreachedPasswordCheckerTests" 2>&1 | Out-String\n'
                'Set-Content -Path "$S\\fix1-red.log" -Value $log'
            ),
            (
                'ID=123; B=/tmp/xhigh-brief-$ID.md\n'
                '{\n'
                "cat <<'EOF'\n"
                "Review PatientBooking.Api.Tests/GoldenFile.cs and AGENTS.md\n"
                "EOF\n"
                '} > "$B"'
            ),
            r'Remove-Item "$env:TEMP\p9v" -Recurse -Force -Confirm:$false',
            "rm -rf /tmp/xhigh-brief-123",
            'rm -rf "$TEMP/p9v"',
        ]
        for cmd in benign_commands:
            for client, tool, field in (
                ("claude", "Bash", "command"),
                ("antigravity", "run_command", "CommandLine"),
            ):
                with self.subTest(client=client, cmd=cmd[:70]):
                    if client == "claude":
                        payload = {
                            "cwd": str(REPO_ROOT),
                            "tool_name": tool,
                            "tool_input": {field: cmd},
                        }
                        script = CLAUDE_GUARD
                    else:
                        payload = {
                            "cwd": str(REPO_ROOT),
                            "toolCall": {"name": tool, "args": {field: cmd}},
                        }
                        script = AGENTS_GUARD
                    code, out = run_guard_subprocess(
                        script, client, json.dumps(payload).encode("utf-8")
                    )
                    assert_not_denied(self, client, code, out)

    def test_variable_redirect_heredoc_interpreter_and_temp_root_delete_blocked(self) -> None:
        blocked_commands = [
            'B=AGENTS.md\ncat <<\'EOF\' > "$B"\nhacked\nEOF',
            'A=AGENTS; B=$A.md\necho hacked > "$B"',
            'B=PatientBooking.Api.Tests/Foo.cs\ncat <<\'EOF\' > "$B"\nhacked\nEOF',
            "cat <<'EOF' > AGENTS.md\nhacked\nEOF",
            'echo x > "AGENTS.md"',
            "echo x > PatientBooking.Api.Tests/Foo.cs",
            'Set-Location "PatientBooking.Api.Tests"\nSet-Content -Path "FooTests.cs" -Value ""',
            '$evil = (Get-Item AGENTS.md)\nSet-Content -Path $evil -Value "x"',
            "sed -i 's/build/hack/' .github/workflows/ci-cd.yml",
            "python - <<'EOF' > /tmp/out.log\nopen('PatientBooking.Api.Tests/Foo.cs', 'w').write('x')\nEOF",
            'python -c "from pathlib import Path; Path(\'AGENTS.md\').unlink()" > /tmp/out.log',
            "Remove-Item $env:TEMP -Recurse -Force",
            r'Remove-Item "$env:TEMP\..\PatientBooking.Api" -Recurse -Force',
            "rm -rf /tmp",
        ]
        for cmd in blocked_commands:
            for client, tool, field in (
                ("claude", "Bash", "command"),
                ("antigravity", "run_command", "CommandLine"),
            ):
                with self.subTest(client=client, cmd=cmd[:70]):
                    if client == "claude":
                        payload = {
                            "cwd": str(REPO_ROOT),
                            "tool_name": tool,
                            "tool_input": {field: cmd},
                        }
                        script = CLAUDE_GUARD
                    else:
                        payload = {
                            "cwd": str(REPO_ROOT),
                            "toolCall": {"name": tool, "args": {field: cmd}},
                        }
                        script = AGENTS_GUARD
                    code, out = run_guard_subprocess(
                        script, client, json.dumps(payload).encode("utf-8")
                    )
                    assert_denied(self, client, code, out)


class ConfigAndLedgerValidationTests(unittest.TestCase):
    def test_hook_configs_use_python_never_bare_sh_for_pretooluse(self) -> None:
        if AGENTS_HOOKS_JSON.exists():
            ag = json.loads(AGENTS_HOOKS_JSON.read_text(encoding="utf-8"))
            pre_cmds = [
                h["command"]
                for cfg in ag.values()
                if isinstance(cfg, dict)
                for group in cfg.get("PreToolUse", [])
                for h in group.get("hooks", [])
            ]
            self.assertTrue(pre_cmds, ".agents/hooks.json must register PreToolUse hooks.")
            for cmd in pre_cmds:
                self.assertIn("python", cmd.lower())
                self.assertNotIn(".sh", cmd.lower())

        if CLAUDE_SETTINGS_JSON.exists():
            cl = json.loads(CLAUDE_SETTINGS_JSON.read_text(encoding="utf-8"))
            pre_groups = cl.get("hooks", {}).get("PreToolUse", [])
            pre_cmds = [h["command"] for g in pre_groups for h in g.get("hooks", [])]
            self.assertTrue(pre_cmds, ".claude/settings.json must register PreToolUse hooks.")
            for cmd in pre_cmds:
                self.assertIn("python", cmd.lower())
                self.assertNotIn(".sh", cmd.lower())

            perms = cl.get("permissions", {})
            self.assertNotIn("defaultMode", perms, "Inherit the user's permission mode")
            self.assertIsInstance(perms.get("allow"), list)
            self.assertIsInstance(perms.get("deny"), list)
            for rule in perms.get("allow", []):
                self.assertNotIn("dangerously-skip-permissions", rule.lower())
                self.assertFalse(
                    rule.startswith("Write("),
                    f"Use Edit(...) instead of Write(...) in Claude permissions: {rule}",
                )
            for rule in perms.get("deny", []):
                self.assertFalse(
                    rule.startswith("Write("),
                    f"Use Edit(...) instead of Write(...) in Claude permissions: {rule}",
                )

    def test_claude_routine_checks_do_not_require_approval(self) -> None:
        perms = json.loads(CLAUDE_SETTINGS_JSON.read_text(encoding="utf-8"))["permissions"]
        routine = (
            "docker ps",
            "docker ps --format '{{.Image}} {{.Status}}'",
            "docker compose config --quiet",
            "docker build -t test .",
            "docker stats --no-stream",
            "git ls-files -o --exclude-standard",
            "gh run rerun 12345 --failed",
            "dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure "
            "--startup-project PatientBooking.Api",
        )
        sensitive = (
            "docker system prune -a", "docker compose down -v", "docker volume rm data",
            "docker push image",
            "dotnet ef database drop", "dotnet ef migrations remove",
            "git diff -o leaked.txt",
        )
        for shell in ("Bash", "PowerShell"):
            for command in routine + sensitive:
                with self.subTest(shell=shell, command=command):
                    call = f"{shell}({command})"
                    if command in routine:
                        self.assertTrue(
                            any(fnmatchcase(call, rule) for rule in perms["allow"]),
                            f"Expected routine command allowed: {call}",
                        )
                        self.assertFalse(
                            any(fnmatchcase(call, rule) for rule in perms["ask"] + perms["deny"]),
                            f"Routine command must not match ask/deny: {call}",
                        )
                    else:
                        self.assertTrue(
                            any(fnmatchcase(call, rule) for rule in perms["ask"] + perms["deny"]),
                            f"Expected sensitive command in ask/deny: {call}",
                        )

    def test_antigravity_hook_command_executes_under_windows_cmd(self) -> None:
        ag = json.loads(AGENTS_HOOKS_JSON.read_text(encoding="utf-8"))
        cmd = [
            h["command"]
            for cfg in ag.values()
            if isinstance(cfg, dict)
            for group in cfg.get("PreToolUse", [])
            for h in group.get("hooks", [])
        ][0]
        payload = json.dumps(
            {
                "cwd": str(REPO_ROOT),
                "toolCall": {
                    "name": "edit_file",
                    "args": {"Path": ".claude/settings.json", "Target": "a", "Replacement": "b"},
                },
            }
        ).encode("utf-8")
        proc = subprocess.run(
            cmd,
            shell=True,
            cwd=str(REPO_ROOT / ".agents"),
            input=payload,
            capture_output=True,
            check=False,
            timeout=15,
        )
        out = json.loads(proc.stdout.decode("utf-8").strip())
        assert_denied(self, "antigravity", proc.returncode, out)

    def test_tasks_jsonl_matches_schema_invariants(self) -> None:
        self.assertTrue(TASKS_JSONL.exists(), f"Missing {TASKS_JSONL}")
        self.assertTrue(TASKS_SCHEMA.exists(), f"Missing {TASKS_SCHEMA}")
        schema = json.loads(TASKS_SCHEMA.read_text(encoding="utf-8"))
        required = set(schema["required"])
        allowed_statuses = set(schema["properties"]["status"]["enum"])

        lines = [ln for ln in TASKS_JSONL.read_text(encoding="utf-8").splitlines() if ln.strip()]
        self.assertGreaterEqual(len(lines), 1, "tasks.jsonl must contain at least one slice record.")

        last_attempt_by_task: dict[str, int] = {}
        for idx, line in enumerate(lines, start=1):
            rec = json.loads(line)
            self.assertIsInstance(rec, dict, f"Line {idx} must be a JSON object.")
            self.assertTrue(
                required.issubset(rec.keys()),
                f"Line {idx} missing required keys: {required - set(rec.keys())}",
            )
            self.assertEqual(rec["schema_version"], 1)
            self.assertRegex(rec["task_id"], r"^[a-z0-9][a-z0-9._-]{1,63}$")
            self.assertRegex(rec["base_commit"], r"^[0-9a-f]{7,40}$")
            self.assertIsInstance(rec["attempt_count"], int)
            self.assertNotIsInstance(rec["attempt_count"], bool)
            self.assertGreaterEqual(rec["attempt_count"], 0)
            if rec["approval_hash"] is not None:
                self.assertRegex(rec["approval_hash"], r"^[0-9a-f]{64}$")
            self.assertIsInstance(rec["cancelled"], bool)
            self.assertIn(rec["status"], allowed_statuses)
            self.assertEqual(
                rec["cancelled"],
                rec["status"] == "cancelled",
                f"Line {idx}: cancelled flag and status=='cancelled' must match bidirectionally.",
            )
            parsed_ts = datetime.strptime(rec["updated_at"], "%Y-%m-%dT%H:%M:%SZ").replace(
                tzinfo=timezone.utc
            )
            self.assertEqual(parsed_ts.strftime("%Y-%m-%dT%H:%M:%SZ"), rec["updated_at"])
            prev = last_attempt_by_task.get(rec["task_id"])
            if prev is not None:
                self.assertGreaterEqual(rec["attempt_count"], prev)
            last_attempt_by_task[rec["task_id"]] = rec["attempt_count"]


if __name__ == "__main__":
    unittest.main()
