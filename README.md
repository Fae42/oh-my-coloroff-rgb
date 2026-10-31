<p align="center">
  <img src="assets/banner.png" alt="oh-my-coloroff-rgb banner">
</p>
<p align="center">
  简体中文 | <a href="README.en.md">English</a>
</p>

**屏幕熄灭 → 灯灭。屏幕点亮 → 灯效回来。**

晚上想开着电脑挂机跑东西，机箱 RGB 灯却亮得人睡不着。这个 Windows 托盘小程序把七彩虹主板的风扇灯效和显示器电源状态绑在一起：熄屏即灯灭，亮屏即恢复。

## 快速开始（30 秒）

需要 Windows 10/11、**七彩虹主板**和**已安装 [iGC.Lite](https://www.colorful.cn)**。

### 安装版（推荐）

1. 下载[安装版 ZIP](../../releases/latest/download/oh-my-coloroff-rgb-win-x64.zip)，解压到一个准备长期保留的文件夹。
2. 双击 `install.cmd`。程序会立即启动并设置开机自启，托盘出现黄点就可以了。

**绿色版**：下载 [`RgbAuto.exe`](../../releases/latest/download/RgbAuto.exe)，双击直接运行；不安装，也不设置开机自启或自动拉起。

**卸载**：双击安装版文件夹里的 `uninstall.cmd`，然后删除文件夹。

## 特性

- **跟着屏幕走**：Windows 熄屏时自动关灯，屏幕点亮后恢复原来的灯效。
- **和 iGC.Lite 配合**：灯效继续在 iGC.Lite 里设置；打开它调灯时，本程序会自动让位。
- **托盘就能操作**：黄点表示灯亮、灰点表示灯灭；右键可恢复灯效、立即关灯或退出。
- **放着就行**：安装后开机自启，程序意外退出也会自动拉起。

## 日常使用

- **调灯效**：打开 iGC.Lite，调好后关闭，本程序会重新接管。
- **临时开灯或关灯**：使用托盘右键菜单，效果会保持到下一次屏幕状态变化。
- **暂时停用**：选择托盘“退出”。程序不会被自动拉起，但开机任务仍在；重新运行 `install.cmd` 可恢复全部功能。

## 常见问题

### 为什么一定要安装 iGC.Lite？

七彩虹这些设备的灯控依赖厂商组件，OpenRGB 目前不支持。本程序只调用电脑里已有的 iGC.Lite 组件，不修改也不打包它们，所以需要先安装 iGC.Lite。

### 退出和卸载有什么区别？

托盘“退出”只是停止本次运行，开机任务仍在。`uninstall.cmd` 会停止程序并删除开机任务和自动拉起任务，之后删除文件夹即可。

## 支持范围与限制

- 目前只在 **BATTLE-AX B760M-WHITE WIFI D5** 上验证过，其他七彩虹型号可能表现不同。
- 只处理显示器熄屏，不处理系统睡眠或休眠。
- 依赖 iGC.Lite 的组件，厂商更新后可能需要适配。

<details>
<summary><strong>技术细节与源码构建</strong></summary>

### 工作原理

程序监听 Windows 显示器电源通知：熄屏稳定后，向所有识别到的灯控设备发送睡眠灯效；亮屏后恢复 iGC.Lite 保存的配置。连续状态判断和写灯后的事件过滤用于避免灯光来回切换。

### 从源码构建

无需 IDE，使用 .NET Framework 4.x 自带的 `csc`：

```bat
csc -nologo -platform:x64 -target:winexe -win32icon:assets/app.ico -out:bin\RgbAuto.exe ^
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
