# Assembles a release folder and zip for TTPlayer-Echo.
# The package never contains original TTPlayer skins, user data or caches.
# With -SelfContained it also bundles the rebuilt runtime DLLs (ttpcomm.dll,
# ttpres.dll) so the extracted folder runs without an existing installation.
#
# Examples:
#   powershell -ExecutionPolicy Bypass -File packaging\build-release.ps1 -Version 2026.12.09
#   powershell -ExecutionPolicy Bypass -File packaging\build-release.ps1 -Version 2026.12.09 `
#       -CppExe build\Release\TTPlayerRebuild.exe -NodeExe C:\node\node.exe `
#       -AddInDir C:\TTPlayer\AddIn -NodeModulesDir Music\server\node_modules `
#       -SelfContained -TtpCommDll C:\comp\ttpcomm.dll -TtpResDll C:\comp\ttpres.dll
[CmdletBinding()]
param(
    [string]$Version = (Get-Date -Format 'yyyy.MM.dd'),
    [string]$CppExe = '',
    [switch]$SkipCpp,
    [switch]$SkipBackend,
    [string]$CscPath = '',
    [string]$NodeExe = '',
    [string]$NodeModulesDir = '',
    [string]$AddInDir = '',
    [string]$TtpCommDll = '',
    [string]$TtpResDll = '',
    [switch]$SelfContained,
    [string]$WithAssets = '',
    [string]$OutputRoot = '',
    [switch]$SkipZip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutputRoot) { $OutputRoot = Join-Path $root 'dist' }
$name = "TTPlayerRebuild-Network-$Version"
$stage = Join-Path $OutputRoot $name

function Find-VsWhere {
    $p = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $p) { return $p }
    return $null
}

function Find-Tool([string]$name, [string[]]$extra) {
    $cmd = Get-Command $name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($p in $extra) {
        if ($p -and (Test-Path -LiteralPath $p)) { return $p }
    }
    return $null
}

function Build-Cpp {
    $vswhere = Find-VsWhere
    if (-not $vswhere) { throw 'vswhere.exe not found. Install Visual Studio / Build Tools.' }
    $vcvars = & $vswhere -latest -products * -find 'VC\Auxiliary\Build\vcvars32.bat' 2>$null |
        Select-Object -First 1
    if (-not $vcvars) { throw 'vcvars32.bat not found. Install the C++ x86 toolchain.' }

    $cmake = Find-Tool 'cmake' @('C:\Program Files\Python313\Scripts\cmake.exe')
    if (-not $cmake) { throw 'cmake not found.' }
    $ninja = Find-Tool 'ninja' @('C:\Program Files\Python313\Scripts\ninja.exe')
    if (-not $ninja) { throw 'ninja not found. Install it with pip or the VS CMake tools.' }

    $buildDir = Join-Path $root 'build\ninja'
    New-Item -ItemType Directory -Path $buildDir -Force | Out-Null

    if (-not (Test-Path (Join-Path $buildDir 'CMakeCache.txt'))) {
        $configure = '"{0}" -S "{1}" -B "{2}" -G Ninja -DCMAKE_BUILD_TYPE=Release -DTTPLAYER_STAGE_RUNTIME=OFF -DTTPLAYER_BUILD_BROWSER=OFF -DCMAKE_MAKE_PROGRAM="{3}"' -f `
            $cmake, $root, $buildDir, $ninja
        cmd /c "call `"$vcvars`" && $configure" | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'CMake configure failed.' }
    }
    cmd /c "call `"$vcvars`" && `"$cmake`" --build `"$buildDir`" --target TTPlayerRebuild.exe" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'C++ build failed.' }

    $exe = Join-Path $buildDir 'TTPlayerRebuild.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "Built EXE not found: $exe" }
    return $exe
}

# ------------------------------------------------------------------ build
if (-not $CppExe) {
    if ($SkipCpp) {
        $candidates = @(
            (Join-Path $root 'build\Release\TTPlayerRebuild.exe'),
            (Join-Path $root 'build\ninja\TTPlayerRebuild.exe'),
            (Join-Path $root 'build\TTPlayerRebuild.exe')
        )
        $CppExe = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $CppExe) { throw 'No built TTPlayerRebuild.exe found; run without -SkipCpp or pass -CppExe.' }
    } else {
        $CppExe = Build-Cpp
    }
}
$CppExe = (Resolve-Path -LiteralPath $CppExe).Path

if (-not $SkipBackend) {
    $backendArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root 'echo_backend\build.ps1'))
    if ($CscPath) { $backendArgs += @('-CscPath', $CscPath) }
    & powershell @backendArgs
    if ($LASTEXITCODE -ne 0) { throw 'EchoBackend build failed.' }
}
$backendExe = Join-Path $root 'echo_backend\EchoBackend.exe'
if (-not (Test-Path -LiteralPath $backendExe)) { throw "EchoBackend.exe not found: $backendExe" }

# ------------------------------------------------------------------ stage
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'Music\web') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'Music\server') -Force | Out-Null

Copy-Item -LiteralPath $CppExe -Destination (Join-Path $stage 'TTPlayerRebuild.exe') -Force
Copy-Item -LiteralPath $backendExe -Destination (Join-Path $stage 'Music\EchoBackend.exe') -Force

foreach ($dll in @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll')) {
    $src = Join-Path $root "echo_backend\$dll"
    if (-not (Test-Path -LiteralPath $src)) { throw "Missing WebView2 file: $src" }
    Copy-Item -LiteralPath $src -Destination (Join-Path $stage 'Music') -Force
}

# web
Copy-Item -Path (Join-Path $root 'Music\web\*') -Destination (Join-Path $stage 'Music\web') -Force -Recurse

# server sources (never data, .env or VCS files)
$serverRoot = Join-Path $root 'Music\server'
Get-ChildItem -LiteralPath $serverRoot -Force | Where-Object {
    $_.Name -notin @('node_modules', '.env', '.git')
} | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $stage 'Music\server') -Recurse -Force
}

# node_modules
$modulesSrc = $NodeModulesDir
if (-not $modulesSrc) {
    $local = Join-Path $serverRoot 'node_modules'
    if (Test-Path -LiteralPath $local) { $modulesSrc = $local }
}
if ($modulesSrc -and (Test-Path -LiteralPath $modulesSrc)) {
    robocopy $modulesSrc (Join-Path $stage 'Music\server\node_modules') /E /NFL /NDL /NJH /NJS | Out-Null
} else {
    $npm = Find-Tool 'npm.cmd' @()
    if ($npm) {
        Push-Location (Join-Path $stage 'Music\server')
        try {
            & $npm ci --omit=dev --ignore-scripts --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
        } finally { Pop-Location }
    } else {
        Write-Warning 'No node_modules found and npm is unavailable; the packaged server will not start. Pass -NodeModulesDir.'
    }
}

# node runtime
if ($NodeExe) {
    if (-not (Test-Path -LiteralPath $NodeExe)) { throw "node.exe not found: $NodeExe" }
    New-Item -ItemType Directory -Path (Join-Path $stage 'Music\runtime') -Force | Out-Null
    Copy-Item -LiteralPath $NodeExe -Destination (Join-Path $stage 'Music\runtime\node.exe') -Force
    Copy-Item -LiteralPath (Join-Path $root 'LICENSES\Node.txt') -Destination (Join-Path $stage 'Music\runtime\LICENSE.txt') -Force
} else {
    Write-Warning 'No -NodeExe given: the package relies on node.exe in PATH.'
}

# optional MIT AddIn plugins (ttp_https / ttp_lrcsh)
if ($AddInDir -and (Test-Path -LiteralPath $AddInDir)) {
    New-Item -ItemType Directory -Path (Join-Path $stage 'AddIn') -Force | Out-Null
    foreach ($dll in @('ttp_https.dll', 'ttp_lrcsh.dll')) {
        $src = Join-Path $AddInDir $dll
        if (Test-Path -LiteralPath $src) {
            Copy-Item -LiteralPath $src -Destination (Join-Path $stage 'AddIn') -Force
        }
    }
}

# rebuilt runtime DLLs (ttpcomm.dll / ttpres.dll)
function Copy-RuntimeDll([string]$name, [string]$path, [string]$expectedDescription) {
    if (-not $path) { return }
    if (-not (Test-Path -LiteralPath $path)) { throw "$name not found: $path" }
    if ((Split-Path -Leaf $path) -ne $name) { throw "Expected a file named $name, got: $path" }
    $info = (Get-Item -LiteralPath $path).VersionInfo
    if ($expectedDescription -and $info.FileDescription -and $info.FileDescription -notlike "*$expectedDescription*") {
        Write-Warning "$name description is '$($info.FileDescription)', expected something like '$expectedDescription'."
    }
    Copy-Item -LiteralPath $path -Destination (Join-Path $stage $name) -Force
    Write-Host ("Runtime DLL: {0} {1} SHA256 {2}" -f $name, $info.FileVersion, (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant())
}

if ($SelfContained) {
    if (-not $TtpCommDll -or -not $TtpResDll) {
        throw '-SelfContained requires both -TtpCommDll and -TtpResDll (official rebuilds from TTPlayerRebuild/TTPlayerComm and TTPlayerRebuild/TTPlayerRes).'
    }
}
Copy-RuntimeDll 'ttpcomm.dll' $TtpCommDll 'common library'
Copy-RuntimeDll 'ttpres.dll' $TtpResDll ''


Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $stage 'LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $root 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $stage 'THIRD_PARTY_NOTICES.md') -Force
$readmeFirst = Join-Path $PSScriptRoot 'README-FIRST.txt'
if (Test-Path -LiteralPath $readmeFirst) {
    # ASCII file name keeps the zip portable across system code pages.
    Copy-Item -LiteralPath $readmeFirst -Destination (Join-Path $stage 'README-FIRST.txt') -Force
}
Set-Content -LiteralPath (Join-Path $stage 'version.txt') -Value "TTPlayer-Echo $Version`r`nbuilt $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" -Encoding UTF8

# optional personal assets (never publish this result)
if ($WithAssets) {
    foreach ($item in @('Skin', 'ttpcomm.dll', 'ttpres.dll', 'Icons', 'AddIn')) {
        $src = Join-Path $WithAssets $item
        if (Test-Path -LiteralPath $src) {
            Copy-Item -LiteralPath $src -Destination $stage -Recurse -Force
        }
    }
    Write-Warning 'Package contains original TTPlayer assets (personal use only). Do not redistribute this folder or zip.'
}

# ------------------------------------------------------------------ zip
if (-not $SkipZip) {
    $zip = Join-Path $OutputRoot "$name.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $sums = Join-Path $OutputRoot 'SHA256SUMS.txt'
    Set-Content -LiteralPath $sums -Value ("{0}  {1}" -f $hash, (Split-Path -Leaf $zip)) -Encoding ASCII
    Write-Host ("`nZIP: {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
    Write-Host ("SHA256: {0}" -f $hash)
}

Write-Host ("Stage: {0}" -f $stage)
