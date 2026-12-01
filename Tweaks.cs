using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace TuneUp
{
    /// <summary>
    /// One checklist item: a set of steps that are each safe to run again
    /// (they do nothing when the change is already in place).
    /// </summary>
    public class Tweak
    {
        public string Id, Title, Description;
        public bool NeedsReset;         // takes effect after a soft reset
        public bool Default = true;
        public Action<Journal> Apply;
        public Tweak(string id, string title, string description, bool needsReset, Action<Journal> apply)
        {
            Id = id; Title = title; Description = description; NeedsReset = needsReset; Apply = apply;
        }
    }


    public static class Tweaks
    {
        public const string DataDir = @"\Application\TuneUpData";
        public const string BackupDir = DataDir + @"\Backup";
        public const string RegFile = @"\Application\TuneUp.reg";   // re-applied by RegMerge at every cold boot
        const string StartMenu = @"\Windows\Start Menu\Programs";

        public static List<Tweak> Cleanup()
        {
            List<Tweak> t = new List<Tweak>();

            t.Add(new Tweak("cetls", "CeTls debug leftovers",
                "Deletes the debugging tools' files: the ROM dumps and logs in \\Application\\CeTls, the " +
                "TlsProbe, RootTest and SchShadow folders, and their logs on the storage card, and removes " +
                "the Shadow and Spy settings. The files are debug output and are deleted, not backed up. " +
                "(CeTls's own log is a switch on the Network tab.)",
                false, delegate(Journal j)
                {
                    j.DeleteKey(@"HKLM\Software\CeTls\Shadow");
                    j.DeleteKey(@"HKLM\Software\CeTls\Spy");
                    j.DeleteMatching(@"\Application\CeTls", "CeTls-*-0.bin");
                    j.DeleteFile(@"\Application\CeTls\CeTls-dump.txt");
                    j.DeleteFile(@"\Application\CeTls\CeTls.log");
                    j.DeleteFolder(@"\Application\TlsProbe");
                    j.DeleteFolder(@"\Application\RootTest");
                    j.DeleteFolder(@"\Application\SchShadow");
                    j.DeleteFile(@"\Storage Card\CeTlsSpy.log");
                    j.DeleteFile(@"\Storage Card\SchShadow.log");
                    j.DeleteFile(@"\Storage Card\TlsProbe.txt");
                }));

            t.Add(new Tweak("services", "Stop dead Microsoft services",
                "SQM (Microsoft's usage reporting) and the Windows Live service still load, but the servers " +
                "they talk to are gone. Also hides the MSN Money, MSN Weather and Windows Live shortcuts.",
                true, delegate(Journal j)
                {
                    j.DisableService(@"HKLM\Services\SqmUpload");
                    j.DisableService(@"HKLM\Services\Windows Live");
                    j.HideFile(StartMenu + @"\MSN Money.lnk");
                    j.HideFile(StartMenu + @"\MSN Weather.lnk");
                    j.HideFile(StartMenu + @"\Windows Live.lnk");
                }));

            t.Add(new Tweak("previous", "Previous owner: Micronet installer and Wi-Fi profile",
                "Stops \\Application\\2577\\Autorun.exe (a broken Route Rider installer that runs at every " +
                "boot) and Marin.reg (their Wi-Fi profile, restored at every cold boot) by renaming them. " +
                "airbeam.reg is left alone: it keeps AirBEAM switched off.",
                false, delegate(Journal j)
                {
                    j.Rename(@"\Application\2577", @"\Application\_2577.disabled");
                    j.Rename(@"\Application\Marin.reg", @"\Application\Marin.reg.disabled");
                }));

            t.Add(new Tweak("soti", "Previous owner: remove MobiControl Stage",
                "Uninstalls SOTI's MobiControl Stage agent (device management for their fleet). " +
                "Undo can't bring it back.",
                false, delegate(Journal j)
                {
                    j.Uninstall("SOTI MobiControl Stage Agent");
                    j.HideFile(StartMenu + @"\MobiControl Stage.lnk");
                }));

            t.Add(new Tweak("mgmt", "Previous owner: hide AirBEAM, MSP and Rapid Deployment",
                "These are part of the OS and already inactive (no server set), so they can't be " +
                "uninstalled; this hides their Start menu shortcuts.",
                false, delegate(Journal j)
                {
                    j.HideFile(StartMenu + @"\Airbeam Client.lnk");
                    j.HideFile(StartMenu + @"\MSP Agent.lnk");
                    j.HideFile(StartMenu + @"\Rapid Deployment Client.lnk");
                }));

            t.Add(new Tweak("tidy", "Tidy up",
                "Hides the old Book Scout shortcut (BookScanner) if its program is gone, and deletes " +
                "ClockSync's old log.",
                false, delegate(Journal j)
                {
                    string lnk = StartMenu + @"\BookScanner.lnk";
                    if (File.Exists(lnk) && !File.Exists(LinkTarget(lnk))) j.HideFile(lnk);
                    j.DeleteFile(@"\Application\ClockSync\ClockSync.old.log");
                }));

            return t;
        }

        /// <summary>The program a .lnk file points at ("23#"\path\app.exe" args").</summary>
        public static string LinkTarget(string lnk)
        {
            try
            {
                string s;
                using (StreamReader r = new StreamReader(lnk, Encoding.Default)) s = r.ReadToEnd();
                int hash = s.IndexOf('#');
                if (hash >= 0) s = s.Substring(hash + 1);
                s = s.Trim();
                if (s.StartsWith("\""))
                {
                    int end = s.IndexOf('"', 1);
                    return end > 0 ? s.Substring(1, end - 1) : s.Substring(1);
                }
                int sp = s.IndexOf(' ');
                return sp > 0 ? s.Substring(0, sp) : s;
            }
            catch (Exception) { return ""; }
        }
    }

    /// <summary>
    /// Makes the changes and records how to undo each one, newest last, in
    /// \Application\TuneUpData\undo.txt (tab-separated, escaped like File Server).
    /// </summary>
    public class Journal
    {
        const string FileName = Tweaks.DataDir + @"\undo.txt";
        readonly List<string> lines = new List<string>();
        public readonly List<string> Done = new List<string>();      // what this run changed, for the user
        public readonly List<string> Problems = new List<string>();
        public readonly List<string> Skipped = new List<string>();     // harmless things that can't be done
        public bool RegFileChanged;

        [DllImport("coredll.dll")]
        static extern int RegFlushKey(IntPtr key);

        [DllImport("coredll.dll", EntryPoint = "SetFileAttributesW")]
        static extern bool SetFileAttributesW(string path, uint attributes);
        [DllImport("coredll.dll", EntryPoint = "SetFileAttributes")]
        static extern bool SetFileAttributesPlain(string path, uint attributes);

        static bool SetFileAttributes(string path, uint attributes)
        {
            try { return SetFileAttributesW(path, attributes); }
            catch (MissingMethodException) { return SetFileAttributesPlain(path, attributes); }
        }

        // The Compact Framework has no File.SetAttributes: clear read-only etc. so Delete works.
        static void ClearAttributes(string path)
        {
            try { SetFileAttributes(path, 0x80); } catch (Exception) { }   // FILE_ATTRIBUTE_NORMAL
        }

        public static Journal Load()
        {
            Journal j = new Journal();
            if (File.Exists(FileName))
                using (StreamReader r = new StreamReader(FileName, Encoding.UTF8))
                {
                    string l;
                    while ((l = r.ReadLine()) != null) if (l.Length > 0) j.lines.Add(l);
                }
            return j;
        }

        public bool Empty { get { return lines.Count == 0; } }

        public void Save()
        {
            Directory.CreateDirectory(Tweaks.DataDir);
            using (StreamWriter w = new StreamWriter(FileName, false, Encoding.UTF8))
                foreach (string l in lines) w.WriteLine(l);
            Flush();
        }

        void Record(params string[] f)
        {
            string[] e = new string[f.Length];
            for (int i = 0; i < f.Length; i++) e[i] = Esc(f[i]);
            lines.Add(string.Join("\t", e));
        }

        static void Flush()
        {
            try { RegFlushKey(new IntPtr(unchecked((int)0x80000002))); } catch (Exception) { }
            try { RegFlushKey(new IntPtr(unchecked((int)0x80000001))); } catch (Exception) { }
        }

        // ---------- registry ----------

        static RegistryKey Open(string path, bool write, bool create)
        {
            int bs = path.IndexOf('\\');
            string root = bs < 0 ? path : path.Substring(0, bs), rest = bs < 0 ? "" : path.Substring(bs + 1);
            RegistryKey hive = root == "HKLM" ? Registry.LocalMachine : root == "HKCU" ? Registry.CurrentUser : null;
            if (hive == null) throw new ArgumentException("bad key " + path);
            if (rest.Length == 0) return hive;
            return create ? hive.CreateSubKey(rest) : hive.OpenSubKey(rest, write);
        }

        static string Kind(object v)
        {
            if (v is int) return "dword";
            if (v is string[]) return "multi";
            if (v is byte[]) return "binary";
            return "sz";
        }

        static string Text(object v)
        {
            if (v is int) return ((uint)(int)v).ToString();
            if (v is string[]) return string.Join("\n", (string[])v);
            if (v is byte[])
            {
                StringBuilder sb = new StringBuilder();
                foreach (byte b in (byte[])v) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
            return v.ToString();
        }

        static object Parse(string kind, string text)
        {
            if (kind == "dword") return unchecked((int)uint.Parse(text));
            if (kind == "multi") return text.Length == 0 ? new string[0] : text.Split('\n');
            if (kind == "binary")
            {
                byte[] b = new byte[text.Length / 2];
                for (int i = 0; i < b.Length; i++)
                    b[i] = byte.Parse(text.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber);
                return b;
            }
            return text;
        }

        /// <summary>Remember a value's current state (or that it's absent) so undo can put it back.</summary>
        void RecordValue(string key, string name)
        {
            object old = null;
            using (RegistryKey k = Open(key, false, false))
                if (k != null) old = k.GetValue(name);
            if (old == null) Record("regval", key, name, "absent", "");
            else Record("regval", key, name, Kind(old), Text(old));
        }

        public void SetDword(string key, string name, int value, bool persist)
        {
            try
            {
                using (RegistryKey k = Open(key, false, false))
                {
                    object cur = k == null ? null : k.GetValue(name);
                    if (cur is int && (int)cur == value) { if (persist) PersistDword(key, name, value); return; }
                }
                RecordValue(key, name);
                using (RegistryKey k = Open(key, true, true)) k.SetValue(name, value);
                Done.Add("Set " + key + "\\" + name + " = " + (uint)value);
                if (persist) PersistDword(key, name, value);
            }
            catch (Exception ex) { Problems.Add(key + "\\" + name + ": " + Err(ex)); }
        }

        public void SetString(string key, string name, string value)
        {
            try
            {
                using (RegistryKey k = Open(key, false, false))
                    if (k != null && value.Equals(k.GetValue(name))) return;
                RecordValue(key, name);
                using (RegistryKey k = Open(key, true, true)) k.SetValue(name, value);
                Done.Add("Set " + key + "\\" + name);
            }
            catch (Exception ex) { Problems.Add(key + "\\" + name + ": " + Err(ex)); }
        }

        public void DeleteValue(string key, string name)
        {
            try
            {
                using (RegistryKey k = Open(key, false, false))
                    if (k == null || k.GetValue(name) == null) return;
                RecordValue(key, name);
                using (RegistryKey k = Open(key, true, false)) k.DeleteValue(name, false);
                Done.Add("Removed " + key + "\\" + name);
            }
            catch (Exception ex) { Problems.Add(key + "\\" + name + ": " + Err(ex)); }
        }

        public void DeleteKey(string key)
        {
            try
            {
                using (RegistryKey k = Open(key, false, false)) if (k == null) return;
                RecordTree(key);
                int bs = key.LastIndexOf('\\');
                using (RegistryKey parent = Open(key.Substring(0, bs), true, false))
                    parent.DeleteSubKeyTree(key.Substring(bs + 1));
                Done.Add("Removed key " + key);
            }
            catch (Exception ex) { Problems.Add(key + ": " + Err(ex)); }
        }

        void RecordTree(string key)
        {
            Record("regkey", key);
            using (RegistryKey k = Open(key, false, false))
            {
                foreach (string n in k.GetValueNames())
                {
                    object v = k.GetValue(n);
                    if (v != null) Record("regset", key, n, Kind(v), Text(v));
                }
                foreach (string sub in k.GetSubKeyNames()) RecordTree(key + "\\" + sub);
            }
        }

        /// <summary>Point a services.exe service at a DLL that doesn't exist, so it no longer loads.</summary>
        public void DisableService(string key)
        {
            try
            {
                string name = null, dll = null;
                using (RegistryKey k = Open(key, false, false))
                {
                    if (k == null) return;
                    foreach (string n in new string[] { "Dll", "DLL" })
                        if (k.GetValue(n) is string) { name = n; dll = (string)k.GetValue(n); break; }
                }
                if (dll == null) return;
                string off = dll.StartsWith("TuneUp-off-") ? dll : "TuneUp-off-" + dll;
                if (dll != off)
                {
                    RecordValue(key, name);
                    using (RegistryKey k = Open(key, true, false)) k.SetValue(name, off);
                    Done.Add("Disabled " + key.Substring(key.LastIndexOf('\\') + 1));
                }
                // Deliberately not written to TuneUp.reg: if a disabled service ever
                // stopped the device booting properly, a cold boot puts it back (and
                // /boot re-applies it once the device is up).
            }
            catch (Exception ex) { Problems.Add(key + ": " + Err(ex)); }
        }

        // ---------- TuneUp.reg: registry changes RegMerge re-applies at cold boot ----------

        public void PersistDword(string key, string name, int value)
        {
            PersistLine(key, "\"" + RegEsc(name) + "\"=dword:" + ((uint)value).ToString("x8"));
        }

        void PersistLine(string key, string line)
        {
            string full = key.StartsWith("HKLM") ? "HKEY_LOCAL_MACHINE" + key.Substring(4)
                        : "HKEY_CURRENT_USER" + key.Substring(4);
            List<string> sections = new List<string>(), entries = new List<string>();
            ReadRegFile(sections, entries);
            string valueName = line.Substring(0, line.IndexOf("\"=") + 2);
            bool found = false;
            for (int i = 0; i < sections.Count; i++)
                if (sections[i] == full && entries[i].StartsWith(valueName))
                {
                    if (entries[i] == line) return;
                    entries[i] = line; found = true;
                }
            if (!found)
            {
                if (!File.Exists(Tweaks.RegFile)) Record("regfile", Tweaks.RegFile);
                sections.Add(full); entries.Add(line);
            }
            WriteRegFile(sections, entries);
            RegFileChanged = true;
        }

        static void ReadRegFile(List<string> sections, List<string> entries)
        {
            if (!File.Exists(Tweaks.RegFile)) return;
            string section = null, l;
            using (StreamReader r = new StreamReader(Tweaks.RegFile, Encoding.Default))
                while ((l = r.ReadLine()) != null)
                {
                    l = l.Trim();
                    if (l.StartsWith("[") && l.EndsWith("]")) section = l.Substring(1, l.Length - 2);
                    else if (l.StartsWith("\"") && section != null) { sections.Add(section); entries.Add(l); }
                }
        }

        static void WriteRegFile(List<string> sections, List<string> entries)
        {
            using (StreamWriter w = new StreamWriter(Tweaks.RegFile, false, Encoding.Default))
            {
                w.WriteLine("REGEDIT4");
                w.WriteLine("; Written by Tune-up: these settings are put back after every cold boot.");
                w.WriteLine("; Use Tune-up's Undo to remove them (or delete this file).");
                List<string> done = new List<string>();
                foreach (string s in sections)
                {
                    if (done.Contains(s)) continue;
                    done.Add(s);
                    w.WriteLine();
                    w.WriteLine("[" + s + "]");
                    for (int i = 0; i < sections.Count; i++) if (sections[i] == s) w.WriteLine(entries[i]);
                }
            }
        }

        static string RegEsc(string s) { return s.Replace("\\", "\\\\").Replace("\"", "\\\""); }

        // ---------- files ----------

        public void DeleteFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                ClearAttributes(path);
                File.Delete(path);
                Done.Add("Deleted " + path);
            }
            catch (Exception ex) { Problems.Add(path + ": " + Err(ex)); }
        }

        public void DeleteMatching(string dir, string pattern)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir, pattern)) DeleteFile(f);
            }
            catch (Exception ex) { Problems.Add(dir + "\\" + pattern + ": " + Err(ex)); }
        }

        public void DeleteFolder(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return;
                foreach (string f in Directory.GetFiles(path)) ClearAttributes(f);
                Directory.Delete(path, true);
                Done.Add("Deleted " + path);
            }
            catch (Exception ex) { Problems.Add(path + ": " + Err(ex)); }
        }

        /// <summary>Move a file into the backup folder (undo moves it back).</summary>
        public void HideFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                Directory.CreateDirectory(Tweaks.BackupDir);
                string dest = Tweaks.BackupDir + "\\" + Path.GetFileName(path);
                for (int n = 2; File.Exists(dest); n++)
                    dest = Tweaks.BackupDir + "\\" + Path.GetFileNameWithoutExtension(path) + " (" + n + ")" + Path.GetExtension(path);
                File.Copy(path, dest);
                uint attrs = GetAttributes(path);
                ClearAttributes(path);      // shortcuts are often read-only, which blocks Delete
                try { File.Delete(path); }
                catch (Exception)
                {
                    // Still refused, so it's part of the OS image (ROM): it can't be
                    // removed, but a file written with the same name can take its place.
                    if (attrs != 0xFFFFFFFF) SetFileAttributes(path, attrs & ~FILE_ATTRIBUTE_INROM);
                    File.Delete(dest);
                    if (path.ToLower().IndexOf(@"\startup\") >= 0) Shadow(path);
                    else HiddenCopy(path);
                    return;
                }
                Record("moved", path, dest);
                Done.Add("Hid " + Path.GetFileName(path));
            }
            catch (Exception ex) { Problems.Add(path + ": " + Err(ex)); }
        }

        /// <summary>A Startup shortcut that runs Tune-up with /none, which exits at once.</summary>
        public const string NoOpLink = "38#\"\\Application\\TuneUp\\TuneUp.exe\" /none";

        /// <summary>True if this file is one of Tune-up's do-nothing shortcuts.</summary>
        public static bool IsShadow(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using (StreamReader r = new StreamReader(path, Encoding.Default))
                    return r.ReadToEnd().IndexOf("TuneUp.exe\" /none") >= 0;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Write a do-nothing shortcut over a built-in (ROM) one; undo deletes it and the original returns.</summary>
        public void Shadow(string path)
        {
            if (IsShadow(path)) return;
            try
            {
                ClearAttributes(path);
                using (StreamWriter w = new StreamWriter(path, false, Encoding.Default)) w.Write(NoOpLink);
            }
            catch (UnauthorizedAccessException)
            {
                Problems.Add(Path.GetFileName(path) + " is built into the OS and Windows won't let it be replaced, " +
                             "so it still runs at startup");
                return;
            }
            Record("shadowed", path);
            Done.Add("Switched off " + Path.GetFileName(path) + " (built into the OS, so replaced by a do-nothing shortcut)");
        }

        const uint FILE_ATTRIBUTE_HIDDEN = 0x2, FILE_ATTRIBUTE_INROM = 0x40;

        [DllImport("coredll.dll", EntryPoint = "GetFileAttributesW")]
        static extern uint GetFileAttributesW(string path);
        [DllImport("coredll.dll", EntryPoint = "GetFileAttributes")]
        static extern uint GetFileAttributesPlain(string path);

        static uint GetAttributes(string path)
        {
            try { return GetFileAttributesW(path); }
            catch (MissingMethodException) { return GetFileAttributesPlain(path); }
        }

        /// <summary>
        /// Hide a built-in (ROM) Start menu shortcut: write a copy over it with the
        /// hidden attribute, which the Start menu doesn't show. Undo deletes the copy.
        /// </summary>
        void HiddenCopy(string path)
        {
            try
            {
                byte[] content;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read))
                {
                    content = new byte[fs.Length];
                    fs.Read(content, 0, content.Length);
                }
                ClearAttributes(path);
                using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write)) fs.Write(content, 0, content.Length);
                SetFileAttributes(path, FILE_ATTRIBUTE_HIDDEN);
                Record("hiddencopy", path);
                Done.Add("Hid " + Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                Skipped.Add(Path.GetFileName(path) + " (built into the OS; Windows won't let it be hidden: " +
                            ex.GetType().Name + ")");
            }
        }

        /// <summary>Put back a file HideFile moved away (newest backup of that name), or remove a shadow.</summary>
        public void Unhide(string path)
        {
            try
            {
                if (IsShadow(path))
                {
                    File.Delete(path);      // the built-in original shows through again
                    for (int i = lines.Count - 1; i >= 0; i--)
                        if (lines[i].Split('\t')[0] == "shadowed" && Unesc(lines[i].Split('\t')[1]) == path) { lines.RemoveAt(i); break; }
                    Done.Add("Restored " + Path.GetFileName(path));
                    return;
                }
                if (File.Exists(path)) return;
                for (int i = lines.Count - 1; i >= 0; i--)
                {
                    string[] f = lines[i].Split('\t');
                    if (f[0] != "moved" || Unesc(f[1]) != path) continue;
                    string backup = Unesc(f[2]);
                    if (!File.Exists(backup)) continue;
                    File.Move(backup, path);
                    lines.RemoveAt(i);
                    Done.Add("Restored " + Path.GetFileName(path));
                    return;
                }
                Problems.Add(Path.GetFileName(path) + ": no backup to restore");
            }
            catch (Exception ex) { Problems.Add(path + ": " + Err(ex)); }
        }

        /// <summary>Run a program and wait; record another to run if this is undone.</summary>
        public bool Run(string exe, string args, string undoExe, string undoArgs, string what)
        {
            try
            {
                int code = -1;
                using (Process p = Process.Start(new ProcessStartInfo(exe, args)))
                {
                    if (p != null && p.WaitForExit(120000)) code = p.ExitCode;
                }
                if (code != 0) { Problems.Add(what + ": " + Path.GetFileName(exe) + " exit code " + code); return false; }
                if (undoExe != null) Record("run", undoExe, undoArgs);
                Done.Add(what);
                return true;
            }
            catch (Exception ex) { Problems.Add(what + ": " + Err(ex)); return false; }
        }

        /// <summary>Switch the Bluetooth radio (0 off, 1 on); undo puts the old mode back.</summary>
        public void SetBluetooth(int mode)
        {
            try
            {
                int now = Bluetooth.GetMode();
                if ((now != 0) == (mode != 0)) return;
                Bluetooth.SetMode(mode);
                Record("bth", now.ToString());
                Done.Add("Bluetooth " + (mode != 0 ? "on" : "off"));
            }
            catch (Exception ex) { Problems.Add("Bluetooth: " + Err(ex)); }
        }

        public void Rename(string from, string to)
        {
            try
            {
                bool isDir = Directory.Exists(from);
                if (!isDir && !File.Exists(from)) return;
                if (Directory.Exists(to) || File.Exists(to)) { Problems.Add(to + " already exists; left " + from + " alone"); return; }
                if (isDir) Directory.Move(from, to); else File.Move(from, to);
                Record("renamed", from, to);
                Done.Add("Renamed " + from + " to " + Path.GetFileName(to));
            }
            catch (Exception ex) { Problems.Add(from + ": " + Err(ex)); }
        }

        /// <summary>Write a small text file (e.g. a Startup shortcut); undo deletes it.</summary>
        public void CreateFile(string path, string content)
        {
            try
            {
                if (File.Exists(path))
                {
                    string cur;
                    using (StreamReader r = new StreamReader(path, Encoding.Default)) cur = r.ReadToEnd();
                    if (cur == content) return;
                }
                else Record("created", path);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (StreamWriter w = new StreamWriter(path, false, Encoding.Default)) w.Write(content);
            }
            catch (Exception ex) { Problems.Add(path + ": " + Err(ex)); }
        }

        [DllImport("aygshell.dll", CharSet = CharSet.Unicode)]
        static extern int DMProcessConfigXML(string configXml, uint flags, out IntPtr result);

        public void Uninstall(string app)
        {
            try
            {
                using (RegistryKey k = Open(@"HKLM\Security\AppInstall\" + app, false, false))
                    if (k == null) return;
                // Windows Mobile uninstalls through the configuration manager (the
                // UnInstall CSP), as Settings > Remove Programs does.
                string xml = "<wap-provisioningdoc><characteristic type=\"UnInstall\">" +
                             "<characteristic type=\"" + app.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;") + "\">" +
                             "<parm name=\"uninstall\" value=\"1\"/></characteristic></characteristic></wap-provisioningdoc>";
                IntPtr result;
                int hr = DMProcessConfigXML(xml, 1 /* CFGFLAG_PROCESS */, out result);
                if (hr != 0) { Problems.Add(app + ": uninstall failed (0x" + hr.ToString("x8") + "); remove it in Settings > System > Remove Programs"); return; }
                using (RegistryKey k = Open(@"HKLM\Security\AppInstall\" + app, false, false))
                {
                    if (k != null) Problems.Add(app + " is still installed; remove it in Settings > System > Remove Programs");
                    else Done.Add("Uninstalled " + app);
                }
            }
            catch (Exception ex) { Problems.Add(app + ": " + Err(ex)); }
        }

        // ---------- undo ----------

        /// <summary>Reverse every recorded change, newest first.</summary>
        public void UndoAll()
        {
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string[] f = lines[i].Split('\t');
                for (int k = 0; k < f.Length; k++) f[k] = Unesc(f[k]);
                try
                {
                    switch (f[0])
                    {
                        case "regval":
                            if (f[3] == "absent")
                            {
                                using (RegistryKey k = Open(f[1], true, false))
                                    if (k != null) k.DeleteValue(f[2], false);
                            }
                            else
                                using (RegistryKey k = Open(f[1], true, true)) k.SetValue(f[2], Parse(f[3], f[4]));
                            Done.Add("Restored " + f[1] + "\\" + f[2]);
                            break;
                        case "regset":
                            using (RegistryKey k = Open(f[1], true, true)) k.SetValue(f[2], Parse(f[3], f[4]));
                            break;
                        case "regkey":
                            using (RegistryKey k = Open(f[1], true, true)) { }
                            Done.Add("Restored key " + f[1]);
                            break;
                        case "moved":
                            if (!File.Exists(f[1]) && File.Exists(f[2])) File.Move(f[2], f[1]);
                            Done.Add("Restored " + Path.GetFileName(f[1]));
                            break;
                        case "renamed":
                            if (Directory.Exists(f[2])) Directory.Move(f[2], f[1]);
                            else if (File.Exists(f[2])) File.Move(f[2], f[1]);
                            Done.Add("Renamed " + Path.GetFileName(f[2]) + " back to " + Path.GetFileName(f[1]));
                            break;
                        case "hiddencopy":
                            {
                                uint a = GetAttributes(f[1]);
                                if (a != 0xFFFFFFFF && (a & FILE_ATTRIBUTE_INROM) == 0)
                                {
                                    ClearAttributes(f[1]);
                                    File.Delete(f[1]);     // the built-in original shows again
                                }
                                Done.Add("Restored " + Path.GetFileName(f[1]));
                            }
                            break;
                        case "shadowed":
                            if (IsShadow(f[1])) File.Delete(f[1]);
                            Done.Add("Restored " + Path.GetFileName(f[1]));
                            break;
                        case "bth":
                            Bluetooth.SetMode(int.Parse(f[1]));
                            Done.Add("Bluetooth back to how it was");
                            break;
                        case "run":
                            using (Process p = Process.Start(new ProcessStartInfo(f[1], f[2])))
                                if (p != null) p.WaitForExit(120000);
                            Done.Add("Ran " + Path.GetFileName(f[1]) + " " + f[2]);
                            break;
                        case "created":
                            if (File.Exists(f[1])) File.Delete(f[1]);
                            break;
                        case "regfile":
                            if (File.Exists(f[1])) File.Delete(f[1]);
                            Done.Add("Removed " + f[1]);
                            break;
                    }
                    lines.RemoveAt(i);
                }
                catch (Exception ex) { Problems.Add("Undo " + f[0] + " " + f[1] + ": " + Err(ex)); }
            }
            Save();
        }

        // ---------- helpers ----------

        internal static string Err(Exception ex)
        {
            string m = ex.Message;
            return m == null || m.Length == 0 ? ex.GetType().Name : ex.GetType().Name + ": " + m;
        }

        static string Esc(string t)
        {
            return t.Replace("%", "%25").Replace("\t", "%09").Replace("\r", "%0D").Replace("\n", "%0A");
        }

        static string Unesc(string t)
        {
            return t.Replace("%0A", "\n").Replace("%0D", "\r").Replace("%09", "\t").Replace("%25", "%");
        }
    }

    /// <summary>The Microsoft Bluetooth stack's radio mode (what Wireless Manager switches).</summary>
    public static class Bluetooth
    {
        [DllImport("bthutil.dll")]
        static extern int BthGetMode(out int mode);
        [DllImport("bthutil.dll")]
        static extern int BthSetMode(int mode);

        /// <summary>0 off, 1 connectable, 2 discoverable.</summary>
        public static int GetMode()
        {
            int mode;
            int r = BthGetMode(out mode);
            if (r != 0) throw new InvalidOperationException("BthGetMode failed (" + r + ")");
            return mode;
        }

        public static void SetMode(int mode)
        {
            int r = BthSetMode(mode);
            if (r != 0) throw new InvalidOperationException("BthSetMode failed (" + r + ")");
        }
    }
}
