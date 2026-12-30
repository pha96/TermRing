using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace TermRing
{
    public class MainForm : Form
    {
        public const string AppName = "Term Ring";

        public Graph G = new Graph();
        public GraphView view = new GraphView();
        string path;                 // where the graph on screen is kept between two runs of the program
        bool dirty, updating;
        public bool NoSave;          // a run that only checks or takes pictures never writes the graph file
        List<string> undo = new List<string>();
        string defaultKind = "builds";
        Settings settings = Settings.Load();

        TextBox txtSearch = new TextBox(), txtName = new TextBox(), txtNote = new TextBox();
        ListBox lstWords = new ListBox(), lstIn = new ListBox(), lstOut = new ListBox(), lstDocs = new ListBox();
        SentenceList lstSent = new SentenceList();
        ComboBox cmbLevel = new ComboBox();
        Label lblSel = new Label(), lblInfo = new Label(), lblDocs, lblSent;
        ToolTip tip = new ToolTip();
        ToolStripStatusLabel status = new ToolStripStatusLabel();
        ToolStripMenuItem[] miArrange = new ToolStripMenuItem[3];
        ToolStripMenuItem miShow, miDefKind;

        static readonly Color PanelBg = Color.FromArgb(37, 37, 43), FieldBg = Color.FromArgb(48, 48, 56), Fg = Color.FromArgb(226, 226, 232), Dim = Color.FromArgb(150, 150, 160);

        class DocHit
        {
            public int Doc, Count; public string Name;
            public override string ToString() { return Count + " \u00D7   " + Name; }
        }

        public MainForm() : this(null) { }

        // open: a graph file or a folder of PDFs to start with
        public MainForm(string open)
        {
            Text = AppName; Font = new Font("Segoe UI", 9f); StartPosition = FormStartPosition.CenterScreen;
            SuspendLayout(); AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1360, 860); MinimumSize = new Size(940, 600);
            BuildMenu();
            var side = BuildSide();
            var ss = new StatusStrip(); ss.Items.Add(status); status.Spring = true; status.TextAlign = ContentAlignment.MiddleLeft;
            view.Dock = DockStyle.Fill; view.G = G;
            Controls.Add(view); Controls.Add(side); Controls.Add(ss); Controls.Add(MainMenuStrip);
            ResumeLayout(false); PerformLayout();
            var screen = Screen.PrimaryScreen.WorkingArea;     // on a small screen the window must not be larger than the screen
            if (Width > screen.Width || Height > screen.Height) Size = new Size(Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));

            view.SelectionChanged = OnSelection;
            view.BeforeChange = BeforeChange; view.AfterChange = AfterChange;
            view.DefaultKind = delegate { return defaultKind; };
            view.NodeMenu = ShowNodeMenu; view.EdgeMenu = ShowEdgeMenu; view.CanvasMenu = ShowCanvasMenu;
            view.AddWordAt = delegate(PointF p) { AddWord(p, true, null, true); };
            view.AddLinkedWordAt = delegate(GNode from, PointF p) { AddWord(p, true, from, true); };
            view.RenameRequested = delegate(GNode n) { txtName.Focus(); txtName.SelectAll(); };
            view.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) DeleteSelection(); else if (e.KeyCode == Keys.F2 && view.Selected != null) { txtName.Focus(); txtName.SelectAll(); } };

            AllowDrop = true;
            DragEnter += delegate(object s, DragEventArgs e) { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            DragDrop += delegate(object s, DragEventArgs e)
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length == 0) return;
                string f = files[0];
                BeginInvoke((Action)delegate { Open(f); });     // after the drop is over, so that Explorer is not held up
            };

            path = StorePath();
            if (File.Exists(path))
            {
                try { G.FromJson(File.ReadAllText(path, Encoding.UTF8)); Program.Ready(G, view); }
                catch (Exception ex)
                {
                    MessageBox.Show("Could not read the graph of the last run,\n" + path + ":\n\n" + ex.Message + "\n\nStarting with an empty graph. The file is left as it is until a new graph is stored.", AppName);
                    G = new Graph(); view.G = G;
                }
            }
            SyncArrange(); RefreshLevels();
            Shown += delegate { view.Fit(); if (!string.IsNullOrEmpty(open)) Open(open); };
            FormClosing += delegate { if (dirty && !NoSave) TrySave(false); };
            RefreshAll();
        }

        // The graph on screen is kept next to the program, or in the user's own folder where the program's folder cannot be written.
        static string StorePath()
        {
            string here = Path.Combine(Scanner.AppDir, "graph.json");
            if (File.Exists(here)) return here;
            try { string probe = Path.Combine(Scanner.AppDir, "~termring.tmp"); File.WriteAllText(probe, ""); File.Delete(probe); return here; }
            catch (Exception) { return Path.Combine(Scanner.DataDir, "graph.json"); }
        }

        void Open(string what)
        {
            try { if (Directory.Exists(what)) { ScanFolder(what); return; } }
            catch (Exception) { }
            ImportFile(what);
        }

        void SyncArrange() { for (int i = 0; i < 3; i++) if (miArrange[i] != null) miArrange[i].Checked = view.Arrange == i; }

        void RefreshLevels()
        {
            updating = true;
            int sel = cmbLevel.SelectedIndex;
            cmbLevel.Items.Clear(); cmbLevel.Items.AddRange(G.NumberedLevels());
            if (sel >= 0 && sel < 5) cmbLevel.SelectedIndex = sel;
            updating = false;
        }

        // ---------- UI construction ----------
        ToolStripMenuItem Item(string text, Keys keys, EventHandler h) { var m = new ToolStripMenuItem(text, null, h); if (keys != Keys.None) m.ShortcutKeys = keys; return m; }

        void BuildMenu()
        {
            var ms = new MenuStrip();
            var file = new ToolStripMenuItem("&File");
            file.DropDownItems.Add(Item("&Scan a folder of PDFs...", Keys.Control | Keys.N, delegate { ScanFolder(null); }));
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add(Item("&Import graph...", Keys.Control | Keys.O, delegate { ImportGraph(); }));
            file.DropDownItems.Add(Item("&Export graph...", Keys.Control | Keys.E, delegate { ExportGraph(); }));
            file.DropDownItems.Add(Item("Export &picture...", Keys.None, delegate { ExportPicture(); }));
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add(Item("&New empty graph", Keys.None, delegate
            {
                if (G.Nodes.Count > 0 && !Confirm("Remove every term and link from the graph on screen?\n(Undo brings them back.)")) return;
                Put(new Graph()); status.Text = "The graph is empty. Ctrl+Z brings the last one back.";
            }));
            file.DropDownItems.Add(Item("&Clear the stored text of scanned PDFs...", Keys.None, delegate { ClearCache(); }));
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add(Item("E&xit", Keys.None, delegate { Close(); }));

            var edit = new ToolStripMenuItem("&Edit");
            edit.DropDownItems.Add(Item("&Undo", Keys.Control | Keys.Z, delegate { var tb = ActiveControl as TextBox; if (tb != null && tb.CanUndo) tb.Undo(); else Undo(); }));
            edit.DropDownItems.Add(new ToolStripSeparator());
            edit.DropDownItems.Add(Item("Add &term...", Keys.Control | Keys.T, delegate { AddWord(view.ToWorld(new Point(view.Width / 2, view.Height / 2)), false, null, true); }));
            edit.DropDownItems.Add(Item("Add &link from the selected term...", Keys.Control | Keys.L, delegate { AddLinkDialog(); }));
            var ren = Item("&Rename the selected term", Keys.None, delegate { if (view.Selected != null) { txtName.Focus(); txtName.SelectAll(); } }); ren.ShortcutKeyDisplayString = "F2"; edit.DropDownItems.Add(ren);
            var del = Item("&Delete the selected term or link", Keys.None, delegate { DeleteSelection(); }); del.ShortcutKeyDisplayString = "Del"; edit.DropDownItems.Add(del);
            edit.DropDownItems.Add(new ToolStripSeparator());
            miDefKind = new ToolStripMenuItem("Type of new links");
            for (int i = 0; i < Graph.Kinds.Length; i++)
            {
                string kk = Graph.Kinds[i];
                var mi = Item(Graph.KindNames[i], Keys.None, delegate { defaultKind = kk; foreach (ToolStripMenuItem x in miDefKind.DropDownItems) x.Checked = (string)x.Tag == kk; });
                mi.Tag = kk; mi.Checked = kk == defaultKind; miDefKind.DropDownItems.Add(mi);
            }
            edit.DropDownItems.Add(miDefKind);
            edit.DropDownItems.Add(Item("&Names of the levels...", Keys.None, delegate { RenameLevels(); }));

            var v = new ToolStripMenuItem("&View");
            v.DropDownItems.Add(Item("Zoom to &fit", Keys.Control | Keys.D0, delegate { view.Fit(); }));
            string[] an = { "Arrange in &rings: plain words (middle) \u2192 specialized terms (outside)", "Arrange in &layers: plain words (top) \u2192 specialized terms (bottom)", "Arrange freely, without levels" };
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                miArrange[i] = Item(an[i], Keys.None, delegate { Cursor = Cursors.WaitCursor; try { view.SetArrange(k); } finally { Cursor = Cursors.Default; } SyncArrange(); dirty = true; OnSelection(); });
                v.DropDownItems.Add(miArrange[i]);
            }
            v.DropDownItems.Add(Item("Re-run la&yout", Keys.F5, delegate { Cursor = Cursors.WaitCursor; try { view.Relayout(G.Nodes.Count > 400 ? 3 : 6); } finally { Cursor = Cursors.Default; } view.Fit(); dirty = true; }));
            v.DropDownItems.Add(Item("Unpin all terms", Keys.None, delegate { foreach (var n in G.Nodes) n.Pinned = false; view.Reheat(0.6); dirty = true; }));
            v.DropDownItems.Add(new ToolStripSeparator());
            miShow = new ToolStripMenuItem("Show links");
            miShow.DropDownItems.Add(new ToolStripMenuItem("(no links)") { Enabled = false });
            miShow.DropDownOpening += delegate
            {   // one entry for every kind of link the graph on screen has
                miShow.DropDownItems.Clear();
                foreach (string kind in G.Edges.Select(e => e.Kind).Distinct().OrderBy(q => { int at = Array.IndexOf(Graph.Kinds, q); return at < 0 ? 99 : at; }))
                {
                    string kk = kind;
                    var mi = new ToolStripMenuItem(Graph.KindName(kk) + "   (" + G.Edges.Count(e => e.Kind == kk) + ")") { Checked = !view.HiddenKinds.Contains(kk) };
                    mi.Click += delegate { if (!view.HiddenKinds.Remove(kk)) view.HiddenKinds.Add(kk); view.Touch(); };
                    miShow.DropDownItems.Add(mi);
                }
                if (miShow.DropDownItems.Count == 0) miShow.DropDownItems.Add(new ToolStripMenuItem("(no links)") { Enabled = false });
            };
            v.DropDownItems.Add(miShow);

            var help = new ToolStripMenuItem("&Help");
            help.DropDownItems.Add(Item("&How to use", Keys.F1, delegate { MessageBox.Show(this, HelpText, AppName, MessageBoxButtons.OK, MessageBoxIcon.Information); }));
            help.DropDownItems.Add(Item("How the &graph is made", Keys.None, delegate { MessageBox.Show(this, MadeText, AppName, MessageBoxButtons.OK, MessageBoxIcon.Information); }));
            ms.Items.AddRange(new ToolStripItem[] { file, edit, v, help });
            MainMenuStrip = ms;
        }

        const string HelpText =
            "Term Ring reads the PDF files of a folder and draws the terms they use as rings.\n" +
            "Every dot is a term. Plain words lie in the middle, and every ring further out holds more specialized terms. An arrow runs from a simpler term to a term\n" +
            "that is built on it, for example  wave \u2192 Kelvin wave \u2192 equatorial Kelvin wave.  A larger dot is a term the documents use more often.\n\n" +
            "SCAN\n" +
            "  \u2022 File > Scan a folder of PDFs: choose the folder and how many terms the graph should have.\n" +
            "  \u2022 The PDFs are read and the terms are found on this computer, by counting and by rules. No AI model is used and nothing is sent anywhere.\n" +
            "  \u2022 Reading PDFs needs Python 3 with the package PyMuPDF; the program says how to install them when they are missing.\n\n" +
            "LOOK\n" +
            "  \u2022 Drag the background to move, turn the wheel to zoom, Ctrl+0 to fit.\n" +
            "  \u2022 Point at a term to light up its direct neighbours; click it to light up its whole chain.\n" +
            "  \u2022 The panel on the right shows how often a term is used, the documents that use it and sentences from them.\n" +
            "    Double-click a document or a sentence to open the PDF (at the page of the sentence, where the PDF viewer allows that).\n" +
            "  \u2022 Type in Search to find a term. View > Arrange in layers, or freely, shows the same graph in another shape.\n\n" +
            "EDIT\n" +
            "  \u2022 Double-click empty space: add a term. Right-drag from one term to another: add a link. Shift+click a second term: link the selected term to it.\n" +
            "  \u2022 Right-click a term or a link for more: rename, change level, reverse, change type, pin, delete.\n" +
            "  \u2022 Edit > Names of the levels renames the five rings. Ctrl+Z undoes, also a scan or an import.\n\n" +
            "EXPORT AND IMPORT\n" +
            "  \u2022 File > Export graph writes the graph as JSON (complete: the file to keep, or to pass on), as GraphML (for Gephi, yEd, Cytoscape, NetworkX)\n" +
            "    or as two CSV tables (for a spreadsheet). File > Export picture writes a PNG of the view.\n" +
            "  \u2022 File > Import graph reads any of these again, and the graph.json of the earlier word-graph programs. When a graph is on screen,\n" +
            "    you choose between replacing it and merging the two.\n\n" +
            "The graph on screen is kept in graph.json next to the program and opens again at the next start.";

        const string MadeText =
            "1. READING.  Each PDF is turned into text by a short Python program that TermRing.exe carries inside it (it uses the PyMuPDF package).\n" +
            "Running page headers and the reference list are left out; scanned PDFs can be read with the text recognition that is part of Windows.\n" +
            "The text of each PDF is stored in your user profile, so that the next scan is quick (File > Clear the stored text removes it).\n" +
            "A PDF that cannot be read, or whose text is not English, is left out; the program names these files after the scan.\n\n" +
            "2. TERMS.  The program counts every group of one to five words. Plural, British and American spelling and hyphen variants count as one word,\n" +
            "and an abbreviation counts with the words it stands for when a document defines it, as in \"moist static energy (MSE)\".\n" +
            "A group becomes a term when it is frequent, spread over the documents, a group of nouns (word lists and rules decide that),\n" +
            "and not just a piece of a longer term.\n\n" +
            "3. LEVELS.  An everyday word is level 1, a general word of science level 2, any other single word level 3. A term of several words lies\n" +
            "one level above the highest of its words and of the terms it is built on.\n\n" +
            "4. LINKS.  \"built on\": a term contains another term (wave \u2192 Kelvin wave) or belongs to its word family (convection \u2192 convective system).\n" +
            "\"example of\": a sentence says so (\"waves such as Kelvin waves\"). \"used together\": two terms stand in one sentence far more often than by chance.\n\n" +
            "The word lists and the rules are made for English text. Levels are estimates: change them where you disagree.\n" +
            "No AI model takes part in any step, and nothing is sent over the network.";

        Label Lab(string t, int x, int y, int w) { return new Label { Text = t, Left = x, Top = y, Width = w, Height = 18, ForeColor = Dim }; }
        void Dark(Control c) { c.BackColor = FieldBg; c.ForeColor = Fg; }
        void DarkList(ListBox l, int x, int y, int w, int h) { l.SetBounds(x, y, w, h); Dark(l); l.BorderStyle = BorderStyle.FixedSingle; l.IntegralHeight = false; }

        Panel BuildSide()
        {
            var p = new Panel { Dock = DockStyle.Right, Width = 318, BackColor = PanelBg, ForeColor = Fg, AutoScroll = true };
            const AnchorStyles LR = AnchorStyles.Top | AnchorStyles.Left;
            const int W = 286;
            txtSearch.SetBounds(12, 28, W, 24); Dark(txtSearch); txtSearch.BorderStyle = BorderStyle.FixedSingle;
            DarkList(lstWords, 12, 56, W, 92);
            lblSel.SetBounds(12, 156, W, 18); lblSel.ForeColor = Dim; lblSel.Text = "Selected term";
            txtName.SetBounds(12, 176, W, 24); Dark(txtName); txtName.BorderStyle = BorderStyle.FixedSingle;
            cmbLevel.SetBounds(62, 206, W - 50, 24); cmbLevel.DropDownStyle = ComboBoxStyle.DropDownList; cmbLevel.FlatStyle = FlatStyle.Flat; Dark(cmbLevel);
            txtNote.SetBounds(62, 236, W - 50, 40); txtNote.Multiline = true; Dark(txtNote); txtNote.BorderStyle = BorderStyle.FixedSingle; txtNote.ScrollBars = ScrollBars.Vertical;
            lblInfo.SetBounds(12, 282, W, 34); lblInfo.ForeColor = Dim; lblInfo.AutoEllipsis = true;
            DarkList(lstIn, 12, 340, W, 52);
            DarkList(lstOut, 12, 418, W, 52);
            var bAdd = Btn("Add term", 12, 478, 90); var bLink = Btn("Add link...", 108, 478, 94); var bDel = Btn("Delete", 208, 478, 90);
            lblDocs = Lab("Documents that use it", 12, 516, W);
            DarkList(lstDocs, 12, 536, W, 84);
            lblSent = Lab("Sentences from the documents", 12, 628, W);
            DarkList(lstSent, 12, 648, W, 176); lstSent.Dim = Dim;
            lstSent.TextOf = delegate(object o) { return ((Example)o).Text; };
            lstSent.SourceOf = delegate(object o) { return Where((Example)o); };
            p.Controls.AddRange(new Control[] { Lab("Search", 12, 8, W), txtSearch, lstWords, lblSel, txtName, Lab("Level", 12, 210, 48), cmbLevel, Lab("Note", 12, 239, 48), txtNote, lblInfo,
                Lab("\u2190  Simpler terms it is built on", 12, 320, W), lstIn, Lab("\u2192  More advanced terms built on it", 12, 398, W), lstOut, bAdd, bLink, bDel, lblDocs, lstDocs, lblSent, lstSent });
            foreach (Control c in p.Controls) c.Anchor = LR;
            // the list of sentences takes the room that is left; in a low window the panel scrolls instead
            p.Resize += delegate { lstSent.Height = Math.Max(110, p.ClientSize.Height - (lstSent.Top - p.AutoScrollPosition.Y) - 10); };
            lstDocs.MouseMove += delegate(object s, MouseEventArgs e)
            {   // the whole name of the file under the mouse
                int i = lstDocs.IndexFromPoint(e.Location);
                string t = i >= 0 && i < lstDocs.Items.Count ? G.SourcePath(((DocHit)lstDocs.Items[i]).Doc) + "\n(double-click to open)" : "";
                if (tip.GetToolTip(lstDocs) != t) tip.SetToolTip(lstDocs, t);
            };
            tip.SetToolTip(lstSent, "Double-click to open the PDF at this sentence");

            lstDocs.DoubleClick += delegate { var h = lstDocs.SelectedItem as DocHit; if (h != null) status.Text = Pdf.Open(G.SourcePath(h.Doc), 0); };
            lstSent.DoubleClick += delegate
            {
                var ex = lstSent.SelectedItem as Example;
                if (ex == null) return;
                status.Text = ex.Doc < 0 || G.SourcePath(ex.Doc).Length == 0 ? "The graph does not say which document this sentence is from." : Pdf.Open(G.SourcePath(ex.Doc), ex.Page);
            };
            txtSearch.TextChanged += delegate { view.SearchText = txtSearch.Text; view.Invalidate(); FillWordList(); };
            txtSearch.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter && lstWords.Items.Count > 0) { lstWords.SelectedIndex = 0; e.SuppressKeyPress = true; } };
            lstWords.SelectedIndexChanged += delegate { if (updating || lstWords.SelectedItem == null) return; var n = G.Find((string)lstWords.SelectedItem); if (n != null) { view.Select(n, null); view.CenterOn(n); } };
            EventHandler nav = delegate(object s, EventArgs e) { var lb = (ListBox)s; if (lb.SelectedItem == null) return; var n = G.Find((string)lb.SelectedItem); if (n != null) { view.Select(n, null); view.CenterOn(n); } };
            lstIn.DoubleClick += nav; lstOut.DoubleClick += nav;
            txtName.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { CommitName(); e.SuppressKeyPress = true; view.Focus(); } else if (e.KeyCode == Keys.Escape) { OnSelection(); view.Focus(); } };
            txtName.Leave += delegate { CommitName(); };
            cmbLevel.SelectionChangeCommitted += delegate { var n = view.Selected; if (n == null || updating || cmbLevel.SelectedIndex < 0) return; BeforeChange(); n.Level = cmbLevel.SelectedIndex + 1; AfterChange(); };
            txtNote.Leave += delegate { var n = view.Selected; if (n == null || n.Note == txtNote.Text) return; BeforeChange(); n.Note = txtNote.Text; AfterChange(); };
            bAdd.Click += delegate { AddWord(view.ToWorld(new Point(view.Width / 2, view.Height / 2)), false, null, true); };
            bLink.Click += delegate { AddLinkDialog(); };
            bDel.Click += delegate { DeleteSelection(); };
            return p;
        }

        Button Btn(string t, int x, int y, int w)
        {
            var b = new Button { Text = t, Left = x, Top = y, Width = w, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = FieldBg, ForeColor = Fg };
            b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 92);
            return b;
        }

        // where a sentence stands: the file and the page
        string Where(Example ex)
        {
            if (ex == null || ex.Doc < 0 || ex.Doc >= G.D.Sources.Count) return "";
            return Path.GetFileName(G.D.Sources[ex.Doc].Path) + (ex.Page > 0 ? ", p. " + ex.Page : "");
        }

        // ---------- state ----------
        public void BeforeChange()
        {
            G.D.Arrange = view.ArrangeName;
            undo.Add(G.ToJson());
            if (undo.Count > 30) undo.RemoveAt(0);
        }

        public void AfterChange()
        {
            dirty = true;
            G.Reindex();
            if (view.Selected != null && G.Get(view.Selected.Id) != view.Selected) view.Selected = G.Get(view.Selected.Id);
            if (view.SelEdge != null && !G.Edges.Contains(view.SelEdge)) view.SelEdge = null;
            view.Reheat(0.5); view.Touch();
            RefreshAll();
        }

        internal void Undo()
        {
            if (undo.Count == 0) { status.Text = "Nothing to undo."; return; }
            int selId = view.Selected != null ? view.Selected.Id : -1;
            G.FromJson(undo[undo.Count - 1]); undo.RemoveAt(undo.Count - 1);
            view.Adopt(G.D.Arrange, true);   // the places of that moment, in the arrangement on screen
            view.Selected = G.Get(selId); view.SelEdge = null; view.Hover = null;
            dirty = true; RefreshLevels(); view.Touch(); RefreshAll();
            status.Text = "Undone.";
        }

        // Puts another graph on screen. Undo brings the one before back.
        public void Put(Graph g)
        {
            BeforeChange();
            Cursor = Cursors.WaitCursor;
            try
            {
                G = g; view.G = g; view.Selected = null; view.SelEdge = null; view.Hover = null;
                Program.Ready(g, view);
            }
            finally { Cursor = Cursors.Default; }
            SyncArrange(); RefreshLevels();
            AfterChange();
            view.Fit();
        }

        void RefreshAll() { FillWordList(); OnSelection(); }

        void FillWordList()
        {
            updating = true;
            string q = Graph.Norm(txtSearch.Text);
            lstWords.BeginUpdate(); lstWords.Items.Clear();
            foreach (var n in G.Nodes.Where(n => q.Length == 0 || Graph.Norm(n.Name).Contains(q)).OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)) lstWords.Items.Add(n.Name);
            if (view.Selected != null) { int i = lstWords.Items.IndexOf(view.Selected.Name); if (i >= 0) lstWords.SelectedIndex = i; }
            lstWords.EndUpdate();
            updating = false;
        }

        void OnSelection()
        {
            updating = true;
            var n = view.Selected; var ed = view.SelEdge;
            bool on = n != null;
            txtName.Enabled = cmbLevel.Enabled = txtNote.Enabled = on;
            txtName.Text = on ? n.Name : ""; txtNote.Text = on ? n.Note : "";
            cmbLevel.SelectedIndex = on && cmbLevel.Items.Count == 5 ? n.Level - 1 : -1;
            lstIn.Items.Clear(); lstOut.Items.Clear(); lstDocs.Items.Clear(); lstSent.Items.Clear();
            string info = "";
            if (on)
            {
                foreach (var x in G.Simpler(n).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)) lstIn.Items.Add(x.Name);
                foreach (var x in G.Advanced(n).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)) lstOut.Items.Add(x.Name);
                lstWords.SelectedIndex = lstWords.Items.IndexOf(n.Name);
                int docs = n.Docs != null ? n.Docs.Count : 0, all = G.D.Sources.Count;
                info = n.Freq > 0 ? "Used " + n.Freq.ToString("N0") + (n.Freq == 1 ? " time" : " times") + (docs > 0 ? " in " + docs + " of " + all + (all == 1 ? " document" : " documents") : "") : "Not counted in documents (added by hand, or imported)";
                if (n.Forms != null && n.Forms.Count > 0) info += "\nAlso written: " + string.Join(", ", n.Forms.ToArray());
                if (n.Docs != null)
                    foreach (var d in n.Docs)
                        if (d[0] >= 0 && d[0] < all) lstDocs.Items.Add(new DocHit { Doc = d[0], Count = d[1], Name = Path.GetFileName(G.D.Sources[d[0]].Path) });
                if (n.Examples != null) foreach (var x in n.Examples) lstSent.Items.Add(x);
            }
            else
            {
                lstWords.SelectedIndex = -1;
                if (ed != null && ed.Why != null) lstSent.Items.Add(ed.Why);
            }
            lblInfo.Text = info; tip.SetToolTip(lblInfo, info);
            lblDocs.Text = on && lstDocs.Items.Count > 0 ? "Documents that use it  (uses \u00D7 file)" : "Documents that use it";
            lblSent.Text = ed != null && !on ? "A sentence behind this link" : "Sentences from the documents";
            updating = false;
            Text = AppName + (G.D.Title.Length > 0 ? "  \u2013  " + G.D.Title : "") + (dirty ? " *" : "");
            if (ed != null)
            {
                var a = G.Get(ed.From); var b = G.Get(ed.To);
                status.Text = "Link:  " + (a != null ? a.Name : "?") + "  \u2192  " + (b != null ? b.Name : "?") + "   [" + Graph.KindName(ed.Kind) + (ed.Label.Length > 0 && ed.Label != Graph.KindName(ed.Kind) ? ", " + ed.Label : "")
                    + (ed.Count > 0 ? ", in " + ed.Count + (ed.Count == 1 ? " sentence" : " sentences") : "") + "]   right-click for options, Del to delete";
            }
            else if (on) status.Text = n.Name + "   \u2022   " + G.LevelName(n.Level) + "   \u2022   " + lstIn.Items.Count + " simpler, " + lstOut.Items.Count + " more advanced   \u2022   right-drag to another term to link";
            else if (G.Nodes.Count == 0) status.Text = "No graph yet   \u2022   File > Scan a folder of PDFs (Ctrl+N), or File > Import graph (Ctrl+O)   \u2022   F1 for help";
            else status.Text = G.Nodes.Count + " terms, " + G.Edges.Count + " links" + (G.D.Sources.Count > 0 ? " from " + G.D.Sources.Count + (G.D.Sources.Count == 1 ? " document" : " documents") : "")
                + (G.D.Folder.Length > 0 ? " in " + G.D.Folder : "") + (G.D.Scanned.Length > 0 ? "   \u2022   scanned " + G.D.Scanned : "") + "   \u2022   F1 for help";
        }

        bool Confirm(string msg) { return MessageBox.Show(this, msg, AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK; }

        // ---------- scanning ----------
        // startAtOnce: for a run without a person at the window
        public void ScanFolder(string preset, bool startAtOnce = false)
        {
            string start = !string.IsNullOrEmpty(preset) ? preset : G.D.Folder.Length > 0 && Directory.Exists(G.D.Folder) ? G.D.Folder : settings.LastFolder;
            using (var d = new ScanDialog(start, settings))
            {
                d.StartAtOnce = startAtOnce;
                if (d.ShowDialog(this) != DialogResult.OK || d.Result == null) return;
                TakeScan(d.Result);
            }
        }

        public void TakeScan(ScanResult r)
        {
            settings.Save();
            Put(r.Graph);
            status.Text = r.Summary() + "  Ctrl+Z brings the graph before back.";
            if (!NoSave) TrySave(false);
            if (r.Problems.Count > 0 && !NoSave)
                MessageBox.Show(this, r.Problems.Count + (r.Problems.Count == 1 ? " PDF file is not part of the graph:\n\n" : " PDF files are not part of the graph:\n\n")
                    + string.Join("\n", r.Problems.Take(12).ToArray()) + (r.Problems.Count > 12 ? "\n... and " + (r.Problems.Count - 12) + " more" : ""), AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void ClearCache()
        {
            long size = Scanner.CacheSize();
            if (size == 0) { status.Text = "No text of scanned PDFs is stored."; return; }
            if (!Confirm("The text of the PDFs scanned so far is stored in\n" + Scanner.CacheDir + "\n(" + (size / 1048576.0).ToString("0.0") + " MB), so that scanning the same files again is quick.\n\nRemove it? The graph on screen does not change.")) return;
            int n = Scanner.CleanCache(0);
            status.Text = "The stored text was removed (" + n + " files).";
        }

        // ---------- import and export ----------
        void ImportGraph()
        {
            using (var d = new OpenFileDialog { Title = "Import graph", Filter = Exchange.ImportFilter })
            {
                if (settings.LastExportDir.Length > 0 && Directory.Exists(settings.LastExportDir)) d.InitialDirectory = settings.LastExportDir;
                if (d.ShowDialog(this) == DialogResult.OK) ImportFile(d.FileName);
            }
        }

        // merge: null asks when a graph is on screen
        public bool ImportFile(string file, bool? merge = null)
        {
            Graph g;
            Cursor = Cursors.WaitCursor;
            try { g = Exchange.Read(file); }
            catch (Exception ex)
            {
                Cursor = Cursors.Default;
                if (NoSave) throw;
                MessageBox.Show(this, "Could not import " + Path.GetFileName(file) + ":\n\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            finally { Cursor = Cursors.Default; }
            string name = Path.GetFileName(file);
            if (merge == null && G.Nodes.Count > 0)
                using (var d = new ImportDialog(name, g.Nodes.Count, g.Edges.Count, G.Nodes.Count))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return false;
                    merge = d.Merge;
                }
            if (merge == true && G.Nodes.Count > 0)
            {
                BeforeChange();
                var m = Exchange.Merge(G, g, view.Place);
                AfterChange(); view.Reheat(1);
                status.Text = m.Terms + (m.Terms == 1 ? " new term and " : " new terms and ") + m.Links + (m.Links == 1 ? " new link" : " new links") + " added from " + name + "; " + m.Known + " of its terms were in the graph already. Ctrl+Z undoes the import.";
            }
            else
            {
                Put(g);
                status.Text = "Imported " + name + ": " + g.Nodes.Count + " terms, " + g.Edges.Count + " links. Ctrl+Z brings the graph before back.";
            }
            if (!NoSave) TrySave(false);
            return true;
        }

        static string SafeName(string s)
        {
            s = Regex.Replace(s ?? "", "[\\\\/:*?\"<>|\\s]+", " ").Trim();
            return s.Length == 0 ? "terms" : s.Length > 60 ? s.Substring(0, 60).Trim() : s;
        }

        void ExportGraph()
        {
            if (G.Nodes.Count == 0) { status.Text = "There is no graph to export yet."; return; }
            using (var d = new SaveFileDialog { Title = "Export graph", Filter = Exchange.ExportFilter, FileName = SafeName(G.D.Title), OverwritePrompt = true })
            {
                if (settings.LastExportDir.Length > 0 && Directory.Exists(settings.LastExportDir)) d.InitialDirectory = settings.LastExportDir;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (Path.GetExtension(d.FileName).ToLowerInvariant() == ".csv")
                {
                    string[] two = Exchange.CsvNames(d.FileName);
                    if ((File.Exists(two[0]) || File.Exists(two[1])) && !Confirm("The two tables\n" + two[0] + "\n" + two[1] + "\nwill be written; one of them exists already. Replace it?")) return;
                }
                try
                {
                    G.D.Arrange = view.ArrangeName;
                    status.Text = "Exported to " + Exchange.Write(G, d.FileName);
                    settings.LastExportDir = Path.GetDirectoryName(d.FileName); settings.Save();
                }
                catch (Exception ex) { MessageBox.Show(this, "Could not export to " + d.FileName + ":\n\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        void ExportPicture()
        {
            if (G.Nodes.Count == 0) { status.Text = "There is no graph to draw yet."; return; }
            using (var d = new SaveFileDialog { Title = "Export picture", Filter = "PNG picture (*.png)|*.png", FileName = SafeName(G.D.Title) + ".png" })
            {
                if (settings.LastExportDir.Length > 0 && Directory.Exists(settings.LastExportDir)) d.InitialDirectory = settings.LastExportDir;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    // the view as it is on screen, with twice as many dots so that it stays sharp when enlarged
                    using (var bmp = new Bitmap(view.Width * 2, view.Height * 2)) { view.RenderTo(bmp, 2); bmp.Save(d.FileName, System.Drawing.Imaging.ImageFormat.Png); }
                    status.Text = "Picture of the view saved to " + d.FileName;
                    settings.LastExportDir = Path.GetDirectoryName(d.FileName); settings.Save();
                }
                catch (Exception ex) { MessageBox.Show(this, "Could not write the picture:\n\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        // Stores the graph on screen for the next run.
        bool TrySave(bool report)
        {
            G.D.Arrange = view.ArrangeName;
            string json = G.ToJson();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, json, new UTF8Encoding(false));
                    dirty = false;
                    if (report) { OnSelection(); status.Text = "Stored in " + path; }
                    return true;
                }
                catch (Exception ex)
                {
                    string own = Path.Combine(Scanner.DataDir, "graph.json");
                    if (attempt == 0 && !string.Equals(path, own, StringComparison.OrdinalIgnoreCase)) { path = own; continue; }   // the folder of the program cannot be written
                    if (report) MessageBox.Show(this, "Could not store the graph in " + path + ":\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            return false;
        }

        // ---------- editing ----------
        void RenameLevels()
        {
            using (var d = new LevelsDialog(Enumerable.Range(1, 5).Select(l => G.LevelName(l)).ToArray()))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                BeforeChange(); G.D.LevelNames = d.Names; RefreshLevels(); AfterChange();
            }
        }

        void CommitName()
        {
            var n = view.Selected;
            if (n == null || updating) return;
            string t = txtName.Text.Trim();
            if (t == n.Name) return;
            if (t.Length == 0) { txtName.Text = n.Name; return; }
            var ex = G.Find(t);
            if (ex != null && ex != n) { status.Text = "\"" + ex.Name + "\" is already in the graph; the name was not changed."; txtName.Text = n.Name; return; }
            BeforeChange(); G.Rename(n, t); AfterChange();
        }

        GNode AddWord(PointF at, bool place, GNode linkFrom, bool fromIsSimpler)
        {
            int lvl = linkFrom != null ? Math.Max(1, Math.Min(5, linkFrom.Level + (fromIsSimpler ? 1 : -1))) : 3;
            string title = linkFrom == null ? "Add term" : (fromIsSimpler ? "Add a more advanced term after \"" : "Add a simpler term before \"") + linkFrom.Name + "\"";
            using (var d = new WordDialog(title, "", lvl, G.NumberedLevels()))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.WordName.Length == 0) return null;
                BeforeChange();
                bool existed = G.Find(d.WordName) != null;
                var n = G.AddNode(d.WordName, d.Level, at.X, at.Y, true);
                if (!existed && !place) view.Place(n);
                if (linkFrom != null) { if (fromIsSimpler) G.AddEdge(linkFrom, n, defaultKind, ""); else G.AddEdge(n, linkFrom, defaultKind, ""); }
                AfterChange();
                view.Select(n, null);
                if (existed) status.Text = "\"" + n.Name + "\" was already in the graph" + (linkFrom != null ? "; it is now linked." : "; it is now selected.");
                return n;
            }
        }

        void AddLinkDialog()
        {
            var from = view.Selected;
            if (from == null) { status.Text = "Select a term first, then add a link from it."; return; }
            using (var d = new LinkDialog(from, G.Nodes.Where(n => n != from).Select(n => n.Name), defaultKind))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Other.Length == 0) return;
                BeforeChange();
                var o = G.Find(d.Other);
                if (o == null)
                {
                    o = G.AddNode(d.Other, Math.Max(1, Math.Min(5, from.Level + (d.OtherIsMoreAdvanced ? 1 : -1))), 0, 0, true);
                    view.Place(o);
                }
                if (o == from) { AfterChange(); return; }
                var e = d.OtherIsMoreAdvanced ? G.AddEdge(from, o, d.Kind, d.LinkLabel) : G.AddEdge(o, from, d.Kind, d.LinkLabel);
                AfterChange();
                if (e != null && (e.From != (d.OtherIsMoreAdvanced ? from.Id : o.Id))) status.Text = "These two terms were already linked the other way round; right-click the link to reverse it.";
            }
        }

        void DeleteSelection()
        {
            if (view.Selected != null)
            {
                var n = view.Selected;
                BeforeChange(); G.RemoveNode(n); view.Selected = null; AfterChange();
                status.Text = "Deleted \"" + n.Name + "\". Ctrl+Z brings it back.";
            }
            else if (view.SelEdge != null) { BeforeChange(); G.RemoveEdge(view.SelEdge); view.SelEdge = null; AfterChange(); }
        }

        void ShowNodeMenu(GNode n, Point at)
        {
            var m = new ContextMenuStrip();
            m.Items.Add("Add a more advanced term...", null, delegate { AddWord(new PointF((float)n.X, (float)n.Y), false, n, true); });
            m.Items.Add("Add a simpler term...", null, delegate { AddWord(new PointF((float)n.X, (float)n.Y), false, n, false); });
            m.Items.Add("Link to another term...", null, delegate { AddLinkDialog(); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Rename", null, delegate { txtName.Focus(); txtName.SelectAll(); });
            var lv = new ToolStripMenuItem("Level");
            for (int i = 0; i < 5; i++) { int L = i + 1; var mi = new ToolStripMenuItem(L + "  " + G.LevelName(L), null, delegate { BeforeChange(); n.Level = L; AfterChange(); }); mi.Checked = n.Level == L; lv.DropDownItems.Add(mi); }
            m.Items.Add(lv);
            m.Items.Add(n.Pinned ? "Unpin (let the layout move it)" : "Pin here", null, delegate { n.Pinned = !n.Pinned; dirty = true; view.Reheat(0.3); view.Invalidate(); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Delete term", null, delegate { view.Select(n, null); DeleteSelection(); });
            m.Show(view, at);
        }

        void ShowEdgeMenu(GEdge e, Point at)
        {
            var m = new ContextMenuStrip();
            m.Items.Add("Reverse direction", null, delegate { BeforeChange(); int t = e.From; e.From = e.To; e.To = t; AfterChange(); });
            var kd = new ToolStripMenuItem("Type");
            for (int i = 0; i < Graph.Kinds.Length; i++) { string kk = Graph.Kinds[i]; var mi = new ToolStripMenuItem(Graph.KindNames[i], null, delegate { BeforeChange(); e.Kind = kk; AfterChange(); }); mi.Checked = e.Kind == kk; kd.DropDownItems.Add(mi); }
            m.Items.Add(kd);
            m.Items.Add("Edit label...", null, delegate
            {
                using (var d = new TextDialog("Label of the link", "Label shown on the link", e.Label))
                    if (d.ShowDialog(this) == DialogResult.OK) { BeforeChange(); e.Label = d.Value; AfterChange(); }
            });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Delete link", null, delegate { view.Select(null, e); DeleteSelection(); });
            m.Show(view, at);
        }

        void ShowCanvasMenu(PointF world, Point at)
        {
            var m = new ContextMenuStrip();
            m.Items.Add("Add term here...", null, delegate { AddWord(world, true, null, true); });
            m.Items.Add("Zoom to fit", null, delegate { view.Fit(); });
            m.Show(view, at);
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length >= 1 && args[0].StartsWith("--")) return Cli(args);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message, MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
            return 0;
        }

        // Gives a graph that was just read or made its places: as it was saved (carried over from layers for a graph of the
        // earlier programs), or worked out afresh, in rings, for a graph that says nothing about places.
        public static void Ready(Graph g, GraphView v)
        {
            v.G = g;
            if (g.Placed) v.Adopt(g.D.Arrange, false);
            else { v.Adopt("rings", false); v.Relayout(g.Nodes.Count > 400 ? 3 : 6); }
            g.D.Arrange = v.ArrangeName; g.Placed = true;
        }

        static string Arg(string[] a, int i) { return a.Length > i && a[i] != "-" ? a[i] : ""; }

        // Modes without a person at the window: they write their result to a file and end. They are how the program is checked,
        // and --scan and --convert can be used in scripts.
        //   --scan <folder> <out.json|.graphml|.csv> [terms] [--no-ocr] [--flat]
        //   --convert <graph file> <out.json|.graphml|.csv|.png>
        //   --render <out.png> <graph file> [term|-] [select|hover|-] [rings|layers|free|-] [WIDTHxHEIGHT]
        //   --shot <out.png> [graph file|-] [term|-] [WIDTHxHEIGHT]
        //   --scanui <out.png> <folder>      the scan as the window runs it; also writes <out.png>.dialog.png
        //   --selftest <out.txt>
        // --scan also takes --cancel-after <milliseconds>, to check that a scan can be stopped.
        static int Cli(string[] a)
        {
            string outFile = a.Length > 2 && (a[0] == "--scan" || a[0] == "--convert") ? a[2] : a.Length > 1 ? a[1] : "termring";
            try
            {
                string outDir = Path.GetDirectoryName(Path.GetFullPath(outFile));
                if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
                if (a[0] == "--scan" && a.Length >= 3)
                {
                    var opt = new ScanOptions { Folder = a[1], Ocr = !a.Contains("--no-ocr"), Subfolders = !a.Contains("--flat") };
                    int terms;
                    if (a.Length > 3 && int.TryParse(a[3], out terms)) opt.Terms = terms;
                    var log = new StringBuilder(); var sw = Stopwatch.StartNew(); string last = "";
                    var sc = new Scanner();
                    int stopAt = Array.IndexOf(a, "--cancel-after"), stopMs = 0;
                    if (stopAt > 0 && stopAt + 1 < a.Length && int.TryParse(a[stopAt + 1], out stopMs)) sc.Cancelled = delegate { return sw.ElapsedMilliseconds >= stopMs; };
                    sc.Progress = delegate(string what, double part)
                    {
                        string stage = Regex.Replace(Regex.Replace(Regex.Replace(what, @"^Reading the text of .*$", "Going through the text"), @"^Reading .* by text recognition.*$", "Text recognition for a scanned PDF"), @"^Reading .*$", "Reading the PDF files");
                        if (stage != last) { last = stage; log.AppendLine(sw.Elapsed.TotalSeconds.ToString("0.0") + " s\t" + stage); }
                    };
                    var r = sc.Scan(opt);
                    Exchange.Write(r.Graph, a[2]);
                    File.WriteAllText(a[2] + ".report.txt", r.Summary() + "\r\nPDF files " + r.Files + ", read " + r.Read + ", text taken from the store " + r.FromCache + ", read by text recognition " + r.Recognized
                        + ", sentences " + r.Sentences + "\r\nPython: " + Scanner.PythonInfo + "\r\npeak memory " + (Process.GetCurrentProcess().PeakWorkingSet64 >> 20) + " MB\r\n\r\n" + log
                        + (r.Problems.Count > 0 ? "\r\nNot read:\r\n" + string.Join("\r\n", r.Problems.ToArray()) + "\r\n" : "") + "\r\n" + r.Report, new UTF8Encoding(false));
                }
                else if (a[0] == "--convert" && a.Length >= 3)
                {
                    var g = Exchange.Read(a[1]);
                    using (var v = new GraphView { Size = new Size(1600, 1000) })
                    {
                        Ready(g, v);
                        if (Path.GetExtension(a[2]).ToLowerInvariant() == ".png") Exchange.WritePicture(g, v.Arrange, a[2], 1600, 1000, null);
                        else Exchange.Write(g, a[2]);
                    }
                }
                else if (a[0] == "--render" && a.Length >= 3)
                {
                    var size = new Size(1600, 1000);
                    var sm = Regex.Match(Arg(a, 6), @"^(\d+)x(\d+)$");
                    if (sm.Success) size = new Size(int.Parse(sm.Groups[1].Value), int.Parse(sm.Groups[2].Value));
                    var g = Exchange.Read(a[2]);
                    using (var v = new GraphView { Size = size })
                    using (var bmp = new Bitmap(size.Width, size.Height))
                    {
                        Ready(g, v);
                        if (Arg(a, 5).Length > 0) v.SetArrange(Array.IndexOf(GraphView.ArrangeNames, Arg(a, 5)));
                        v.Freeze(); v.Fit(); v.RenderTo(bmp, 1); v.Fit();
                        var n = Arg(a, 3).Length > 0 ? g.Find(Arg(a, 3)) : null;
                        if (Arg(a, 3).Length > 0 && n == null) throw new InvalidOperationException("the graph has no term \"" + Arg(a, 3) + "\"");
                        if (n != null) { if (Arg(a, 4) == "hover") v.Hover = n; else v.Selected = n; }
                        v.RenderTo(bmp, 1);
                        bmp.Save(a[1], System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                else if (a[0] == "--shot" && a.Length >= 2)
                {
                    var f = new MainForm(null); f.NoSave = true;
                    var wh = Regex.Match(Arg(a, 4), @"^(\d+)x(\d+)$");
                    if (wh.Success) f.Size = new Size(int.Parse(wh.Groups[1].Value), int.Parse(wh.Groups[2].Value));
                    var t = new Timer { Interval = 2500 };
                    t.Tick += delegate
                    {
                        t.Stop();
                        try
                        {
                            if (Arg(a, 3).Length > 0) { var n = f.G.Find(Arg(a, 3)); if (n != null) f.view.Select(n, null); }
                            Application.DoEvents();
                            using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(a[1], System.Drawing.Imaging.ImageFormat.Png); }
                        }
                        catch (Exception ex) { try { File.WriteAllText(a[1] + ".error.txt", ex.ToString()); } catch { } }
                        f.Close();
                    };
                    f.Shown += delegate { if (Arg(a, 2).Length > 0) f.ImportFile(Arg(a, 2), false); t.Start(); };
                    Application.Run(f);
                }
                else if (a[0] == "--scanui" && a.Length >= 3)
                {
                    var f = new MainForm(null); f.NoSave = true;
                    var peek = new Timer { Interval = 900 };      // a look at the dialog while it works
                    peek.Tick += delegate
                    {
                        peek.Stop();
                        var d = Application.OpenForms.OfType<ScanDialog>().FirstOrDefault();
                        if (d == null) return;
                        using (var bmp = new Bitmap(d.Width, d.Height)) { d.DrawToBitmap(bmp, new Rectangle(0, 0, d.Width, d.Height)); bmp.Save(a[1] + ".dialog.png", System.Drawing.Imaging.ImageFormat.Png); }
                    };
                    var t = new Timer { Interval = 2000 };
                    t.Tick += delegate
                    {
                        t.Stop();
                        using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(a[1], System.Drawing.Imaging.ImageFormat.Png); }
                        f.Close();
                    };
                    f.Shown += delegate { peek.Start(); f.ScanFolder(a[2], true); t.Start(); };
                    Application.Run(f);
                }
                else if (a[0] == "--selftest" && a.Length >= 2) File.WriteAllText(a[1], SelfTest.Run(), new UTF8Encoding(false));
                else return 2;
                return 0;
            }
            catch (Exception ex) { try { File.WriteAllText(outFile + ".error.txt", ex.ToString()); } catch { } return 1; }
        }
    }
}
