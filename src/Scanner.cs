using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TermRing
{
    public class ScanOptions
    {
        public string Folder = "";
        public bool Subfolders = true;
        public bool Ocr = true;         // read scanned PDFs with the text recognition of Windows
        public int Terms = 250;
    }

    public class ScanResult
    {
        public Graph Graph;
        public int Files, Read, FromCache, Recognized;       // PDFs found; read; of those: text taken from the cache; read by text recognition
        public List<string> Problems = new List<string>();   // the PDFs that are not part of the graph, and why
        public int Sentences; public long Words;
        public double Seconds;
        public string Report = "";

        public string Summary()
        {
            return Graph.Nodes.Count + (Graph.Nodes.Count == 1 ? " term and " : " terms and ") + Graph.Edges.Count + (Graph.Edges.Count == 1 ? " link from " : " links from ") + Read + (Read == 1 ? " PDF file" : " PDF files") + " (" + Words.ToString("N0") + " words) in "
                + Seconds.ToString("0.0") + " s" + (Problems.Count > 0 ? "; " + Problems.Count + (Problems.Count == 1 ? " file was" : " files were") + " left out" : "") + ".";
        }
    }

    // Scanning cannot start: Python or PyMuPDF is missing. The message says what to install.
    public class NeedsPythonException : InvalidOperationException { public NeedsPythonException(string m) : base(m) { } }

    // Reads the PDF files of a folder and builds the graph of their terms. Everything happens on this computer:
    // the text of a PDF is read by a short Python program (PyMuPDF) that the exe carries inside it, and the terms are
    // found by counting and by rules (TermMiner). Scan runs on a worker thread; Progress and Cancelled are called from it.
    public class Scanner
    {
        public Action<string, double> Progress;   // what is being done, and how far (0..1)
        public Func<bool> Cancelled;

        public static string AppDir { get { return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); } }
        public static string DataDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TermRing"); } }
        public static string CacheDir { get { return Path.Combine(DataDir, "cache"); } }

        void Say(string what, double part)
        {
            if (Progress != null) Progress(what, part);
            if (Cancelled != null && Cancelled()) throw new OperationCanceledException();
        }

        // ---------- the PDF files of a folder ----------
        public static List<string> FindPdfs(string folder, bool subfolders, Func<bool> stop)
        {
            var found = new List<string>();
            var todo = new Stack<string>(); todo.Push(folder);
            while (todo.Count > 0)
            {
                if (stop != null && stop()) break;
                string dir = todo.Pop();
                try
                {
                    foreach (string f in Directory.GetFiles(dir, "*.pdf")) if (f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) found.Add(f);
                    if (!subfolders) continue;
                    foreach (string d in Directory.GetDirectories(dir))
                    {
                        var at = File.GetAttributes(d);
                        if ((at & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;   // links to other places, and folders of Windows
                        todo.Push(d);
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        // ---------- Python ----------
        class Candidate { public string Exe, Args; }
        static string pythonExe, pythonArgs;      // found once per run of the program
        public static string PythonInfo = "";     // what the check answered

        static string FirstLine(string file)
        {
            try
            {
                foreach (string l in File.ReadAllLines(file)) { string t = l.Trim().Trim('"'); if (t.Length > 0 && t[0] != '#') return t; }
            }
            catch (Exception) { }
            return "";
        }

        static List<string> Dirs(string root, string pattern)
        {
            try { if (!string.IsNullOrEmpty(root) && Directory.Exists(root)) return Directory.GetDirectories(root, pattern).OrderByDescending(x => x.Length).ThenByDescending(x => x, StringComparer.OrdinalIgnoreCase).ToList(); }
            catch (Exception) { }
            return new List<string>();
        }

        static string Join(string a, string b) { try { return Path.Combine(a, b); } catch (ArgumentException) { return null; } }

        static IEnumerable<Candidate> Candidates()
        {
            string own = (Environment.GetEnvironmentVariable("TERMRING_PYTHON") ?? "").Trim().Trim('"');
            if (own.Length > 0) yield return new Candidate { Exe = own, Args = "" };
            string noted = FirstLine(Path.Combine(AppDir, "python.txt"));
            if (noted.Length > 0) yield return new Candidate { Exe = noted, Args = "" };
            string[] path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0).ToArray();
            foreach (string d in path) { string p = Join(d, "python.exe"); if (p != null && File.Exists(p)) yield return new Candidate { Exe = p, Args = "" }; }
            foreach (string d in path) { string p = Join(d, "py.exe"); if (p != null && File.Exists(p)) yield return new Candidate { Exe = p, Args = "-3" }; }
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var roots = new List<string>();
            roots.AddRange(Dirs(Path.Combine(local, "Programs", "Python"), "Python3*"));
            roots.AddRange(Dirs(Environment.GetEnvironmentVariable("ProgramFiles"), "Python3*"));
            roots.AddRange(Dirs(Environment.GetEnvironmentVariable("ProgramFiles(x86)"), "Python3*"));
            roots.AddRange(Dirs(Path.GetPathRoot(Environment.SystemDirectory), "Python3*"));
            foreach (string name in new[] { "anaconda3", "miniconda3", "miniforge3" })
            {
                roots.Add(Path.Combine(home, name));
                roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), name));
            }
            foreach (string r in roots) { string p = Join(r, "python.exe"); if (p != null && File.Exists(p)) yield return new Candidate { Exe = p, Args = "" }; }
        }

        static string Quote(string s) { return "\"" + s + "\""; }
        static string Command(string exe, string args) { return (exe.IndexOf(' ') >= 0 ? Quote(exe) : exe) + (args.Length > 0 ? " " + args : ""); }

        static ProcessStartInfo Start(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            psi.EnvironmentVariables["PYTHONUTF8"] = "1";
            psi.EnvironmentVariables["PYTHONWARNINGS"] = "ignore";
            return psi;
        }

        // Stops a program that this class started, with the helpers it started itself (the reader of scanned pages starts one).
        static void Kill(Process p)
        {
            try
            {
                if (p.HasExited) return;
                try
                {
                    using (var k = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true })) k.WaitForExit(5000);
                }
                catch (Exception) { }
                if (!p.HasExited) p.Kill();
            }
            catch (Exception) { }
        }

        // Runs a short program to its end. The exit code, or null when it could not be started or gave no answer in time.
        static int? Run(string exe, string args, int timeoutMs, out string output, out string error)
        {
            output = ""; error = "";
            try
            {
                using (var p = Process.Start(Start(exe, args)))
                {
                    var o = new StringBuilder(); var e = new StringBuilder();
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs a) { if (a.Data != null) lock (o) o.AppendLine(a.Data); };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs a) { if (a.Data != null) lock (e) e.AppendLine(a.Data); };
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs)) { Kill(p); error = "no answer after " + timeoutMs / 1000 + " seconds"; return null; }
                    p.WaitForExit();
                    lock (o) output = o.ToString();
                    lock (e) error = e.ToString();
                    return p.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception ex) { error = ex.Message; return null; }
            catch (InvalidOperationException ex) { error = ex.Message; return null; }
        }

        // The Python that can read PDFs. Throws NeedsPythonException, which says what to do, when there is none.
        public static void FindPython(string script, out string exe, out string args)
        {
            if (pythonExe != null && File.Exists(pythonExe)) { exe = pythonExe; args = pythonArgs; return; }
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string without = null;   // a Python that runs but has no PyMuPDF
            foreach (var c in Candidates())
            {
                if (!tried.Add(c.Exe + "|" + c.Args)) continue;
                string o, e;
                int? code = Run(c.Exe, (c.Args.Length > 0 ? c.Args + " " : "") + Quote(script) + " --check", 60000, out o, out e);
                if (code == null) continue;
                if (code == 0 && o.Contains("TERMRING_OK"))
                {
                    pythonExe = c.Exe; pythonArgs = c.Args; PythonInfo = o.Trim().Replace("TERMRING_OK ", "") + "  (" + Command(c.Exe, c.Args) + ")";
                    exe = pythonExe; args = pythonArgs;
                    return;
                }
                if (without == null && Regex.IsMatch(e, "ModuleNotFoundError|ImportError|No module named")) without = Command(c.Exe, c.Args);
            }
            if (without != null)
                throw new NeedsPythonException("Reading PDF files needs the Python package PyMuPDF, and it is not installed.\n\nPython was found here:\n    " + without
                    + "\n\nTo install the package, open a command prompt and run:\n    " + without + " -m pip install pymupdf\n\nThen scan again. Term Ring installs nothing by itself.");
            throw new NeedsPythonException("Reading PDF files needs Python 3 with the package PyMuPDF, and no Python was found on this computer.\n\n"
                + "1. Install Python 3 from python.org (tick \"Add python.exe to PATH\").\n2. Open a command prompt and run:\n    python -m pip install pymupdf\n\n"
                + "Then scan again. Term Ring installs nothing by itself.\nIf Python is installed in an unusual place, write the full path of python.exe into a file named python.txt next to TermRing.exe.");
        }

        // The reader of PDF files is a short Python program that the exe carries inside it. It is written to a folder of its own
        // before every use, so that what runs is what the exe holds.
        public static string ScriptPath()
        {
            string text = null;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("extract_text.py"))
                if (s != null) using (var r = new StreamReader(s, Encoding.UTF8)) text = r.ReadToEnd();
            if (text == null)
            {   // a build without the reader inside: the file of the source tree
                string d = AppDir;
                for (int i = 0; i < 4 && d != null; i++, d = Path.GetDirectoryName(d))
                {
                    string f = Path.Combine(d, "tools", "extract_text.py");
                    if (File.Exists(f)) return f;
                }
                throw new InvalidOperationException("The reader of PDF files (extract_text.py) is missing from the program.");
            }
            string dir = Path.Combine(DataDir, "reader");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "extract_text.py");
            try { if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != text) File.WriteAllText(path, text, new UTF8Encoding(false)); }
            catch (IOException) { if (!File.Exists(path)) throw; }   // another scan is using it
            return path;
        }

        // ---------- the text cache ----------
        // The text of a PDF is kept (in the user's own profile) until the PDF changes, so that a second scan of a folder is quick.
        static string Hex(byte[] h, int n) { var sb = new StringBuilder(); for (int i = 0; i < n; i++) sb.Append(h[i].ToString("x2")); return sb.ToString(); }

        static string KeyOf(string pdf, FileInfo fi, string stamp)
        {
            using (var sha = SHA1.Create())
                return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(pdf.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "|" + stamp)), 12);
        }

        static string Stamp(string script)
        {
            using (var sha = SHA1.Create()) return Hex(sha.ComputeHash(File.ReadAllBytes(script)), 6);   // text read by another version of the reader is read again
        }

        // pages, how it was read (text | ocr | empty), characters, whether text recognition was allowed
        static string[] ReadMeta(string file)
        {
            try { if (File.Exists(file)) { string[] m = File.ReadAllText(file, Encoding.UTF8).Trim().Split('\t'); if (m.Length >= 4) return m; } }
            catch (Exception) { }
            return null;
        }

        static int Int(string s) { int v; return int.TryParse(s, out v) ? v : 0; }

        static bool Usable(string[] m, bool ocr)
        {
            if (!ocr || m[3] == "1") return true;
            // read before without text recognition: a PDF that gave little or no text is read again now that recognition is allowed
            return m[1] != "empty" && Int(m[2]) >= 200 * Math.Max(1, Int(m[0]));
        }

        // Removes the text of PDFs that were not scanned for a long time. Returns the number of files removed.
        public static int CleanCache(int olderThanDays)
        {
            int n = 0;
            try
            {
                if (!Directory.Exists(CacheDir)) return 0;
                DateTime limit = DateTime.UtcNow.AddDays(-olderThanDays);
                foreach (string f in Directory.GetFiles(CacheDir))
                    try { if (olderThanDays <= 0 || File.GetLastWriteTimeUtc(f) < limit) { File.Delete(f); n++; } } catch (Exception) { }
            }
            catch (Exception) { }
            return n;
        }

        public static long CacheSize()
        {
            try { return Directory.Exists(CacheDir) ? new DirectoryInfo(CacheDir).GetFiles().Sum(f => f.Length) : 0; }
            catch (Exception) { return 0; }
        }

        static string Relative(string folder, string file)
        {
            string f = folder.EndsWith("\\") ? folder : folder + "\\";
            return file.StartsWith(f, StringComparison.OrdinalIgnoreCase) ? file.Substring(f.Length) : file;
        }

        // ---------- the scan ----------
        public ScanResult Scan(ScanOptions opt)
        {
            var sw = Stopwatch.StartNew();
            var res = new ScanResult();
            string folder;
            try { folder = Path.GetFullPath((opt.Folder ?? "").Trim().Trim('"')); }
            catch (Exception) { throw new InvalidOperationException("This is not the name of a folder:\n" + opt.Folder); }
            if (folder.Length > 3) folder = folder.TrimEnd('\\');
            if (!Directory.Exists(folder)) throw new InvalidOperationException("The folder does not exist:\n" + folder);
            Say("Looking for PDF files", 0);
            var pdfs = FindPdfs(folder, opt.Subfolders, Cancelled);
            Say("Looking for PDF files", 0.01);
            res.Files = pdfs.Count;
            if (pdfs.Count == 0) throw new InvalidOperationException("No PDF files were found in\n" + folder + (opt.Subfolders ? "\nor in its subfolders." : ""));

            // the text of every PDF: from the cache when the file has not changed since it was read
            Directory.CreateDirectory(CacheDir);
            string script = ScriptPath(), stamp = Stamp(script);
            int n = pdfs.Count;
            var textFile = new string[n]; var meta = new string[n][]; var jobs = new List<int>();
            for (int i = 0; i < n; i++)
            {
                FileInfo fi;
                try { fi = new FileInfo(pdfs[i]); if (!fi.Exists) throw new FileNotFoundException(); }
                catch (Exception) { res.Problems.Add(Relative(folder, pdfs[i]) + ": the file cannot be opened"); continue; }
                textFile[i] = Path.Combine(CacheDir, KeyOf(pdfs[i], fi, stamp) + ".txt");
                string[] m = ReadMeta(textFile[i] + ".meta");
                if (m != null && File.Exists(textFile[i]) && Usable(m, opt.Ocr))
                {
                    meta[i] = m; res.FromCache++;
                    try { if (File.GetLastWriteTimeUtc(textFile[i]) < DateTime.UtcNow.AddDays(-7)) { File.SetLastWriteTimeUtc(textFile[i], DateTime.UtcNow); File.SetLastWriteTimeUtc(textFile[i] + ".meta", DateTime.UtcNow); } }
                    catch (Exception) { }
                }
                else jobs.Add(i);
            }
            if (jobs.Count > 0)
            {
                Say("Looking for Python", 0.015);
                string exe, args;
                FindPython(script, out exe, out args);
                string list = Path.Combine(DataDir, "scan-" + Process.GetCurrentProcess().Id + "-" + DateTime.UtcNow.Ticks + ".list");
                File.WriteAllLines(list, jobs.Select(i => pdfs[i] + "\t" + textFile[i] + ".part").ToArray(), new UTF8Encoding(false));
                try { ReadPdfs(exe, args, script, list, opt.Ocr, folder, pdfs, textFile, meta, jobs, res); }
                finally
                {
                    try { File.Delete(list); } catch (Exception) { }
                    foreach (int i in jobs) try { if (File.Exists(textFile[i] + ".part")) File.Delete(textFile[i] + ".part"); } catch (Exception) { }
                }
            }

            var docs = new List<DocText>();
            for (int i = 0; i < n; i++)
            {
                if (meta[i] == null) continue;
                string rel = Relative(folder, pdfs[i]);
                if (meta[i][1] == "empty") { res.Problems.Add(rel + ": no text was found" + (opt.Ocr ? "" : " (perhaps a scanned PDF; text recognition was switched off)")); continue; }
                if (!TermMiner.LooksEnglish(textFile[i])) { res.Problems.Add(rel + ": its text is not English, or is damaged (the rules that find terms are made for English)"); continue; }
                docs.Add(new DocText { Path = rel, TextFile = textFile[i], Pages = Int(meta[i][0]), Read = meta[i][1] });
                if (meta[i][1] == "ocr") res.Recognized++;
            }
            res.Read = docs.Count;
            if (docs.Count == 0) throw new InvalidOperationException((n == 1 ? "The PDF file gave no text that can be used.\n\n" : "None of the " + n + " PDF files gave text that can be used.\n\n")
                + string.Join("\n", res.Problems.Take(8).ToArray()) + (res.Problems.Count > 8 ? "\n... and " + (res.Problems.Count - 8) + " more" : ""));

            var miner = new TermMiner { Wanted = Math.Max(10, opt.Terms), Cancelled = Cancelled };
            miner.Progress = delegate(string what, double part) { if (Progress != null) Progress(what, 0.60 + 0.34 * part); };
            string title = Path.GetFileName(folder);
            var g = miner.Build(docs, folder, string.IsNullOrEmpty(title) ? folder : title);
            Say("Arranging the rings", 0.95);
            Arrange(g);
            Say("Done", 1);
            res.Graph = g; res.Sentences = miner.Sentences; res.Words = miner.WordsRead; res.Report = miner.Report.ToString();
            CleanCache(180);
            res.Seconds = sw.Elapsed.TotalSeconds;
            return res;
        }

        // Lets Python read the PDFs of the list; it prints one line per file when the file is done.
        void ReadPdfs(string exe, string args, string script, string list, bool ocr, string folder, List<string> pdfs, string[] textFile, string[][] meta, List<int> jobs, ScanResult res)
        {
            var lines = new Queue<string>(); var err = new StringBuilder();
            int done = 0;
            Func<int, string> name = delegate(int k) { return Path.GetFileName(pdfs[jobs[k]]); };
            using (var p = Process.Start(Start(exe, (args.Length > 0 ? args + " " : "") + Quote(script) + " " + Quote(list) + (ocr ? "" : " --no-ocr"))))
            {
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs a) { if (a.Data != null) lock (lines) lines.Enqueue(a.Data); };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs a) { if (a.Data != null) lock (err) { if (err.Length < 8000) err.AppendLine(a.Data); } };
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                Action drain = delegate
                {
                    while (true)
                    {
                        string line;
                        lock (lines) { if (lines.Count == 0) break; line = lines.Dequeue(); }
                        string[] f = line.Split('\t');
                        int k = f.Length > 1 ? Int(f[1]) - 1 : -1;
                        if (k < 0 || k >= jobs.Count) continue;
                        int i = jobs[k];
                        if (f[0] == "OK" && f.Length >= 5)
                        {
                            try
                            {
                                if (File.Exists(textFile[i])) File.Delete(textFile[i]);
                                File.Move(textFile[i] + ".part", textFile[i]);
                                meta[i] = new[] { f[2], f[4], f[3], ocr ? "1" : "0" };
                                File.WriteAllText(textFile[i] + ".meta", string.Join("\t", meta[i]), new UTF8Encoding(false));
                            }
                            catch (Exception ex) { meta[i] = null; res.Problems.Add(Relative(folder, pdfs[i]) + ": its text could not be stored (" + ex.Message + ")"); }
                        }
                        else if (f[0] == "ERR") res.Problems.Add(Relative(folder, pdfs[i]) + ": " + (f.Length > 2 ? f[2] : "could not be read"));
                        else
                        {   // a scanned PDF: its pages are pictures, and reading them takes much longer
                            if (f[0] == "OCR") Say("Reading " + name(k) + " by text recognition, " + (f.Length > 2 ? f[2] : "?") + " pages   (" + (k + 1) + " of " + jobs.Count + ")", 0.02 + 0.56 * done / jobs.Count);
                            continue;
                        }
                        done++;
                        Say(done < jobs.Count ? "Reading " + name(done) + "   (" + (done + 1) + " of " + jobs.Count + ")" : "The PDF files are read", 0.02 + 0.56 * done / jobs.Count);
                    }
                };
                try
                {
                    Say("Reading " + name(0) + "   (1 of " + jobs.Count + ")", 0.02);
                    while (!p.WaitForExit(150)) { drain(); if (Cancelled != null && Cancelled()) throw new OperationCanceledException(); }
                    p.WaitForExit();
                    drain();
                }
                finally { if (!p.HasExited) Kill(p); }
                if (done < jobs.Count)
                {
                    string[] e;
                    lock (err) e = err.ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    throw new InvalidOperationException("The reader of PDF files stopped after " + done + " of " + jobs.Count + " files" + (e.Length > 0 ? ":\n" + e[e.Length - 1] : " (exit code " + p.ExitCode + ")."));
                }
            }
        }

        // Works out where the terms lie: rings, the plain words in the middle. The places are stored with the graph.
        public static void Arrange(Graph g)
        {
            using (var v = new GraphView { G = g, Size = new Size(1600, 1000) })
            {
                v.Relayout(g.Nodes.Count > 400 ? 3 : 6);
                g.D.Arrange = v.ArrangeName;
            }
            foreach (var n in g.Nodes) { n.X = Math.Round(n.X, 1); n.Y = Math.Round(n.Y, 1); n.VX = n.VY = 0; if (n.X == 0 && n.Y == 0) n.X = 0.1; }   // (0, 0) would read as "no place yet"
            g.Placed = true;
        }
    }

    // Opening a PDF, at a page where the viewer can be told the page.
    public static class Pdf
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindExecutable(string file, string dir, StringBuilder result);

        static void Start(string exe, string args) { using (Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true })) { } }

        // Browsers, Acrobat, SumatraPDF, Foxit and PDF-XChange can be told the page; with any other viewer the page is opened
        // in Microsoft Edge, which ships with Windows. Returns one line for the status bar.
        public static string Open(string pdf, int page)
        {
            if (string.IsNullOrEmpty(pdf) || !File.Exists(pdf)) return "The PDF is no longer at " + pdf;
            string name = Path.GetFileName(pdf);
            if (page > 0)
            {
                string viewer = "";
                try { var sb = new StringBuilder(1024); if (FindExecutable(pdf, null, sb).ToInt64() > 32) viewer = sb.ToString(); } catch (Exception) { }
                string exe = Path.GetFileNameWithoutExtension(viewer ?? "").ToLowerInvariant();
                string url = new Uri(pdf).AbsoluteUri + "#page=" + page;
                try
                {
                    if (exe.StartsWith("acro") || exe.Contains("foxit") || exe.StartsWith("pdfx")) Start(viewer, "/A \"page=" + page + "\" \"" + pdf + "\"");
                    else if (exe.Contains("sumatra")) Start(viewer, "-page " + page + " \"" + pdf + "\"");
                    else if (Regex.IsMatch(exe, "^(msedge|chrome|firefox|brave|opera|vivaldi)")) Start(viewer, "\"" + url + "\"");
                    else Start("msedge.exe", "\"" + url + "\"");
                    return "Opened " + name + " at page " + page + ".";
                }
                catch (Exception) { }
            }
            try { using (Process.Start(pdf)) { } return "Opened " + name + (page > 0 ? ". The sentence is on page " + page + "." : "."); }
            catch (Exception ex) { return "Could not open " + pdf + ": " + ex.Message; }
        }
    }

    // What the program remembers between runs: the folder scanned last and the choices of the scan.
    public class Settings
    {
        public string LastFolder = "", LastExportDir = "";
        public int Terms = 250;
        public bool Subfolders = true, Ocr = true;

        static string File_ { get { return Path.Combine(Scanner.DataDir, "settings.json"); } }

        public static Settings Load()
        {
            try { if (File.Exists(File_)) { var s = Graph.Json().Deserialize<Settings>(File.ReadAllText(File_, Encoding.UTF8)); if (s != null) { s.LastFolder = s.LastFolder ?? ""; s.LastExportDir = s.LastExportDir ?? ""; s.Terms = Math.Max(30, Math.Min(600, s.Terms)); return s; } } }
            catch (Exception) { }
            return new Settings();
        }

        public void Save()
        {
            try { Directory.CreateDirectory(Scanner.DataDir); File.WriteAllText(File_, Graph.Json().Serialize(this), new UTF8Encoding(false)); }
            catch (Exception) { }
        }
    }
}
