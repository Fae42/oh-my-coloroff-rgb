# AGENTS.md — contributor & agent notes for oh-my-coloroff-rgb

Human-facing docs live in [README.md](README.md) (Chinese, default) / [README.en.md](README.en.md).
This file is for anyone (human or coding agent) about to modify the code. Read it first;
it records hard-won empirical facts that are not visible in the source.

## What this is

A Windows tray daemon (~620-line `src\RgbAuto.cs`, .NET Framework 4.x, no IDE) that turns
Colorful (七彩虹) motherboard RGB fans off when the display sleeps and restores the
saved effect on wake. It reuses the LED service stack that ships with the vendor's
iGC.Lite (read-only) because OpenRGB does not support Colorful boards.

## Build & test

Compile commands are in the header comment of `src\RgbAuto.cs`, or run
`.\tools\build.ps1` (add `-Package` to build and SHA256-verify the installer ZIP in `bin\`;
accepts `-SkipTests`, `-OutDir`, `-LiteDir`). The tests scaffolding is a
separate assembly (`src\RgbAuto.Tests.cs` → `bin\RgbAuto.Tests.exe`) and must stay out of the
shipped daemon. `csc.exe` on this machine targets **C# 5** only.

```powershell
# diagnostics (bin\RgbAuto.Tests.exe):
.\bin\RgbAuto.Tests.exe selftest             # pure-logic debounce state-machine tests (no hardware)
.\bin\RgbAuto.Tests.exe wincheck             # assert the running daemon has no visible window
.\bin\RgbAuto.Tests.exe listen               # log display power events, no LED access
.\bin\RgbAuto.Tests.exe test svc sleep 45    # push Sleep for 45 s, then release the stack
.\bin\RgbAuto.Tests.exe test svc rainbow 30  # push Rainbow, then release
.\bin\RgbAuto.Tests.exe test probe           # LedDriver dump
.\bin\RgbAuto.Tests.exe test nprobe 20       # raw iGameMBoard.dll P/Invoke test (crashes on
                                             # some driver states — treat results skeptically)
```

Verification workflow: `taskkill /IM bin\RgbAuto.exe /F` before rebuilding (the exe is
locked while running) → start `bin\RgbAuto.exe` → check `bin\rgbrun.log` → exercise with
`tools\turn-off-display.cmd` (screen off) and real mouse input (wake). Never verify a
wake with `SC_MONITORPOWER -1` — see findings below.

## Releasing

Releases are created via the GitHub REST API (no `gh` CLI on this machine; token via
`git credential fill`, in-memory only). Keep release notes short and reader-facing:
what changed for the user, upgrade notes, SHA256. Internal details (class names,
refactors, test scaffolding) belong in commit messages, not in the notes.

Publish two assets built from the SAME `bin\RgbAuto.exe`: the portable `RgbAuto.exe`
and the installer `oh-my-coloroff-rgb-win-x64.zip`. The ZIP layout is
`oh-my-coloroff-rgb/{install.cmd, uninstall.cmd, bin/RgbAuto.exe}`. Users only double-click
the root `.cmd` files; `install.cmd` delegates to `bin\RgbAuto.exe --install` and then
starts the daemon after successful setup. The tasks reference the extracted folder,
so the README tells users to keep it. Verify from a path containing spaces, verify
that missing `bin\RgbAuto.exe` produces a non-zero exit without starting the daemon,
and check that the ZIP exe and portable exe have identical SHA256 hashes.

In the `.cmd` wrappers, compare `%ERRORLEVEL%` explicitly with 0. Do NOT simplify to
`if errorlevel 1`: negative exit codes would bypass a positive-only check.

## Architecture invariants (do not break)

- **Single instance** via named mutex `Local\RgbAutoDaemon.SingleInstance` (daemon AND
  deferred instance). Duplicates exit 0.
- **iGC.Lite handoff chain**: when Lite starts, the daemon spawns itself with
  `--deferred` and exits; the deferred instance polls until Lite exits, then becomes the
  daemon. If spawn fails 3× before LED init, fall back to waiting in-process. Yield
  handoffs never leave zero instances; the remaining exits (init blocked, no device,
  spawn failure with LED live) leave zero by necessity, and the 5-minute watchdog is
  what brings the daemon back once the condition clears.
- **The logon scheduled task must NOT have a restart-on-failure count**: yield exits
  use non-zero codes by design and a restart policy would fight iGC.Lite for hardware.
  `TaskScheduler.BuildLogonTaskXml` sets `<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>`
  and omits `<RestartOnFailure>`.
- **The watchdog must only cover unexpected death**: tray Exit disables the
  `RGB Auto Off Watchdog` task (via `schtasks /Disable`, no elevation needed for own
  tasks); `install.cmd` (or toggling autostart in the tray menu) re-enables it.
- **The watchdog task action must stay windowless and dependency-free**: it invokes
  `bin\RgbAuto.exe --watchdog` directly (GUI-subsystem `winexe`, zero console flash,
  no VBScript / `wscript.exe` / `powershell.exe` — Windows 11 is deprecating VBScript).
- **Triggers**: `MainForm` handles display power (`GUID_CONSOLE_DISPLAY_STATE`), session
  lock/unlock (`WTSRegisterSessionNotification`), and system suspend/resume
  (`PBT_APMSUSPEND` writes `Sleep` immediately; `PBT_APMRESUMEAUTOMATIC` stays off;
  `PBT_APMRESUMESUSPEND` restores when unlocked).
- **Minimal backend seam**: `ILedBackend` decouples `MainForm` from `ServiceLed` without
  adding extra dependencies or runtime overhead.
- **The daemon window is never shown**: `CreateParams` strips WS_VISIBLE and
  `SetVisibleCore` denies every show (a shown form is a blank white box in Alt+Tab;
  minimizing is not enough — launchers can hijack the first ShowWindow). `Load` never
  fires, so the `MainForm` ctor creates the handle and runs init directly, and the tray
  Exit handler calls `CleanupOnExit()` itself (a never-shown form is not in OpenForms, so
  `Application.Exit` would skip `OnFormClosing` and leak the tray icon). Verify with
  `bin\RgbAuto.Tests.exe wincheck` against a running daemon.
- **Debounce + one-way echo guard** are load-bearing. The decision logic lives in the
  pure `Debounce` class (unit-tested by `selftest`; `MainForm` adapts it to WinForms
  events and the LED driver using a monotonic `Stopwatch` clock so wall-clock jumps
  cannot stall the timers). LED writes produce fake `GUID_CONSOLE_DISPLAY_STATE`
  events; the guard swallows On-direction events for 3 s after a lights-off write and
  NEVER ignores Off-direction ones. Manual tray actions (restore / lights off) go through
  `Debounce.Manual`, so a manual choice becomes the believed display state instead of
  being reverted by the timer.
- **`LiteDir` auto-detection** checks `RGB_AUTO_LITE_DIR`, then `C:\Program Files\iGC.Lite`,
  then HKLM Uninstall registry keys (64/32-bit views). `Program.Bootstrap()` returns `false`
  if `iGameAPI.Contracts.dll` is missing (daemon exits with `ExitLiteNotFound = 2`).
- Keep paths location-independent (derived from `Application.ExecutablePath` / `$PSScriptRoot`);
  no machine-specific paths in the repo.

## Hardware findings (empirical — trust these over intuition)

Verified on a BATTLE-AX B760M-WHITE WIFI D5 + iGC.Lite, Sept 2026:

- **The MCU needs a resident pumper.** ANY controlling process exit — ours AND the
  vendor's Lite — freezes the LEDs on the last frame. A clean `Uninit()` returning
  success does NOT bring back the boot-time default animation; only a reboot does. The
  BIOS default rainbow runs before the first software init and never returns. Do not
  attempt "exit and let the hardware animate" — it cannot.
- **`SetLightingEffect` returns `UnknowError(1)` on success.** The vendor's own stack
  treats this as OK. Trust the fans, not the HRESULT; log it and move on.
- **`SC_MONITORPOWER -1` ("force wake" without input) is not a wake**: Windows turns
  the display back off ~1.1 s later, producing On→Off pairs in the log that look like
  daemon noise but are Windows behavior. Always test wakes with real input.
- **LED writes echo fake power events** (likely the stack re-enumerates the display
  output). This created a ~8 Hz write/echo oscillation before the debounce + echo guard
  existed. Any new write path must respect the 3 s refractory window.
- **iGC.Lite holds the hardware exclusively** while running; another process's native
  Init blocks (don't wait forever — the daemon's init watchdog gives up after 40 s).
- Effects are pushed per device id from `GetDeviceInfos()`; the daemon must loop over
  ALL ids, not just the first.

## Vendor-stack fragility (expected breakage modes)

The daemon constructs `iGC.Lite.Service.LED.LEDAPIService` by hand because its DI
container is internal: reflection fills `ConfigManager<T>`'s non-public constructor,
plus `ConfigManagerFactory` and `HardwareMonitor`. An iGC.Lite update can rename any of
these — if the daemon stops finding devices after an update, diff the new
`iGC.Lite.Service.dll` / `iGameCenter.ConfigManager.dll` against these names first.

## License

MIT — see [LICENSE](LICENSE).
