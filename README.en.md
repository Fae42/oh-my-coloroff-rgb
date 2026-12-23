<p align="center">
  <img src="assets/banner.png" alt="oh-my-coloroff-rgb banner">
</p>
<p align="center">
  <a href="../../releases/latest"><img src="https://img.shields.io/github/v/release/Fae42/oh-my-coloroff-rgb?label=Release&color=29abe2" alt="Latest Release"></a>
  <a href="../../releases"><img src="https://img.shields.io/github/downloads/Fae42/oh-my-coloroff-rgb/total?label=Downloads&color=2ecc71" alt="Downloads"></a>
  <img src="https://img.shields.io/badge/Windows-10%2F11%20x64-0078d4" alt="Windows 10/11 x64">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Fae42/oh-my-coloroff-rgb?color=f1c40f" alt="MIT License"></a>
</p>
<p align="center">
  English | <a href="README.md">简体中文</a>
</p>

**Screen off → lights off. Screen on → lights back.**

Leaving the PC running overnight for downloads is fine; the RGB fans lighting up your bedroom are not. This Windows tray app ties your Colorful motherboard's fan lighting to the display power state: screen off, lights off; screen on, your saved effect returns.

## Quick start (30 seconds)

Requires Windows 10/11 (x64), a **Colorful motherboard**, and **[iGC.Lite](https://www.colorful.cn) installed**.

### Installer (recommended)

1. Download the [installer ZIP](../../releases/latest/download/oh-my-coloroff-rgb-win-x64.zip) and extract it to a folder you plan to keep.
2. Double-click `install.cmd`. The app starts immediately and at boot; a yellow dot in the tray means it is running.

> [!TIP]
> The scheduled tasks reference the extracted folder, so keep it where it is after installing. Because the binary is not commercially code-signed, if Windows SmartScreen prompts on first launch, choose **More info → Run anyway**.

### Installer vs. portable

| Item | Installer (ZIP) | Portable (`RgbAuto.exe`) |
| :--- | :--- | :--- |
| Download | [`oh-my-coloroff-rgb-win-x64.zip`](../../releases/latest/download/oh-my-coloroff-rgb-win-x64.zip) | [`RgbAuto.exe`](../../releases/latest/download/RgbAuto.exe) |
| Setup | Extract and double-click `install.cmd` | Double-click to run |
| Start at logon | ✅ Logon task registered | ✅ Toggle from tray menu |
| Crash relaunch | ✅ 5-min native windowless watchdog | ✅ Included when autostart is enabled |
| Uninstall | Run `uninstall.cmd`, then delete folder | Disable autostart, exit, delete file |

## Features

- **Follows display, lock, and suspend**: lights go off when the display turns off, when you lock Windows (`Win+L`), or right before system suspend; they return when the screen comes back on, unlocks, or wakes interactively (unattended maintenance wakes stay dark).
- **Works with iGC.Lite**: keep setting effects in iGC.Lite; the app steps aside while you use it and takes over again when you close it.
- **Single-file, quiet, windowless**: no visible window and nothing in Alt+Tab; built-in `--watchdog` / `--install` / `--uninstall` mean zero VBScript, zero PowerShell, and zero console flashes.
- **Stays running**: starts at boot and relaunches after an unexpected exit; choosing **Exit** in the tray keeps it stopped.

### Tray icon & menu

| State / Item | Meaning |
| :--- | :--- |
| 🟡 Yellow dot | Lights are currently believed to be on |
| ⚪ Gray dot | Lights are currently believed to be off |
| 恢复灯效 (Restore) | Immediately restore the saved iGC.Lite effect until the next state change |
| 立即关灯 (Lights off) | Immediately turn lights off until the next state change |
| 开机自启 (Autostart) | Toggle logon autostart and the 5-min native windowless watchdog |
| 退出 (Exit) | Stop this run and disable the watchdog (boot task remains); run `install.cmd` again to re-enable |

## Everyday use

- **Change effects**: open iGC.Lite, make your changes, then close it so this app can take over again.
- **Turn lights on or off manually**: use the tray menu; your choice stays until the next display state change.
- **Stop for now**: choose **Exit** in the tray. The app will not relaunch, but the boot task remains. Run `install.cmd` again to restore full functionality.

## Supported systems & compatibility

| Motherboard | iGC.Lite Version | Status |
| :--- | :--- | :--- |
| BATTLE-AX B760M-WHITE WIFI D5 | 2.0.0.3 | ✅ Verified |

Tested on another Colorful motherboard? Please share your result using the [compatibility report template](../../issues/new?template=compatibility.yml).

Other limitations:
- Depends on iGC.Lite components, so a vendor update may require compatibility changes.
- Lights-off on system suspend depends on the motherboard honoring the final `Sleep` write before entering S3/standby; some boards may also need standby power settings (e.g. ErP) adjusted in BIOS.

## FAQ

### Why is iGC.Lite required?

These Colorful devices depend on vendor components that OpenRGB does not currently support. This app only calls the iGC.Lite components already on your PC; it does not modify or bundle them, so iGC.Lite must be installed first.

### What if iGC.Lite is not installed in the default `C:\Program Files\iGC.Lite` path?

The app automatically probes `C:\Program Files\iGC.Lite` and Windows uninstall registry entries for `iGC.Lite`. For a custom or portable location, set the `RGB_AUTO_LITE_DIR` environment variable to the directory containing `iGameAPI.Contracts.dll`.

### What is the difference between Exit and Uninstall?

**Exit** in the tray only stops the current run and disables the watchdog; the boot task remains. `uninstall.cmd` stops the app and removes both the boot and auto-relaunch tasks, after which you can delete the folder.

### How do I troubleshoot an issue?

Key events and errors are logged to `bin\rgbrun.log` (automatically rotated to `.1` at 1 MB). When filing a [bug report](../../issues/new?template=bug_report.yml), please attach relevant log lines around the issue.

<details>
<summary><strong>Technical details and building from source</strong></summary>

### How it works

```mermaid
flowchart LR
    A["Display power event<br/>(Off / On / Dim)"] --> B["Debounce & 3s one-way echo guard"]
    L["Session lock event<br/>(Lock / Unlock)"] --> B
    S["Before suspend<br/>(PBT_APMSUSPEND)"] --> C["Send Sleep effect<br/>(all detected devices)"]
    R["System resume<br/>(auto / interactive)"] --> B
    B -->|Off / Lock stable 1.5s| C
    B -->|On / Unlock stable 1.0s| D["Restore saved<br/>iGC.Lite config"]
    E["iGC.Lite launch detected"] --> F["Spawn --deferred<br/>wait & resume"]
```

The app listens for `GUID_CONSOLE_DISPLAY_STATE`, session lock notifications (`WTSRegisterSessionNotification`), and suspend/resume broadcasts (`PBT_APMSUSPEND` / `PBT_APMRESUME*`), driving a debounce state machine from a monotonic clock: once display-off or lock holds for 1.5 s, it sends the sleep effect to every lighting device found; before suspend it writes `Sleep` immediately and keeps lights off on automatic maintenance wakes; once display-on, unlock, or interactive wake holds for 1.0 s, it restores the saved iGC.Lite configuration. A 3 s refractory window and one-way echo guard prevent feedback loops caused by fake power events emitted after LED writes. The installer ZIP contains only `install.cmd`, `uninstall.cmd`, and `bin/RgbAuto.exe`; task management and the watchdog are built directly into `RgbAuto.exe` (`--install` / `--uninstall` / `--watchdog`).

### Build from source

No IDE is needed; use `csc` from .NET Framework 4.x. The helper script automatically locates `csc.exe` and `iGC.Lite`, compiles both assemblies, and runs `selftest`:

```powershell
# Build and run pure-logic self tests
.\tools\build.ps1

# Build, test, and package + verify the installer ZIP
.\tools\build.ps1 -Package
```

Or invoke `csc` directly:

```bat
csc -nologo -platform:x64 -target:winexe -win32icon:assets\app.ico -out:bin\RgbAuto.exe ^
  "-r:C:\Program Files\iGC.Lite\iGameAPI.Contracts.dll" "-r:C:\Program Files\iGC.Lite\iGC.Lite.Service.dll" ^
  "-r:C:\Program Files\iGC.Lite\iGameCenter.ConfigManager.dll" "-r:C:\Program Files\iGC.Lite\Castle.Core.dll" ^
  "-r:C:\Program Files\iGC.Lite\iGameCenter.Hardware.dll" "-r:C:\Program Files\iGC.Lite\iGameCenter.Contracts.dll" ^
  -r:System.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll src\RgbAuto.cs
```

Read [AGENTS.md](AGENTS.md) for hardware findings and compatibility caveats before modifying the code. Manual display-off helpers are in the source repository's [`tools`](tools/) directory and are not included in the installer ZIP.

</details>

## Disclaimer

This is a non-commercial personal project written for the author's own motherboard, mostly AI-assisted (vibe coding), and shared for learning and exchange only. It is not affiliated with Colorful. Product and service names belong to their respective owners and are used only to describe compatibility.

The app calls the iGC.Lite components on the local PC without modifying or redistributing vendor files. iGC.Lite's bundled License.txt permits personal installation and use and prohibits reverse engineering, decompilation, and commercial use; this project involves none of those restricted activities. If anything here infringes your rights, please [open an issue](../../issues); it will be handled promptly, including taking the project down if necessary.

## License

MIT — see [LICENSE](LICENSE).
