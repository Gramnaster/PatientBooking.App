#!/usr/bin/env bash
set -euo pipefail

INPUT=$(cat)

if ! command -v jq >/dev/null 2>&1; then
    SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
    if command -v powershell.exe >/dev/null 2>&1 && [[ -f "$SCRIPT_DIR/statusline.ps1" ]]; then
        PS_PATH="$SCRIPT_DIR/statusline.ps1"
        if command -v cygpath >/dev/null 2>&1; then
            PS_PATH="$(cygpath -w "$PS_PATH")"
        fi
        printf '%s' "$INPUT" | powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PS_PATH"
        exit 0
    fi
    echo "claude"
    exit 0
fi

MODEL=$(printf '%s' "$INPUT" | jq -r '.model.display_name // .model.id // "unknown"')
CTX_TOKENS=$(printf '%s' "$INPUT" | jq -r '
  ((.context_window.current_usage.input_tokens // 0)
   + (.context_window.current_usage.cache_creation_input_tokens // 0)
   + (.context_window.current_usage.cache_read_input_tokens // 0))')
CTX_PCT=$(printf '%s' "$INPUT" | jq -r '.context_window.used_percentage // 0 | floor')
PLAN_PCT=$(printf '%s' "$INPUT" | jq -r '.rate_limits.five_hour.used_percentage // empty')

if [[ -n "$PLAN_PCT" ]]; then
    PLAN_INT=$(printf '%.0f' "$PLAN_PCT")
    printf '%s | ctx %s (%s%%) | plan %s%%\n' "$MODEL" "$CTX_TOKENS" "$CTX_PCT" "$PLAN_INT"
else
    COST=$(printf '%s' "$INPUT" | jq -r '.cost.total_cost_usd // 0')
    printf '%s | ctx %s (%s%%) | $%.2f\n' "$MODEL" "$CTX_TOKENS" "$CTX_PCT" "$COST"
fi
