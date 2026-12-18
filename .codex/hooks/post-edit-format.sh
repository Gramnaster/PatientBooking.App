#!/usr/bin/env bash
# Post-edit hook: auto-format changed .cs files
# Runs dotnet format on specific files after Claude edits them.
#
# Usage:
#   Called automatically by Claude Code PostToolUse hook after Edit/Write on .cs files.
#   Accepts file path via:
#     1. First argument ($1)
#     2. CLAUDE_EDITED_FILE env var
#     3. PostToolUse stdin JSON ({"tool_input":{"file_path":"..."}})

set -euo pipefail

FILE="${1:-${CLAUDE_EDITED_FILE:-}}"

# Fallback: parse file_path from PostToolUse stdin JSON. Prefer jq (handles JSON
# escapes like \\ in Windows paths correctly); fall back to a sed extraction.
if [[ -z "$FILE" ]] && [[ ! -t 0 ]]; then
    STDIN=$(cat)
    if command -v jq >/dev/null 2>&1; then
        FILE=$(printf '%s' "$STDIN" | jq -r '.tool_input.file_path // empty' 2>/dev/null) || true
    fi
    if [[ -z "$FILE" ]]; then
        FILE=$(printf '%s' "$STDIN" | sed -n 's/.*"file_path"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -1) || true
        # sed sees raw JSON escapes: collapse \\ to \ so the path is usable
        FILE="${FILE//\\\\/\\}"
    fi
fi

if [[ -z "$FILE" ]]; then
    exit 0
fi

# Normalize Windows backslash paths (C:\Users\... → C:/Users/...) so the
# directory walk below works under Git Bash
FILE="${FILE//\\//}"

# Only format C# files
if [[ "$FILE" != *.cs ]]; then
    exit 0
fi

# Skip if file doesn't exist (deleted)
if [[ ! -f "$FILE" ]]; then
    exit 0
fi

# Find the nearest .csproj or .sln to scope the format
DIR=$(dirname "$FILE")
PROJECT=""
while [[ "$DIR" != "/" && "$DIR" != "." ]]; do
    # Check for .csproj first (more specific)
    CSPROJ=$(find "$DIR" -maxdepth 1 -name "*.csproj" -print -quit 2>/dev/null || true)
    if [[ -n "$CSPROJ" ]]; then
        PROJECT="$CSPROJ"
        break
    fi
    # Check for .sln
    SLN=$(find "$DIR" -maxdepth 1 -name "*.sln" -print -quit 2>/dev/null || true)
    if [[ -n "$SLN" ]]; then
        PROJECT="$SLN"
        break
    fi
    # Fixed-point guard: on Windows drive roots dirname "C:" returns "C:",
    # which never equals "/" or ".", without this break the walk loops forever
    PARENT=$(dirname "$DIR")
    if [[ "$PARENT" == "$DIR" ]]; then
        break
    fi
    DIR="$PARENT"
done

if [[ -n "$PROJECT" ]]; then
    # dotnet format matches --include against paths relative to the current
    # directory, and an absolute path matches nothing while still exiting 0.
    # Run from the project's folder (the file is under it, since the walk
    # started at the file) and pass the file relative to that folder.
    PROJECT_DIR=$(dirname "$PROJECT")
    (cd "$PROJECT_DIR" && dotnet format "$PROJECT" --include "${FILE#"$PROJECT_DIR"/}" --no-restore 2>/dev/null) || true
else
    echo "No .csproj or .sln found for $FILE, skipping format"
fi
