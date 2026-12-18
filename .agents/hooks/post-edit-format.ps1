[CmdletBinding()]
param()

$ErrorActionPreference = 'SilentlyContinue'

# dotnet format matches --include against paths relative to the current directory. An absolute
# path matches nothing and still exits 0, so the file would silently stay unformatted. Run from
# the project's folder and pass the file relative to it. The file is always under that folder,
# because the scope was found by walking up from the file.
function Invoke-DotnetFormat {
    param([string]$Project, [string]$File)

    $projectDirectory = Split-Path -Parent $Project
    $prefix = $projectDirectory.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    if (-not $File.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) { return }

    $relative = $File.Substring($prefix.Length).Replace('\', '/')
    Push-Location -LiteralPath $projectDirectory
    try { & dotnet format $Project --include $relative --no-restore *>$null }
    finally { Pop-Location }
}

try {
    $raw = [Console]::In.ReadToEnd()
    if (-not [string]::IsNullOrWhiteSpace($raw)) {
        $payload = $raw | ConvertFrom-Json -ErrorAction Stop
        $candidate = $payload.toolCall.args.Path

        if (-not [string]::IsNullOrWhiteSpace($candidate) -and $candidate -like '*.cs' -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            $path = (Resolve-Path -LiteralPath $candidate).ProviderPath
            $directory = Split-Path -Parent $path
            while (-not [string]::IsNullOrEmpty($directory)) {
                $scope = Get-ChildItem -LiteralPath $directory -File -ErrorAction SilentlyContinue |
                    Where-Object { $_.Extension -in '.csproj', '.sln', '.slnx' } |
                    Sort-Object @{ Expression = { if ($_.Extension -eq '.csproj') { 0 } else { 1 } } } |
                    Select-Object -First 1
                if ($null -ne $scope) {
                    Invoke-DotnetFormat -Project $scope.FullName -File $path
                    break
                }

                $parent = Split-Path -Parent $directory
                if ($parent -eq $directory) { break }
                $directory = $parent
            }
        }
    }
}
catch { }

Write-Output '{}'
exit 0
