using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TuneUp
{
    public enum SettingKind { Toggle, Choice, Slider }

    /// <summary>
    /// A setting on one of the tabs. Read() asks the device what it is now;
    /// Write() changes it through the Journal (so Undo all can reverse it) and,
    /// for registry settings, into TuneUp.reg so a cold boot keeps it.
    /// </summary>
    public abstract class Setting
    {
        public string Id, Tab, Title, Help;
        public SettingKind Kind;
        public string[] Labels;     // Choice: one per value; Slider: [low end, high end]
        public int[] Values;        // Choice: the values; Toggle: {off, on}; Slider: {min, max}
        public int Stock;           // the device's out-of-the-box value
        public bool NeedsReset;
        public bool ReapplyAtBoot = true;

        public abstract int Read();
        public abstract void Write(Journal j, int value);

        public string Describe(int value)
        {
            if (Kind == SettingKind.Toggle) return value != 0 ? "on" : "off";
            if (Kind == SettingKind.Slider) return value.ToString();
            for (int i = 0; i < Values.Length; i++) if (Values[i] == value) return Labels[i];
            return value.ToString();
        }
    }

    // ---------- kinds of setting ----------

    /// <summary>A DWORD registry value; optionally signals a named event so the change takes effect now.</summary>
    public class RegSetting : Setting
    {
        public string Key, Name, Event;
        public override int Read()
        {
            return Settings.ReadDword(Key, Name, Stock);
        }
        public override void Write(Journal j, int value)
        {
            j.SetDword(Key, Name, value, true);
            if (Event != null) Settings.Signal(Event);
        }
    }

    /// <summary>The CPU driver's two load thresholds, as one choice.</summary>
    public class CpuSetting : Setting
    {
        const string Key = @"HKLM\Drivers\BuiltIn\CPU";
        static readonly int[] High = { 60, 80, 95 }, Low = { 20, 30, 50 };
        public override int Read()
        {
            int hi = Settings.ReadDword(Key, "HighCpuThreshold", 80), lo = Settings.ReadDword(Key, "LowCpuThreshold", 30);
            for (int i = 0; i < High.Length; i++) if (High[i] == hi && Low[i] == lo) return i;
            return -1;      // something else: shown as "custom"
        }
        public override void Write(Journal j, int value)
        {
            j.SetDword(Key, "HighCpuThreshold", High[value], true);
            j.SetDword(Key, "LowCpuThreshold", Low[value], true);
        }
    }

    /// <summary>A program in \Windows\StartUp, switched off by moving its shortcut to the backup folder.</summary>
    public class StartupSetting : Setting
    {
        public string Link;
        public override int Read() { return File.Exists(Link) && !Journal.IsShadow(Link) ? 1 : 0; }
        public override void Write(Journal j, int value)
        {
            if (value == 0) j.HideFile(Link); else j.Unhide(Link);
        }
    }

    /// <summary>The Bluetooth radio, switched the way Wireless Manager does it.</summary>
    public class BluetoothSetting : Setting
    {
        public override int Read() { return Bluetooth.GetMode() != 0 ? 1 : 0; }
        public override void Write(Journal j, int value) { j.SetBluetooth(value); }
    }

    /// <summary>CeTls installed (a RAM schannel.dll in \Windows) or not; CeTls.exe does the work.</summary>
    public class CeTlsSetting : Setting
    {
        const string Exe = @"\Application\CeTls\CeTls.exe";
        const string Dll = @"\Windows\schannel.dll";

        [DllImport("coredll.dll", EntryPoint = "GetFileAttributesW")]
        static extern uint GetFileAttributesW(string path);
        [DllImport("coredll.dll", EntryPoint = "GetFileAttributes")]
        static extern uint GetFileAttributesPlain(string path);

        static uint GetFileAttributes(string path)
        {
            try { return GetFileAttributesW(path); }
            catch (MissingMethodException) { return GetFileAttributesPlain(path); }
        }

        public override int Read()
        {
            uint a = GetFileAttributes(Dll);
            if (a == 0xFFFFFFFF) return 0;
            return (a & 0x40) != 0 ? 0 : 1;          // FILE_ATTRIBUTE_INROM: the original
        }

        public override void Write(Journal j, int value)
        {
            if (!File.Exists(Exe)) { j.Problems.Add("CeTls isn't installed from App Store (no " + Exe + ")"); return; }
            if (value == 1)
                j.Run(Exe, "/install /quiet", Exe, "/uninstall /quiet",
                      "Turned CeTls on (needs CeTls 1.2.2 or newer; takes effect after a soft reset)");
            else
                j.Run(Exe, "/uninstall /quiet", Exe, "/install /quiet", "Turned CeTls off (takes effect after a soft reset)");
        }
    }

    /// <summary>CeTls writes a line per connection while its Log value is set.</summary>
    public class CeTlsLogSetting : Setting
    {
        const string Key = @"HKLM\Software\CeTls";
        public override int Read()
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"Software\CeTls"))
                return k != null && k.GetValue("Log") != null ? 1 : 0;
        }
        public override void Write(Journal j, int value)
        {
            if (value == 0) j.DeleteValue(Key, "Log");
            else j.SetString(Key, "Log", @"\Application\CeTls\CeTls.log");
        }
    }

    // ---------- the list ----------

    public static class Settings
    {
        public const string File_ = Tweaks.DataDir + @"\settings.txt";   // id=value the user chose
        const string StartUp = @"\Windows\StartUp";

        public static List<Setting> All()
        {
            List<Setting> s = new List<Setting>();

            // Performance
            CpuSetting cpu = new CpuSetting();
            Set(cpu, "cpu", "Performance", "CPU speed",
                "How eagerly the CPU speeds up. Battery saver keeps it at slower speeds until it's " +
                "really busy (lookups may be a little slower); Fast speeds up sooner.",
                SettingKind.Choice, new string[] { "Fast", "Standard", "Battery saver" }, new int[] { 0, 1, 2 }, 1, true);
            s.Add(cpu);

            s.Add(Reg("brightness", "Performance", "Screen brightness",
                "0 is the dimmest, 4 the brightest (the screen is never fully off). The screen is the " +
                "biggest power draw, so each step down helps.",
                SettingKind.Slider, new string[] { "dim", "bright" }, new int[] { 0, 4 }, 4, false,
                @"HKCU\ControlPanel\BackLight", "Brightness", "BackLightChangeEvent"));

            s.Add(Reg("screenoff", "Performance", "Screen off on battery after",
                "How long the screen stays lit on battery with nothing pressed. Pulling the scan trigger " +
                "or pressing a key turns it back on.",
                SettingKind.Choice, new string[] { "15 seconds", "30 seconds", "1 minute", "2 minutes", "5 minutes" },
                new int[] { 15, 30, 60, 120, 300 }, 60, false,
                @"HKCU\ControlPanel\BackLight", "BatteryTimeout", "BackLightChangeEvent"));

            s.Add(Reg("sleep", "Performance", "Sleep on battery after",
                "This device is set to never sleep on battery, so it stays fully on in your pocket. " +
                "Book Scout and File Server keep it awake while they're open. Press power to wake it.",
                SettingKind.Choice, new string[] { "Never", "1 minute", "2 minutes", "3 minutes", "5 minutes", "10 minutes" },
                new int[] { 0, 60, 120, 180, 300, 600 }, 0, false,
                @"HKLM\System\CurrentControlSet\Control\Power\Timeouts", "BattSuspendTimeout",
                "PowerManager/ReloadActivityTimeouts"));

            // Startup
            s.Add(Startup("datawedge", "DataWedge",
                "Types scans into whatever app is open. Book Scout reads the scanner itself, so it's only " +
                "needed for scanning into other apps (like Internet Explorer).", "DataWedge.lnk"));
            BluetoothSetting bt = new BluetoothSetting();
            Set(bt, "bluetooth", "Startup", "Bluetooth",
                "The Bluetooth radio, switched the same way as Wireless Manager; the device remembers it " +
                "across resets. Turn off unless you use a Bluetooth printer, keyboard or scanner.",
                SettingKind.Toggle, null, new int[] { 0, 1 }, 1, false);
            s.Add(bt);
            s.Add(Startup("outlook", "Pocket Outlook",
                "Email and calendar sync. Not needed unless you use email or calendar on the device.", "poutlook.lnk"));

            CeTlsSetting cetls = new CeTlsSetting();
            Set(cetls, "cetls", "Startup", "CeTls (modern HTTPS)",
                "CeTls replaces the device's TLS library so Internet Explorer and apps can reach current " +
                "HTTPS sites. Off puts the original back. Either way takes effect after a soft reset.",
                SettingKind.Toggle, null, new int[] { 0, 1 }, 0, true);
            cetls.ReapplyAtBoot = false;      // it persists itself
            s.Add(cetls);

            // Network
            s.Add(Reg("tcp", "Network", "TCP window",
                "64 KB lets downloads from distant servers (App Store, GitHub, Pango) go up to about twice " +
                "as fast.",
                SettingKind.Choice, new string[] { "32 KB", "64 KB" }, new int[] { 32768, 65535 }, 32768, true,
                @"HKLM\Comm\Tcpip\Parms", "TcpWindowSize", null));

            s.Add(Reg("ie", "Network", "Internet Explorer view",
                "Mobile view gets lighter pages; desktop view (the current setting) makes sites send their " +
                "full desktop pages. Takes effect the next time IE starts.",
                SettingKind.Choice, new string[] { "Mobile", "Desktop" }, new int[] { 0, 2 }, 2, false,
                @"HKCU\Software\Microsoft\Internet Explorer\Main", "User Agent", null));

            CeTlsLogSetting log = new CeTlsLogSetting();
            Set(log, "cetlslog", "Network", "CeTls log",
                "Writes a line per HTTPS connection to \\Application\\CeTls\\CeTls.log. Useful for " +
                "troubleshooting; reinstalling or updating CeTls turns it back on.",
                SettingKind.Toggle, null, new int[] { 0, 1 }, 1, false);
            s.Add(log);

            return s;
        }

        static void Set(Setting s, string id, string tab, string title, string help, SettingKind kind,
                        string[] labels, int[] values, int stock, bool reset)
        {
            s.Id = id; s.Tab = tab; s.Title = title; s.Help = help; s.Kind = kind;
            s.Labels = labels; s.Values = values; s.Stock = stock; s.NeedsReset = reset;
        }

        static RegSetting Reg(string id, string tab, string title, string help, SettingKind kind, string[] labels,
                              int[] values, int stock, bool reset, string key, string name, string evt)
        {
            RegSetting r = new RegSetting();
            Set(r, id, tab, title, help, kind, labels, values, stock, reset);
            r.Key = key; r.Name = name; r.Event = evt;
            return r;
        }

        static StartupSetting Startup(string id, string title, string help, string link)
        {
            StartupSetting r = new StartupSetting();
            Set(r, id, "Startup", title, help, SettingKind.Toggle, null, new int[] { 0, 1 }, 1, true);
            r.Link = StartUp + "\\" + link;
            return r;
        }

        // ---------- saved choices (re-applied at boot) ----------

        public static Dictionary<string, int> LoadChoices()
        {
            Dictionary<string, int> d = new Dictionary<string, int>();
            if (!File.Exists(File_)) return d;
            using (StreamReader r = new StreamReader(File_))
            {
                string l;
                while ((l = r.ReadLine()) != null)
                {
                    int eq = l.IndexOf('=');
                    if (eq <= 0) continue;
                    try { d[l.Substring(0, eq)] = int.Parse(l.Substring(eq + 1)); } catch (Exception) { }
                }
            }
            return d;
        }

        public static void SaveChoices(Dictionary<string, int> d)
        {
            Directory.CreateDirectory(Tweaks.DataDir);
            using (StreamWriter w = new StreamWriter(File_, false))
                foreach (KeyValuePair<string, int> kv in d) w.WriteLine(kv.Key + "=" + kv.Value);
        }

        // ---------- helpers ----------

        public static int ReadDword(string key, string name, int fallback)
        {
            try
            {
                RegistryKey hive = key.StartsWith("HKLM") ? Registry.LocalMachine : Registry.CurrentUser;
                using (RegistryKey k = hive.OpenSubKey(key.Substring(5)))
                {
                    object v = k == null ? null : k.GetValue(name);
                    if (v is int) return (int)v;
                }
            }
            catch (Exception) { }
            return fallback;
        }

        [DllImport("coredll.dll", EntryPoint = "CreateEventW")]
        static extern IntPtr CreateEventW(IntPtr attributes, bool manualReset, bool initialState, string name);
        [DllImport("coredll.dll", EntryPoint = "CreateEvent")]
        static extern IntPtr CreateEventPlain(IntPtr attributes, bool manualReset, bool initialState, string name);

        static IntPtr CreateEvent(IntPtr attributes, bool manualReset, bool initialState, string name)
        {
            try { return CreateEventW(attributes, manualReset, initialState, name); }
            catch (MissingMethodException) { return CreateEventPlain(attributes, manualReset, initialState, name); }
        }
        [DllImport("coredll.dll")]
        static extern bool EventModify(IntPtr handle, uint func);
        [DllImport("coredll.dll")]
        static extern bool CloseHandle(IntPtr handle);

        /// <summary>Set a named event (drivers watch these to reload their settings).</summary>
        public static void Signal(string name)
        {
            try
            {
                IntPtr h = CreateEvent(IntPtr.Zero, false, false, name);
                if (h == IntPtr.Zero) return;
                EventModify(h, 3);      // EVENT_SET
                CloseHandle(h);
            }
            catch (Exception) { }
        }
    }
}
