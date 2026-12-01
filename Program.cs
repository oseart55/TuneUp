// Tune-up 2: device settings on tabs (Performance, Startup, Network) plus the
// one-time Cleanup fixes. See Settings.cs and Tweaks.cs.
//
//   TuneUp.exe          the app
//   TuneUp.exe /boot    re-apply your choices quietly (run from StartUp, so they
//                       come back after a cold boot), then exit
//   TuneUp.exe /none    do nothing (what a switched-off built-in Startup shortcut runs)
//
// Everything it changes is recorded in \Application\TuneUpData\undo.txt first,
// and Undo all reverses it.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TuneUp
{
    static class Program
    {
        [MTAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0].ToLower() == "/none") return;   // a switched-off Startup shortcut
            if (args.Length > 0 && args[0].ToLower() == "/boot")
            {
                try { MainForm.ApplySaved(); } catch (Exception) { }
                return;
            }
            Application.Run(new MainForm());
        }
    }

    public class MainForm : Form
    {
        const string SelectedFile = Tweaks.DataDir + @"\selected.txt";
        const string BootLink = "\"\\Application\\TuneUp\\TuneUp.exe\" /boot";
        static readonly string[] StartupFolders = { @"\Application\StartUp", @"\Windows\StartUp" };
        static readonly string[] TabNames = { "Performance", "Startup", "Network", "Cleanup" };

        [DllImport("coredll.dll")]
        static extern bool KernelIoControl(int code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, IntPtr ret);

        readonly List<Setting> settings = Settings.All();
        readonly List<Tweak> cleanup = Tweaks.Cleanup();
        readonly Dictionary<Setting, Control> controls = new Dictionary<Setting, Control>();
        readonly Dictionary<Setting, Label> valueLabels = new Dictionary<Setting, Label>();
        readonly List<CheckBox> cleanupBoxes = new List<CheckBox>();
        readonly Dictionary<string, Panel> pages = new Dictionary<string, Panel>();

        TabControl tabs;
        TextBox help;
        Button applyButton, undoButton;
        float k = 1;       // DPI scale

        public MainForm()
        {
            Version v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            Text = "Tune-up " + v.Major + "." + v.Minor + "." + v.Build;
            MinimizeBox = false;
            using (Graphics g = CreateGraphics()) k = g.DpiY / 96f;

            tabs = new TabControl();
            foreach (string name in TabNames)
            {
                TabPage tp = new TabPage();
                tp.Text = name;
                Panel p = new Panel();
                p.AutoScroll = true;
                tp.Controls.Add(p);
                tabs.TabPages.Add(tp);
                pages[name] = p;
            }
            tabs.SelectedIndexChanged += delegate { LayoutPages(); };
            Controls.Add(tabs);

            help = new TextBox();
            help.Multiline = true;
            help.ReadOnly = true;
            help.ScrollBars = ScrollBars.Vertical;
            help.Text = "Tap a setting to see what it does. Nothing changes until you tap Apply.";
            Controls.Add(help);

            applyButton = new Button();
            applyButton.Text = "Apply";
            applyButton.Click += delegate { DoApply(); };
            Controls.Add(applyButton);

            undoButton = new Button();
            undoButton.Text = "Undo all";
            undoButton.Click += delegate { DoUndo(); };
            Controls.Add(undoButton);

            BuildRows();
            RefreshFromDevice();
            undoButton.Enabled = !Journal.Load().Empty;

            Resize += delegate { LayoutControls(); };
            LayoutControls();
        }

        int S(int px) { return (int)(px * k); }

        // ---------- building the tabs ----------

        void BuildRows()
        {
            foreach (Setting s in settings)
            {
                Panel page = pages[s.Tab];
                Setting setting = s;
                if (s.Kind == SettingKind.Toggle)
                {
                    CheckBox cb = new CheckBox();
                    cb.Text = s.Title;
                    cb.GotFocus += delegate { ShowHelp(setting); };
                    cb.Click += delegate { ShowHelp(setting); };
                    page.Controls.Add(cb);
                    controls[s] = cb;
                    continue;
                }

                Label title = new Label();
                title.Text = s.Title;
                page.Controls.Add(title);

                if (s.Kind == SettingKind.Choice)
                {
                    ComboBox combo = new ComboBox();
                    combo.DropDownStyle = ComboBoxStyle.DropDownList;
                    foreach (string l in s.Labels) combo.Items.Add(l);
                    combo.GotFocus += delegate { ShowHelp(setting); };
                    combo.SelectedIndexChanged += delegate { ShowHelp(setting); };
                    page.Controls.Add(combo);
                    controls[s] = combo;
                }
                else
                {
                    TrackBar bar = new TrackBar();
                    bar.Minimum = s.Values[0];
                    bar.Maximum = s.Values[1];
                    bar.SmallChange = 1;
                    bar.LargeChange = 1;
                    Label value = new Label();
                    value.TextAlign = ContentAlignment.TopRight;
                    bar.ValueChanged += delegate { value.Text = bar.Value.ToString(); ShowHelp(setting); };
                    bar.GotFocus += delegate { ShowHelp(setting); };
                    page.Controls.Add(bar);
                    page.Controls.Add(value);
                    controls[s] = bar;
                    valueLabels[s] = value;
                }
            }

            List<string> chosen = LoadSelected();
            Panel cpage = pages["Cleanup"];
            Label intro = new Label();
            intro.Text = "One-time fixes. Tick what to run, then Apply.";
            cpage.Controls.Add(intro);
            foreach (Tweak t in cleanup)
            {
                CheckBox cb = new CheckBox();
                cb.Text = t.Title + (t.NeedsReset ? " *" : "");
                cb.Checked = chosen == null ? t.Default : chosen.Contains(t.Id);
                Tweak tweak = t;
                cb.GotFocus += delegate { help.Text = tweak.Description + (tweak.NeedsReset ? "\r\n\r\nTakes effect after a soft reset." : ""); };
                cb.Click += delegate { help.Text = tweak.Description; };
                cpage.Controls.Add(cb);
                cleanupBoxes.Add(cb);
            }
        }

        void LayoutControls()
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            int pad = S(4), bh = S(28), helpH = S(84);
            tabs.Bounds = new Rectangle(0, 0, w, h - helpH - bh - pad * 3);
            help.Bounds = new Rectangle(0, tabs.Bottom + pad, w, helpH);
            int bw = (w - pad * 3) / 2;
            applyButton.Bounds = new Rectangle(pad, h - bh - pad, bw, bh);
            undoButton.Bounds = new Rectangle(pad * 2 + bw, h - bh - pad, bw, bh);
            LayoutPages();
        }

        void LayoutPages()
        {
            foreach (TabPage tp in tabs.TabPages)
            {
                Panel p = pages[tp.Text];
                p.Bounds = new Rectangle(0, 0, tp.ClientSize.Width, tp.ClientSize.Height);
                int w = p.ClientSize.Width - S(8), y = S(4), x = S(4);
                int labelH = S(18), ctlH = S(24), gap = S(10);
                foreach (Control c in p.Controls)
                {
                    if (c is Label && valueLabels.ContainsValue((Label)c)) continue;   // placed with its slider
                    if (c is Label)
                    {
                        c.Bounds = new Rectangle(x, y, w, labelH);
                        y += labelH;
                    }
                    else if (c is TrackBar)
                    {
                        Label v = null;
                        foreach (KeyValuePair<Setting, Control> kv in controls)
                            if (kv.Value == c) v = valueLabels[kv.Key];
                        c.Bounds = new Rectangle(x, y, w - S(30), S(30));
                        if (v != null) v.Bounds = new Rectangle(x + w - S(28), y + S(6), S(28), labelH);
                        y += S(30) + gap;
                    }
                    else
                    {
                        c.Bounds = new Rectangle(x, y, w, ctlH);
                        y += ctlH + gap;
                    }
                }
            }
        }

        // ---------- showing state ----------

        void RefreshFromDevice()
        {
            foreach (Setting s in settings)
            {
                int now;
                try { now = s.Read(); } catch (Exception) { now = s.Stock; }
                Control c = controls[s];
                if (c is CheckBox) ((CheckBox)c).Checked = now != 0;
                else if (c is ComboBox)
                {
                    ComboBox combo = (ComboBox)c;
                    combo.SelectedIndex = Array.IndexOf(s.Values, now);   // -1 (blank) for a value we don't list
                }
                else
                {
                    TrackBar bar = (TrackBar)c;
                    bar.Value = Math.Max(bar.Minimum, Math.Min(bar.Maximum, now));
                    valueLabels[s].Text = bar.Value.ToString();
                }
            }
        }

        int Chosen(Setting s)
        {
            Control c = controls[s];
            if (c is CheckBox) return ((CheckBox)c).Checked ? 1 : 0;
            if (c is ComboBox)
            {
                int i = ((ComboBox)c).SelectedIndex;
                return i < 0 ? int.MinValue : s.Values[i];
            }
            return ((TrackBar)c).Value;
        }

        void ShowHelp(Setting s)
        {
            string now;
            try { now = s.Describe(s.Read()); } catch (Exception) { now = "?"; }
            help.Text = s.Help + "\r\n\r\nNow: " + now + ".  Stock: " + s.Describe(s.Stock) + "." +
                        (s.NeedsReset ? "  Takes effect after a soft reset." : "");
        }

        // ---------- apply ----------

        void DoApply()
        {
            Cursor.Current = Cursors.WaitCursor;
            Journal j = Journal.Load();
            Dictionary<string, int> choices = Settings.LoadChoices();
            bool reset = false;

            foreach (Setting s in settings)
            {
                int want = Chosen(s);
                if (want == int.MinValue) continue;
                int now;
                try { now = s.Read(); } catch (Exception) { now = int.MinValue; }
                if (want == now) continue;
                int before = j.Done.Count;
                s.Write(j, want);
                if (j.Done.Count > before && s.NeedsReset) reset = true;
                if (s.ReapplyAtBoot) choices[s.Id] = want;
            }
            Settings.SaveChoices(choices);

            List<Tweak> chosen = new List<Tweak>();
            for (int i = 0; i < cleanup.Count; i++)
                if (cleanupBoxes[i].Checked) chosen.Add(cleanup[i]);
            foreach (Tweak t in chosen)
            {
                int before = j.Done.Count;
                t.Apply(j);
                if (j.Done.Count > before && t.NeedsReset) reset = true;
            }
            SaveSelected(chosen);

            if (choices.Count > 0 || chosen.Count > 0)
                foreach (string dir in StartupFolders)          // re-apply after a cold boot
                    j.CreateFile(dir + @"\TuneUp.lnk", BootLink.Length + "#" + BootLink);
            j.Save();
            Cursor.Current = Cursors.Default;
            undoButton.Enabled = !j.Empty;
            RefreshFromDevice();

            StringBuilder sb = new StringBuilder();
            if (j.Done.Count == 0 && j.Problems.Count == 0) sb.Append("Nothing to change: everything already matches.");
            foreach (string d in j.Done) sb.Append(d).Append("\r\n");
            if (j.Problems.Count > 0)
            {
                sb.Append("\r\nCouldn't do:\r\n");
                foreach (string p in j.Problems) sb.Append(p).Append("\r\n");
            }
            if (j.Skipped.Count > 0)
            {
                sb.Append("\r\nSkipped (harmless):\r\n");
                foreach (string p in j.Skipped) sb.Append(p).Append("\r\n");
            }
            help.Text = sb.ToString();

            if (reset && MessageBox.Show("Some changes take effect after a soft reset. Reset now?", Text,
                                         MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                                         MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                SoftReset();
        }

        /// <summary>At startup (/boot): re-apply saved settings and cleanup; each step does nothing if already done.</summary>
        public static void ApplySaved()
        {
            Journal j = Journal.Load();
            Dictionary<string, int> choices = Settings.LoadChoices();
            foreach (Setting s in Settings.All())
            {
                int want;
                if (!s.ReapplyAtBoot || !choices.TryGetValue(s.Id, out want)) continue;
                try { if (s.Read() != want) s.Write(j, want); } catch (Exception) { }
            }
            List<string> ids = LoadSelected();
            if (ids != null)
                foreach (Tweak t in Tweaks.Cleanup()) if (ids.Contains(t.Id)) t.Apply(j);
            j.Save();
        }

        // ---------- undo ----------

        void DoUndo()
        {
            if (MessageBox.Show("Put back everything Tune-up changed? (Deleted debug files and uninstalled apps can't come back.)",
                                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            Cursor.Current = Cursors.WaitCursor;
            Journal j = Journal.Load();
            j.UndoAll();
            try { if (File.Exists(SelectedFile)) File.Delete(SelectedFile); } catch (Exception) { }
            try { if (File.Exists(Settings.File_)) File.Delete(Settings.File_); } catch (Exception) { }
            Settings.Signal("BackLightChangeEvent");
            Settings.Signal("PowerManager/ReloadActivityTimeouts");
            Cursor.Current = Cursors.Default;
            undoButton.Enabled = !j.Empty;
            RefreshFromDevice();
            for (int i = 0; i < cleanup.Count; i++) cleanupBoxes[i].Checked = cleanup[i].Default;

            StringBuilder sb = new StringBuilder();
            foreach (string d in j.Done) sb.Append(d).Append("\r\n");
            if (j.Problems.Count > 0)
            {
                sb.Append("\r\nCouldn't undo:\r\n");
                foreach (string p in j.Problems) sb.Append(p).Append("\r\n");
            }
            help.Text = sb.Length > 0 ? sb.ToString() : "Nothing to undo.";
            if (MessageBox.Show("Undone. Soft reset now so everything goes back?", Text,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                SoftReset();
        }

        // ---------- helpers ----------

        static List<string> LoadSelected()
        {
            if (!File.Exists(SelectedFile)) return null;
            List<string> ids = new List<string>();
            using (StreamReader r = new StreamReader(SelectedFile))
            {
                string l;
                while ((l = r.ReadLine()) != null) if (l.Trim().Length > 0) ids.Add(l.Trim());
            }
            return ids;
        }

        static void SaveSelected(List<Tweak> chosen)
        {
            Directory.CreateDirectory(Tweaks.DataDir);
            using (StreamWriter w = new StreamWriter(SelectedFile, false))
                foreach (Tweak t in chosen) w.WriteLine(t.Id);
        }

        static void SoftReset()
        {
            const int IOCTL_HAL_REBOOT = 0x101003C;
            KernelIoControl(IOCTL_HAL_REBOOT, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero);
        }
    }
}
