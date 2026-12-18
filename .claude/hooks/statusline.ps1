[CmdletBinding()]
param()

$ErrorActionPreference = 'SilentlyContinue'

try {
    $raw = [Console]::In.ReadToEnd()
    if ([string]::IsNullOrWhiteSpace($raw)) {
        Write-Output 'claude'
        exit 0
    }

    $data = $raw | ConvertFrom-Json -ErrorAction Stop
    $model = $data.model.display_name
    if ([string]::IsNullOrWhiteSpace($model)) { $model = $data.model.id }
    if ([string]::IsNullOrWhiteSpace($model)) { $model = 'unknown' }

    $usage = $data.context_window.current_usage
    $ctxTokens = 0L
    if ($null -ne $usage) {
        if ($null -ne $usage.input_tokens) { $ctxTokens += [int64]$usage.input_tokens }
        if ($null -ne $usage.cache_creation_input_tokens) { $ctxTokens += [int64]$usage.cache_creation_input_tokens }
        if ($null -ne $usage.cache_read_input_tokens) { $ctxTokens += [int64]$usage.cache_read_input_tokens }
    }

    $ctxPct = 0
    if ($null -ne $data.context_window.used_percentage) {
        $ctxPct = [int][math]::Floor([double]$data.context_window.used_percentage)
    }

    $planPct = $null
    if ($null -ne $data.rate_limits -and $null -ne $data.rate_limits.five_hour -and $null -ne $data.rate_limits.five_hour.used_percentage) {
        $planPct = [int][math]::Round([double]$data.rate_limits.five_hour.used_percentage)
    }

    if ($null -ne $planPct) {
        Write-Output ("{0} | ctx {1} ({2}%) | plan {3}%" -f $model, $ctxTokens, $ctxPct, $planPct)
    }
    else {
        $cost = 0.0
        if ($null -ne $data.cost -and $null -ne $data.cost.total_cost_usd) {
            $cost = [double]$data.cost.total_cost_usd
        }
        Write-Output ("{0} | ctx {1} ({2}%) | `${3:F2}" -f $model, $ctxTokens, $ctxPct, $cost)
    }
}
catch {
    Write-Output 'claude'
}

exit 0
