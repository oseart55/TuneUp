// Tune-up: a reversible checklist of fixes for the MC55A (see Tweaks.cs).
//
//   TuneUp.exe          the checklist
//   TuneUp.exe /boot    re-apply the chosen fixes quietly (run from StartUp, so
//                       they come back after a cold boot), then exit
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

        [DllImport("coredll.dll")]
        static extern bool KernelIoControl(int code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, IntPtr ret);

        List<Tweak> tweaks = Tweaks.All();
        Label header;
        ListView list;
        TextBox details;
        Button applyButton, undoButton;

        public MainForm()
        {
            Text = "Tune-up";
            MinimizeBox = false;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;

            header = new Label();
            header.Text = "Tick the fixes to apply. Tap one to read what it does.";
            Controls.Add(header);

            list = new ListView();
            list.View = View.Details;
            list.CheckBoxes = true;
            list.FullRowSelect = true;
            list.HeaderStyle = ColumnHeaderStyle.None;
            list.Columns.Add("", 400, HorizontalAlignment.Left);
            List<string> saved = LoadSelected();
            foreach (Tweak t in tweaks)
            {
                ListViewItem it = new ListViewItem(t.Title + (t.NeedsReset ? " *" : ""));
                it.Checked = saved == null ? t.Default : saved.Contains(t.Id);
                list.Items.Add(it);
            }
            list.SelectedIndexChanged += delegate { ShowDetails(); };
            Controls.Add(list);

            details = new TextBox();
            details.Multiline = true;
            details.ReadOnly = true;
            details.ScrollBars = ScrollBars.Vertical;
            details.Text = "* takes effect after a soft reset.";
            Controls.Add(details);

            applyButton = new Button();
            applyButton.Text = "Apply";
            applyButton.Click += delegate { DoApply(); };
            Controls.Add(applyButton);

            undoButton = new Button();
            undoButton.Text = "Undo all";
            undoButton.Click += delegate { DoUndo(); };
            Controls.Add(undoButton);
            undoButton.Enabled = !Journal.Load().Empty;

            Resize += delegate { LayoutControls(); };
            LayoutControls();
        }

        void LayoutControls()
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            float dpi = 96;
            using (Graphics g = CreateGraphics()) dpi = g.DpiY;
            int pad = (int)(4 * dpi / 96), bh = (int)(30 * dpi / 96), lh = (int)(20 * dpi / 96);
            header.Bounds = new Rectangle(pad, pad, w - pad * 2, lh);
            int top = pad + lh + pad;
            int listH = (h - top - bh - pad * 3) * 55 / 100;
            list.Bounds = new Rectangle(0, top, w, listH);
            list.Columns[0].Width = w - (int)(24 * dpi / 96);
            details.Bounds = new Rectangle(0, top + listH + pad, w, h - (top + listH + pad) - bh - pad * 2);
            int bw = (w - pad * 3) / 2;
            applyButton.Bounds = new Rectangle(pad, h - bh - pad, bw, bh);
            undoButton.Bounds = new Rectangle(pad * 2 + bw, h - bh - pad, bw, bh);
        }

        void ShowDetails()
        {
            if (list.SelectedIndices.Count == 0) return;
            Tweak t = tweaks[list.SelectedIndices[0]];
            details.Text = t.Description + (t.NeedsReset ? "\r\n\r\nTakes effect after a soft reset." : "");
        }

        // ---------- apply ----------

        void DoApply()
        {
            List<Tweak> chosen = new List<Tweak>();
            for (int i = 0; i < tweaks.Count; i++) if (list.Items[i].Checked) chosen.Add(tweaks[i]);
            if (chosen.Count == 0) { MessageBox.Show("Nothing is ticked.", Text); return; }

            Cursor.Current = Cursors.WaitCursor;
            Journal j = Journal.Load();
            bool reset = false;
            foreach (Tweak t in chosen)
            {
                t.Apply(j);
                if (t.NeedsReset) reset = true;
            }
            SaveSelected(chosen);
            foreach (string dir in StartupFolders)          // re-apply after a cold boot
                j.CreateFile(dir + @"\TuneUp.lnk", BootLink.Length + "#" + BootLink);
            j.Save();
            Cursor.Current = Cursors.Default;
            undoButton.Enabled = !j.Empty;

            StringBuilder sb = new StringBuilder();
            if (j.Done.Count == 0 && j.Problems.Count == 0) sb.Append("Everything ticked was already done.");
            foreach (string d in j.Done) sb.Append(d).Append("\r\n");
            if (j.Problems.Count > 0)
            {
                sb.Append("\r\nCouldn't do:\r\n");
                foreach (string p in j.Problems) sb.Append(p).Append("\r\n");
            }
            details.Text = sb.ToString();

            if (reset && j.Done.Count > 0 &&
                MessageBox.Show("Some changes take effect after a soft reset. Reset now?", Text,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                SoftReset();
        }

        /// <summary>At startup (/boot): re-apply the saved choices; each step does nothing if already done.</summary>
        public static void ApplySaved()
        {
            List<string> ids = LoadSelected();
            if (ids == null || ids.Count == 0) return;
            Journal j = Journal.Load();
            foreach (Tweak t in Tweaks.All()) if (ids.Contains(t.Id)) t.Apply(j);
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
            Cursor.Current = Cursors.Default;
            undoButton.Enabled = !j.Empty;
            for (int i = 0; i < tweaks.Count; i++) list.Items[i].Checked = tweaks[i].Default;

            StringBuilder sb = new StringBuilder();
            foreach (string d in j.Done) sb.Append(d).Append("\r\n");
            if (j.Problems.Count > 0)
            {
                sb.Append("\r\nCouldn't undo:\r\n");
                foreach (string p in j.Problems) sb.Append(p).Append("\r\n");
            }
            details.Text = sb.Length > 0 ? sb.ToString() : "Nothing to undo.";
            if (MessageBox.Show("Undone. Soft reset now so the services and network setting go back too?", Text,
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
