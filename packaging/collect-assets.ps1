# Copies the original TTPlayer runtime assets (skins, ttpcomm.dll, ttpres.dll)
# from an existing legal installation into a test/personal build directory.
# The result is for personal use only and must NOT be redistributed.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$Target,
    [switch]$IncludeAllAddIn
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $Source)) { throw "Source not found: $Source" }
if (-not (Test-Path -LiteralPath $Target)) { New-Item -ItemType Directory -Path $Target -Force | Out-Null }

$required = @('ttpcomm.dll', 'ttpres.dll')
foreach ($f in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $Source $f))) {
        throw "Source is not a complete TTPlayer installation (missing $f): $Source"
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $Source 'Skin'))) {
    throw "Source has no Skin folder: $Source"
}

foreach ($item in @('Skin', 'Icons')) {
    $src = Join-Path $Source $item
    if (Test-Path -LiteralPath $src) {
        robocopy $src (Join-Path $Target $item) /E /NFL /NDL /NJH /NJS | Out-Null
    }
}
foreach ($file in $required) {
    Copy-Item -LiteralPath (Join-Path $Source $file) -Destination $Target -Force
}

# Merge original plugins / codecs only when they exist. These are proprietary
# and are copied for the local machine, never for a public release.
foreach ($item in @('AddIn', 'Plugins', 'RealCodec', 'Lyrics')) {
    $src = Join-Path $Source $item
    if (Test-Path -LiteralPath $src) {
        robocopy $src (Join-Path $Target $item) /E /NFL /NDL /NJH /NJS | Out-Null
    }
}
if (-not $IncludeAllAddIn) {
    Write-Host 'Copied AddIn/Plugins as-is for local use. Public releases must not include them.'
}

Write-Host "Assets copied to $Target"
Write-Host 'Personal use only: do not publish this folder.'
