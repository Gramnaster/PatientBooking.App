[CmdletBinding()]
param()

function Get-TouchedFilePaths {
    param([object]$ToolInput)

    $paths = [System.Collections.Generic.List[string]]::new()
    if ($ToolInput.PSObject.Properties.Name -contains 'file_path' -and $ToolInput.file_path) { $paths.Add([string]$ToolInput.file_path) }
    if ($ToolInput.PSObject.Properties.Name -contains 'command' -and $ToolInput.command) {
        [regex]::Matches([string]$ToolInput.command, '(?m)^\*\*\* (?:Add|Update) File: (.+)$') |
            ForEach-Object { $paths.Add($_.Groups[1].Value.Trim()) }
    }

    return $paths | Select-Object -Unique
}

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
    try { & dotnet format $Project --include $relative --no-restore 2>$null }
    catch { }
    finally { Pop-Location }
}

$root = git rev-parse --show-toplevel 2>$null
if ([string]::IsNullOrWhiteSpace($root)) { exit 0 }

$payload = [Console]::In.ReadToEnd()
try { $toolInput = ($payload | ConvertFrom-Json -ErrorAction Stop).tool_input }
catch { exit 0 }

foreach ($file in (Get-TouchedFilePaths $toolInput | Where-Object { $_ -like '*.cs' })) {
    $candidate = if ([System.IO.Path]::IsPathRooted($file)) { $file } else { Join-Path $root $file }
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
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

exit 0
