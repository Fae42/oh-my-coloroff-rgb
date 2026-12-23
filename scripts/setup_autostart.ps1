$ErrorActionPreference = 'Stop'
trap {
    Write-Host ("RGB Auto Off setup failed. " + $_.Exception.Message)
    exit 1
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root  = Split-Path -Parent $scriptDir
$bin   = Join-Path $root 'bin'
$exe   = Join-Path $bin 'RgbAuto.exe'
$wdScript = Join-Path $scriptDir 'watchdog.vbs'
$wdPs1 = Join-Path $scriptDir 'watchdog.ps1'

foreach ($required in @($exe, $wdScript, $wdPs1)) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Required file missing: $required"
    }
}

$liteFound = $false
if ($env:RGB_AUTO_LITE_DIR -and (Test-Path -LiteralPath (Join-Path ($env:RGB_AUTO_LITE_DIR.Trim().Trim('"')) 'iGameAPI.Contracts.dll'))) {
    $liteFound = $true
} elseif (Test-Path -LiteralPath 'C:\Program Files\iGC.Lite\iGameAPI.Contracts.dll') {
    $liteFound = $true
} else {
    foreach ($uninstallPath in @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
    )) {
        $match = Get-ItemProperty $uninstallPath -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -like '*iGC.Lite*' -and $_.InstallLocation } |
            Select-Object -First 1
        if ($match) {
            $loc = $match.InstallLocation.Trim().Trim('"')
            if (Test-Path -LiteralPath (Join-Path $loc 'iGameAPI.Contracts.dll')) {
                $liteFound = $true
                break
            }
        }
    }
}
if (-not $liteFound) {
    Write-Warning "iGC.Lite was not detected. Install iGC.Lite before running RGB Auto Off (or set RGB_AUTO_LITE_DIR)."
}

$user = [System.Environment]::UserName
$action = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $bin
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
# No RestartCount: yield exits (5/6) are non-zero and would be misread as failure,
# relaunching the daemon while iGC.Lite owns the hardware.
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive
Register-ScheduledTask -TaskName 'RGB Auto Off' -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Description 'Turn off RGB fan lights when display sleeps, restore on wake' -Force | Out-Null

# Watchdog: every 5 minutes, relaunch the daemon if no instance is running.
# A Once trigger with 5-min repetition (AtLogOn triggers can't carry Repetition here).
# Interactive principal keeps it from firing while the user is logged off (the
# daemon needs an interactive session).
# The task action must go through watchdog.vbs (wscript): a direct powershell.exe
# action flashes a console window even with -WindowStyle Hidden, which steals
# focus from fullscreen games.
$wdAction = New-ScheduledTaskAction -Execute 'wscript.exe' -Argument ('//nologo "' + $wdScript + '"')
$wdTrigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5) -RepetitionDuration ([TimeSpan]::FromDays(3650))
Register-ScheduledTask -TaskName 'RGB Auto Off Watchdog' -Action $wdAction -Trigger $wdTrigger -Settings $settings -Principal $principal -Description 'Relaunch RGB Auto Off daemon every 5 min if not running' -Force | Out-Null
# Tray exit disables the watchdog; re-running setup must bring it back.
Enable-ScheduledTask -TaskName 'RGB Auto Off Watchdog' | Out-Null

Get-ScheduledTask -TaskName 'RGB Auto Off*' | Select-Object TaskName, State
