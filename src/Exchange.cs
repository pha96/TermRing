using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace TermRing
{
    public class MergeResult { public int Terms, Links, Known; }

    // Graphs written to files and read from files.
    //   .json      the whole graph: terms, levels, links, places, documents, example sentences. Also read: the graph.json of
    //              the earlier word-graph programs, and node-link JSON as written by D3 and NetworkX.
    //   .graphml   for Gephi, yEd, Cytoscape, NetworkX: terms, levels, links, places, one example sentence per term.
    //   .csv       two tables for a spreadsheet, <name>.terms.csv and <name>.links.csv. Read: those two, or any table of links.
    //   .png       a picture.
    public static class Exchange
    {
        public const string ExportFilter = "Term Ring graph, complete (*.json)|*.json|GraphML, for Gephi, yEd, Cytoscape (*.graphml)|*.graphml|Tables for a spreadsheet: terms and links (*.csv)|*.csv";
        public const string ImportFilter = "Graphs (*.json;*.graphml;*.xml;*.csv)|*.json;*.graphml;*.xml;*.csv|All files (*.*)|*.*";

        // ---------- reading ----------
        // Reads a graph file. What the file holds decides how it is read, not its name. g.Placed: the file says where the terms lie.
        public static Graph Read(string path)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) throw new FileNotFoundException("The file does not exist: " + path);
            if (fi.Length > 256L << 20) throw new InvalidDataException("The file is larger than 256 MB; that is no graph this program can show.");
            string text = File.ReadAllText(path, Encoding.UTF8);
            string t = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (t.Length == 0) throw new InvalidDataException("The file is empty.");
            Graph g = t[0] == '{' || t[0] == '[' ? FromJsonText(text) : t[0] == '<' ? FromGraphML(text) : FromCsvFile(path, text);
            if (g.D.Title.Length == 0) g.D.Title = Regex.Replace(Path.GetFileNameWithoutExtension(path), @"\.(terms|links)$", "", RegexOptions.IgnoreCase);
            return g;
        }

        static object Pick(Dictionary<string, object> d, params string[] names)
        {
            if (d == null) return null;
            foreach (string n in names)
                foreach (var kv in d) if (string.Equals(kv.Key, n, StringComparison.OrdinalIgnoreCase) && kv.Value != null) return kv.Value;
            return null;
        }

        static string Str(object o)
        {
            if (o == null) return "";
            if (o is string) return ((string)o).Trim();
            if (o is IDictionary || (o is IEnumerable)) return "";
            return Convert.ToString(o, CultureInfo.InvariantCulture).Trim();
        }

        static bool Num(object o, out double v)
        {
            v = 0;
            if (o == null || o is bool) return false;
            if (o is string) return double.TryParse((string)o, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v);
            try { v = Convert.ToDouble(o, CultureInfo.InvariantCulture); return !double.IsNaN(v) && !double.IsInfinity(v); }
            catch (Exception) { return false; }
        }

        static int Int(object o) { double v; return Num(o, out v) ? (int)Math.Max(int.MinValue / 2, Math.Min(int.MaxValue / 2, Math.Round(v))) : 0; }

        static IEnumerable<object> List(object o)
        {
            var e = o as IEnumerable;
            if (e == null || o is string || o is IDictionary) yield break;
            foreach (object x in e) yield return x;
        }

        public static Graph FromJsonText(string text)
        {
            object root;
            try { root = Graph.Json().DeserializeObject(text); }
            catch (Exception ex) { throw new InvalidDataException("This is not a readable JSON file: " + ex.Message); }
            var d = root as Dictionary<string, object>;
            object nodes = Pick(d, "nodes"), links = Pick(d, "edges", "links");
            if (d == null || nodes == null) throw new InvalidDataException("This JSON file holds no graph: it has no list named Nodes.");
            var first = List(nodes).FirstOrDefault() as Dictionary<string, object>;
            var firstLink = List(links).FirstOrDefault() as Dictionary<string, object>;
            if (first != null && Pick(first, "name") != null && Pick(first, "id") != null && (firstLink == null || (Pick(firstLink, "from") != null && Pick(firstLink, "to") != null)))
            {   // a graph of this program, or of the earlier word-graph programs
                var own = new Graph();
                try { own.FromJson(text); }
                catch (Exception ex) { throw new InvalidDataException("The graph in this JSON file could not be read: " + ex.Message); }
                return own;
            }

            // node-link JSON: {"nodes": [{"id": .., "label" or "name": ..}], "links" or "edges": [{"source": .., "target": ..}]}
            var g = new Graph();
            var byKey = new Dictionary<string, GNode>(StringComparer.Ordinal); var inOrder = new List<GNode>();
            bool levels = false;
            foreach (object o in List(nodes))
            {
                var nd = o as Dictionary<string, object>;
                string id = nd == null ? Str(o) : Str(Pick(nd, "id", "key", "name", "label"));
                string name = nd == null ? Str(o) : Str(Pick(nd, "label", "name", "title", "id"));
                if (name.Length == 0) { inOrder.Add(null); continue; }
                int level = Int(Pick(nd, "level", "layer", "group"));
                double x, y;
                bool at = Num(Pick(nd, "x"), out x) & Num(Pick(nd, "y"), out y);
                var n = g.AddNode(name, level >= 1 && level <= 5 ? level : 3, x, y, at);
                if (level >= 1 && level <= 5) levels = true;
                if (n.Note.Length == 0) n.Note = Str(Pick(nd, "note", "description"));
                if (n.Freq == 0) n.Freq = Math.Max(0, Int(Pick(nd, "freq", "frequency", "count")));
                if (id.Length > 0 && !byKey.ContainsKey(id)) byKey[id] = n;
                inOrder.Add(n);
            }
            Func<object, GNode> node = delegate(object o)
            {
                var od = o as Dictionary<string, object>;
                string key = od != null ? Str(Pick(od, "id", "key", "name")) : Str(o);
                GNode n; double v;
                if (byKey.TryGetValue(key, out n)) return n;
                if (od == null && Num(o, out v) && v >= 0 && v < inOrder.Count && v == Math.Floor(v)) return inOrder[(int)v];   // D3 writes the position in the list of nodes
                return null;
            };
            foreach (object o in List(links))
            {
                var ed = o as Dictionary<string, object>;
                if (ed == null) continue;
                GNode a = node(Pick(ed, "source", "from")), b = node(Pick(ed, "target", "to"));
                if (a == null || b == null || a == b) continue;
                bool isNew = g.FindEdge(a.Id, b.Id) == null && g.FindEdge(b.Id, a.Id) == null;
                var e = g.AddEdge(a, b, Graph.KindOf(Str(Pick(ed, "kind", "type"))), Str(Pick(ed, "label", "relation")));
                if (isNew && e != null) e.Count = Math.Max(0, Int(Pick(ed, "count", "weight", "value")));
            }
            if (g.Nodes.Count == 0) throw new InvalidDataException("This JSON file holds no terms.");
            if (!levels) LevelsFromLinks(g);
            g.D.Title = Str(Pick(d, "title", "name"));
            g.D.LevelNames = (string[])Graph.DefaultLevels.Clone();
            g.Reindex();
            g.Placed = false;   // places made elsewhere follow other rules than the rings
            return g;
        }

        // A graph from elsewhere says nothing about levels: a term that nothing leads to gets level 1, and every link leads
        // one level up, as far as level 5.
        public static void LevelsFromLinks(Graph g)
        {
            var depth = new Dictionary<int, int>();
            foreach (var n in g.Nodes) depth[n.Id] = 1;
            for (int round = 0; round < 6; round++)
            {
                bool changed = false;
                foreach (var e in g.Edges)
                {
                    int want = Math.Min(5, depth[e.From] + 1);
                    if (depth[e.To] < want) { depth[e.To] = want; changed = true; }
                }
                if (!changed) break;
            }
            foreach (var n in g.Nodes) n.Level = depth[n.Id];
        }

        // ----- GraphML -----
        static IEnumerable<XmlElement> Children(XmlNode parent, string name)
        {
            foreach (XmlNode c in parent.ChildNodes)
            {
                var e = c as XmlElement;
                if (e != null && e.LocalName == name) yield return e;
            }
        }

        static void Collect(XmlElement graph, List<XmlElement> nodes, List<XmlElement> edges, int depth)
        {
            foreach (XmlNode c in graph.ChildNodes)
            {
                var e = c as XmlElement;
                if (e == null) continue;
                if (e.LocalName == "edge") edges.Add(e);
                else if (e.LocalName == "node")
                {
                    nodes.Add(e);
                    if (depth < 16) foreach (var inner in Children(e, "graph")) Collect(inner, nodes, edges, depth + 1);   // a group of yEd holds a graph of its own
                }
            }
        }

        static Dictionary<string, string> Data(XmlElement el, Dictionary<string, string> keyName)
        {
            var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dt in Children(el, "data"))
            {
                string name;
                if (!keyName.TryGetValue(dt.GetAttribute("key"), out name)) name = dt.GetAttribute("key");
                if (!r.ContainsKey(name)) r[name] = dt.InnerText.Trim();
            }
            return r;
        }

        static string First(Dictionary<string, string> d, params string[] names)
        {
            foreach (string n in names) { string v; if (d.TryGetValue(n, out v) && v.Length > 0) return v; }
            return "";
        }

        public static Graph FromGraphML(string xml)
        {
            var doc = new XmlDocument(); doc.XmlResolver = null;
            try
            {
                using (var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null }))
                    doc.Load(r);
            }
            catch (XmlException ex) { throw new InvalidDataException("This is not a readable XML file: " + ex.Message); }
            var root = doc.DocumentElement;
            if (root == null || root.LocalName != "graphml") throw new InvalidDataException("This XML file is not a GraphML graph (its first element is \"" + (root == null ? "" : root.LocalName) + "\").");
            var keyName = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var k in Children(root, "key")) keyName[k.GetAttribute("id")] = k.GetAttribute("attr.name").Length > 0 ? k.GetAttribute("attr.name") : k.GetAttribute("id");
            var graph = Children(root, "graph").FirstOrDefault();
            if (graph == null) throw new InvalidDataException("This GraphML file holds no graph.");
            var nodes = new List<XmlElement>(); var edges = new List<XmlElement>();
            Collect(graph, nodes, edges, 0);

            var g = new Graph();
            var gd = Data(graph, keyName);
            g.D.Title = First(gd, "title", "name");
            g.D.Folder = First(gd, "folder"); g.D.Scanned = First(gd, "scanned");
            string[] ln = First(gd, "level_names").Split('|');
            g.D.LevelNames = ln.Length == 5 && ln.All(x => x.Trim().Length > 0) ? ln.Select(x => x.Trim()).ToArray() : (string[])Graph.DefaultLevels.Clone();
            string arrange = First(gd, "arrange");
            var byKey = new Dictionary<string, GNode>(StringComparer.Ordinal);
            bool levels = false, places = true;
            foreach (var el in nodes)
            {
                var d = Data(el, keyName);
                string id = el.GetAttribute("id"), name = First(d, "label", "name", "title");
                if (name.Length == 0)
                {   // yEd keeps the name inside its drawing data
                    var lab = el.GetElementsByTagName("*").OfType<XmlElement>().FirstOrDefault(q => q.LocalName == "NodeLabel");
                    if (lab != null) name = lab.InnerText.Trim();
                }
                if (name.Length == 0) name = id;
                if (name.Length == 0) continue;
                int level = Int(First(d, "level", "layer"));
                double x, y;
                bool at = Num(First(d, "x"), out x) & Num(First(d, "y"), out y);
                var n = g.AddNode(name, level >= 1 && level <= 5 ? level : 3, x, y, at);
                if (level >= 1 && level <= 5) levels = true;
                if (!at) places = false;
                if (!byKey.ContainsKey(id)) byKey[id] = n;
                if (n.Note.Length == 0) n.Note = First(d, "note", "description");
                if (n.Freq == 0) n.Freq = Math.Max(0, Int(First(d, "frequency", "freq")));
                if (!n.Pinned) n.Pinned = First(d, "pinned").ToLowerInvariant() == "true";
                string forms = First(d, "other_forms"), example = First(d, "example");
                if (forms.Length > 0 && n.Forms == null) n.Forms = forms.Split('|').Select(q => q.Trim()).Where(q => q.Length > 0).ToList();
                if (example.Length > 0 && n.Examples == null) n.Examples = new List<Example> { new Example { Text = example } };
            }
            foreach (var el in edges)
            {
                GNode a, b;
                if (!byKey.TryGetValue(el.GetAttribute("source"), out a) || !byKey.TryGetValue(el.GetAttribute("target"), out b) || a == b) continue;
                var d = Data(el, keyName);
                bool isNew = g.FindEdge(a.Id, b.Id) == null && g.FindEdge(b.Id, a.Id) == null;
                var e = g.AddEdge(a, b, Graph.KindOf(First(d, "kind", "type")), First(d, "label", "relation"));
                if (!isNew || e == null) continue;
                e.Count = Math.Max(0, Int(First(d, "count", "weight")));
                string why = First(d, "sentence");
                if (why.Length > 0) e.Why = new Example { Text = why };
            }
            if (g.Nodes.Count == 0) throw new InvalidDataException("This GraphML file holds no terms.");
            if (!levels) LevelsFromLinks(g);
            g.Reindex();
            // only a file written by this program says how its places are meant; places made elsewhere follow other rules
            g.Placed = places && Array.IndexOf(GraphView.ArrangeNames, arrange) >= 0;
            g.D.Arrange = g.Placed ? arrange : null;
            return g;
        }

        // ----- tables -----
        public static List<string[]> ParseCsv(string text, char sep)
        {
            var rows = new List<string[]>(); var row = new List<string>(); var cell = new StringBuilder();
            bool quoted = false, any = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quoted = false; }
                    else cell.Append(c);
                }
                else if (c == '"' && cell.Length == 0) { quoted = true; any = true; }
                else if (c == sep) { row.Add(cell.ToString()); cell.Length = 0; any = true; }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    if (any || cell.Length > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
                    row.Clear(); cell.Length = 0; any = false;
                }
                else cell.Append(c);
            }
            if (any || cell.Length > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
            return rows;
        }

        static char Separator(string text)
        {
            int end = text.IndexOf('\n'); string line = end < 0 ? text : text.Substring(0, end);
            int comma = line.Count(c => c == ','), semi = line.Count(c => c == ';'), tab = line.Count(c => c == '\t');
            return tab > comma && tab >= semi ? '\t' : semi > comma ? ';' : ',';
        }

        static int Col(string[] head, params string[] names)
        {
            for (int i = 0; i < head.Length; i++)
            {
                string h = Regex.Replace(head[i].Trim().Trim('\uFEFF').ToLowerInvariant(), @"[\s_\-]+", " ");
                if (Array.IndexOf(names, h) >= 0) return i;
            }
            return -1;
        }

        static readonly string[] FromNames = { "from", "source", "simpler", "simpler term", "parent", "from term", "term 1", "a" };
        static readonly string[] ToNames = { "to", "target", "advanced", "more advanced", "more advanced term", "child", "to term", "term 2", "b" };
        static readonly string[] TermNames = { "term", "name", "label", "word", "node", "id" };

        // a cell as it was written: the apostrophe that keeps a spreadsheet from reading a formula is taken off again
        static string Val(string[] row, int i)
        {
            if (i < 0 || i >= row.Length) return "";
            string s = row[i].Trim();
            return s.Length > 1 && s[0] == '\'' && "=+-@".IndexOf(s[1]) >= 0 ? s.Substring(1) : s;
        }

        static void ReadTerms(Graph g, List<string[]> rows, ref bool levels, string[] levelNames)
        {
            if (rows.Count == 0) return;
            string[] h = rows[0];
            int cLevelName = Col(h, "level name");
            int cTerm = Col(h, TermNames), cLevel = Col(h, "level"), cNote = Col(h, "note", "description"), cFreq = Col(h, "frequency", "freq", "count"), cForms = Col(h, "other forms"), cEx = Col(h, "example", "sentence");
            if (cTerm < 0) return;
            for (int r = 1; r < rows.Count; r++)
            {
                string name = Val(rows[r], cTerm);
                if (name.Length == 0) continue;
                int level = Int(Val(rows[r], cLevel));
                bool known = g.Find(name) != null;
                var n = g.AddNode(name, level >= 1 && level <= 5 ? level : 3, 0, 0, false);
                if (known) continue;
                if (level >= 1 && level <= 5)
                {
                    levels = true;
                    string ln = Val(rows[r], cLevelName);
                    if (ln.Length > 0 && levelNames[level - 1] == null) levelNames[level - 1] = ln;     // the table names the level of every term
                }
                n.Note = Val(rows[r], cNote); n.Freq = Math.Max(0, Int(Val(rows[r], cFreq)));
                string forms = Val(rows[r], cForms), ex = Val(rows[r], cEx);
                if (forms.Length > 0) n.Forms = forms.Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (ex.Length > 0) n.Examples = new List<Example> { new Example { Text = ex } };
            }
        }

        static void ReadLinks(Graph g, List<string[]> rows)
        {
            if (rows.Count == 0) return;
            string[] h = rows[0];
            int cFrom = Col(h, FromNames), cTo = Col(h, ToNames), cKind = Col(h, "kind", "type"), cLabel = Col(h, "label", "relation"), cCount = Col(h, "count", "weight"), cWhy = Col(h, "sentence", "example");
            int start = 1;
            if (cFrom < 0 || cTo < 0)
            {   // no heading: the first two columns are the two terms of a link
                cFrom = 0; cTo = 1; cKind = -1; cLabel = h.Length > 2 ? 2 : -1; cCount = cWhy = -1; start = 0;
            }
            for (int r = start; r < rows.Count; r++)
            {
                string a = Val(rows[r], cFrom), b = Val(rows[r], cTo);
                if (a.Length == 0 || b.Length == 0) continue;
                GNode na = g.AddNode(a, 3, 0, 0, false), nb = g.AddNode(b, 3, 0, 0, false);
                if (na == nb) continue;
                bool isNew = g.FindEdge(na.Id, nb.Id) == null && g.FindEdge(nb.Id, na.Id) == null;
                var e = g.AddEdge(na, nb, Graph.KindOf(Val(rows[r], cKind)), Val(rows[r], cLabel));
                if (!isNew || e == null) continue;
                e.Count = Math.Max(0, Int(Val(rows[r], cCount)));
                string why = Val(rows[r], cWhy);
                if (why.Length > 0) e.Why = new Example { Text = why };
            }
        }

        static string Sibling(string path, string from, string to)
        {
            if (!path.EndsWith(from, StringComparison.OrdinalIgnoreCase)) return null;
            string other = path.Substring(0, path.Length - from.Length) + to;
            return File.Exists(other) ? other : null;
        }

        public static Graph FromCsvFile(string path, string text)
        {
            var rows = ParseCsv(text, Separator(text));
            if (rows.Count == 0) throw new InvalidDataException("The table is empty.");
            bool links = Col(rows[0], FromNames) >= 0 && Col(rows[0], ToNames) >= 0, terms = !links && Col(rows[0], TermNames) >= 0;
            if (!links && !terms && rows[0].Length < 2) throw new InvalidDataException("This is not a table of links: it needs two columns, the two terms of each link (or columns named from and to), or a column named term.");
            var g = new Graph();
            bool levels = false;
            var levelNames = new string[5];
            if (terms)
            {
                ReadTerms(g, rows, ref levels, levelNames);
                string other = Sibling(path, ".terms.csv", ".links.csv");
                if (other != null) { string t = File.ReadAllText(other, Encoding.UTF8); ReadLinks(g, ParseCsv(t, Separator(t))); }
            }
            else
            {
                string other = Sibling(path, ".links.csv", ".terms.csv");
                if (other != null) { string t = File.ReadAllText(other, Encoding.UTF8); ReadTerms(g, ParseCsv(t, Separator(t)), ref levels, levelNames); }
                ReadLinks(g, rows);
            }
            if (g.Nodes.Count == 0) throw new InvalidDataException("The table holds no terms.");
            if (!levels) LevelsFromLinks(g);
            g.D.LevelNames = Enumerable.Range(0, 5).Select(i => levelNames[i] ?? Graph.DefaultLevels[i]).ToArray();
            g.Reindex();
            g.Placed = false;
            return g;
        }

        // ---------- writing ----------
        // Writes the graph in the form its file name asks for. Returns what was written, for the status line.
        public static string Write(Graph g, string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".graphml" || ext == ".xml") { File.WriteAllBytes(path, ToGraphML(g)); return path; }
            if (ext == ".csv")
            {
                string[] two = CsvNames(path);
                File.WriteAllText(two[0], TermsCsv(g), new UTF8Encoding(true));    // with the mark that lets a spreadsheet read the letters right
                File.WriteAllText(two[1], LinksCsv(g), new UTF8Encoding(true));
                return two[0] + " and " + Path.GetFileName(two[1]);
            }
            File.WriteAllText(path, Pretty(g.ToJson()), new UTF8Encoding(false));
            return path;
        }

        public static string[] CsvNames(string path)
        {
            string b = Regex.Replace(path, @"(\.(terms|links))?\.csv$", "", RegexOptions.IgnoreCase);
            return new[] { b + ".terms.csv", b + ".links.csv" };
        }

        // The same JSON with line breaks: one term, one link, one document per line, so that the file can be read and compared.
        public static string Pretty(string json)
        {
            var sb = new StringBuilder(json.Length + json.Length / 20);
            int depth = 0; bool inString = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length) sb.Append(json[++i]);
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; sb.Append(c); }
                else if (c == '{' || c == '[')
                {
                    depth++; sb.Append(c);
                    bool empty = i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']');
                    if (depth <= 2 && !empty) { sb.Append('\n'); sb.Append(' ', depth); }
                }
                else if (c == '}' || c == ']')
                {
                    depth--;
                    bool empty = i > 0 && (json[i - 1] == '{' || json[i - 1] == '[');
                    if (depth <= 1 && !empty) { sb.Append('\n'); sb.Append(' ', depth); }
                    sb.Append(c);
                }
                else if (c == ',') { sb.Append(c); if (depth <= 2) { sb.Append('\n'); sb.Append(' ', depth); } }
                else sb.Append(c);
            }
            sb.Append('\n');
            return sb.ToString();
        }

        // text that XML can hold
        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = c == '\t' || c == '\n' || c == '\r' || (c >= ' ' && c < 0xD800) || (c >= 0xE000 && c <= 0xFFFD);
                if (!ok && char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { if (sb != null) { sb.Append(c); sb.Append(s[i + 1]); } i++; continue; }
                if (!ok && sb == null) { sb = new StringBuilder(s.Length); sb.Append(s, 0, i); }
                if (sb != null) sb.Append(ok ? c : ' ');
            }
            return sb == null ? s : sb.ToString();
        }

        static string D(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        public static byte[] ToGraphML(Graph g)
        {
            var ms = new MemoryStream();
            using (var w = XmlWriter.Create(ms, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) }))
            {
                const string ns = "http://graphml.graphdrawing.org/xmlns";
                w.WriteStartDocument();
                w.WriteStartElement("graphml", ns);
                Action<string, string, string, string> key = delegate(string id, string on, string name, string type)
                {
                    w.WriteStartElement("key", ns); w.WriteAttributeString("id", id); w.WriteAttributeString("for", on);
                    w.WriteAttributeString("attr.name", name); w.WriteAttributeString("attr.type", type); w.WriteEndElement();
                };
                Action<string, string> data = delegate(string id, string value)
                {
                    if (string.IsNullOrEmpty(value)) return;
                    w.WriteStartElement("data", ns); w.WriteAttributeString("key", id); w.WriteString(Clean(value)); w.WriteEndElement();
                };
                key("g_title", "graph", "title", "string"); key("g_levels", "graph", "level_names", "string"); key("g_arrange", "graph", "arrange", "string");
                key("g_folder", "graph", "folder", "string"); key("g_scanned", "graph", "scanned", "string");
                key("label", "node", "label", "string"); key("level", "node", "level", "int"); key("level_name", "node", "level_name", "string");
                key("frequency", "node", "frequency", "int"); key("documents", "node", "documents", "int"); key("note", "node", "note", "string");
                key("other_forms", "node", "other_forms", "string"); key("example", "node", "example", "string");
                key("x", "node", "x", "double"); key("y", "node", "y", "double"); key("pinned", "node", "pinned", "boolean");
                key("kind", "edge", "kind", "string"); key("e_label", "edge", "label", "string"); key("count", "edge", "count", "int"); key("sentence", "edge", "sentence", "string");
                w.WriteStartElement("graph", ns); w.WriteAttributeString("id", "G"); w.WriteAttributeString("edgedefault", "directed");
                data("g_title", g.D.Title); data("g_levels", string.Join("|", Enumerable.Range(1, 5).Select(l => g.LevelName(l).Replace('|', '/')).ToArray()));
                data("g_arrange", g.D.Arrange); data("g_folder", g.D.Folder); data("g_scanned", g.D.Scanned);
                foreach (var n in g.Nodes)
                {
                    w.WriteStartElement("node", ns); w.WriteAttributeString("id", "n" + n.Id);
                    data("label", n.Name); data("level", n.Level.ToString()); data("level_name", g.LevelName(n.Level));
                    if (n.Freq > 0) data("frequency", n.Freq.ToString());
                    if (n.Docs != null && n.Docs.Count > 0) data("documents", n.Docs.Count.ToString());
                    data("note", n.Note);
                    if (n.Forms != null && n.Forms.Count > 0) data("other_forms", string.Join(" | ", n.Forms.ToArray()));
                    if (n.Examples != null && n.Examples.Count > 0) data("example", n.Examples[0].Text);
                    data("x", D(n.X)); data("y", D(n.Y));
                    if (n.Pinned) data("pinned", "true");
                    w.WriteEndElement();
                }
                int k = 0;
                foreach (var e in g.Edges)
                {
                    w.WriteStartElement("edge", ns); w.WriteAttributeString("id", "e" + (++k)); w.WriteAttributeString("source", "n" + e.From); w.WriteAttributeString("target", "n" + e.To);
                    data("kind", e.Kind); data("e_label", e.Label);
                    if (e.Count > 0) data("count", e.Count.ToString());
                    if (e.Why != null) data("sentence", e.Why.Text);
                    w.WriteEndElement();
                }
                w.WriteEndElement(); w.WriteEndElement(); w.WriteEndDocument();
            }
            return ms.ToArray();
        }

        static string Cell(string s)
        {
            s = (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            if (s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0) s = "'" + s;      // a spreadsheet must not take the cell for a formula
            return s.IndexOfAny(new[] { ',', '"', '\n', ';', '\t' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        static string Line(params string[] cells) { return string.Join(",", cells.Select(Cell).ToArray()) + "\r\n"; }

        public static string TermsCsv(Graph g)
        {
            var sb = new StringBuilder();
            sb.Append(Line("term", "level", "level_name", "frequency", "documents", "built_on", "leads_to", "note", "other_forms", "example"));
            foreach (var n in g.Nodes.OrderBy(x => x.Level).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                sb.Append(Line(n.Name, n.Level.ToString(), g.LevelName(n.Level), n.Freq > 0 ? n.Freq.ToString() : "", n.Docs != null && n.Docs.Count > 0 ? n.Docs.Count.ToString() : "",
                    string.Join(" | ", g.Simpler(n).Select(x => x.Name).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray()),
                    string.Join(" | ", g.Advanced(n).Select(x => x.Name).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray()),
                    n.Note, n.Forms == null ? "" : string.Join(" | ", n.Forms.ToArray()), n.Examples != null && n.Examples.Count > 0 ? n.Examples[0].Text : ""));
            return sb.ToString();
        }

        public static string LinksCsv(Graph g)
        {
            var sb = new StringBuilder();
            sb.Append(Line("from", "to", "kind", "label", "count", "sentence"));
            foreach (var e in g.Edges)
            {
                GNode a = g.Get(e.From), b = g.Get(e.To);
                if (a == null || b == null) continue;
                sb.Append(Line(a.Name, b.Name, Graph.KindName(e.Kind), e.Label, e.Count > 0 ? e.Count.ToString() : "", e.Why != null ? e.Why.Text : ""));
            }
            return sb.ToString();
        }

        // A picture of the whole graph as it is arranged, without the window.
        public static void WritePicture(Graph g, int arrange, string path, int width, int height, string select)
        {
            using (var v = new GraphView { G = g, Size = new Size(width, height) })
            using (var bmp = new Bitmap(width, height))
            {
                v.Arrange = arrange; v.Freeze(); v.Fit();
                v.RenderTo(bmp, 1); v.Fit();                 // the first drawing tells how tall the legend is
                if (!string.IsNullOrEmpty(select)) v.Selected = g.Find(select);
                v.RenderTo(bmp, 1);
                bmp.Save(path, ImageFormat.Png);
            }
        }

        // ---------- merging ----------
        // Adds the terms and links of another graph to this one. A term both graphs have (same name, or same abbreviation)
        // stays as it is here and only takes over what it lacks; its links are added.
        public static MergeResult Merge(Graph into, Graph from, Action<GNode> place)
        {
            var r = new MergeResult();
            // the documents of the other graph, added to the list of this one
            var docMap = new int[from.D.Sources.Count];
            for (int i = 0; i < docMap.Length; i++)
            {
                string full = from.SourcePath(i);
                int at = -1;
                for (int k = 0; k < into.D.Sources.Count && at < 0; k++) if (full.Length > 0 && string.Equals(into.SourcePath(k), full, StringComparison.OrdinalIgnoreCase)) at = k;
                if (at < 0)
                {
                    var s = from.D.Sources[i];
                    string keep = full.Length > 0 ? full : s.Path;
                    string root = into.D.Folder.Length > 0 ? into.D.Folder.TrimEnd('\\') + "\\" : "";
                    if (root.Length > 1 && keep.StartsWith(root, StringComparison.OrdinalIgnoreCase)) keep = keep.Substring(root.Length);
                    into.D.Sources.Add(new Source { Path = keep, Pages = s.Pages, Words = s.Words, Read = s.Read });
                    at = into.D.Sources.Count - 1;
                }
                docMap[i] = at;
            }
            Func<Example, Example> ex = delegate(Example e) { return e == null ? null : new Example { Text = e.Text, Page = e.Page, Doc = e.Doc >= 0 && e.Doc < docMap.Length ? docMap[e.Doc] : -1 }; };
            var map = new Dictionary<int, GNode>();
            foreach (var n in from.Nodes)
            {
                var have = into.Find(n.Name);
                bool isNew = have == null;
                if (isNew)
                {
                    have = into.AddNode(n.Name, n.Level, 0, 0, false);
                    if (have == null) continue;
                    have.Note = n.Note; r.Terms++;
                    if (place != null) place(have);
                }
                else r.Known++;
                if (have.Note.Length == 0) have.Note = n.Note;
                if (have.Freq == 0 && n.Freq > 0)
                {
                    have.Freq = n.Freq;
                    if (n.Docs != null) have.Docs = n.Docs.Where(d => d[0] >= 0 && d[0] < docMap.Length).Select(d => new[] { docMap[d[0]], d[1] }).ToList();
                }
                if ((have.Examples == null || have.Examples.Count == 0) && n.Examples != null) have.Examples = n.Examples.Select(ex).ToList();
                if ((have.Forms == null || have.Forms.Count == 0) && n.Forms != null) have.Forms = new List<string>(n.Forms);
                map[n.Id] = have;
            }
            foreach (var e in from.Edges)
            {
                GNode a, b;
                if (!map.TryGetValue(e.From, out a) || !map.TryGetValue(e.To, out b) || a == b) continue;
                if (into.FindEdge(a.Id, b.Id) != null || into.FindEdge(b.Id, a.Id) != null) continue;
                var ne = into.AddEdge(a, b, e.Kind, e.Label);
                if (ne == null) continue;
                ne.Count = e.Count; ne.Why = ex(e.Why); r.Links++;
            }
            into.Reindex();
            return r;
        }
    }
}
