# Builds Music\EchoBackend.exe with the .NET Framework 4.x C# compiler (Roslyn).
# Usage:
#   powershell -ExecutionPolicy Bypass -File echo_backend\build.ps1
#   powershell -ExecutionPolicy Bypass -File echo_backend\build.ps1 -CscPath "C:\path\to\csc.exe"
[CmdletBinding()]
param(
    [string]$CscPath = '',
    [string]$Output = ''
)

$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
if (-not $Output) { $Output = Join-Path $dir 'EchoBackend.exe' }

function Resolve-Csc {
    param([string]$Explicit)

    if ($Explicit) {
        if (-not (Test-Path -LiteralPath $Explicit)) { throw "csc.exe not found: $Explicit" }
        return $Explicit
    }
    if ($env:CSC_PATH -and (Test-Path -LiteralPath $env:CSC_PATH)) { return $env:CSC_PATH }

    # Visual Studio / Build Tools (Roslyn lives next to MSBuild)
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $found = & $vswhere -latest -products * -find 'MSBuild\**\Bin\Roslyn\csc.exe' 2>$null |
            Select-Object -First 1
        if ($found -and (Test-Path -LiteralPath $found)) { return $found }
    }

    # dotnet SDK ships the same compiler as csc.dll; run it through dotnet.
    $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
    if ($dotnet) {
        $sdkRoot = Join-Path $env:ProgramFiles 'dotnet\sdk'
        if (Test-Path -LiteralPath $sdkRoot) {
            $sdk = Get-ChildItem -LiteralPath $sdkRoot -Directory |
                Sort-Object Name -Descending | Select-Object -First 1
            if ($sdk) {
                $dll = Join-Path $sdk.FullName 'Roslyn\bincore\csc.dll'
                if (Test-Path -LiteralPath $dll) { return $dll }
            }
        }
    }

    # Last resort: in-box compiler. It may be too old for this source.
    $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
    if (Test-Path -LiteralPath $fw) { return $fw }

    throw 'No C# compiler found. Install Visual Studio Build Tools with the Roslyn compiler, or pass -CscPath.'
}

$csc = Resolve-Csc -Explicit $CscPath
$useDotnet = $csc.EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase)
$fwDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'

$refs = @(
    'mscorlib.dll',
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll',
    'System.IO.Compression.dll',
    'System.IO.Compression.FileSystem.dll'
) | ForEach-Object { Join-Path $fwDir $_ }

# WebView2 SDK assemblies ship next to the sources.
$localRefs = @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll') |
    ForEach-Object { Join-Path $dir $_ } |
    Where-Object { Test-Path -LiteralPath $_ }
$refs = $refs + $localRefs

$sources = Get-ChildItem -LiteralPath $dir -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
if ($sources.Count -eq 0) { throw "No .cs files in $dir" }

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:x86',
    '/unsafe',
    '/langversion:latest',
    '/utf8output',
    ('/out:' + $Output)
) + ($refs | ForEach-Object { '/r:' + $_ }) + $sources

Push-Location $dir
try {
    if ($useDotnet) {
        $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
        if (-not $dotnet) { throw "dotnet is required to run $csc" }
        & $dotnet $csc @argsList
    } else {
        & $csc @argsList
    }
    if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }

    # WebView2Loader.dll must sit next to the EXE.
    $loader = Join-Path $dir 'WebView2Loader.dll'
    $outDir = Split-Path -Parent $Output
    if (Test-Path -LiteralPath $loader) {
        $target = Join-Path $outDir 'WebView2Loader.dll'
        if ([IO.Path]::GetFullPath($loader) -ne [IO.Path]::GetFullPath($target)) {
            Copy-Item -LiteralPath $loader -Destination $outDir -Force
        }
    } else {
        Write-Warning 'WebView2Loader.dll not found next to the sources; the built EXE may not start.'
    }
    Write-Host "Built $Output"
} finally {
    Pop-Location
}
