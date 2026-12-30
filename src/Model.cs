using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TermRing
{
    // A sentence of the documents, and where it stands.
    public class Example
    {
        public string Text = "";
        public int Doc = -1;            // index into GraphData.Sources; -1: not known
        public int Page;                // page of the PDF; 0: not known
    }

    // One scanned PDF.
    public class Source
    {
        public string Path = "";        // relative to GraphData.Folder, or a full path
        public int Pages;
        public int Words;
        public string Read = "text";    // text | ocr (a scanned PDF, read with the text recognition of Windows)
    }

    public class GNode
    {
        public int Id;
        public string Name = "";
        public int Level = 3;           // 1 plain word ... 5 highly specialized term
        public string Note = "";
        public double X, Y;
        public bool Pinned;
        public int Freq;                // how often the documents use the term; 0 for a term added by hand
        public List<int[]> Docs;        // [document, uses], most uses first
        public List<Example> Examples;  // sentences that use the term
        public List<string> Forms;      // other ways the documents write the term
        [ScriptIgnore] public double VX, VY;
        [ScriptIgnore] public int Deg;
    }

    public class GEdge
    {
        public int From, To;            // From = simpler or more general term, To = the term that rests on it
        public string Kind = "builds";  // builds | example | cooc, and the kinds of graphs made by the earlier programs
        public string Label = "";
        public int Count;               // on how many sentences the link rests; 0: not counted
        public Example Why;             // a sentence that shows the link
    }

    public class GraphData
    {
        public string App = "TermRing";
        public int Format = 1;
        public string Title = "";
        public string Folder = "";      // the folder that was scanned
        public string Scanned = "";     // when
        public string[] LevelNames;
        public List<Source> Sources = new List<Source>();
        public List<GNode> Nodes = new List<GNode>();
        public List<GEdge> Edges = new List<GEdge>();
        public string Arrange;          // how the places were arranged when the graph was saved: rings, layers or free
    }

    public class Graph
    {
        public static readonly string[] DefaultLevels = { "Plain word", "General science", "Field term", "Specialized term", "Highly specialized term" };
        static readonly string[] ClassicLevels = { "Plain word", "General science", "Field term", "Specialized term", "Theory / framework" };
        static readonly string[] BookLevels = { "Mathematical concept", "Physical concept", "Dynamics term", "Specialized term", "Theory / framework" };

        // link kinds: the three this program makes first, then those of graphs made by the earlier word-graph programs
        public static readonly string[] Kinds = { "builds", "example", "cooc", "concept", "wording", "abbr", "math", "physics" };
        public static readonly string[] KindNames = { "built on", "example of", "used together", "concept link", "wording link", "abbreviation", "mathematical link", "physical link" };
        public static readonly string[] OwnKinds = { "builds", "example", "cooc" };

        public static string KindName(string kind)
        {
            int i = Array.IndexOf(Kinds, kind);
            return i >= 0 ? KindNames[i] : string.IsNullOrEmpty(kind) ? "link" : kind;
        }

        // the kind that a name stands for: "used together" and "cooc" are both cooc; a name that is not known is kept as it is
        public static string KindOf(string name)
        {
            string k = Norm(name);
            if (k.Length == 0) return "concept";
            for (int i = 0; i < Kinds.Length; i++) if (k == Kinds[i] || k == KindNames[i]) return Kinds[i];
            return k;
        }

        public GraphData D = new GraphData();
        public bool Placed;             // the graph that was read last says where its terms lie
        Dictionary<int, GNode> byId = new Dictionary<int, GNode>();
        Dictionary<string, GNode> alias = new Dictionary<string, GNode>();
        int nextId = 1;
        static Random rnd = new Random(7);

        public List<GNode> Nodes { get { return D.Nodes; } }
        public List<GEdge> Edges { get { return D.Edges; } }

        public string LevelName(int level)
        {
            int i = Math.Max(1, Math.Min(5, level)) - 1;
            var names = D.LevelNames != null && D.LevelNames.Length == 5 ? D.LevelNames : DefaultLevels;
            return string.IsNullOrEmpty(names[i]) ? DefaultLevels[i] : names[i];
        }

        public string[] NumberedLevels() { var r = new string[5]; for (int i = 0; i < 5; i++) r[i] = (i + 1) + "  " + LevelName(i + 1); return r; }

        // where a scanned PDF lies
        public string SourcePath(int doc)
        {
            if (doc < 0 || doc >= D.Sources.Count) return "";
            string p = (D.Sources[doc].Path ?? "").Replace('/', Path.DirectorySeparatorChar);
            if (p.Length == 0) return "";
            try { return Path.IsPathRooted(p) || string.IsNullOrEmpty(D.Folder) ? p : Path.Combine(D.Folder, p); }
            catch (ArgumentException) { return ""; }
        }

        public static JavaScriptSerializer Json()
        {
            var js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            js.RecursionLimit = 64;
            return js;
        }

        public string ToJson()
        {
            foreach (var n in D.Nodes) if (Bad(n.X) || Bad(n.Y)) { n.X = 0.1; n.Y = 0; }
            return Json().Serialize(D);
        }

        static bool Bad(double v) { return double.IsNaN(v) || double.IsInfinity(v); }

        public Graph Copy() { var g = new Graph(); g.FromJson(ToJson()); return g; }

        // Reads a graph of this program, or a graph.json of the earlier word-graph programs (they have no App field).
        public void FromJson(string s)
        {
            var d = Json().Deserialize<GraphData>(s);
            if (d == null) d = new GraphData();
            bool earlier = s.IndexOf("\"App\"", StringComparison.Ordinal) < 0;
            if (d.Nodes == null) d.Nodes = new List<GNode>();
            if (d.Edges == null) d.Edges = new List<GEdge>();
            if (d.Sources == null) d.Sources = new List<Source>();
            if (d.Title == null) d.Title = "";
            if (d.Folder == null) d.Folder = "";
            if (d.Scanned == null) d.Scanned = "";
            d.App = "TermRing"; d.Format = 1;
            d.Nodes.RemoveAll(n => n == null);
            d.Edges.RemoveAll(e => e == null);
            var ids = new HashSet<int>();
            d.Nodes.RemoveAll(n => !ids.Add(n.Id));          // two terms with one number: the first one stays
            for (int i = 0; i < d.Sources.Count; i++)
            {
                if (d.Sources[i] == null) d.Sources[i] = new Source();
                if (d.Sources[i].Path == null) d.Sources[i].Path = "";
                if (string.IsNullOrEmpty(d.Sources[i].Read)) d.Sources[i].Read = "text";
            }
            Placed = d.Nodes.Count > 0 && d.Nodes.Count(n => n.X != 0 || n.Y != 0) * 2 >= d.Nodes.Count;
            D = d;
            Reindex();
            int sources = D.Sources.Count;
            foreach (var n in D.Nodes)
            {
                if (n.Name == null) n.Name = "";
                if (n.Note == null) n.Note = "";
                if (n.Level < 1) n.Level = 1;
                if (n.Level > 5) n.Level = 5;
                if (n.Freq < 0) n.Freq = 0;
                if (Bad(n.X) || Bad(n.Y)) { n.X = 0; n.Y = 0; }
                if (n.X == 0 && n.Y == 0) Scatter(n);
                if (n.Docs != null) n.Docs.RemoveAll(x => x == null || x.Length < 2 || x[0] < 0 || x[0] >= sources);
                if (n.Examples != null)
                {
                    n.Examples.RemoveAll(x => x == null || string.IsNullOrEmpty(x.Text));
                    foreach (var x in n.Examples) if (x.Doc < -1 || x.Doc >= sources) x.Doc = -1;
                }
                if (n.Forms != null) n.Forms.RemoveAll(x => string.IsNullOrEmpty(x));
            }
            foreach (var e in D.Edges)
            {
                if (string.IsNullOrEmpty(e.Kind)) e.Kind = "concept";
                if (e.Label == null) e.Label = "";
                if (e.Why != null && string.IsNullOrEmpty(e.Why.Text)) e.Why = null;
                if (e.Why != null && (e.Why.Doc < -1 || e.Why.Doc >= sources)) e.Why.Doc = -1;
            }
            D.Edges.RemoveAll(e => !byId.ContainsKey(e.From) || !byId.ContainsKey(e.To) || e.From == e.To);
            if (D.LevelNames == null || D.LevelNames.Length != 5)
                D.LevelNames = !earlier ? (string[])DefaultLevels.Clone() : D.Edges.Any(e => e.Kind == "math" || e.Kind == "physics") ? (string[])BookLevels.Clone() : (string[])ClassicLevels.Clone();
            for (int i = 0; i < 5; i++) if (string.IsNullOrEmpty(D.LevelNames[i])) D.LevelNames[i] = DefaultLevels[i];
            Reindex();
        }

        public static void Scatter(GNode n)
        {
            n.X = (rnd.NextDouble() - 0.5) * 3600;
            n.Y = (n.Level - 3) * 300 + (rnd.NextDouble() - 0.5) * 240;
        }

        public void Reindex()
        {
            byId.Clear(); alias.Clear(); nextId = 1;
            foreach (var n in D.Nodes) { byId[n.Id] = n; n.Deg = 0; if (n.Id >= nextId) nextId = n.Id + 1; }
            foreach (var n in D.Nodes) foreach (var a in Aliases(n.Name)) if (!alias.ContainsKey(a)) alias[a] = n;
            foreach (var e in D.Edges)
            {
                GNode a, b;
                if (byId.TryGetValue(e.From, out a)) a.Deg++;
                if (byId.TryGetValue(e.To, out b)) b.Deg++;
            }
        }

        // "moist static energy (MSE)" answers to the full name, to "moist static energy" and to "mse"
        public static List<string> Aliases(string name)
        {
            var r = new List<string>();
            string k = Norm(name);
            if (k.Length == 0) return r;
            r.Add(k);
            var m = Regex.Match(name, @"^(.*?)\s*\(([^)]+)\)\s*$");
            if (m.Success)
            {
                string a = Norm(m.Groups[1].Value), b = Norm(m.Groups[2].Value);
                if (a.Length > 0) r.Add(a);
                if (b.Length > 0) r.Add(b);
            }
            return r;
        }

        public static string Norm(string s) { return Regex.Replace((s ?? "").Trim().ToLowerInvariant(), @"\s+", " "); }

        public GNode Get(int id) { GNode n; return byId.TryGetValue(id, out n) ? n : null; }
        public GNode Find(string name) { GNode n; return alias.TryGetValue(Norm(name), out n) ? n : null; }

        public GNode AddNode(string name, int level, double x, double y, bool place)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return null;
            var ex = Find(name);
            if (ex != null) return ex;
            var n = new GNode { Id = nextId++, Name = name, Level = Math.Max(1, Math.Min(5, level)) };
            if (place) { n.X = x; n.Y = y; } else Scatter(n);
            D.Nodes.Add(n);
            byId[n.Id] = n;
            foreach (var a in Aliases(n.Name)) if (!alias.ContainsKey(a)) alias[a] = n;
            return n;
        }

        public GEdge FindEdge(int a, int b) { return D.Edges.FirstOrDefault(e => e.From == a && e.To == b); }

        public GEdge AddEdge(GNode a, GNode b, string kind, string label)
        {
            if (a == null || b == null || a.Id == b.Id) return null;
            var ex = FindEdge(a.Id, b.Id);
            if (ex != null) return ex;
            var rev = FindEdge(b.Id, a.Id);
            if (rev != null) return rev;
            var e = new GEdge { From = a.Id, To = b.Id, Kind = string.IsNullOrEmpty(kind) ? "builds" : kind, Label = label ?? "" };
            D.Edges.Add(e);
            a.Deg++; b.Deg++;
            return e;
        }

        public void RemoveNode(GNode n)
        {
            D.Edges.RemoveAll(e => e.From == n.Id || e.To == n.Id);
            D.Nodes.Remove(n);
            Reindex();
        }

        public void RemoveEdge(GEdge e) { D.Edges.Remove(e); Reindex(); }

        public bool Rename(GNode n, string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return false;
            var ex = Find(name);
            if (ex != null && ex != n) return false;
            n.Name = name;
            Reindex();
            return true;
        }

        public IEnumerable<GNode> Simpler(GNode n) { return D.Edges.Where(e => e.To == n.Id).Select(e => Get(e.From)).Where(x => x != null); }
        public IEnumerable<GNode> Advanced(GNode n) { return D.Edges.Where(e => e.From == n.Id).Select(e => Get(e.To)).Where(x => x != null); }

        // every term on a path leading to n (simpler side) or starting from n (advanced side)
        public HashSet<int> Lineage(GNode n)
        {
            var seen = new HashSet<int>(); seen.Add(n.Id);
            var outAdj = D.Edges.ToLookup(e => e.From, e => e.To);
            var inAdj = D.Edges.ToLookup(e => e.To, e => e.From);
            var q = new Queue<int>(); q.Enqueue(n.Id);
            var down = new HashSet<int>(); down.Add(n.Id);
            while (q.Count > 0) { int c = q.Dequeue(); foreach (int t in outAdj[c]) if (down.Add(t)) { seen.Add(t); q.Enqueue(t); } }
            q.Enqueue(n.Id);
            var up = new HashSet<int>(); up.Add(n.Id);
            while (q.Count > 0) { int c = q.Dequeue(); foreach (int t in inAdj[c]) if (up.Add(t)) { seen.Add(t); q.Enqueue(t); } }
            return seen;
        }
    }
}
