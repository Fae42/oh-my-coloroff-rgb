// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Rights-Reserved: TDM reserved under EU 2019/790 Art. 4(3), subject to LICENSE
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
using System.Security;
using System.Security.Principal;
using System.Text;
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
        public const int PBT_APMSUSPEND = 0x0004;
        public const int PBT_APMRESUMESUSPEND = 0x0007;
        public const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        public const int PBT_POWERSETTINGCHANGE = 0x8013;
        public const int WM_WTSSESSION_CHANGE = 0x02B1;
        public const int WTS_SESSION_LOCK = 0x7;
        public const int WTS_SESSION_UNLOCK = 0x8;
        public const int NOTIFY_FOR_THIS_SESSION = 0;
        public const int DEVICE_NOTIFY_WINDOW_HANDLE = 0;
        public static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        public static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        public static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

        [DllImport("kernel32.dll")]
        public static extern bool AttachConsole(int dwProcessId);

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

        DisplayState displayState = DisplayState.On;
        bool locked;
        bool suspended;

        public DisplayState RawState { get; private set; }      // last accepted effective target state
        public DisplayState AppliedState { get; private set; }  // state last pushed to the LEDs
        public DateTime RawSince { get; private set; }          // since when RawState has held
        public bool IsLocked { get { return locked; } }
        public bool IsSuspended { get { return suspended; } }
        DateTime lastAction;                                    // last committed LED write

        public Debounce(DateTime now)
        {
            RawState = AppliedState = DisplayState.On;
            RawSince = lastAction = now;
        }

        DisplayState EffectiveState()
        {
            if (suspended || locked || displayState == DisplayState.Off)
                return DisplayState.Off;
            return displayState;
        }

        EventResult ApplyEffective(DateTime now)
        {
            DisplayState effective = EffectiveState();
            if (effective == RawState) return EventResult.NoChange;
            RawState = effective;
            RawSince = now;
            return EventResult.Accepted;
        }

        public EventResult OnEvent(DisplayState state, DateTime now)
        {
            double sinceAction = (now - lastAction).TotalSeconds;
            if (state != RawState && sinceAction < RefractorySeconds && state != DisplayState.Off && AppliedState == DisplayState.Off)
                return EventResult.Swallowed; // probable echo of the Sleep write
            displayState = state;
            return ApplyEffective(now);
        }

        // Real user lock/unlock transitions are not LED-write echoes, so they bypass the echo guard.
        public EventResult OnLockChanged(bool isLocked, DateTime now)
        {
            if (locked == isLocked) return EventResult.NoChange;
            locked = isLocked;
            return ApplyEffective(now);
        }

        // Suspend writes Sleep immediately before entering S3/modern standby.
        // Keep displayState Off so an unattended automatic wake stays dark.
        public void OnSuspend(DateTime now)
        {
            suspended = true;
            displayState = DisplayState.Off;
            RawState = DisplayState.Off;
            AppliedState = DisplayState.Off;
            RawSince = lastAction = now;
        }

        // Automatic wakes (maintenance) keep the lights off; interactive wakes restore
        // displayState to On, while a locked session still keeps EffectiveState() Off.
        public EventResult OnResume(bool interactive, DateTime now)
        {
            suspended = false;
            if (interactive)
                displayState = DisplayState.On;
            return ApplyEffective(now);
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

        // A manual tray choice becomes the believed state, so the debounce timer
        // keeps it instead of reverting to a stale raw/lock/suspend state.
        public void Manual(DisplayState target, DateTime now)
        {
            displayState = target;
            locked = false;
            suspended = false;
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

    // Minimal backend seam decoupling the daemon lifecycle from a specific LED stack.
    internal interface ILedBackend
    {
        bool Init();
        void Restore();
        void Sleep();
    }

    // LED control via the iGC.Lite native service stack (hardware requires a resident pumper).
    internal class ServiceLed : ILedBackend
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

    // Self-contained Task Scheduler management via schtasks.exe + XML (no PowerShell, no VBScript).
    public static class TaskScheduler
    {
        public const string LogonTaskName = "RGB Auto Off";
        public const string WatchdogTaskName = "RGB Auto Off Watchdog";

        static string Esc(string value)
        {
            return SecurityElement.Escape(value ?? string.Empty);
        }

        // No <RestartOnFailure>: yield exits (5/6) are non-zero and must not fight iGC.Lite.
        public static string BuildLogonTaskXml(string exePath, string workDir, string userId)
        {
            string u = Esc(userId);
            string exe = Esc(exePath);
            string dir = Esc(workDir);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo>\r\n" +
                "    <Description>Turn off RGB fan lights when display sleeps, locks, or system suspends; restore on wake</Description>\r\n" +
                "  </RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                "      <UserId>" + u + "</UserId>\r\n" +
                "    </LogonTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                "      <UserId>" + u + "</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>LeastPrivilege</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                "      <Command>" + exe + "</Command>\r\n" +
                "      <WorkingDirectory>" + dir + "</WorkingDirectory>\r\n" +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";
        }

        // Calls RgbAuto.exe --watchdog directly (GUI subsystem winexe = zero console flash, no VBScript).
        public static string BuildWatchdogTaskXml(string exePath, string workDir, string userId, DateTime startAt)
        {
            string u = Esc(userId);
            string exe = Esc(exePath);
            string dir = Esc(workDir);
            string start = startAt.ToString("yyyy-MM-ddTHH:mm:ss");
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo>\r\n" +
                "    <Description>Relaunch RGB Auto Off daemon every 5 min if not running</Description>\r\n" +
                "  </RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <TimeTrigger>\r\n" +
                "      <Repetition>\r\n" +
                "        <Interval>PT5M</Interval>\r\n" +
                "        <StopAtDurationEnd>false</StopAtDurationEnd>\r\n" +
                "      </Repetition>\r\n" +
                "      <StartBoundary>" + start + "</StartBoundary>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                "    </TimeTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                "      <UserId>" + u + "</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>LeastPrivilege</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                "      <Command>" + exe + "</Command>\r\n" +
                "      <Arguments>--watchdog</Arguments>\r\n" +
                "      <WorkingDirectory>" + dir + "</WorkingDirectory>\r\n" +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";
        }

        static int RunSchtasks(string arguments, out string output)
        {
            output = string.Empty;
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = arguments,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) lock (stdout) { stdout.AppendLine(e.Data); }
                    };
                    p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) lock (stderr) { stderr.AppendLine(e.Data); }
                    };
                    if (!p.Start()) { output = "schtasks did not start"; return -1; }
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(10000))
                    {
                        try { p.Kill(); } catch { }
                        output = "schtasks timed out";
                        return -1;
                    }
                    p.WaitForExit(); // flush async output buffers
                    string errText;
                    string outText;
                    lock (stderr) { errText = stderr.ToString().Trim(); }
                    lock (stdout) { outText = stdout.ToString().Trim(); }
                    output = !string.IsNullOrEmpty(errText) ? errText : outText;
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }

        static bool TaskExists(string taskName)
        {
            string output;
            return RunSchtasks("/Query /TN \"" + taskName + "\"", out output) == 0;
        }

        public static bool IsAutostartEnabled()
        {
            return TaskExists(LogonTaskName);
        }

        public static bool InstallTasks(string exePath, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                error = "Executable not found: " + exePath;
                return false;
            }
            string workDir = Path.GetDirectoryName(exePath);
            string userId;
            try { userId = WindowsIdentity.GetCurrent().Name; }
            catch { userId = Environment.UserName; }

            string stamp = Guid.NewGuid().ToString("N");
            string logonXmlPath = Path.Combine(Path.GetTempPath(), "rgbauto-logon-" + stamp + ".xml");
            string watchdogXmlPath = Path.Combine(Path.GetTempPath(), "rgbauto-watchdog-" + stamp + ".xml");
            try
            {
                File.WriteAllText(logonXmlPath, BuildLogonTaskXml(exePath, workDir, userId), Encoding.Unicode);
                File.WriteAllText(watchdogXmlPath, BuildWatchdogTaskXml(exePath, workDir, userId, DateTime.Now.AddMinutes(1)), Encoding.Unicode);

                string output;
                int rc = RunSchtasks("/Create /TN \"" + LogonTaskName + "\" /XML \"" + logonXmlPath + "\" /F", out output);
                if (rc != 0)
                {
                    error = "Failed to register logon task (exit " + rc + "): " + output;
                    return false;
                }
                rc = RunSchtasks("/Create /TN \"" + WatchdogTaskName + "\" /XML \"" + watchdogXmlPath + "\" /F", out output);
                if (rc != 0)
                {
                    error = "Failed to register watchdog task (exit " + rc + "): " + output;
                    return false;
                }
                // Tray exit disables the watchdog; re-installing must bring it back.
                rc = RunSchtasks("/Change /TN \"" + WatchdogTaskName + "\" /Enable", out output);
                if (rc != 0)
                {
                    error = "Failed to enable watchdog task (exit " + rc + "): " + output;
                    return false;
                }
                Log.W("tasks installed for " + exePath);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { if (File.Exists(logonXmlPath)) File.Delete(logonXmlPath); } catch { }
                try { if (File.Exists(watchdogXmlPath)) File.Delete(watchdogXmlPath); } catch { }
            }
        }

        public static bool UninstallTasks(out string error)
        {
            error = null;
            foreach (string taskName in new string[] { LogonTaskName, WatchdogTaskName })
            {
                if (!TaskExists(taskName)) continue;
                string output;
                int rc = RunSchtasks("/Delete /TN \"" + taskName + "\" /F", out output);
                if (rc != 0)
                {
                    error = "Failed to remove task '" + taskName + "' (exit " + rc + "): " + output;
                    return false;
                }
            }
            Log.W("tasks removed");
            return true;
        }

        // Tray exit must not be resurrected: disable the watchdog task (fails open - we still exit).
        // Only the tray path does this; yield/crash exits keep the watchdog alive on purpose.
        public static void DisableWatchdog()
        {
            string output;
            int rc = RunSchtasks("/Change /TN \"" + WatchdogTaskName + "\" /Disable", out output);
            if (rc == 0)
                Log.W("disable watchdog: ok");
            else
                Log.W("disable watchdog: exit " + rc + (string.IsNullOrEmpty(output) ? "" : " (" + output + ")"));
        }
    }

    internal class MainForm : Form
    {
        static readonly DateTime MonoOrigin = DateTime.UtcNow;
        static readonly Stopwatch MonoClock = Stopwatch.StartNew();
        static DateTime MonotonicNow() { return MonoOrigin + MonoClock.Elapsed; }

        IntPtr regHandle;
        bool wtsRegistered;
        ILedBackend drv;
        bool ledInitialized; // true once the LED stack is live (drives the spawn-failure fallback)
        NotifyIcon trayIcon;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem miAutostart;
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
            // 开机自启
            miAutostart = new ToolStripMenuItem("\u5f00\u673a\u81ea\u542f");
            miAutostart.Click += delegate { ToggleAutostart(); };
            // 退出（停用看门狗后直接退出，灯保持当前状态不变；重新运行 install.cmd 或开启自启即恢复）
            var miExit = new ToolStripMenuItem("\u9000\u51fa");
            miExit.Click += delegate
            {
                Log.W("exit requested from tray; disabling watchdog, leaving lights as-is");
                TaskScheduler.DisableWatchdog();
                // a never-shown form is not in OpenForms, so Application.Exit alone
                // would skip OnFormClosing and leak the tray icon
                CleanupOnExit();
                Application.Exit();
            };
            trayMenu.Opening += delegate
            {
                try { miAutostart.Checked = TaskScheduler.IsAutostartEnabled(); }
                catch { }
            };
            trayMenu.Items.Add(miRestore);
            trayMenu.Items.Add(miOff);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(miAutostart);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(miExit);
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.BalloonTipTitle = "RGB Auto";
            trayIcon.BalloonTipText = "\u5b88\u62a4\u5df2\u542f\u52a8\uff0c\u53f3\u952e\u6258\u76d8\u56fe\u6807\u53ef\u64cd\u4f5c"; // 守护已启动，右键托盘图标可操作
            trayIcon.ShowBalloonTip(3000);
        }

        void ToggleAutostart()
        {
            string err;
            bool enabled = TaskScheduler.IsAutostartEnabled();
            bool ok = enabled
                ? TaskScheduler.UninstallTasks(out err)
                : TaskScheduler.InstallTasks(Application.ExecutablePath, out err);
            if (ok)
            {
                miAutostart.Checked = !enabled;
                string tip = !enabled
                    ? "\u5df2\u5f00\u542f\u5f00\u673a\u81ea\u542f\u4e0e\u5b88\u62a4"  // 已开启开机自启与守护
                    : "\u5df2\u5173\u95ed\u5f00\u673a\u81ea\u542f\u4e0e\u5b88\u62a4"; // 已关闭开机自启与守护
                try { trayIcon.ShowBalloonTip(2500, "RGB Auto", tip, ToolTipIcon.Info); } catch { }
            }
            else
            {
                Log.W("toggle autostart failed: " + err);
                try { trayIcon.ShowBalloonTip(3500, "RGB Auto", "\u64cd\u4f5c\u5931\u8d25\uff1a" + err, ToolTipIcon.Warning); } catch { }
            }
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
            try { wtsRegistered = Native.WTSRegisterSessionNotification(Handle, Native.NOTIFY_FOR_THIS_SESSION); }
            catch (Exception ex) { wtsRegistered = false; Log.W("session-lock notify failed: " + ex.Message); }
            Log.W("registered session-lock notify, ok=" + wtsRegistered);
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
                if (deb != null && deb.OnEvent(state, MonotonicNow()) == EventResult.Swallowed)
                    Log.W("ignored (probable echo of Sleep write)");
            }
            else if (m.Msg == Native.WM_WTSSESSION_CHANGE && deb != null)
            {
                int ev = m.WParam.ToInt32();
                if (ev == Native.WTS_SESSION_LOCK)
                {
                    Log.W("session -> Locked");
                    deb.OnLockChanged(true, MonotonicNow());
                }
                else if (ev == Native.WTS_SESSION_UNLOCK)
                {
                    Log.W("session -> Unlocked");
                    deb.OnLockChanged(false, MonotonicNow());
                }
            }
            else if (m.Msg == Native.WM_POWERBROADCAST && deb != null)
            {
                int wp = m.WParam.ToInt32();
                if (wp == Native.PBT_APMSUSPEND)
                {
                    if (drv != null && deb.AppliedState != DisplayState.Off)
                    {
                        try { drv.Sleep(); }
                        catch (Exception ex) { Log.W("suspend sleep failed: " + ex.Message); }
                    }
                    deb.OnSuspend(MonotonicNow());
                    SetTrayIcon();
                    Log.W("system suspending -> lights off");
                }
                else if (wp == Native.PBT_APMRESUMEAUTOMATIC)
                {
                    Log.W("system resumed (automatic)");
                    deb.OnResume(false, MonotonicNow());
                }
                else if (wp == Native.PBT_APMRESUMESUSPEND)
                {
                    Log.W("system resumed (interactive)");
                    deb.OnResume(true, MonotonicNow());
                }
            }
            base.WndProc(ref m);
        }

        void CleanupOnExit()
        {
            if (Interlocked.Exchange(ref cleanedUp, 1) != 0) return;
            if (tmr != null) { try { tmr.Stop(); tmr.Dispose(); } catch { } tmr = null; }
            if (wtsRegistered) { try { Native.WTSUnRegisterSessionNotification(Handle); } catch { } wtsRegistered = false; }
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

        static int RunWatchdog()
        {
            bool acquired = false;
            using (var single = new Mutex(false, MutexName))
            {
                try { acquired = single.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) return ExitOk; // daemon or deferred instance is already active
                try { single.ReleaseMutex(); } catch { }
            }
            try
            {
                using (var p = Process.Start(new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    WindowStyle = ProcessWindowStyle.Hidden
                })) { }
                Log.W("watchdog: no RgbAuto instance, relaunched");
                return ExitOk;
            }
            catch (Exception ex)
            {
                Log.W("watchdog relaunch failed: " + ex.Message);
                return 1;
            }
        }

        static int RunInstall()
        {
            Native.AttachConsole(-1);
            if (!IsValidLiteDir(LiteDir))
                Console.WriteLine("WARNING: iGC.Lite was not detected at " + LiteDir + ". Install iGC.Lite before running RGB Auto Off (or set RGB_AUTO_LITE_DIR).");
            string err;
            if (!TaskScheduler.InstallTasks(Application.ExecutablePath, out err))
            {
                Console.WriteLine("RGB Auto Off install failed: " + err);
                Console.Out.Flush();
                return 1;
            }
            Console.WriteLine("RGB Auto Off autostart and watchdog tasks installed.");
            Console.Out.Flush();
            return ExitOk;
        }

        static int RunUninstall()
        {
            Native.AttachConsole(-1);
            string err;
            if (!TaskScheduler.UninstallTasks(out err))
            {
                Console.WriteLine("RGB Auto Off uninstall failed: " + err);
                Console.Out.Flush();
                return 1;
            }
            int selfPid = Process.GetCurrentProcess().Id;
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Application.ExecutablePath));
                for (int i = 0; i < procs.Length; i++)
                {
                    if (procs[i].Id == selfPid) continue;
                    try { procs[i].Kill(); } catch { }
                }
            }
            catch { }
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
            Console.WriteLine("RGB Auto Off stopped and removed (daemon, watchdog, autostart).");
            Console.Out.Flush();
            return ExitOk;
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

            if (args.Length > 0)
            {
                if (args[0] == "--watchdog") return RunWatchdog();
                if (args[0] == "--install") return RunInstall();
                if (args[0] == "--uninstall") return RunUninstall();
            }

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
