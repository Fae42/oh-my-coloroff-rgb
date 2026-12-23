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
  简体中文 | <a href="README.en.md">English</a>
</p>

**屏幕熄灭 → 灯灭。屏幕点亮 → 灯效回来。**

晚上想开着电脑挂机跑东西，机箱 RGB 灯却亮得人睡不着。这个 Windows 托盘小程序把七彩虹主板的风扇灯效和显示器电源状态绑在一起：熄屏即灯灭，亮屏即恢复。

## 快速开始（30 秒）

需要 Windows 10/11（x64）、**七彩虹主板**和**已安装 [iGC.Lite](https://www.colorful.cn)**。

### 安装版（推荐）

1. 下载[安装版 ZIP](../../releases/latest/download/oh-my-coloroff-rgb-win-x64.zip)，解压到一个准备长期保留的文件夹。
2. 双击 `install.cmd`。程序会立即启动并设置开机自启，托盘出现黄点就可以了。

> [!TIP]
> 计划任务会引用解压目录，安装后请勿移动或删除该文件夹。由于程序未购买商业代码签名证书，若首次运行遇到 Windows SmartScreen 拦截，点击 **更多信息 → 仍要运行** 即可。

### 版本对比

| 项目 | 安装版（ZIP） | 绿色版（`RgbAuto.exe`） |
| :--- | :--- | :--- |
| 下载地址 | [`oh-my-coloroff-rgb-win-x64.zip`](../../releases/latest/download/oh-my-coloroff-rgb-win-x64.zip) | [`RgbAuto.exe`](../../releases/latest/download/RgbAuto.exe) |
| 运行方式 | 解压后双击 `install.cmd` | 双击直接运行 |
| 开机自启 | ✅ 自动注册登录任务 | ✅ 可在托盘右键勾选「开机自启」 |
| 意外退出拉起 | ✅ 5 分钟原生无窗看门狗 | ✅ 开启「开机自启」后一并启用 |
| 卸载方式 | 双击 `uninstall.cmd` 后删除文件夹 | 取消「开机自启」并退出后删除文件 |

## 特性

- **跟着屏幕、锁屏与睡眠走**：显示器熄屏、按 `Win+L` 锁屏或系统进入睡眠前自动关灯；亮屏、解锁或交互唤醒后恢复原来的灯效（后台维护唤醒保持熄灯）。
- **和 iGC.Lite 配合**：灯效继续在 iGC.Lite 里设置；打开它调灯时，本程序会自动让位，关闭后重新接管。
- **单文件极简无打扰**：无主窗口、无 Alt+Tab 残留，内置原生 `--watchdog` / `--install` / `--uninstall`（零 VBScript、零 PowerShell、零闪黑框）。
- **放着就行**：开机自启、意外退出自动拉起；手动从托盘退出则不会重启。

### 托盘图标与右键菜单

| 状态 / 菜单 | 说明 |
| :--- | :--- |
| 🟡 黄点 | 当前认为灯光处于开启状态 |
| ⚪ 灰点 | 当前认为灯光处于关闭状态 |
| 恢复灯效 | 立即恢复 iGC.Lite 保存的灯效，并保持到下次状态变化 |
| 立即关灯 | 立即关闭灯光，并保持到下次状态变化 |
| 开机自启 | 一键开启/关闭开机自启与 5 分钟原生无窗看门狗 |
| 退出 | 停止本次运行并停用看门狗（保留开机任务）；重新运行 `install.cmd` 可恢复 |

## 日常使用

- **调灯效**：打开 iGC.Lite，调好后关闭，本程序会自动重新接管。
- **临时开灯或关灯**：使用托盘右键菜单，效果会保持到下一次屏幕状态变化。
- **暂时停用**：选择托盘“退出”。程序不会被自动拉起，但开机任务仍在；重新运行 `install.cmd` 可恢复全部功能。

## 支持范围与兼容性

| 主板型号 | iGC.Lite 版本 | 状态 |
| :--- | :--- | :--- |
| BATTLE-AX B760M-WHITE WIFI D5 | 2.0.0.3 | ✅ 已验证 |

如果你在其他七彩虹主板上测试过，欢迎通过[兼容性反馈模板](../../issues/new?template=compatibility.yml)提交结果，帮助完善列表。

其他限制：
- 依赖 iGC.Lite 的组件，厂商更新后可能需要适配。
- 系统睡眠关灯依赖主板在睡眠前响应最后一帧 `Sleep` 写入，部分主板可能需在 BIOS 中关闭断电常亮（ErP / 关机充电相关选项）。

## 常见问题

### 为什么一定要安装 iGC.Lite？

七彩虹这些设备的灯控依赖厂商组件，OpenRGB 目前不支持。本程序只调用电脑里已有的 iGC.Lite 组件，不修改也不打包它们，所以需要先安装 iGC.Lite。

### iGC.Lite 没装在 C 盘默认路径怎么办？

程序会自动探测 `C:\Program Files\iGC.Lite` 以及 Windows 安装注册表中的 `iGC.Lite` 路径。如果你使用的是绿色免安装位置，可设置环境变量 `RGB_AUTO_LITE_DIR` 指向包含 `iGameAPI.Contracts.dll` 的目录。

### 退出和卸载有什么区别？

托盘“退出”只是停止本次运行并停用看门狗，开机任务仍在。`uninstall.cmd` 会停止程序并删除开机任务和自动拉起任务，之后删除文件夹即可。

### 遇到问题怎么排查？

程序会在 `bin\rgbrun.log`（超过 1 MB 自动轮转为 `.1`）记录关键事件与错误。反馈问题时请使用 [Bug 报告模板](../../issues/new?template=bug_report.yml)并附上相关日志片段。

<details>
<summary><strong>技术细节与源码构建</strong></summary>

### 工作原理

```mermaid
flowchart LR
    A["显示器电源通知<br/>(Off / On / Dim)"] --> B["防抖与 3s 单向回声过滤"]
    L["会话锁屏通知<br/>(Lock / Unlock)"] --> B
    S["系统睡眠前<br/>(PBT_APMSUSPEND)"] --> C["发送 Sleep 灯效<br/>(所有识别设备)"]
    R["系统唤醒<br/>(自动维护 / 交互)"] --> B
    B -->|Off/锁屏稳定 1.5s| C
    B -->|On/解锁稳定 1.0s| D["恢复 iGC.Lite<br/>已保存配置"]
    E["检测到 iGC.Lite 启动"] --> F["拉起 --deferred<br/>让位等待后重新接管"]
```

程序监听 Windows `GUID_CONSOLE_DISPLAY_STATE`、会话锁屏（`WTSRegisterSessionNotification`）和系统睡眠/唤醒广播（`PBT_APMSUSPEND` / `PBT_APMRESUME*`），使用单调时钟驱动防抖状态机：熄屏或锁屏稳定 1.5s 后向所有识别到的设备发送睡眠灯效；睡眠前抢写一次关灯并在后台自动维护唤醒时保持熄灯；亮屏、解锁或交互唤醒稳定 1.0s 后恢复 iGC.Lite 保存的配置。写灯后的 3s 不应期与单向回声过滤用于避免驱动回传伪事件导致的闪烁循环。安装包仅包含 `install.cmd`、`uninstall.cmd` 和 `bin/RgbAuto.exe`，计划任务管理与看门狗均已内置在 `RgbAuto.exe` 中（`--install` / `--uninstall` / `--watchdog`）。

### 从源码构建

无需 IDE，使用 .NET Framework 4.x 自带的 `csc`。推荐直接运行一键构建脚本（自动定位 `csc.exe` 和 `iGC.Lite`、编译并运行 `selftest`）：

```powershell
# 编译并运行纯逻辑自测
.\tools\build.ps1

# 编译、自测并打包验证安装包 ZIP
.\tools\build.ps1 -Package
```

也可直接调用 `csc` 手动构建：

```bat
csc -nologo -platform:x64 -target:winexe -win32icon:assets\app.ico -out:bin\RgbAuto.exe ^
  "-r:C:\Program Files\iGC.Lite\iGameAPI.Contracts.dll" "-r:C:\Program Files\iGC.Lite\iGC.Lite.Service.dll" ^
  "-r:C:\Program Files\iGC.Lite\iGameCenter.ConfigManager.dll" "-r:C:\Program Files\iGC.Lite\Castle.Core.dll" ^
  "-r:C:\Program Files\iGC.Lite\iGameCenter.Hardware.dll" "-r:C:\Program Files\iGC.Lite\iGameCenter.Contracts.dll" ^
  -r:System.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll src\RgbAuto.cs
```

修改代码前请先阅读 [AGENTS.md](AGENTS.md) 中的硬件实测和兼容性注意事项。手动熄屏工具位于源码仓库的 [`tools`](tools/) 目录，不包含在安装版 ZIP 中。

</details>

## 声明

这是作者为自己主板写的非商业个人项目，代码大部分由 AI 辅助完成（vibe coding），仅供学习交流，与七彩虹官方无关。文中产品和服务名称归原厂商所有，仅用于说明兼容性。

程序调用本机 iGC.Lite 组件，不修改、不分发厂商文件。根据 iGC.Lite 自带的 License.txt，其允许个人安装和使用，禁止逆向工程、反编译及商业使用；本项目不涉及这些受限行为。若有内容侵犯您的权益，请[开 Issue](../../issues) 联系，核实后会及时处理，包括下架删除。

## 许可证

MIT — 见 [LICENSE](LICENSE)。
