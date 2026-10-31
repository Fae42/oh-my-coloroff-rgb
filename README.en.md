<p align="center">
  <img src="assets/banner.png" alt="oh-my-coloroff-rgb banner">
</p>
<p align="center">
  English | <a href="README.md">简体中文</a>
</p>

**Screen off → lights off. Screen on → lights back.**

Leaving the PC running overnight for downloads is fine; the RGB fans lighting up your bedroom are not. This Windows tray app ties your Colorful motherboard's fan lighting to the display power state: screen off, lights off; screen on, your saved effect returns.

## Quick start (30 seconds)

Requires Windows 10/11, a **Colorful motherboard**, and **[iGC.Lite](https://www.colorful.cn) installed**.

### Installer (recommended)

1. Download the [installer ZIP](../../releases/latest/download/oh-my-coloroff-rgb-win-x64.zip) and extract it to a folder you plan to keep.
2. Double-click `install.cmd`. The app starts immediately and at boot; a yellow dot in the tray means it is running.

**Portable**: download [`RgbAuto.exe`](../../releases/latest/download/RgbAuto.exe) and double-click it. No installation, autostart, or auto-relaunch.

**Uninstall**: double-click `uninstall.cmd` in the installer folder, then delete the folder.

## Features

- **Follows your display**: lights go off when Windows turns the display off and return with your saved effect when it comes back on.
- **Works with iGC.Lite**: keep setting effects in iGC.Lite; the app steps aside while you use it.
- **Tray controls**: a yellow dot means lights on, gray means off. Right-click to restore the effect, turn lights off, or exit.
- **Stays running**: starts at boot after installation and relaunches after an unexpected exit.

## Everyday use

- **Change effects**: open iGC.Lite, make your changes, then close it so this app can take over again.
- **Turn lights on or off manually**: use the tray menu; your choice stays until the next display state change.
- **Stop for now**: choose **Exit** in the tray. The app will not relaunch, but the boot task remains. Run `install.cmd` again to restore full functionality.

## FAQ

### Why is iGC.Lite required?

These Colorful devices depend on vendor components that OpenRGB does not currently support. This app only calls the iGC.Lite components already on your PC; it does not modify or bundle them, so iGC.Lite must be installed first.

### What is the difference between Exit and Uninstall?

**Exit** in the tray only stops the current run; the boot task remains. `uninstall.cmd` stops the app and removes both the boot and auto-relaunch tasks, after which you can delete the folder.

## Supported systems and limitations

- Tested only on the **BATTLE-AX B760M-WHITE WIFI D5**; other Colorful models may behave differently.
- Handles display sleep, not system sleep or hibernation.
- Depends on iGC.Lite components, so a vendor update may require compatibility changes.

<details>
<summary><strong>Technical details and building from source</strong></summary>

### How it works

The app listens for Windows display power notifications. Once the display has been stably off, it sends the sleep effect to every lighting device found; when the display comes back on, it restores the configuration saved by iGC.Lite. Stability checks and post-write event filtering prevent unwanted effect switching.

### Build from source

No IDE is needed; use `csc` from .NET Framework 4.x:

```bat
csc -nologo -platform:x64 -target:winexe -win32icon:assets/app.ico -out:bin\RgbAuto.exe ^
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
