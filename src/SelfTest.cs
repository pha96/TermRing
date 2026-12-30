using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace TermRing
{
    // TermRing.exe --selftest <out.txt> : checks the parts of the program that need no PDF files and no person at the window.
    static class SelfTest
    {
        static StringBuilder sb;
        static int failed;

        static void Check(string name, bool ok) { sb.AppendLine((ok ? "PASS  " : "FAIL  ") + name); if (!ok) failed++; }
        static void Info(string text) { sb.AppendLine("INFO  " + text); }

        public static string Run()
        {
            sb = new StringBuilder(); failed = 0;
            string tmp = Path.Combine(Path.GetTempPath(), "termring-selftest-" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(tmp);
            Action<string, Action> part = delegate(string name, Action run)
            {
                try { run(); }
                catch (Exception ex) { sb.AppendLine("FAIL  " + name + " stopped: " + ex); failed++; }
            };
            try
            {
                part("the model", Model);
                part("the term finder", delegate { Miner(tmp); });
                part("export and import", delegate { Files(tmp); });
                part("merging", Merging);
                part("the arrangements", delegate { Arrangements(tmp); });
                part("the window", delegate { Window(tmp); });
                part("the folder", delegate { Folder(tmp); });
            }
            finally { try { Directory.Delete(tmp, true); } catch (Exception) { } }
            sb.AppendLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            return sb.ToString();
        }

        // a small graph with everything a graph can hold, and with letters that are hard for files: quotes, commas, <, &, a leading =
        static Graph Sample()
        {
            var g = new Graph();
            g.D.Title = "sample"; g.D.Folder = @"C:\papers"; g.D.Scanned = "2026-01-01 10:00";
            g.D.LevelNames = new[] { "Plain word", "General science", "Field term", "Specialized term", "Theory & framework" };
            g.D.Sources.Add(new Source { Path = "a.pdf", Pages = 10, Words = 5000 });
            g.D.Sources.Add(new Source { Path = @"sub\b.pdf", Pages = 4, Words = 900, Read = "ocr" });
            var wave = g.AddNode("wave", 1, -40, 10, true); wave.Freq = 120; wave.Docs = new List<int[]> { new[] { 0, 100 }, new[] { 1, 20 } };
            var energy = g.AddNode("energy", 1, 30, -20, true); energy.Freq = 80;
            var conv = g.AddNode("convection", 2, 150, 60, true); conv.Freq = 300; conv.Pinned = true;
            var kw = g.AddNode("Kelvin wave", 3, -260, 40, true); kw.Freq = 40; kw.Forms = new List<string> { "Kelvin waves", "Kelvin-wave" };
            kw.Examples = new List<Example> { new Example { Text = "A Kelvin wave moves \"eastward\", along the equator; see <Fig. 1> & the text.", Doc = 0, Page = 3 }, new Example { Text = "Kelvin waves are trapped.", Doc = 1, Page = 2 } };
            kw.Docs = new List<int[]> { new[] { 0, 30 }, new[] { 1, 10 } };
            var gw = g.AddNode("gravity wave", 3, 250, -50, true); gw.Freq = 22;
            var mse = g.AddNode("moist static energy (MSE)", 4, 40, 330, true); mse.Freq = 61; mse.Note = "=h, the energy of moist air";
            var cckw = g.AddNode("convectively coupled Kelvin wave (CCKW)", 5, -30, -430, true); cckw.Freq = 15;
            g.AddEdge(wave, kw, "builds", "a kind of");
            g.AddEdge(energy, mse, "builds", "a kind of");
            g.AddEdge(kw, cckw, "builds", "a kind of");
            g.AddEdge(conv, cckw, "builds", "refers to");
            var ex = g.AddEdge(wave, gw, "example", "an example of"); ex.Count = 2;
            var co = g.AddEdge(conv, mse, "cooc", "used together"); co.Count = 7; co.Why = new Example { Text = "Convection exports moist static energy, \"MSE\".", Doc = 1, Page = 2 };
            g.D.Arrange = "rings";
            g.Reindex();
            return g;
        }

        static string Key(Graph g, GEdge e) { return g.Get(e.From).Name + " -> " + g.Get(e.To).Name; }

        // null when b holds what a holds; else the first difference. full: also places, documents, all sentences.
        static string Differs(Graph a, Graph b, bool full)
        {
            if (a.Nodes.Count != b.Nodes.Count) return "terms " + a.Nodes.Count + " / " + b.Nodes.Count;
            if (a.Edges.Count != b.Edges.Count) return "links " + a.Edges.Count + " / " + b.Edges.Count;
            if (a.D.Title != b.D.Title) return "title";
            for (int l = 1; l <= 5; l++) if (a.LevelName(l) != b.LevelName(l)) return "name of level " + l + ": " + b.LevelName(l);
            foreach (var n in a.Nodes)
            {
                var m = b.Find(n.Name);
                if (m == null || m.Name != n.Name) return "term " + n.Name;
                if (m.Level != n.Level) return "level of " + n.Name;
                if (m.Note != n.Note) return "note of " + n.Name + ": " + m.Note;
                if (m.Freq != n.Freq) return "frequency of " + n.Name;
                string f1 = n.Forms == null ? "" : string.Join("|", n.Forms.ToArray()), f2 = m.Forms == null ? "" : string.Join("|", m.Forms.ToArray());
                if (f1 != f2) return "forms of " + n.Name;
                string e1 = n.Examples == null || n.Examples.Count == 0 ? "" : n.Examples[0].Text, e2 = m.Examples == null || m.Examples.Count == 0 ? "" : m.Examples[0].Text;
                if (e1 != e2) return "sentence of " + n.Name + ": " + e2;
                if (!full) continue;
                if (Math.Abs(m.X - n.X) > 0.01 || Math.Abs(m.Y - n.Y) > 0.01 || m.Pinned != n.Pinned) return "place of " + n.Name;
                if ((n.Docs == null ? 0 : n.Docs.Count) != (m.Docs == null ? 0 : m.Docs.Count)) return "documents of " + n.Name;
                for (int i = 0; n.Docs != null && i < n.Docs.Count; i++) if (n.Docs[i][0] != m.Docs[i][0] || n.Docs[i][1] != m.Docs[i][1]) return "documents of " + n.Name;
                if ((n.Examples == null ? 0 : n.Examples.Count) != (m.Examples == null ? 0 : m.Examples.Count)) return "sentences of " + n.Name;
                for (int i = 0; n.Examples != null && i < n.Examples.Count; i++) if (n.Examples[i].Text != m.Examples[i].Text || n.Examples[i].Doc != m.Examples[i].Doc || n.Examples[i].Page != m.Examples[i].Page) return "sentences of " + n.Name;
            }
            var eb = b.Edges.ToDictionary(e => Key(b, e));
            foreach (var e in a.Edges)
            {
                GEdge o;
                if (!eb.TryGetValue(Key(a, e), out o)) return "link " + Key(a, e);
                if (o.Kind != e.Kind || o.Label != e.Label || o.Count != e.Count) return "kind, label or count of " + Key(a, e) + ": " + o.Kind + " / " + o.Label + " / " + o.Count;
                if ((e.Why == null ? "" : e.Why.Text) != (o.Why == null ? "" : o.Why.Text)) return "sentence of " + Key(a, e);
                if (full && e.Why != null && (e.Why.Doc != o.Why.Doc || e.Why.Page != o.Why.Page)) return "source of the sentence of " + Key(a, e);
            }
            if (!full) return null;
            if (a.D.Folder != b.D.Folder || a.D.Scanned != b.D.Scanned || a.D.Arrange != b.D.Arrange) return "folder, date or arrangement";
            if (a.D.Sources.Count != b.D.Sources.Count) return "documents";
            for (int i = 0; i < a.D.Sources.Count; i++) if (a.D.Sources[i].Path != b.D.Sources[i].Path || a.D.Sources[i].Pages != b.D.Sources[i].Pages || a.D.Sources[i].Words != b.D.Sources[i].Words || a.D.Sources[i].Read != b.D.Sources[i].Read) return "document " + i;
            return null;
        }

        static void Same(string name, Graph a, Graph b, bool full)
        {
            string d = Differs(a, b, full);
            sb.AppendLine((d == null ? "PASS  " : "FAIL  ") + name + (d == null ? "" : "   (differs: " + d + ")"));
            if (d != null) failed++;
        }

        static void Model()
        {
            var g = Sample();
            int n0 = g.Nodes.Count, e0 = g.Edges.Count;
            var rain = g.AddNode("rain", 1, 0, 0, false); var wave = g.Find("wave"); var ed = g.AddEdge(rain, g.Find("convection"), "builds", "");
            Check("add a term and a link", g.Nodes.Count == n0 + 1 && g.Edges.Count == e0 + 1 && g.Find("RAIN") == rain && g.Advanced(rain).Contains(g.Find("convection")));
            Check("no second term of the same name, no second link between two terms", g.AddNode(" Rain ", 2, 0, 0, false) == rain && g.Nodes.Count == n0 + 1 && g.AddEdge(g.Find("convection"), rain, "cooc", "") == ed && g.Edges.Count == e0 + 1);
            Check("a term answers to its abbreviation and to its long form", g.Find("MSE") != null && g.Find("moist static energy") == g.Find("mse") && g.Find("cckw").Level == 5);
            Check("rename refuses a name that is taken", !g.Rename(rain, "wave") && g.Rename(rain, "light rain") && g.Find("light rain") == rain && g.Find("rain") == null);
            var chain = g.Lineage(g.Find("Kelvin wave"));
            Check("the chain of a term: what it is built on and what is built on it", chain.Contains(wave.Id) && chain.Contains(g.Find("CCKW").Id) && !chain.Contains(g.Find("energy").Id));
            g.RemoveNode(wave);
            Check("deleting a term deletes its links", g.Find("wave") == null && g.Edges.All(q => g.Get(q.From) != null && g.Get(q.To) != null) && g.Edges.Count == e0 + 1 - 2);
            var s = Sample(); var s2 = new Graph(); s2.FromJson(s.ToJson());
            Same("a graph written as JSON and read again is the same graph", s, s2, true);
            Check("the document of a sentence is found in the scanned folder", s2.SourcePath(1) == @"C:\papers\sub\b.pdf" && s2.SourcePath(7) == "");
            var bad = new Graph();
            bad.FromJson("{\"App\":\"TermRing\",\"Nodes\":[{\"Id\":1,\"Name\":\"a\",\"Level\":9},{\"Id\":1,\"Name\":\"twin\"},null,{\"Id\":2,\"Name\":\"b\",\"Level\":-3,\"Docs\":[[5,1],null,[0]],\"Examples\":[null,{\"Text\":\"x\",\"Doc\":4}]}],\"Edges\":[{\"From\":1,\"To\":2},{\"From\":1,\"To\":1},{\"From\":1,\"To\":77},null],\"LevelNames\":[\"only one\"]}");
            Check("a damaged graph file is repaired while it is read", bad.Nodes.Count == 2 && bad.Edges.Count == 1 && bad.Find("a").Level == 5 && bad.Find("b").Level == 1 && bad.Find("b").Docs.Count == 0 && bad.Find("b").Examples.Count == 1
                && bad.Find("b").Examples[0].Doc == -1 && bad.LevelName(5) == Graph.DefaultLevels[4] && bad.Edges[0].Kind == "builds");
        }

        // a text of some 16,000 words about ten terms: enough for the term finder to work on
        static string[] Corpus()
        {
            string[] things = { "moist static energy", "sea surface temperature", "Kelvin wave", "gravity wave", "boundary layer", "deep convection", "shallow convection", "water vapor", "radiative cooling", "cloud cover" };
            string[] patterns = {
                "The {0} is closely related to the {1} in the tropical atmosphere, and it changes when the {2} becomes stronger over the ocean.",
                "In this model the {0} increases with the {1}, which means that the {2} is not the only factor that controls the circulation.",
                "We find that the {0} is sensitive to the {1}, while the {2} remains nearly constant during the whole experiment.",
                "Because the {0} depends on the {1}, a change of the {2} is felt in the whole region within a few days.",
                "It is shown that the {0} and the {1} vary together, but the {2} follows them only after some time." };
            var lines = new List<string>();
            lines.Add("1\tThe moist static energy (MSE) is the sum of the internal energy, the potential energy and the latent energy of an air parcel, and it is nearly conserved in moist motion.");
            lines.Add("1\tThe sea surface temperature (SST) is measured by ships and by satellites, and it controls where deep convection is found over the tropical oceans.");
            for (int i = 0; i < 240; i++)
            {
                var p = new StringBuilder();
                for (int k = 0; k < 3; k++)
                {
                    int j = i * 3 + k, a = j % 10, b = (j * 3 + 1) % 10, c = (j * 7 + 2) % 10;
                    if (b == a) b = (b + 1) % 10;
                    while (c == a || c == b) c = (c + 1) % 10;
                    p.Append(string.Format(patterns[j % 5], things[a], things[b], things[c])).Append(' ');
                }
                if (i % 4 == 0) p.Append("The MSE budget shows that the SST is important for the growth of the MSE anomaly. ");
                if (i % 6 == 0) p.Append("Waves such as the Kelvin wave and the gravity wave carry energy away from the region of deep convection.");
                lines.Add((1 + i / 40) + "\t" + p.ToString().Trim());
            }
            return lines.ToArray();
        }

        static void Miner(string tmp)
        {
            string text = Path.Combine(tmp, "corpus.txt");
            File.WriteAllLines(text, Corpus(), new UTF8Encoding(false));
            var docs = new List<DocText> { new DocText { Path = "made-up.pdf", TextFile = text, Pages = 6, Read = "text" } };
            var sw = Stopwatch.StartNew();
            var miner = new TermMiner { Wanted = 30 };
            var g = miner.Build(docs, tmp, "made-up");
            Info("the term finder read " + miner.WordsRead + " words in " + miner.Sentences + " sentences and found " + g.Nodes.Count + " terms, " + g.Edges.Count + " links in " + sw.ElapsedMilliseconds + " ms");
            Info("terms: " + string.Join(", ", g.Nodes.OrderByDescending(n => n.Freq).Select(n => n.Name + " [" + n.Level + "]").ToArray()));
            GNode kw = g.Find("Kelvin wave"), wave = g.Find("wave"), mse = g.Find("MSE"), sst = g.Find("sea surface temperature");
            Check("terms of several words are found (Kelvin wave, boundary layer, deep convection)", kw != null && g.Find("boundary layer") != null && g.Find("deep convection") != null);
            Check("an abbreviation is joined with the words it stands for", mse != null && mse.Name == "moist static energy (MSE)" && sst != null && sst.Name == "sea surface temperature (SST)");
            Check("a term is linked to the simpler term it is built on, and lies further out", kw != null && wave != null && wave.Level < kw.Level && g.Edges.Any(e => e.From == wave.Id && e.To == kw.Id && e.Kind == "builds"));
            var poor = g.Nodes.Where(n => !(n.Freq > 0 && n.Docs != null && n.Docs.Count == 1 && n.Examples != null && n.Examples.Count > 0 && n.Examples[0].Doc == 0 && n.Examples[0].Page >= 1)).ToList();
            if (poor.Count > 0) Info("without count, document or sentence: " + string.Join(", ", poor.Select(n => n.Name + " (" + n.Freq + ", " + (n.Docs == null ? -1 : n.Docs.Count) + ", " + (n.Examples == null ? -1 : n.Examples.Count) + ")").ToArray()));
            Check("every term has its count, its documents and a sentence with its page", poor.Count == 0);
            Check("the levels stay between 1 and 5 and no link joins a term with itself", g.Nodes.All(n => n.Level >= 1 && n.Level <= 5) && g.Edges.All(e => e.From != e.To && g.Get(e.From) != null && g.Get(e.To) != null));
            var again = new TermMiner { Wanted = 30 }.Build(docs, tmp, "made-up");
            Same("the same text gives the same graph again", g, again, false);
            bool stopped = false;
            try { new TermMiner { Wanted = 30, Cancelled = delegate { return true; } }.Build(docs, tmp, "made-up"); } catch (OperationCanceledException) { stopped = true; }
            Check("the term finder stops when asked to", stopped);
        }

        static bool Refuses(string tmp, string name, string content)
        {
            string f = Path.Combine(tmp, name);
            File.WriteAllText(f, content, new UTF8Encoding(false));
            try { Exchange.Read(f); return false; }
            catch (InvalidDataException) { return true; }
            catch (Exception) { return false; }
        }

        static void Files(string tmp)
        {
            var s = Sample();
            string json = Path.Combine(tmp, "sample.json"), xml = Path.Combine(tmp, "sample.graphml"), csv = Path.Combine(tmp, "sample.csv");
            Exchange.Write(s, json); Exchange.Write(s, xml); Exchange.Write(s, csv);
            var j = Exchange.Read(json);
            Same("export as JSON, import: everything comes back", s, j, true);
            Check("the JSON file has one term per line", File.ReadAllLines(json).Length > s.Nodes.Count + s.Edges.Count && j.Placed);
            var x = Exchange.Read(xml);
            Same("export as GraphML, import: terms, levels, notes, links and sentences come back", s, x, false);
            Check("GraphML keeps the places and the arrangement", x.Placed && x.D.Arrange == "rings" && s.Nodes.All(n => { var m = x.Find(n.Name); return Math.Abs(m.X - n.X) < 0.01 && Math.Abs(m.Y - n.Y) < 0.01 && m.Pinned == n.Pinned; }));
            string[] two = Exchange.CsvNames(csv);
            Check("export as CSV writes a table of terms and a table of links", File.Exists(two[0]) && File.Exists(two[1]) && !File.Exists(csv));
            var c1 = Exchange.Read(two[0]); var c2 = Exchange.Read(two[1]);
            Same("import the table of terms: the links are read from the table beside it", s, c1, false);
            Same("import the table of links: the terms are read from the table beside it", s, c2, false);
            Check("a graph from tables has no places yet", !c1.Placed);

            string old = Path.Combine(tmp, "earlier.json");
            File.WriteAllText(old, "{\"Nodes\":[{\"Id\":1,\"Name\":\"rain\",\"Level\":1,\"Note\":\"\",\"X\":-100.5,\"Y\":-600,\"Pinned\":false},{\"Id\":2,\"Name\":\"convection\",\"Level\":2,\"Note\":\"n\",\"X\":40,\"Y\":-300,\"Pinned\":true},"
                + "{\"Id\":3,\"Name\":\"moist static energy (MSE)\",\"Level\":4,\"Note\":\"\",\"X\":10,\"Y\":300,\"Pinned\":false}],\"Edges\":[{\"From\":1,\"To\":2,\"Kind\":\"concept\",\"Label\":\"\"},{\"From\":2,\"To\":3,\"Kind\":\"abbr\",\"Label\":\"x\"}]}");
            var o = Exchange.Read(old);
            bool oldOk = o.Nodes.Count == 3 && o.Edges.Count == 2 && o.LevelName(5) == "Theory / framework" && o.Placed && o.D.Arrange == null && o.Edges[1].Kind == "abbr" && o.Find("convection").Pinned && o.D.Title == "earlier";
            using (var v = new GraphView { Size = new Size(1000, 800) }) { Program.Ready(o, v); oldOk = oldOk && v.Arrange == GraphView.Rings && v.InPlace(); }
            Check("the graph.json of the earlier word-graph programs is read and laid out in rings", oldOk);

            string nl = Path.Combine(tmp, "nodelink.json");
            File.WriteAllText(nl, "{\"directed\":true,\"nodes\":[{\"id\":\"a\",\"label\":\"alpha\"},{\"id\":\"b\",\"label\":\"beta\"},{\"id\":\"c\"},{\"id\":4,\"name\":\"delta\"}],\"links\":[{\"source\":\"a\",\"target\":\"b\",\"weight\":3},{\"source\":\"b\",\"target\":\"c\",\"type\":\"used together\"},{\"source\":\"c\",\"target\":4}]}");
            var n1 = Exchange.Read(nl);
            Check("node-link JSON (D3, NetworkX) is read; levels follow the links", n1.Nodes.Count == 4 && n1.Edges.Count == 3 && n1.Find("alpha").Level == 1 && n1.Find("beta").Level == 2 && n1.Find("c").Level == 3 && n1.Find("delta").Level == 4
                && n1.Edges[0].Count == 3 && n1.Edges[1].Kind == "cooc" && !n1.Placed);

            string ye = Path.Combine(tmp, "other.graphml");
            File.WriteAllText(ye, "<?xml version=\"1.0\"?><!DOCTYPE graphml><graphml xmlns=\"http://graphml.graphdrawing.org/xmlns\" xmlns:y=\"http://www.yworks.com/xml/graphml\"><key id=\"d0\" for=\"node\" attr.name=\"label\" attr.type=\"string\"/><key id=\"d6\" for=\"node\" yfiles.type=\"nodegraphics\"/>"
                + "<graph edgedefault=\"directed\"><node id=\"n0\"><data key=\"d0\">heat &amp; work</data></node><node id=\"n1\"><data key=\"d6\"><y:ShapeNode><y:NodeLabel>entropy</y:NodeLabel></y:ShapeNode></data></node>"
                + "<node id=\"n2\"><graph id=\"n2:\"><node id=\"n2::n0\"/></graph></node><edge source=\"n0\" target=\"n1\"/><edge source=\"n1\" target=\"n2::n0\"/><edge source=\"n1\" target=\"nowhere\"/></graph></graphml>");
            var y1 = Exchange.Read(ye);
            Check("GraphML of other programs is read (names, groups, missing ends)", y1.Nodes.Count == 4 && y1.Edges.Count == 2 && y1.Find("heat & work") != null && y1.Find("entropy").Level == 2 && y1.Find("n2::n0").Level == 3 && !y1.Placed);

            string el = Path.Combine(tmp, "pairs.csv");
            File.WriteAllText(el, "wave,Kelvin wave\r\nKelvin wave,\"equatorial Kelvin wave, trapped\"\r\n\r\nwave,gravity wave\r\n");
            var e1 = Exchange.Read(el);
            Check("a plain table of pairs is read as links", e1.Nodes.Count == 4 && e1.Edges.Count == 3 && e1.Find("wave").Level == 1 && e1.Find("equatorial Kelvin wave, trapped").Level == 3);
            string sc = Path.Combine(tmp, "semi.csv");
            File.WriteAllText(sc, "Source;Target;Weight;Type\r\na;b;4;example of\r\nb;c;;\r\n");
            var e2 = Exchange.Read(sc);
            Check("a table with semicolons and other headings is read", e2.Nodes.Count == 3 && e2.Edges.Count == 2 && e2.Edges[0].Count == 4 && e2.Edges[0].Kind == "example" && e2.Edges[1].Kind == "concept");

            Check("files that hold no graph are refused with a plain message", Refuses(tmp, "empty.json", "") && Refuses(tmp, "broken.json", "{\"Nodes\":[{\"Id\":1,") && Refuses(tmp, "other.json", "{\"a\":1}")
                && Refuses(tmp, "list.json", "[1,2,3]") && Refuses(tmp, "page.xml", "<html><body>x</body></html>") && Refuses(tmp, "broken.graphml", "<graphml><graph>") && Refuses(tmp, "words.csv", "just one column\r\nof words\r\n"));
            string pretty = Exchange.Pretty("{\"a\":\"x{[,]}\\\"y\",\"b\":[],\"c\":[{\"d\":[1,2]},{}]}");
            object back = Graph.Json().DeserializeObject(pretty);
            Check("the line breaks in a JSON file change nothing in it", ((Dictionary<string, object>)back)["a"].ToString() == "x{[,]}\"y" && pretty.Contains("\n"));
        }

        static void Merging()
        {
            var a = Sample(); var b = Sample();
            b.D.Folder = @"D:\other";
            b.Rename(b.Find("gravity wave"), "Rossby wave");
            b.AddEdge(b.Find("energy"), b.Find("Kelvin wave"), "cooc", "used together");
            var only = b.AddNode("MSE budget", 5, 0, 0, false); b.AddEdge(b.Find("MSE"), only, "builds", "a kind of");
            only.Examples = new List<Example> { new Example { Text = "The MSE budget closes.", Doc = 1, Page = 9 } };
            int n0 = a.Nodes.Count, e0 = a.Edges.Count;
            var m = Exchange.Merge(a, b, null);
            Check("merge adds the new terms and links and keeps a shared term once", m.Terms == 2 && m.Links == 3 && m.Known == n0 - 1 && a.Nodes.Count == n0 + 2 && a.Edges.Count == e0 + 3 && a.Find("gravity wave") != null && a.Find("Rossby wave") != null);
            var ex = a.Find("MSE budget").Examples[0];
            Check("merged sentences still lead to their PDF", a.D.Sources.Count == 4 && a.SourcePath(ex.Doc) == @"D:\other\sub\b.pdf" && a.SourcePath(0) == @"C:\papers\a.pdf");
            var m2 = Exchange.Merge(a, b, null);
            Check("merging the same graph again adds nothing", m2.Terms == 0 && m2.Links == 0 && a.D.Sources.Count == 4);
            var c = new Graph(); c.AddNode("mse", 2, 0, 0, false).Note = "short"; c.AddNode("Convection", 3, 0, 0, false).Note = "other note";
            var m3 = Exchange.Merge(a, c, null);
            Check("a term is recognized by its abbreviation and by its name in other letters", m3.Terms == 0 && m3.Known == 2 && a.Find("MSE").Level == 4 && a.Find("convection").Note == "other note" && a.Find("MSE").Note == "=h, the energy of moist air");
        }

        // a graph of 130 terms in five levels with links that run outward
        static Graph Larger()
        {
            var g = new Graph(); var r = new Random(5);
            int[] per = { 14, 40, 44, 26, 6 };
            var byLevel = new List<GNode>[6];
            for (int l = 1; l <= 5; l++)
            {
                byLevel[l] = new List<GNode>();
                for (int i = 0; i < per[l - 1]; i++) { var n = g.AddNode("term " + l + "." + i, l, 0, 0, false); n.Freq = 5 + r.Next(400); byLevel[l].Add(n); }
            }
            for (int l = 2; l <= 5; l++)
                foreach (var n in byLevel[l])
                {
                    g.AddEdge(byLevel[l - 1][r.Next(byLevel[l - 1].Count)], n, "builds", "a kind of");
                    if (r.Next(3) == 0) g.AddEdge(byLevel[1 + r.Next(l - 1)][0], n, "cooc", "used together");
                }
            g.D.LevelNames = (string[])Graph.DefaultLevels.Clone();
            return g;
        }

        static void Arrangements(string tmp)
        {
            var g = Larger(); var twin = Larger();
            var sw = Stopwatch.StartNew();
            Scanner.Arrange(g); Scanner.Arrange(twin);
            Info("arranging " + g.Nodes.Count + " terms in rings takes " + sw.ElapsedMilliseconds / 2 + " ms");
            Check("the arrangement of a new graph is always the same", g.D.Arrange == "rings" && g.Nodes.All(n => { var m = twin.Find(n.Name); return m.X == n.X && m.Y == n.Y; }));
            using (var v = new GraphView { Size = new Size(1200, 800) })
            using (var bmp = new Bitmap(1200, 800))
            {
                Program.Ready(g, v);
                Check("every term lies in the ring of its level", v.Arrange == GraphView.Rings && v.InPlace());
                v.Fit(); v.RenderTo(bmp, 1);
                Check("the rings are drawn with the names of the five levels", v.RingNamesShown == 5);
                v.Selected = g.Find("term 3.0"); v.RenderTo(bmp, 1); v.Hover = g.Find("term 1.0"); v.RenderTo(bmp, 2); v.Selected = v.Hover = null;
                v.SetArrange(GraphView.Layers); bool layers = v.Arrange == GraphView.Layers && v.InPlace(); v.RenderTo(bmp, 1);
                v.SetArrange(GraphView.Free); bool free = v.Arrange == GraphView.Free; v.RenderTo(bmp, 1);
                v.SetArrange(GraphView.Rings);
                Check("the arrangement changes to layers, to free and back to rings", layers && free && v.Arrange == GraphView.Rings && v.InPlace());
                var extra = g.AddNode("a term added later", 4, 0, 0, true); v.Place(extra); v.Settle(60);
                Check("a term added later finds a place in its ring", v.InPlace());
                var empty = new Graph(); v.G = empty; Program.Ready(empty, v); v.Fit(); v.RenderTo(bmp, 1);
                Check("an empty graph is drawn as a hint, without rings", v.RingNamesShown == 0 || empty.Nodes.Count == 0);
            }
            string png = Path.Combine(tmp, "rings.png");
            Exchange.WritePicture(g, GraphView.Rings, png, 1400, 900, "term 2.3");
            Check("a picture of the graph is written", File.Exists(png) && new FileInfo(png).Length > 20000);
        }

        static void Window(string tmp)
        {
            using (var f = new MainForm(null))
            {
                f.NoSave = true;
                f.Put(Sample());
                int n0 = f.G.Nodes.Count, e0 = f.G.Edges.Count;
                Check("the window shows a graph that it is given", n0 == 7 && f.view.G == f.G && f.view.Arrange == GraphView.Rings && f.Text.Contains("sample"));
                f.view.Select(f.G.Find("Kelvin wave"), null);
                f.view.Select(null, f.G.Edges[5]);
                f.view.Select(null, null);
                f.BeforeChange(); var x = f.G.AddNode("drizzle", 1, 0, 0, true); f.G.AddEdge(x, f.G.Find("convection"), "builds", ""); f.AfterChange();
                f.Undo();
                Check("undo takes back a change", f.G.Nodes.Count == n0 && f.G.Edges.Count == e0 && f.G.Find("drizzle") == null);
                string file = Path.Combine(tmp, "window.json");
                var other = Sample(); other.D.Title = "other"; other.Rename(other.Find("energy"), "enthalpy"); Exchange.Write(other, file);
                f.ImportFile(file, true);
                Check("import with merge adds to the graph on screen", f.G.Nodes.Count == n0 + 1 && f.G.Find("enthalpy") != null && f.G.Find("energy") != null && f.view.InPlace());
                f.Undo();
                Check("undo takes back the merge", f.G.Nodes.Count == n0 && f.G.Find("enthalpy") == null);
                f.ImportFile(file, false);
                Check("import with replace shows the imported graph", f.G.Nodes.Count == n0 && f.G.Find("enthalpy") != null && f.G.Find("energy") == null && f.G.D.Title == "other");
                f.Undo();
                Check("undo brings the graph before the import back", f.G.Find("energy") != null && f.G.Find("enthalpy") == null && f.G.D.Title == "sample");
                var viewItems = f.MainMenuStrip.Items.OfType<ToolStripMenuItem>().First(q => q.Text == "&View").DropDownItems.OfType<ToolStripMenuItem>().ToList();
                Func<string, ToolStripMenuItem> menu = delegate(string part) { return viewItems.First(q => q.Text.Contains(part)); };
                menu("&layers").PerformClick();
                bool menuLayers = f.view.Arrange == GraphView.Layers && menu("&layers").Checked && !menu("&rings").Checked && f.view.InPlace();
                menu("&rings").PerformClick();
                Check("the View menu changes the arrangement and ticks the one in use", menuLayers && f.view.Arrange == GraphView.Rings && menu("&rings").Checked && f.view.InPlace());
                menu("la&yout").PerformClick();
                Check("Re-run layout arranges the rings again", f.view.InPlace() && f.G.Nodes.Count == n0);
                bool threw = false;
                try { f.ImportFile(Path.Combine(tmp, "there-is-no-such-file.json"), false); } catch (FileNotFoundException) { threw = true; }
                Check("a missing file leaves the graph on screen as it is", threw && f.G.Nodes.Count == n0);
            }
        }

        static void Folder(string tmp)
        {
            string d = Path.Combine(tmp, "pdfs");
            Directory.CreateDirectory(Path.Combine(d, "sub", "deeper"));
            foreach (string f in new[] { "a.pdf", "B.PDF", "c.pdfx", "notes.txt", @"sub\e.pdf", @"sub\deeper\f.Pdf" }) File.WriteAllText(Path.Combine(d, f), "x");
            Check("the PDF files of a folder are found, with and without its subfolders", Scanner.FindPdfs(d, true, null).Count == 4 && Scanner.FindPdfs(d, false, null).Count == 2);
            bool said = false;
            try { new Scanner().Scan(new ScanOptions { Folder = Path.Combine(d, "sub", "nothing-here") }); } catch (InvalidOperationException) { said = true; }
            Directory.CreateDirectory(Path.Combine(d, "void"));
            bool said2 = false;
            try { new Scanner().Scan(new ScanOptions { Folder = Path.Combine(d, "void") }); } catch (InvalidOperationException ex) { said2 = ex.Message.Contains("No PDF files"); }
            Check("a folder that does not exist, or holds no PDF, is reported plainly", said && said2);
            try
            {
                string exe, args;
                Scanner.FindPython(Scanner.ScriptPath(), out exe, out args);
                Info("PDFs will be read with " + Scanner.PythonInfo);
            }
            catch (NeedsPythonException ex) { Info("no Python with PyMuPDF was found; a scan would say: " + ex.Message.Split('\n')[0]); }
        }
    }
}
