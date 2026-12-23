// RGB Auto Off daemon (shipped core).
// Compile daemon (from repo root):   csc -nologo -platform:x64 -target:winexe -win32icon:assets\app.ico -out:bin\RgbAuto.exe <refs below> src\RgbAuto.cs
// Compile tests (from repo root):    csc -nologo -platform:x64 -target:winexe -out:bin\RgbAuto.Tests.exe -r:bin\RgbAuto.exe <refs below> src\RgbAuto.Tests.cs
// refs: "-r:C:\Program Files\iGC.Lite\iGameAPI.Contracts.dll" "-r:C:\Program Files\iGC.Lite\iGC.Lite.Service.dll"
//       "-r:C:\Program Files\iGC.Lite\iGameCenter.ConfigManager.dll" "-r:C:\Program Files\iGC.Lite\Castle.Core.dll"
//       "-r:C:\Program Files\iGC.Lite\iGameCenter.Hardware.dll" "-r:C:\Program Files\iGC.Lite\iGameCenter.Contracts.dll"
//       -r:System.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;
using Microsoft.Win32;
using iGameAPI.Contracts.LED;
using iGameAPI.Contracts.LED.iGameLEDDevices;

namespace RgbAuto
{
    // Windows console display state (GUID_CONSOLE_DISPLAY_STATE data value)
    public enum DisplayState { Off = 0, On = 1, Dim = 2 }

    public static class Native
    {
        public const int WM_POWERBROADCAST = 0x0218;
        public const int PBT_POWERSETTINGCHANGE = 0x8013;
        public const int DEVICE_NOTIFY_WINDOW_HANDLE = 0;
        public static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr handle);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct POWERBROADCAST_SETTING
        {
            public Guid PowerSetting;
            public int DataLength;
            public byte Data;
        }

        static readonly int PowerSettingDataOffset = Marshal.OffsetOf(typeof(POWERBROADCAST_SETTING), "Data").ToInt32();

        // Decode a GUID_CONSOLE_DISPLAY_STATE broadcast; shared by MainForm and the tests' ListenerForm.
        public static bool TryDecodeDisplayState(ref Message m, out DisplayState state)
        {
            state = DisplayState.Off;
            if (m.Msg != WM_POWERBROADCAST || m.WParam.ToInt32() != PBT_POWERSETTINGCHANGE || m.LParam == IntPtr.Zero)
                return false;
            var st = (POWERBROADCAST_SETTING)Marshal.PtrToStructure(m.LParam, typeof(POWERBROADCAST_SETTING));
            if (st.PowerSetting != GUID_CONSOLE_DISPLAY_STATE) return false;
            if (st.DataLength < 4) return false; // console display state payload is a DWORD
            int raw = Marshal.ReadInt32(m.LParam, PowerSettingDataOffset);
            if (raw < 0 || raw > 2) return false;
            state = (DisplayState)raw;
            return true;
        }
    }

    public enum LedAction { None, Sleep, Restore }
    public enum EventResult { Accepted, NoChange, Swallowed }

    // Pure debounce + one-way echo-guard decision logic (no hardware, no message loop).
    // MainForm adapts this to WinForms events and the LED driver; RgbAuto.Tests' selftest
    // mode drives it directly. Semantics:
    // - Off must hold 1.5 s before Sleep; On-direction 1.0 s before Restore.
    // - After each committed LED write there is a 3 s refractory window. LED writes produce
    //   fake GUID_CONSOLE_DISPLAY_STATE events, so On-direction events are swallowed while
    //   the believed applied state is Off — answering a Sleep write's own "On" echo would
    //   resurrect the lights with the display off and re-arm the write/echo loop. Off
    //   events are NEVER swallowed: lights-on-with-display-off defeats the product's
    //   purpose, and a wrongly accepted Off only parks the lights in the safe direction.
    //   Cost: a genuine wake within 3 s of a lights-off write is missed until the next
    //   transition or a manual tray action (which now sticks — see Manual).
    // - Tick never mutates state; the caller writes and then reports success via Commit,
    //   so a failed write is retried on the next tick.
    public sealed class Debounce
    {
        public const double RefractorySeconds = 3.0;
        const double OffStableSeconds = 1.5;
        const double OnStableSeconds = 1.0;

        public DisplayState RawState { get; private set; }      // last accepted display state
        public DisplayState AppliedState { get; private set; }  // state last pushed to the LEDs
        public DateTime RawSince { get; private set; }          // since when RawState has held
        DateTime lastAction;                                    // last committed LED write

        public Debounce(DateTime now)
        {
            RawState = AppliedState = DisplayState.On;
            RawSince = lastAction = now;
        }

        public EventResult OnEvent(DisplayState state, DateTime now)
        {
            if (state == RawState) return EventResult.NoChange;
            double sinceAction = (now - lastAction).TotalSeconds;
            if (sinceAction < RefractorySeconds && state != DisplayState.Off && AppliedState == DisplayState.Off)
                return EventResult.Swallowed; // probable echo of the Sleep write
            RawState = state;
            RawSince = now;
            return EventResult.Accepted;
        }

        public LedAction Tick(DateTime now)
        {
            if ((now - lastAction).TotalSeconds < RefractorySeconds) return LedAction.None;
            double stable = (now - RawSince).TotalSeconds;
            if (RawState == DisplayState.Off && stable >= OffStableSeconds && AppliedState != DisplayState.Off)
                return LedAction.Sleep;
            if (RawState != DisplayState.Off && stable >= OnStableSeconds && AppliedState != DisplayState.On)
                return LedAction.Restore;
            return LedAction.None;
        }

        public void Commit(LedAction action, DateTime now)
        {
            AppliedState = action == LedAction.Sleep ? DisplayState.Off : DisplayState.On;
            lastAction = now;
        }

        // A manual tray choice becomes the believed display state, so the debounce timer
        // keeps it instead of reverting to a stale raw state.
        public void Manual(DisplayState target, DateTime now)
        {
            AppliedState = target;
            RawState = target;
            RawSince = lastAction = now;
        }
    }

    public static class Log
    {
        const long MaxBytes = 1 * 1024 * 1024; // rotate to .1 when the log exceeds 1 MB
        static readonly object sync = new object();
        static string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rgbrun.log");
        public static void W(string msg)
        {
            lock (sync)
            {
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string bak = file + ".1";
                        File.Delete(bak);
                        File.Move(file, bak);
                    }
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + msg + "\r\n");
                }
                catch { }
            }
        }
    }

    // Shared ConfigManager construction (reflection: non-public ctor of ConfigManager<T>).
    // Used by the daemon (ServiceLed) and by RgbAuto.Tests (SvcMode).
    public static class Cm
    {
        public static object Make(Type cfgType, Castle.Core.Logging.ILoggerFactory f, string path)
        {
            Type openType = cfgType.Assembly.GetType("iGameCenter.ConfigManager.ConfigManager`1");
            if (openType == null)
                throw new InvalidOperationException("Type not found: iGameCenter.ConfigManager.ConfigManager`1 in " + cfgType.Assembly.GetName().Name);
            var gm = openType.MakeGenericType(cfgType);
            var ctor = gm.GetConstructor(
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance,
                null,
                new Type[] { typeof(Castle.Core.Logging.ILoggerFactory), typeof(string) },
                null);
            if (ctor == null)
                throw new InvalidOperationException("Constructor not found: " + gm.FullName + "(ILoggerFactory, string)");
            try
            {
                return ctor.Invoke(new object[] { f, path });
            }
            catch (TargetInvocationException tie)
            {
                Log.W("Cm.Make(" + cfgType.Name + ") inner: " + (tie.InnerException == null ? "?" : tie.InnerException.GetType().Name + " " + tie.InnerException.Message));
                throw;
            }
        }
    }

    // Construction of the iGC.Lite LED service stack, shared by the daemon (ServiceLed)
    // and RgbAuto.Tests (SvcMode). Hardware requires a resident pumper.
    public static class LedStack
    {
        public static iGC.Lite.Service.LED.LEDAPIService Create(out int deviceCount, List<string> idsOut)
        {
            string cfgDir = Path.Combine(Program.LiteDir, "CCData", "Configs");
            var loggerFactory = new Castle.Core.Logging.TraceLoggerFactory(Castle.Core.Logging.LoggerLevel.Error);

            object cmNormal = Cm.Make(typeof(iGameCenter.ConfigManager.NormalConfig), loggerFactory, Path.Combine(cfgDir, "NormalConfig.json"));
            object cmLight = Cm.Make(typeof(iGameCenter.ConfigManager.LiteRGBEffectConfig), loggerFactory, Path.Combine(cfgDir, "LiteRGBEffectConfig.json"));
            object cmOrder = Cm.Make(typeof(iGameCenter.ConfigManager.Configs.LEDOrderConfig), loggerFactory, Path.Combine(cfgDir, "LEDOrderConfig.json"));
            var cmf = new iGameCenter.ConfigManager.ConfigManagerFactory(loggerFactory);

            iGameCenter.Contracts.Hardware.IHardwareMonitor hw = null;
            try
            {
                hw = new iGameCenter.Hardware.HardwareMonitor(new iGameCenter.Hardware.HardwareMonitorConfig());
                Log.W("hw monitor created");
            }
            catch (Exception ex) { Log.W("hw monitor failed, using null: " + ex.Message); }

            var svc = new iGC.Lite.Service.LED.LEDAPIService(
                loggerFactory,
                (iGameCenter.ConfigManager.IConfigManager<iGameCenter.ConfigManager.NormalConfig>)cmNormal,
                (iGameCenter.ConfigManager.IConfigManager<iGameCenter.ConfigManager.LiteRGBEffectConfig>)cmLight,
                (iGameCenter.ConfigManager.IConfigManager<iGameCenter.ConfigManager.Configs.LEDOrderConfig>)cmOrder,
                cmf, hw);
            var r = svc.Init();
            Log.W("svc.Init -> " + r + " (" + (int)r + ")");

            deviceCount = 0;
            var infos = svc.GetDeviceInfos();
            if (infos != null)
            {
                deviceCount = infos.Count;
                foreach (var di in infos)
                {
                    Log.W("  dev type=" + di.DeviceType + " name=" + di.Name + " id=" + di.ID + " idx=" + di.DeviceIndex);
                    if (idsOut != null && !string.IsNullOrEmpty(di.ID)) idsOut.Add(di.ID);
                }
            }
            return svc;
        }

        // lights-out parameter set (Sleep effect, zero brightness)
        public static iGameEasyCalc_LEDParameter SleepParam()
        {
            var p = new iGameEasyCalc_LEDParameter();
            p.LEDType = iGameEasyCalc_LEDType.Sleep;
            p.Brightness = 0;
            return p;
        }

        // default Rainbow parameter set (tests use as-is; LedDriver overlays the Lite config on top)
        public static iGameEasyCalc_LEDParameter RainbowParam()
        {
            var p = new iGameEasyCalc_LEDParameter();
            p.LEDType = iGameEasyCalc_LEDType.Rainbow;
            p.Brightness = 255; p.Speed = 2; p.LEDCount = 100; p.FPS = 30; p.Direction = 0; p.Sensitivity = 10;
            return p;
        }
    }

    // LED control via the iGC.Lite native service stack (hardware requires a resident pumper).
    internal class ServiceLed
    {
        iGC.Lite.Service.LED.LEDAPIService svc;
        readonly List<string> ids = new List<string>();

        public bool Init()
        {
            ids.Clear();
            int deviceCount;
            svc = LedStack.Create(out deviceCount, ids);
            if (deviceCount > 0 && ids.Count == 0)
                Log.W("warning: reported " + deviceCount + " device(s) but none had a non-empty ID");
            return ids.Count > 0;
        }

        public void Restore()
        {
            if (svc == null) return;
            svc.InitLightingEffect();
            Log.W("restored configured effect");
        }

        public void Sleep()
        {
            if (svc == null) return;
            var p = LedStack.SleepParam();
            foreach (var devId in ids)
            {
                var r = svc.SetLightingEffect(devId, p);
                Log.W("SetLightingEffect(Sleep) on " + devId + " -> " + r + " (" + (int)r + ")");
            }
        }
    }

    internal class MainForm : Form
    {
        static readonly DateTime MonoOrigin = DateTime.UtcNow;
        static readonly Stopwatch MonoClock = Stopwatch.StartNew();
        static DateTime MonotonicNow() { return MonoOrigin + MonoClock.Elapsed; }

        IntPtr regHandle;
        ServiceLed drv;
        bool ledInitialized; // true once the LED stack is live (drives the spawn-failure fallback)
        NotifyIcon trayIcon;
        ContextMenuStrip trayMenu;
        Icon iconOn, iconOff; // cached; created once, destroyed on close
        Debounce deb; // debounce/echo-guard decisions; created in OnLoad, unit-tested via selftest
        System.Windows.Forms.Timer tmr;
        int cleanedUp;

        public MainForm()
        {
            ShowInTaskbar = false;
            // This window must never be shown: shown, it is a blank white box in Alt+Tab.
            // Born without WS_VISIBLE (CreateParams below) and SetVisibleCore denies every
            // show, so Load never fires — init here.
            CreateHandle();
            OnLoad(this, EventArgs.Empty);
        }

        // Tray-only app: the form exists only to host the message loop and power notifications.
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style &= ~0x10000000; // WS_VISIBLE
                return cp;
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            base.SetVisibleCore(false);
        }

        public static bool LiteRunning()
        {
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName("iGC.Lite");
                return procs.Length > 0;
            }
            catch { return false; }
            finally
            {
                if (procs != null)
                {
                    for (int i = 0; i < procs.Length; i++)
                    {
                        try { procs[i].Dispose(); } catch { }
                    }
                }
            }
        }

        // shared poll: used by a deferred instance (Main) and by the in-process handoff fallback
        public static void WaitForLiteExit()
        {
            while (LiteRunning()) Thread.Sleep(3000);
        }

        // Hand over to a deferred instance that waits for iGC.Lite to exit, then becomes the daemon,
        // and exit — UNLESS the spawn itself fails before the LED stack is live: then we must not
        // leave zero daemons behind, so we wait in-process (exactly what the deferred instance would
        // have done) and return, letting OnLoad continue. Callers must tolerate both postconditions.
        public void HandoffOrWaitInProcess(int code)
        {
            bool spawned = false;
            for (int attempt = 1; attempt <= 3 && !spawned; attempt++)
            {
                try
                {
                    using (var p = Process.Start(new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        Arguments = "--deferred",
                        WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                        WindowStyle = ProcessWindowStyle.Hidden
                    }))
                    {
                        spawned = true;
                    }
                    Log.W("spawned deferred instance; exiting (" + code + ")");
                }
                catch (Exception ex)
                {
                    Log.W("spawn deferred failed (attempt " + attempt + "/3): " + ex.Message);
                    Thread.Sleep(1000);
                }
            }
            if (!spawned && !ledInitialized)
            {
                Log.W("spawn failed before LED init; waiting in-process for iGC.Lite to exit.");
                WaitForLiteExit();
                Log.W("iGC.Lite closed; resuming in-process.");
                return; // OnLoad continues and initializes normally
            }
            if (!spawned) Log.W("spawn failed with LED stack live; exiting anyway (" + code + "). Relaunch RgbAuto.exe after closing iGC.Lite.");
            // best-effort cleanup; Environment.Exit skips OnFormClosing
            CleanupOnExit();
            Environment.Exit(code);
        }

        // cached icons were created with Icon.FromHandle (we own the handles) — destroy them
        void DisposeIcons()
        {
            foreach (var ic in new Icon[] { iconOn, iconOff })
            {
                if (ic != null)
                {
                    IntPtr h = IntPtr.Zero;
                    try { h = ic.Handle; } catch { }
                    try { ic.Dispose(); } catch { }
                    if (h != IntPtr.Zero) { try { Native.DestroyIcon(h); } catch { } }
                }
            }
            iconOn = iconOff = null;
        }

        void CreateTray()
        {
            iconOn = MakeIcon(true);
            iconOff = MakeIcon(false);
            trayIcon = new NotifyIcon();
            trayIcon.Icon = iconOn;
            trayIcon.Visible = true;
            trayIcon.Text = "RGB \u606f\u5c4f\u5173\u706f\u5b88\u62a4\uff08\u706f\u4eae\uff09"; // 息屏关灯守护（灯亮）
            trayMenu = new ContextMenuStrip();
            // 恢复灯效
            var miRestore = new ToolStripMenuItem("\u6062\u590d\u706f\u6548");
            miRestore.Click += delegate { ManualSet(DisplayState.On); };
            // 立即关灯
            var miOff = new ToolStripMenuItem("\u7acb\u5373\u5173\u706f");
            miOff.Click += delegate { ManualSet(DisplayState.Off); };
            // 退出（停用看门狗后直接退出，灯保持当前状态不变；重新运行 setup_autostart.ps1 或手动启动即恢复）
            var miExit = new ToolStripMenuItem("\u9000\u51fa");
            miExit.Click += delegate
            {
                Log.W("exit requested from tray; disabling watchdog, leaving lights as-is");
                DisableWatchdog();
                // a never-shown form is not in OpenForms, so Application.Exit alone
                // would skip OnFormClosing and leak the tray icon
                CleanupOnExit();
                Application.Exit();
            };
            trayMenu.Items.Add(miRestore);
            trayMenu.Items.Add(miOff);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(miExit);
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.BalloonTipTitle = "RGB Auto";
            trayIcon.BalloonTipText = "\u5b88\u62a4\u5df2\u542f\u52a8\uff0c\u53f3\u952e\u6258\u76d8\u56fe\u6807\u53ef\u64cd\u4f5c"; // 守护已启动，右键托盘图标可操作
            trayIcon.ShowBalloonTip(3000);
        }

        // Tray exit must not be resurrected: disable the watchdog task (fails open - we still exit).
        // Only the tray path does this; yield/crash exits keep the watchdog alive on purpose.
        static void DisableWatchdog()
        {
            const string task = "RGB Auto Off Watchdog";
            try
            {
                using (var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = "/Change /TN \"" + task + "\" /Disable",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }))
                {
                    if (p == null) { Log.W("disable watchdog: schtasks did not start"); return; }
                    if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } Log.W("disable watchdog: schtasks timed out"); return; }
                    Log.W("disable watchdog: schtasks exit " + p.ExitCode + (p.ExitCode == 0 ? "" : " (watchdog will still relaunch the daemon)"));
                }
            }
            catch (Exception ex) { Log.W("disable watchdog failed: " + ex.Message); }
        }

        void ManualSet(DisplayState target)
        {
            if (drv == null) return;
            try
            {
                if (target == DisplayState.On) { drv.Restore(); Log.W("manual restore"); }
                else { drv.Sleep(); Log.W("manual lights off"); }
                deb.Manual(target, MonotonicNow());
                SetTrayIcon();
            }
            catch (Exception ex) { Log.W("manual: " + ex.Message); }
        }

        void SetTrayIcon()
        {
            if (trayIcon == null || iconOn == null || iconOff == null) return;
            try
            {
                bool isOn = deb.AppliedState == DisplayState.On;
                trayIcon.Icon = isOn ? iconOn : iconOff;
                trayIcon.Text = isOn
                    ? "RGB \u606f\u5c4f\u5173\u706f\u5b88\u62a4\uff08\u706f\u4eae\uff09"  // 息屏关灯守护（灯亮）
                    : "RGB \u606f\u5c4f\u5173\u706f\u5b88\u62a4\uff08\u706f\u706d\uff09"; // 息屏关灯守护（灯灭）
            }
            catch { }
        }

        static Icon MakeIcon(bool on)
        {
            using (var bmp = new Bitmap(16, 16))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(on ? Color.Goldenrod : Color.DimGray))
                    g.FillEllipse(brush, 2, 2, 12, 12);
                using (var pen = new Pen(Color.FromArgb(60, 60, 60), 1))
                    g.DrawEllipse(pen, 2, 2, 12, 12);
                return Icon.FromHandle(bmp.GetHicon()); // caller must DestroyIcon the handle
            }
        }

        void OnLoad(object s, EventArgs e)
        {
            if (LiteRunning())
            {
                Log.W("iGC.Lite is running at daemon start; deferring.");
                HandoffOrWaitInProcess(Program.ExitYieldAtStart);
            }
            drv = new ServiceLed();
            // init watchdog: native Init can block if another app holds the hardware
            bool ok = false;
            Thread t = new Thread(delegate()
            {
                try { ok = drv.Init(); }
                catch (Exception ex) { ok = false; Log.W("init thread: " + ex.GetType().Name + ": " + ex.Message); }
            });
            t.IsBackground = true;
            t.Start();
            if (!t.Join(40000))
            {
                Log.W("init blocked >40s; another program may hold LED hardware (iGC.Lite?). exiting.");
                Environment.Exit(Program.ExitInitBlocked);
            }
            if (!ok)
            {
                Log.W("no LED device found; exiting.");
                Environment.Exit(Program.ExitNoDevice);
            }
            ledInitialized = true;
            deb = new Debounce(MonotonicNow());
            Guid g = Native.GUID_CONSOLE_DISPLAY_STATE;
            regHandle = Native.RegisterPowerSettingNotification(Handle, ref g, Native.DEVICE_NOTIFY_WINDOW_HANDLE);
            Log.W("registered display-state notify, handle=" + regHandle);
            // initial state: display is on -> apply configured effect
            try { drv.Restore(); }
            catch (Exception ex) { Log.W("initial restore failed: " + ex.Message); }

            // debounce timer: apply LED state only when display state is stable
            tmr = new System.Windows.Forms.Timer();
            tmr.Interval = 500;
            tmr.Tick += delegate
            {
                try
                {
                    var now = MonotonicNow();
                    var action = deb.Tick(now);
                    if (action == LedAction.None) return;
                    try
                    {
                        if (action == LedAction.Sleep) drv.Sleep(); else drv.Restore();
                    }
                    catch (Exception ex) { Log.W("tick write failed, will retry next tick: " + ex.Message); return; }
                    deb.Commit(action, now);
                    double stable = (now - deb.RawSince).TotalSeconds;
                    Log.W("stable " + deb.RawState + " for " + stable.ToString("0.0") + "s -> " + (action == LedAction.Sleep ? "lights off" : "lights restored"));
                    SetTrayIcon();
                }
                catch (Exception ex) { Log.W("tick: " + ex.Message); }
            };
            tmr.Start();
            CreateTray();

            // if user starts iGC.Lite, yield and exit to avoid fighting over hardware;
            // a deferred instance waits for iGC.Lite to close and then resumes control
            var watcher = new Thread(delegate()
            {
                while (true)
                {
                    Thread.Sleep(10000);
                    if (LiteRunning())
                    {
                        Log.W("iGC.Lite started; daemon yielding.");
                        HandoffOrWaitInProcess(Program.ExitYieldWhileRunning);
                    }
                }
            });
            watcher.IsBackground = true;
            watcher.Start();
        }

        protected override void WndProc(ref Message m)
        {
            DisplayState state;
            if (Native.TryDecodeDisplayState(ref m, out state))
            {
                Log.W("display state -> " + state);
                if (deb.OnEvent(state, MonotonicNow()) == EventResult.Swallowed)
                    Log.W("ignored (probable echo of Sleep write)");
            }
            base.WndProc(ref m);
        }

        void CleanupOnExit()
        {
            if (Interlocked.Exchange(ref cleanedUp, 1) != 0) return;
            if (tmr != null) { try { tmr.Stop(); tmr.Dispose(); } catch { } tmr = null; }
            if (regHandle != IntPtr.Zero) { try { Native.UnregisterPowerSettingNotification(regHandle); } catch { } regHandle = IntPtr.Zero; }
            if (trayIcon != null) { try { trayIcon.Visible = false; trayIcon.Dispose(); } catch { } trayIcon = null; }
            if (trayMenu != null) { try { trayMenu.Dispose(); } catch { } trayMenu = null; }
            DisposeIcons();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            CleanupOnExit();
            base.OnFormClosing(e);
        }
    }

    public class Program
    {
        const string DefaultLiteDir = @"C:\Program Files\iGC.Lite";
        public static readonly string LiteDir = ResolveLiteDir();
        const string MutexName = @"Local\RgbAutoDaemon.SingleInstance";

        // process exit codes (visible to Task Scheduler and in logs)
        public const int ExitOk = 0;
        public const int ExitLiteNotFound = 2;     // iGC.Lite install directory / contracts DLL not found
        public const int ExitInitBlocked = 3;      // native Init blocked >40s, another app holds the hardware
        public const int ExitNoDevice = 4;         // no LED device enumerated
        public const int ExitYieldAtStart = 5;     // iGC.Lite running when the daemon started
        public const int ExitYieldWhileRunning = 6; // iGC.Lite started while the daemon was running

        static bool IsValidLiteDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            try { return File.Exists(Path.Combine(dir, "iGameAPI.Contracts.dll")); }
            catch { return false; }
        }

        static string ProbeUninstallRegistry(RegistryView view)
        {
            const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var uninstall = baseKey.OpenSubKey(uninstallPath))
                {
                    if (uninstall == null) return null;
                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        using (var sub = uninstall.OpenSubKey(name))
                        {
                            if (sub == null) continue;
                            var display = sub.GetValue("DisplayName") as string;
                            if (display == null || display.IndexOf("iGC.Lite", StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            var loc = sub.GetValue("InstallLocation") as string;
                            if (loc == null) continue;
                            loc = loc.Trim().Trim('"');
                            if (IsValidLiteDir(loc)) return loc;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        // Locate iGC.Lite: RGB_AUTO_LITE_DIR -> default path -> HKLM Uninstall (64/32-bit) -> default path.
        public static string ResolveLiteDir()
        {
            string envDir = Environment.GetEnvironmentVariable("RGB_AUTO_LITE_DIR");
            if (envDir != null)
            {
                envDir = envDir.Trim().Trim('"');
                if (IsValidLiteDir(envDir)) return envDir;
            }
            if (IsValidLiteDir(DefaultLiteDir)) return DefaultLiteDir;

            string fromReg = ProbeUninstallRegistry(RegistryView.Registry64);
            if (fromReg != null) return fromReg;
            fromReg = ProbeUninstallRegistry(RegistryView.Registry32);
            if (fromReg != null) return fromReg;

            return DefaultLiteDir;
        }

        // Resolve and load the vendor assemblies under LiteDir and make its native iGameAPI
        // folder reachable. Shared by the daemon and RgbAuto.Tests.
        public static bool Bootstrap()
        {
            string contracts = Path.Combine(LiteDir, "iGameAPI.Contracts.dll");
            if (!File.Exists(contracts))
            {
                Log.W("iGC.Lite not found at " + LiteDir + " (missing iGameAPI.Contracts.dll)");
                return false;
            }
            AppDomain.CurrentDomain.AssemblyResolve += (sender, a) =>
            {
                string p = Path.Combine(LiteDir, new AssemblyName(a.Name).Name + ".dll");
                return File.Exists(p) ? Assembly.LoadFrom(p) : null;
            };
            Assembly.LoadFrom(contracts);

            Directory.SetCurrentDirectory(LiteDir);
            string pathEnv = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", Path.Combine(LiteDir, "iGameAPI") + ";" + pathEnv);
            return true;
        }

        static void LogException(string source, Exception ex)
        {
            if (ex == null) { Log.W(source + ": (null exception)"); return; }
            Log.W(source + ": " + ex.GetType().Name + ": " + ex.Message + "\r\n" + ex.StackTrace);
        }

        [STAThread]
        static int Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                LogException("unhandled exception", e.ExceptionObject as Exception);
            };
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                LogException("ui thread exception", e.Exception);
            };

            bool deferred = args.Length > 0 && args[0] == "--deferred";
            // Single instance (daemon or deferred) per session; exit 0 on duplicates so
            // Task Scheduler never treats it as failure. A deferred instance is spawned just
            // before the old daemon exits, so it retries briefly to cover that handoff race.
            using (var single = new Mutex(false, MutexName))
            {
                bool owns = false;
                try
                {
                    int attempts = deferred ? 30 : 1;
                    for (int i = 0; i < attempts && !owns; i++)
                    {
                        try { owns = single.WaitOne(0); }
                        catch (AbandonedMutexException) { owns = true; } // previous holder died; we now own it
                        if (!owns && i + 1 < attempts) Thread.Sleep(500);
                    }
                    if (!owns)
                    {
                        Log.W("another instance is already active; exiting.");
                        return ExitOk;
                    }
                    if (deferred)
                    {
                        Log.W("=== deferred start: waiting for iGC.Lite to exit ===");
                        MainForm.WaitForLiteExit();
                        Log.W("=== iGC.Lite closed; daemon resuming ===");
                    }
                    if (!Bootstrap())
                        return ExitLiteNotFound;

                    Log.W("=== daemon start (lite=" + LiteDir + ") ===");
                    Application.Run(new MainForm());
                    return ExitOk;
                }
                finally
                {
                    if (owns) { try { single.ReleaseMutex(); } catch { } }
                }
            }
        }
    }
}
