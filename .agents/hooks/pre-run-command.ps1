[CmdletBinding()]
param()

$ErrorActionPreference = 'SilentlyContinue'

function Write-Decision {
    param(
        [Parameter(Mandatory)]
        [string]$Decision,
        [string]$Reason
    )

    $result = @{ decision = $Decision }
    if (-not [string]::IsNullOrWhiteSpace($Reason)) {
        $result.reason = $Reason
    }

    $result | ConvertTo-Json -Compress
    exit 0
}

try {
    $raw = [Console]::In.ReadToEnd()
    if ([string]::IsNullOrWhiteSpace($raw)) {
        Write-Decision -Decision 'ask'
    }

    $payload = $raw | ConvertFrom-Json -ErrorAction Stop
    $toolArgs = $payload.toolCall.args
    $command = [string]$toolArgs.CommandLine
    $bypass = $false
    if ($null -ne $toolArgs -and $toolArgs.PSObject.Properties.Name -contains 'BypassSandbox') {
        $bypass = [bool]$toolArgs.BypassSandbox
    }

    if ([string]::IsNullOrWhiteSpace($command)) {
        Write-Decision -Decision 'ask'
    }

    $blockedPatterns = @(
        @{ Pattern = '(?i)\bgit\s+push\s+.*(?:--force|-f)(?:\s|$)'; Reason = 'Force push detected. Use a regular push or discuss it with the user first.' },
        @{ Pattern = '(?i)\bgit\s+reset\s+--hard\b'; Reason = 'git reset --hard discards uncommitted changes. Discuss it with the user first.' },
        @{ Pattern = '(?i)\bgit\s+clean\s+-[a-z]*f'; Reason = 'git clean -f permanently deletes untracked files. Discuss it with the user first.' },
        @{ Pattern = '(?i)\bgit\s+checkout\s+\.'; Reason = 'git checkout . discards unstaged changes. Discuss it with the user first.' }
    )

    foreach ($blocked in $blockedPatterns) {
        if ($command -match $blocked.Pattern) {
            Write-Decision -Decision 'deny' -Reason $blocked.Reason
        }
    }

    if ($command -match '(?i)\brm\s+-[a-z]*r[a-z]*f\b|\brm\s+-[a-z]*f[a-z]*r\b') {
        $safeRemoval = $command -match '(?i)\brm\s+-[a-z]+\s+(?:\./)?(?:[^\s/]+/)*(?:node_modules|bin|obj|TestResults|\.vs)/?(?:\s|$)' -or
            $command -match '(?i)\brm\s+-[a-z]+\s+/tmp(?:/[^\s]*)?(?:\s|$)'
        if (-not $safeRemoval) {
            Write-Decision -Decision 'deny' -Reason 'rm -rf detected outside an approved build-artifact or /tmp path. Verify the target path is intentional.'
        }
    }

    $hasChaining = ($command -match '[;&|<>`\r\n]') -or ($command -match '\$\(')
    if (-not $bypass -and -not $hasChaining -and $command -match '^(?i)\s*(?:dotnet\s+(?:build|test|format)|git\s+(?:status|diff|log))(?:\s|$)') {
        Write-Decision -Decision 'allow'
    }
}
catch { }

Write-Decision -Decision 'ask'
