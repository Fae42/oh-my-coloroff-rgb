param(
    [switch]$SkipTests,
    [string]$OutDir,
    [string]$LiteDir
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $root 'bin'
}

function Find-Csc {
    $frameworkRoot = Join-Path $env:WINDIR 'Microsoft.NET\Framework64'
    $candidates = Get-ChildItem -Path $frameworkRoot -Filter 'v4*' -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending
    foreach ($dir in $candidates) {
        $csc = Join-Path $dir.FullName 'csc.exe'
        if (Test-Path -LiteralPath $csc) {
            return $csc
        }
    }
    throw "csc.exe (.NET Framework 4.x x64) not found under $frameworkRoot"
}

function Test-LiteDir([string]$Dir) {
    if ([string]::IsNullOrWhiteSpace($Dir)) { return $false }
    $clean = $Dir.Trim().Trim('"')
    return (Test-Path -LiteralPath (Join-Path $clean 'iGameAPI.Contracts.dll'))
}

function Find-LiteDir([string]$Override) {
    if ($Override) {
        $clean = $Override.Trim().Trim('"')
        if (-not (Test-LiteDir $clean)) {
            throw "iGameAPI.Contracts.dll not found in -LiteDir: $clean"
        }
        return $clean
    }
    if ($env:RGB_AUTO_LITE_DIR -and (Test-LiteDir $env:RGB_AUTO_LITE_DIR)) {
        return $env:RGB_AUTO_LITE_DIR.Trim().Trim('"')
    }
    $defaultDir = 'C:\Program Files\iGC.Lite'
    if (Test-LiteDir $defaultDir) {
        return $defaultDir
    }
    foreach ($uninstallPath in @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
    )) {
        $match = Get-ItemProperty $uninstallPath -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -like '*iGC.Lite*' -and $_.InstallLocation } |
            Select-Object -First 1
        if ($match -and (Test-LiteDir $match.InstallLocation)) {
            return $match.InstallLocation.Trim().Trim('"')
        }
    }
    throw "iGC.Lite not found. Install iGC.Lite, pass -LiteDir, or set RGB_AUTO_LITE_DIR."
}

$csc = Find-Csc
$resolvedLite = Find-LiteDir $LiteDir
Write-Host "csc:      $csc"
Write-Host "iGC.Lite: $resolvedLite"
Write-Host "out:      $OutDir"

if (-not (Test-Path -LiteralPath $OutDir)) {
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
}

$daemonExe = Join-Path $OutDir 'RgbAuto.exe'
$testsExe  = Join-Path $OutDir 'RgbAuto.Tests.exe'
$iconPath  = Join-Path $root 'assets\app.ico'
$daemonSrc = Join-Path $root 'src\RgbAuto.cs'
$testsSrc  = Join-Path $root 'src\RgbAuto.Tests.cs'

$vendorRefs = @(
    'iGameAPI.Contracts.dll',
    'iGC.Lite.Service.dll',
    'iGameCenter.ConfigManager.dll',
    'Castle.Core.dll',
    'iGameCenter.Hardware.dll',
    'iGameCenter.Contracts.dll'
) | ForEach-Object {
    $dll = Join-Path $resolvedLite $_
    if (-not (Test-Path -LiteralPath $dll)) {
        throw "Required vendor DLL missing: $dll"
    }
    "-r:$dll"
}

$sysRefs = @(
    '-r:System.dll',
    '-r:System.Windows.Forms.dll',
    '-r:System.Drawing.dll'
)

Write-Host "`n[1/2] Compiling RgbAuto.exe..."
$daemonArgs = @(
    '-nologo',
    '-platform:x64',
    '-target:winexe',
    "-win32icon:$iconPath",
    "-out:$daemonExe"
) + $vendorRefs + $sysRefs + @($daemonSrc)
& $csc @daemonArgs
if ($LASTEXITCODE -ne 0) {
    throw "Failed to compile RgbAuto.exe (exit $LASTEXITCODE)"
}

Write-Host "[2/2] Compiling RgbAuto.Tests.exe..."
$testsArgs = @(
    '-nologo',
    '-platform:x64',
    '-target:winexe',
    "-out:$testsExe",
    "-r:$daemonExe"
) + $vendorRefs + $sysRefs + @($testsSrc)
& $csc @testsArgs
if ($LASTEXITCODE -ne 0) {
    throw "Failed to compile RgbAuto.Tests.exe (exit $LASTEXITCODE)"
}

if (-not $SkipTests) {
    Write-Host "`nRunning selftest..."
    $proc = Start-Process -FilePath $testsExe -ArgumentList 'selftest' -Wait -PassThru -NoNewWindow
    if ($proc.ExitCode -ne 0) {
        throw "selftest failed (exit $($proc.ExitCode))"
    }
}

$daemonHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $daemonExe).Hash
Write-Host "`nRgbAuto.exe SHA256: $daemonHash"
Write-Host "`nBuild succeeded."
