using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TermRing
{
    public class WordDialog : Form
    {
        TextBox txt = new TextBox(); ComboBox lvl = new ComboBox();
        public string WordName { get { return txt.Text.Trim(); } }
        public int Level { get { return lvl.SelectedIndex + 1; } }

        public WordDialog(string title, string name, int level, string[] levels)
        {
            Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false; Font = new Font("Segoe UI", 9f);
            SuspendLayout(); AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(400, 138);
            var l1 = new Label { Text = "Term", Left = 14, Top = 14, Width = 100 };
            txt.SetBounds(14, 34, 372, 24); txt.Text = name ?? "";
            var l2 = new Label { Text = "Level (ring)", Left = 14, Top = 68, Width = 100 };
            lvl.DropDownStyle = ComboBoxStyle.DropDownList; lvl.SetBounds(14, 88, 210, 24); lvl.Items.AddRange(levels); lvl.SelectedIndex = Math.Max(0, Math.Min(4, level - 1));
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 232, Top = 86, Width = 74, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 312, Top = 86, Width = 74, Height = 28 };
            Controls.AddRange(new Control[] { l1, txt, l2, lvl, ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
            ResumeLayout(false);
        }
    }

    // one line of text
    public class TextDialog : Form
    {
        TextBox txt = new TextBox();
        public string Value { get { return txt.Text.Trim(); } }

        public TextDialog(string title, string caption, string value)
        {
            Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false; Font = new Font("Segoe UI", 9f);
            SuspendLayout(); AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(400, 112);
            var l1 = new Label { Text = caption, Left = 14, Top = 14, Width = 370 };
            txt.SetBounds(14, 34, 372, 24); txt.Text = value ?? "";
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 232, Top = 70, Width = 74, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 312, Top = 70, Width = 74, Height = 28 };
            Controls.AddRange(new Control[] { l1, txt, ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
            ResumeLayout(false);
        }
    }

    public class LinkDialog : Form
    {
        ComboBox other = new ComboBox(), kind = new ComboBox();
        RadioButton rAdv = new RadioButton(), rSimp = new RadioButton();
        TextBox label = new TextBox();
        public string Other { get { return other.Text.Trim(); } }
        public bool OtherIsMoreAdvanced { get { return rAdv.Checked; } }
        public string Kind { get { return Graph.Kinds[Math.Max(0, kind.SelectedIndex)]; } }
        public string LinkLabel { get { return label.Text.Trim(); } }

        public LinkDialog(GNode from, IEnumerable<string> names, string defaultKind)
        {
            Text = "Link \"" + from.Name + "\""; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false; Font = new Font("Segoe UI", 9f);
            SuspendLayout(); AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(440, 236);
            var l1 = new Label { Text = "Other term (pick one, or type a new term)", Left = 14, Top = 14, Width = 400 };
            other.SetBounds(14, 34, 412, 24); other.Items.AddRange(names.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());
            other.AutoCompleteMode = AutoCompleteMode.SuggestAppend; other.AutoCompleteSource = AutoCompleteSource.ListItems;
            rAdv.Text = "The other term is more advanced  (this \u2192 other)"; rAdv.SetBounds(14, 68, 412, 22); rAdv.Checked = true;
            rSimp.Text = "The other term is simpler  (other \u2192 this)"; rSimp.SetBounds(14, 92, 412, 22);
            var l2 = new Label { Text = "Type of link", Left = 14, Top = 124, Width = 120 };
            kind.DropDownStyle = ComboBoxStyle.DropDownList; kind.SetBounds(14, 144, 170, 24); kind.Items.AddRange(Graph.KindNames);
            kind.SelectedIndex = Math.Max(0, Array.IndexOf(Graph.Kinds, defaultKind ?? "builds"));
            var l3 = new Label { Text = "Label (optional)", Left = 198, Top = 124, Width = 160 };
            label.SetBounds(198, 144, 228, 24);
            var ok = new Button { Text = "Add link", DialogResult = DialogResult.OK, Left = 266, Top = 192, Width = 78, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 350, Top = 192, Width = 76, Height = 28 };
            Controls.AddRange(new Control[] { l1, other, rAdv, rSimp, l2, kind, l3, label, ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
            ResumeLayout(false);
        }
    }

    // the names of the five levels
    public class LevelsDialog : Form
    {
        TextBox[] box = new TextBox[5];
        public string[] Names { get { return box.Select((b, i) => b.Text.Trim().Length > 0 ? b.Text.Trim() : Graph.DefaultLevels[i]).ToArray(); } }

        public LevelsDialog(string[] names)
        {
            Text = "Names of the levels"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false; Font = new Font("Segoe UI", 9f);
            SuspendLayout(); AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(420, 236);
            string[] where = { "Level 1  (middle)", "Level 2", "Level 3", "Level 4", "Level 5  (outside)" };
            for (int i = 0; i < 5; i++)
            {
                Controls.Add(new Label { Text = where[i], Left = 14, Top = 19 + i * 34, Width = 120 });
                box[i] = new TextBox(); box[i].SetBounds(140, 16 + i * 34, 266, 24); box[i].Text = names[i]; box[i].MaxLength = 40;
                Controls.Add(box[i]);
            }
            var def = new Button { Text = "Usual names", Left = 14, Top = 194, Width = 100, Height = 28 };
            def.Click += delegate { for (int i = 0; i < 5; i++) box[i].Text = Graph.DefaultLevels[i]; };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 252, Top = 194, Width = 74, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 332, Top = 194, Width = 74, Height = 28 };
            Controls.AddRange(new Control[] { def, ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
            ResumeLayout(false);
        }
    }

    // A graph is on screen and another one was read: replace, or merge?
    public class ImportDialog : Form
    {
        public bool Merge;

        public ImportDialog(string file, int terms, int links, int have)
        {
            Text = "Import graph"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false; Font = new Font("Segoe UI", 9f);
            SuspendLayout(); AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(500, 158);
            var l1 = new Label { Left = 14, Top = 14, Width = 472, Height = 84 };
            l1.Text = file + " holds " + terms + (terms == 1 ? " term" : " terms") + " and " + links + (links == 1 ? " link" : " links") + ". The graph on screen has " + have + (have == 1 ? " term" : " terms") + ".\n\n"
                + "Replace: the imported graph takes the place of the graph on screen.\nMerge: its terms and links are added; a term both graphs have is kept once.";
            var replace = new Button { Text = "Replace", DialogResult = DialogResult.OK, Left = 226, Top = 114, Width = 84, Height = 28 };
            var merge = new Button { Text = "Merge", DialogResult = DialogResult.OK, Left = 316, Top = 114, Width = 84, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 406, Top = 114, Width = 80, Height = 28 };
            merge.Click += delegate { Merge = true; };
            Controls.AddRange(new Control[] { l1, replace, merge, cancel });
            AcceptButton = replace; CancelButton = cancel;
            ResumeLayout(false);
        }
    }

    // Asks for the folder and the choices of a scan, runs the scan and shows how far it is.
    public class ScanDialog : Form
    {
        TextBox txtFolder = new TextBox();
        CheckBox chkSub = new CheckBox(), chkOcr = new CheckBox();
        NumericUpDown numTerms = new NumericUpDown();
        Label lblFound = new Label(), lblStatus = new Label();
        ProgressBar bar = new ProgressBar();
        Button btnScan = new Button(), btnClose = new Button(), btnBrowse = new Button();
        Timer countTimer = new Timer { Interval = 350 };
        volatile bool cancel;
        volatile int countVersion;
        bool scanning, closeWhenDone;
        Settings settings;
        public ScanResult Result;
        public bool StartAtOnce;    // for a run without a person: the scan starts when the dialog opens

        const string Promise = "The PDFs are read and the terms are found on this computer, by counting and by rules. No AI model is used and nothing is sent anywhere.";

        public ScanDialog(string folder, Settings s)
        {
            settings = s;
            Text = "Scan a folder of PDFs"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false; Font = new Font("Segoe UI", 9f);
            SuspendLayout(); AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(580, 300);
            var l1 = new Label { Text = "Folder with PDF files", Left = 14, Top = 14, Width = 300 };
            txtFolder.SetBounds(14, 34, 462, 24); txtFolder.Text = folder ?? "";
            btnBrowse.Text = "Browse..."; btnBrowse.SetBounds(482, 32, 84, 27);
            lblFound.SetBounds(14, 62, 552, 18); lblFound.ForeColor = SystemColors.GrayText;
            chkSub.Text = "Also read the PDF files in its subfolders"; chkSub.SetBounds(14, 90, 552, 22); chkSub.Checked = s.Subfolders;
            chkOcr.Text = "Read scanned PDFs (pictures of pages) with the text recognition of Windows; this is slow"; chkOcr.SetBounds(14, 114, 552, 22); chkOcr.Checked = s.Ocr;
            var l2 = new Label { Text = "Number of terms in the graph", Left = 14, Top = 150, Width = 180 };
            numTerms.SetBounds(196, 147, 64, 24); numTerms.Minimum = 30; numTerms.Maximum = 600; numTerms.Increment = 10; numTerms.Value = Math.Max(30, Math.Min(600, s.Terms));
            var l3 = new Label { Text = "about 250 fill the rings well; many more are hard to read", Left = 270, Top = 150, Width = 300, ForeColor = SystemColors.GrayText };
            bar.SetBounds(14, 190, 552, 16); bar.Maximum = 1000;
            lblStatus.SetBounds(14, 212, 552, 36); lblStatus.Text = Promise;
            btnScan.Text = "Scan"; btnScan.SetBounds(398, 258, 80, 28);
            btnClose.Text = "Close"; btnClose.SetBounds(486, 258, 80, 28);
            Controls.AddRange(new Control[] { l1, txtFolder, btnBrowse, lblFound, chkSub, chkOcr, l2, numTerms, l3, bar, lblStatus, btnScan, btnClose });
            AcceptButton = btnScan;
            ResumeLayout(false);

            btnBrowse.Click += delegate
            {
                using (var d = new FolderBrowserDialog { Description = "Choose the folder that holds the PDF files", ShowNewFolderButton = false })
                {
                    string now = Folder;
                    if (now.Length > 0 && Directory.Exists(now)) d.SelectedPath = now;
                    if (d.ShowDialog(this) == DialogResult.OK) txtFolder.Text = d.SelectedPath;
                }
            };
            txtFolder.TextChanged += delegate { countTimer.Stop(); countTimer.Start(); };
            chkSub.CheckedChanged += delegate { countTimer.Stop(); countTimer.Start(); };
            countTimer.Tick += delegate { countTimer.Stop(); Count(); };
            btnScan.Click += delegate { StartScan(); };
            btnClose.Click += delegate { if (scanning) Stop(); else { DialogResult = DialogResult.Cancel; Close(); } };
            FormClosing += delegate(object o, FormClosingEventArgs e) { if (scanning) { e.Cancel = true; closeWhenDone = true; Stop(); } else { countVersion++; countTimer.Dispose(); } };
            Shown += delegate { Count(); if (StartAtOnce) StartScan(); };
        }

        string Folder { get { return txtFolder.Text.Trim().Trim('"'); } }

        // how many PDF files the folder holds, counted beside the window so that a large folder does not hold it up
        void Count()
        {
            int mine = ++countVersion;
            string f = Folder; bool sub = chkSub.Checked;
            if (f.Length == 0) { lblFound.Text = ""; return; }
            if (!Directory.Exists(f)) { lblFound.Text = "This folder does not exist."; return; }
            lblFound.Text = "Counting the PDF files...";
            var bw = new BackgroundWorker();
            bw.DoWork += delegate(object o, DoWorkEventArgs e) { e.Result = Scanner.FindPdfs(f, sub, delegate { return mine != countVersion; }).Count; };
            bw.RunWorkerCompleted += delegate(object o, RunWorkerCompletedEventArgs e)
            {
                if (mine != countVersion || IsDisposed || e.Error != null) return;
                int n = (int)e.Result;
                lblFound.Text = n == 0 ? "No PDF files here." : n == 1 ? "1 PDF file" : n.ToString("N0") + " PDF files";
            };
            bw.RunWorkerAsync();
        }

        void Busy(bool on)
        {
            scanning = on;
            txtFolder.Enabled = btnBrowse.Enabled = chkSub.Enabled = chkOcr.Enabled = numTerms.Enabled = btnScan.Enabled = !on;
            btnClose.Text = on ? "Stop" : "Close";
        }

        void Stop() { cancel = true; lblStatus.Text = "Stopping..."; btnClose.Enabled = false; }

        void StartScan()
        {
            if (scanning) return;
            string f = Folder;
            if (f.Length == 0 || !Directory.Exists(f)) { lblStatus.Text = "Choose a folder that exists first."; txtFolder.Focus(); return; }
            var opt = new ScanOptions { Folder = f, Subfolders = chkSub.Checked, Ocr = chkOcr.Checked, Terms = (int)numTerms.Value };
            cancel = false; closeWhenDone = false; Busy(true); bar.Value = 0; lblStatus.Text = "Starting...";
            var bw = new BackgroundWorker { WorkerReportsProgress = true };
            bw.DoWork += delegate(object o, DoWorkEventArgs e)
            {
                var sc = new Scanner();
                sc.Cancelled = delegate { return cancel; };
                sc.Progress = delegate(string what, double part) { bw.ReportProgress((int)(1000 * Math.Max(0, Math.Min(1, part))), what); };
                e.Result = sc.Scan(opt);
            };
            bw.ProgressChanged += delegate(object o, ProgressChangedEventArgs e)
            {
                if (IsDisposed || cancel) return;
                bar.Value = Math.Max(bar.Value, e.ProgressPercentage);
                lblStatus.Text = (string)e.UserState;
            };
            bw.RunWorkerCompleted += delegate(object o, RunWorkerCompletedEventArgs e)
            {
                if (IsDisposed) return;
                Busy(false); btnClose.Enabled = true;
                if (e.Error is OperationCanceledException)
                {
                    bar.Value = 0; lblStatus.Text = "Stopped. The text of the PDFs read so far is kept, so the next scan goes on from there.";
                    if (closeWhenDone) { DialogResult = DialogResult.Cancel; Close(); }
                    return;
                }
                if (e.Error != null)
                {
                    bar.Value = 0; lblStatus.Text = "The scan did not finish.";
                    MessageBox.Show(this, e.Error.Message, "Scan a folder of PDFs", MessageBoxButtons.OK, e.Error is NeedsPythonException ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                    lblStatus.Text = Promise;
                    if (closeWhenDone) { DialogResult = DialogResult.Cancel; Close(); }
                    return;
                }
                Result = (ScanResult)e.Result;
                settings.LastFolder = opt.Folder; settings.Subfolders = opt.Subfolders; settings.Ocr = opt.Ocr; settings.Terms = opt.Terms;
                bar.Value = 1000;
                DialogResult = DialogResult.OK; Close();
            };
            bw.RunWorkerAsync();
        }
    }

    // A list whose entries are sentences: each is written in full, on as many lines as it needs, with its source below.
    public class SentenceList : ListBox
    {
        public Func<object, string> TextOf, SourceOf;
        public Color Dim = Color.Gray, Picked = Color.FromArgb(62, 62, 74);

        public SentenceList() { DrawMode = DrawMode.OwnerDrawVariable; IntegralHeight = false; }

        int TextWidth { get { return Math.Max(60, Width - SystemInformation.VerticalScrollBarWidth - 14); } }

        protected override void OnMeasureItem(MeasureItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            string text = TextOf != null ? TextOf(Items[e.Index]) : Items[e.Index].ToString(), src = SourceOf != null ? SourceOf(Items[e.Index]) : "";
            float line = Font.GetHeight(e.Graphics);
            int h = (int)Math.Ceiling(e.Graphics.MeasureString(text, Font, TextWidth).Height) + (src.Length > 0 ? (int)Math.Ceiling(line) + 2 : 0) + 9;
            e.ItemHeight = Math.Min(255, h);   // a list of Windows gives one entry at most 255 dots
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            string text = TextOf != null ? TextOf(Items[e.Index]) : Items[e.Index].ToString(), src = SourceOf != null ? SourceOf(Items[e.Index]) : "";
            bool sel = (e.State & DrawItemState.Selected) != 0;
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var bg = new SolidBrush(sel ? Picked : BackColor)) g.FillRectangle(bg, e.Bounds);
            float line = (float)Math.Ceiling(Font.GetHeight(g));
            float srcH = src.Length > 0 ? line + 2 : 0;
            var body = new RectangleF(e.Bounds.Left + 4, e.Bounds.Top + 4, TextWidth, e.Bounds.Height - 9 - srcH);
            using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisWord })
            using (var b = new SolidBrush(ForeColor)) g.DrawString(text, Font, b, body, fmt);
            if (src.Length > 0)
                using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (var b = new SolidBrush(Dim)) g.DrawString(src, Font, b, new RectangleF(body.Left, e.Bounds.Bottom - srcH - 4, TextWidth, srcH), fmt);
            using (var pen = new Pen(Color.FromArgb(60, 60, 70))) g.DrawLine(pen, e.Bounds.Left + 4, e.Bounds.Bottom - 1, e.Bounds.Right - 4, e.Bounds.Bottom - 1);
        }
    }
}
