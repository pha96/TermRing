using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TermRing
{
    // The text of one PDF as tools\extract_text.py wrote it: one paragraph per line, "<page> TAB <text>".
    public class DocText
    {
        public string Path = "";        // the PDF, relative to the scanned folder
        public string TextFile = "";
        public int Pages;
        public string Read = "text";
    }

    // Finds the terms of a set of documents and how they are connected, by counting and by fixed rules:
    //   1. the text is cut into sentences and words; plural, spelling and hyphen variants of a word count as one word;
    //   2. every run of one to five words that could name something is counted (how often, in how many documents);
    //   3. the runs that are used as a unit, often and in several documents, become the terms;
    //   4. a term is linked to the terms its wording is built on, to terms the text names as its examples
    //      ("feedbacks such as the cloud feedback") and to terms it is used together with;
    //   5. the level of a word comes from two word lists (everyday words, general science), and a term lies one
    //      level above the most advanced term it is built on.
    // No language model and no network connection is involved.
    public class TermMiner
    {
        public int Wanted = 250;                     // how many terms the graph should have
        public Action<string, double> Progress;      // what is being done, and how far (0..1)
        public Func<bool> Cancelled;
        public StringBuilder Report = new StringBuilder();
        public int Sentences, WordsRead;

        const int MaxN = 5;
        const ushort STOP = 1, OF = 2, DESC = 4, VAGUE = 8, BADFIRST = 16, WEAKTAIL = 32, ABBR = 64, DET = 128, GENERIC = 256;

        static HashSet<string> Set(string words) { return new HashSet<string>(words.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal); }
        static readonly HashSet<string> NoSplit = Set("al fig figs eq eqs sect ref refs vs cf etc approx resp viz ca no vol pp ed eds dr mr mrs prof st inc ltd co corp dept univ");
        static readonly HashSet<string> RefWords = Set("figure figures table tables section sections equation equations chapter chapters appendix panel panels page pages");
        static readonly HashSet<string> Roman = Set("II III IV VI VII VIII IX XI XII XIII XIV XV XX");
        static readonly HashSet<string> NumberWords = Set("zero one two three four five six seven eight nine ten first second third half");
        static readonly HashSet<string> NoAbbr = Set("isbn issn doi url www http https");
        // nouns that are verbs too: after a noun, "increases" is mostly the verb
        static readonly HashSet<string> VerbNoun = Set("increase decrease change rise drop fall peak result cause range decline shift start end stop return turn act work form control influence measure estimate use support focus aim lead show yield");
        static readonly HashSet<string> Units = Set("km cm mm nm kg mg ms hr hrs min sec hpa pa mb mbar hz khz mhz ev kev mev wm kj mj gw mw kw ppm ppb ppmv psu sv dbz utc gmt lst");
        static readonly HashSet<string> Det = Set("the a an this these those its their our his her");
        static readonly Regex BibLike = new Regex(@"\bdoi\b|https?://|www\.|\b\d{1,4}\s*\(\d{1,4}\)\s*[,:]\s*\d+|(?:\b[A-Z]\.\s*){2,}|\b\d{2,4}\s*[-\u2013]\s*\d{2,4}\s*[.,;]?\s*$", RegexOptions.Compiled);
        static readonly Regex AbbrPar = new Regex(@"\(([A-Za-z][A-Za-z0-9]{1,9})\)", RegexOptions.Compiled);

        // ---- the words as written
        readonly List<string> rawWords = new List<string> { "" };
        readonly Dictionary<string, int> rawIds = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly List<int> rawCount = new List<int> { 0 };
        List<int> rawStream = new List<int>(1 << 16);          // word ids, 0 between two runs of words
        readonly List<int> sStart = new List<int>(), sDocL = new List<int>(), sParaL = new List<int>(), sIdxL = new List<int>(), sPageL = new List<int>();
        readonly Dictionary<string, Dictionary<string, int[]>> abbrDefs = new Dictionary<string, Dictionary<string, int[]>>(StringComparer.Ordinal);   // abbreviation, long form: how often, in how many documents, last document
        int[] docWords;

        // ---- the words in one form
        readonly List<string> normWords = new List<string> { "" };
        readonly List<bool> normAbbr = new List<bool> { false };
        readonly Dictionary<string, int> normIds = new Dictionary<string, int>(StringComparer.Ordinal);
        Dictionary<string, int> lowerCount, capsCount;
        string[] rawShow; int[][] rawParts;
        int[] T, R; byte[] P, run, nb; ushort[] cls; double[] proper;
        int[] sAt, sUnit, sDoc; int units, docCount, sCount;
        int[] f1, u1;
        Dictionary<ulong, Stat>[] grams;
        int minMulti, minSingle, minUnits;
        IList<DocText> docs;
        readonly List<AbbrDef> abbrLong = new List<AbbrDef>();

        struct Stat { public int C, U, Last; }
        class AbbrDef { public string Ab, Surface; public int[] Ids; public int Defs, Docs; }

        class Cand
        {
            public int[] Ids; public int N, F, All, U, Seen, FollowDet, FollowWord, FollowSym, Cut, Hyph, VerbS, Supers, MaxSuper, Support, Free, Level, Base, Index, AbbId;
            public double Nested, C, Score, Rank;
            public bool Dead, Made, Hidden, Usual;
            public string Abb, AbbSurface, Name, Key, Verdict;
            public Dictionary<ulong, int[]> FormsAt = new Dictionary<ulong, int[]>();     // a way of writing the term: how often, and where first
            public List<string> Other;
        }

        void Say(string what, double part)
        {
            if (Progress != null) Progress(what, part);
            if (Cancelled != null && Cancelled()) throw new OperationCanceledException();
        }

        static void Add(Dictionary<string, int> d, string k, int by) { int c; d.TryGetValue(k, out c); d[k] = c + by; }

        static ulong Hash(int[] t, int i, int n)
        {
            ulong h = 14695981039346656037UL;
            for (int k = 0; k < n; k++) { h ^= (uint)t[i + k]; h *= 1099511628211UL; h ^= h >> 29; }
            return h;
        }

        public Graph Build(IList<DocText> documents, string folder, string title)
        {
            Lexicon.Load();
            docs = documents; docCount = documents.Count;
            ReadAll();
            if (sStart.Count == 0) throw new InvalidOperationException("No running text was found in the PDF files.");
            Say("Sorting the words", 0.32);
            Normalize();
            Say("Counting word groups", 0.40);
            Count();
            Say("Choosing the terms", 0.62);
            var terms = Select(Candidates());
            if (terms.Count == 0) throw new InvalidOperationException("The text is too short to find terms in it.");
            Say("Checking the terms against the text", 0.70);
            terms = Refine(terms, Tag(terms, false));
            Say("Looking for connections", 0.80);
            var tag = Tag(terms, true);
            Say("Building the graph", 0.92);
            return Assemble(terms, tag, folder, title);
        }

        // ---------- 1. reading: sentences and words ----------

        void ReadAll()
        {
            docWords = new int[docCount];
            var sentToks = new List<List<string>>(); var kept = new List<int>();
            var copies = new Dictionary<ulong, int>();
            for (int d = 0; d < docCount; d++)
            {
                Say("Reading the text of " + System.IO.Path.GetFileName(docs[d].Path), 0.02 + 0.28 * d / Math.Max(1, docCount));
                if (!File.Exists(docs[d].TextFile)) continue;
                int para = -1;
                foreach (string line in File.ReadLines(docs[d].TextFile, Encoding.UTF8))
                {
                    para++;
                    int tab = line.IndexOf('\t');
                    if (tab <= 0) continue;
                    int page; int.TryParse(line.Substring(0, tab), out page);
                    string text = line.Substring(tab + 1);
                    if (text.Length < 40) continue;
                    int letters = 0, digits = 0;
                    foreach (char c in text) { if (char.IsLetter(c)) letters++; else if (char.IsDigit(c)) digits++; }
                    if (digits * 4 > letters) continue;                       // a table or a list of numbers
                    var sents = SplitSentences(text);
                    sentToks.Clear(); kept.Clear();
                    int words = 0, function = 0;
                    for (int si = 0; si < sents.Count; si++)
                    {
                        string s = sents[si];
                        if (s.Length > 1500 || BibLike.IsMatch(s)) continue;   // an entry of a reference list
                        if (s.Length >= 40)
                        {   // the same sentence again and again is a stamp on every page (copyright, "downloaded by"), not text: two copies count
                            ulong key = SentenceKey(s); int times;
                            copies.TryGetValue(key, out times); copies[key] = times + 1;
                            if (times >= 2) continue;
                        }
                        var toks = new List<string>();
                        Tokenize(s, toks, true);
                        foreach (string w in toks) if (w != null) { words++; if (Lexicon.Stop.Contains(w.ToLowerInvariant())) function++; }
                        sentToks.Add(toks); kept.Add(si);
                    }
                    if (words < 6 || function * 100 < words * 15) continue;     // a heading, a list of names, an index: not running text
                    for (int k = 0; k < kept.Count; k++)
                    {
                        sStart.Add(rawStream.Count); sDocL.Add(d); sParaL.Add(para); sIdxL.Add(kept[k]); sPageL.Add(page);
                        foreach (string w in sentToks[k])
                        {
                            if (w == null) { if (rawStream.Count > 0 && rawStream[rawStream.Count - 1] != 0) rawStream.Add(0); continue; }
                            int id;
                            if (!rawIds.TryGetValue(w, out id)) { id = rawWords.Count; rawIds[w] = id; rawWords.Add(w); rawCount.Add(0); }
                            rawCount[id]++; rawStream.Add(id); docWords[d]++;
                        }
                        rawStream.Add(0);
                        FindAbbreviations(sents[kept[k]], d);
                    }
                }
            }
            Sentences = sStart.Count; WordsRead = docWords.Sum();
        }

        // Is the text of a PDF English? The word lists and the rules are made for English: of a document in another language
        // (or with a damaged text layer) only stray pieces would pass as sentences, and they would add noise to the graph.
        // English text has 30 to 50 small words (the, of, is, which) in every 100; other languages have fewer than 13.
        public static bool LooksEnglish(string textFile)
        {
            Lexicon.Load();
            int words = 0, small = 0, k = -1;
            foreach (string line in File.ReadLines(textFile, Encoding.UTF8))
            {
                if (++k % 3 != 0) continue;                    // every third paragraph is enough
                int i = line.IndexOf('\t') + 1, n = line.Length;
                while (i < n)
                {
                    if (!char.IsLetter(line[i])) { i++; continue; }
                    int j = i + 1;
                    while (j < n && char.IsLetter(line[j])) j++;
                    words++;
                    if (j - i <= 14 && Lexicon.Stop.Contains(line.Substring(i, j - i).ToLowerInvariant())) small++;
                    i = j;
                }
                if (words >= 60000) break;
            }
            return words < 300 || small * 100 >= words * 15;
        }

        // one number for a sentence, whatever its capitals, spaces and digits
        static ulong SentenceKey(string s)
        {
            ulong h = 14695981039346656037UL; bool space = false;
            foreach (char ch in s)
            {
                if (char.IsWhiteSpace(ch)) { space = true; continue; }
                char c = char.IsDigit(ch) ? '#' : char.ToLowerInvariant(ch);
                if (space) { h = (h ^ ' ') * 1099511628211UL; space = false; }
                h = (h ^ c) * 1099511628211UL;
            }
            return h;
        }

        // "Newton's" without its 's: the word that is counted. The 's stays in the name of a term (Newton's second law).
        static string NoPoss(string w)
        {
            int n = w.Length;
            return n > 2 && (w[n - 1] == 's' || w[n - 1] == 'S') && (w[n - 2] == '\'' || w[n - 2] == '\u2019') ? w.Substring(0, n - 2) : w;
        }

        // The sentences of a paragraph. "et al. (2015)", "Fig. 3" and initials do not end a sentence.
        public static List<string> SplitSentences(string p)
        {
            var r = new List<string>();
            int start = 0, n = p.Length;
            for (int i = 0; i < n; i++)
            {
                char c = p[i];
                if (c != '.' && c != '?' && c != '!') continue;
                int j = i + 1;
                while (j < n && (p[j] == ')' || p[j] == ']' || p[j] == '"' || p[j] == '\u201d' || p[j] == '\'')) j++;
                if (j + 1 >= n) break;
                if (p[j] != ' ') continue;
                char next = p[j + 1];
                if (!(char.IsUpper(next) || next == '(' || next == '[' || next == '"' || next == '\u201c')) continue;
                if (c == '.')
                {
                    int b = i - 1;
                    while (b >= start && char.IsLetter(p[b])) b--;
                    string before = p.Substring(b + 1, i - b - 1);
                    if (before.Length == 1) continue;                                   // an initial, e.g., i.e.
                    if (NoSplit.Contains(before.ToLowerInvariant())) continue;
                }
                string s = p.Substring(start, j - start).Trim();
                if (s.Length > 0) r.Add(s);
                start = j + 1; i = j;
            }
            if (start < n) { string t = p.Substring(start).Trim(); if (t.Length > 0) r.Add(t); }
            return r;
        }

        static bool Joins(char c) { return c == '-' || c == '\u2010' || c == '\u2011' || c == '\u2013' || c == '\u00ad' || c == '\'' || c == '\u2019'; }

        // does the word at the end of s[..j) point at a numbered thing: Figure 3, Table 2, Section 4.1, Equation (5), Appendix B
        static bool PointsAt(string s, int j)
        {
            int n = s.Length;
            while (j < n && s[j] == ' ') j++;
            if (j >= n) return false;
            if (char.IsDigit(s[j])) return true;
            if (s[j] == '(' && j + 1 < n && char.IsDigit(s[j + 1])) return true;
            if (char.IsLetter(s[j]) && (j + 1 >= n || !char.IsLetter(s[j + 1]))) return true;      // panel a, Appendix B, Figure S1
            return false;
        }

        // The words of a sentence; null where punctuation or a number separates two runs of words.
        static void Tokenize(string s, List<string> toks, bool sentence)
        {
            int n = s.Length, i = 0; bool first = sentence;
            while (i < n)
            {
                char c = s[i];
                if (char.IsLetter(c))
                {
                    int j = i + 1;
                    while (j < n && (char.IsLetterOrDigit(s[j]) || (Joins(s[j]) && j + 1 < n && char.IsLetterOrDigit(s[j + 1])))) j++;
                    string w = s.Substring(i, j - i);
                    i = j;
                    if (w.Length == 0) continue;
                    if (Roman.Contains(w) || (RefWords.Contains(w.ToLowerInvariant()) && PointsAt(s, j))) { toks.Add(null); first = false; continue; }
                    if (first && w.Length > 1 && char.IsUpper(w[0]))
                    {
                        bool rest = true;
                        for (int k = 1; k < w.Length; k++) if (char.IsUpper(w[k])) { rest = false; break; }
                        if (rest) w = char.ToLowerInvariant(w[0]) + w.Substring(1);       // the capital only marks the start of the sentence
                    }
                    toks.Add(w); first = false;
                }
                else if (char.IsDigit(c))
                {
                    int j = i + 1;
                    while (j < n && (char.IsLetterOrDigit(s[j]) || ((s[j] == '.' || s[j] == ',' || Joins(s[j])) && j + 1 < n && char.IsLetterOrDigit(s[j + 1])))) j++;
                    toks.Add(null); i = j; first = false;
                }
                else
                {
                    // "Stokes' theorem": the apostrophe after an s does not part the two words
                    bool possessive = (c == '\'' || c == '\u2019') && i > 0 && (s[i - 1] == 's' || s[i - 1] == 'S') && (i + 1 >= n || s[i + 1] == ' ');
                    if (c != ' ' && !possessive) toks.Add(null);
                    i++;
                }
            }
        }

        static bool IsAbbr(string w)
        {
            if (w.Length < 2 || w.Length > 10 || !char.IsUpper(w[0])) return false;
            int upper = 0, digits = 0;
            foreach (char c in w) { if (char.IsUpper(c)) upper++; else if (char.IsDigit(c)) digits++; else if (!char.IsLower(c)) return false; }
            return upper + digits >= 2 && (upper + digits) * 2 >= w.Length;
        }

        static bool AllCaps(string w) { foreach (char c in w) if (!char.IsUpper(c)) return false; return w.Length > 1; }

        static string SingleAbbr(string ab)
        {
            int n = ab.Length;
            return n > 2 && ab[n - 1] == 's' && (char.IsUpper(ab[n - 2]) || char.IsDigit(ab[n - 2])) ? ab.Substring(0, n - 1) : ab;
        }

        // "sea surface temperature (SST)": the words before the bracket that the abbreviation stands for (Schwartz and Hearst, 2003)
        void FindAbbreviations(string s, int doc)
        {
            if (s.IndexOf('(') < 0) return;
            foreach (Match m in AbbrPar.Matches(s))
            {
                string ab = SingleAbbr(m.Groups[1].Value);
                if (!IsAbbr(ab)) continue;
                string lf = LongForm(s.Substring(0, m.Index), ab);
                if (lf == null) continue;
                Dictionary<string, int[]> forms; int[] st;
                if (!abbrDefs.TryGetValue(ab, out forms)) { forms = new Dictionary<string, int[]>(StringComparer.Ordinal); abbrDefs[ab] = forms; }
                if (!forms.TryGetValue(lf, out st)) { st = new int[3]; forms[lf] = st; }
                st[0]++;
                if (st[2] != doc + 1) { st[2] = doc + 1; st[1]++; }
            }
        }

        static readonly HashSet<string> Small = Set("of the for and in on to a an at by with de la du des von");
        static readonly char[] Ends = { ',', ';', ':', '(', ')', '[', ']', '.', '=', '"', '\u201c', '\u201d', '?', '!' };

        // The words before the bracket whose first letters spell the abbreviation: small words may be left out, one other
        // word in the middle may be left out, and a word may give several of its letters (intertropical convergence zone, ITCZ).
        static string LongForm(string before, string ab)
        {
            string text = before.TrimEnd();
            var letters = new StringBuilder();
            foreach (char ch in ab) if (char.IsLetter(ch)) letters.Append(char.ToLowerInvariant(ch));
            if (text.Length == 0 || letters.Length < 2) return null;
            string want = letters.ToString();
            int most = Math.Min(want.Length * 2 + 1, want.Length + 4), cut = text.Length;
            for (int words = 1; words <= most && cut > 0; words++)
            {
                int j = cut - 1;
                while (j > 0 && text[j - 1] != ' ') j--;
                if (text.IndexOfAny(Ends, j, cut - j) >= 0) break;
                string lf = text.Substring(j);
                var tok = lf.Replace("\u00ad", "").Split(new[] { ' ', '-', '\u2010', '\u2011', '\u2013', '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (tok.Length >= 2 && lf.Length > ab.Length + 2 && Spell(tok, 0, want, 0, 0)) return lf;
                cut = j - 1;
            }
            return null;
        }

        static bool Spell(string[] tok, int ti, string ab, int ai, int left)
        {
            if (ti == tok.Length) return ai == ab.Length;
            string w = tok[ti];
            if (ti > 0 && ti < tok.Length - 1)
            {
                if (Small.Contains(w.ToLowerInvariant())) { if (Spell(tok, ti + 1, ab, ai, left)) return true; }
                else if (left == 0 && Spell(tok, ti + 1, ab, ai, 1)) return true;
            }
            if (ai >= ab.Length || char.ToLowerInvariant(w[0]) != ab[ai]) return false;
            if (Spell(tok, ti + 1, ab, ai + 1, left)) return true;
            int a = ai + 1;
            for (int p = 1; p < w.Length && a < ab.Length; p++)
                if (char.ToLowerInvariant(w[p]) == ab[a]) { a++; if (Spell(tok, ti + 1, ab, a, left)) return true; }
            return false;
        }

        // ---------- 2. one form for every word ----------

        static string Dashes(string w) { return w.Replace('\u2010', '-').Replace('\u2011', '-').Replace('\u2013', '-').Replace('\u2019', '\''); }

        int NormId(string word, bool abbr)
        {
            int id;
            if (normIds.TryGetValue(word, out id)) return id;
            id = normWords.Count; normIds[word] = id; normWords.Add(word); normAbbr.Add(abbr);
            return id;
        }

        static string NormWord(string lower)
        {
            if (Lexicon.Stop.Contains(lower) || Lexicon.VerbForms.Contains(lower)) return lower;
            return Words.American(Words.Singular(lower));
        }

        bool AbbrHere(string w)
        {
            if (!IsAbbr(w)) return false;
            if (!AllCaps(w)) return true;
            string low = w.ToLowerInvariant(); int all, caps;
            lowerCount.TryGetValue(low, out all); capsCount.TryGetValue(low, out caps);
            return !(all - caps > 0 && all - caps >= caps);            // a word of a heading in capitals is not an abbreviation
        }

        // The one or more words a written word stands for: plural and spelling variants as one word, an abbreviation as itself,
        // "long-wave" as "longwave" when the documents also write it so, "self-aggregation" as "self" + "aggregation".
        int[] PartsOf(string w)
        {
            w = NoPoss(w);
            if (AbbrHere(w)) return new[] { NormId(SingleAbbr(w), true) };
            if (w.IndexOf('-') < 0) return new[] { NormId(NormWord(w.ToLowerInvariant()), false) };
            string lower = w.ToLowerInvariant();
            string[] parts = w.Split('-'), low = lower.Split('-');
            string closed = string.Concat(low); int c1, c2;
            lowerCount.TryGetValue(closed, out c1); lowerCount.TryGetValue(lower, out c2);
            if (c1 >= 2 && c1 * 5 >= c2) return new[] { NormId(NormWord(closed), false) };
            // f-plane, two-dimensional, signal-to-noise and in-cloud stay one word
            bool whole = NumberWords.Contains(low[0]);
            foreach (string p in low) if (p.Length <= 1 || Lexicon.Stop.Contains(p)) whole = true;
            if (whole)
            {
                low[low.Length - 1] = NormWord(low[low.Length - 1]);
                return new[] { NormId(string.Join("-", low), false) };
            }
            var ids = new int[parts.Length];
            for (int k = 0; k < parts.Length; k++) ids[k] = AbbrHere(parts[k]) ? NormId(SingleAbbr(parts[k]), true) : NormId(NormWord(low[k]), false);
            return ids;
        }

        // the words of a phrase in their one form; null when the phrase is broken by punctuation
        int[] IdsOf(string phrase)
        {
            var toks = new List<string>();
            Tokenize(phrase, toks, false);
            var ids = new List<int>();
            foreach (string t in toks)
            {
                if (t == null) return null;
                string w = Dashes(t).Replace("\u00ad", "");
                ids.AddRange(PartsOf(w));
            }
            return ids.Count == 0 ? null : ids.ToArray();
        }

        // the form under which a term is counted, for example "cold pool" for "Cold pools"
        public string KeyOf(string name)
        {
            var m = Regex.Match(name, @"^(.*?)\s*\(([^)]+)\)\s*$");
            int[] ids = IdsOf(m.Success ? m.Groups[1].Value : name);
            if (ids == null) return "";
            return string.Join(" ", ids.Select(i => normWords[i]).ToArray());
        }

        // a word broken at a line end: with or without the hyphen, as the documents write it elsewhere
        string Mend(string w)
        {
            if (w.IndexOf('\u00ad') < 0) return w;
            string closed = w.Replace("\u00ad", ""), hyph = w.Replace('\u00ad', '-'); int cc, ch;
            lowerCount.TryGetValue(closed.ToLowerInvariant(), out cc); lowerCount.TryGetValue(hyph.ToLowerInvariant(), out ch);
            return ch > cc ? hyph : closed;
        }

        void Normalize()
        {
            int n = rawWords.Count;
            lowerCount = new Dictionary<string, int>(StringComparer.Ordinal); capsCount = new Dictionary<string, int>(StringComparer.Ordinal);
            var clean = new string[n];
            for (int i = 1; i < n; i++)
            {
                string w = Dashes(rawWords[i]);
                clean[i] = w;
                if (w.IndexOf('\u00ad') >= 0) continue;
                string bare = NoPoss(w), low = bare.ToLowerInvariant();
                Add(lowerCount, low, rawCount[i]);
                if (AllCaps(bare)) Add(capsCount, low, rawCount[i]);
            }
            rawShow = new string[n]; rawParts = new int[n][];
            for (int i = 1; i < n; i++)
            {
                string w = Mend(clean[i]);
                rawShow[i] = w;
                rawParts[i] = PartsOf(w);
            }
            // what the abbreviations stand for
            foreach (var kv in abbrDefs)
            {
                var groups = new Dictionary<string, AbbrDef>(StringComparer.Ordinal);
                foreach (var lf in kv.Value.OrderByDescending(x => x.Value[0]).ThenBy(x => x.Key, StringComparer.Ordinal))
                {
                    string surface = string.Join(" ", lf.Key.Split(' ').Select(x => Mend(x)).ToArray());
                    int[] ids = IdsOf(surface);
                    if (ids == null || ids.Length < 2 || ids.Length > 8) continue;
                    string key = string.Join(" ", ids.Select(x => x.ToString()).ToArray());
                    AbbrDef g;
                    if (!groups.TryGetValue(key, out g)) { g = new AbbrDef { Ab = kv.Key, Surface = surface, Ids = ids }; groups[key] = g; }
                    g.Defs += lf.Value[0]; g.Docs += lf.Value[1];
                }
                if (groups.Count == 0) continue;
                abbrLong.Add(groups.Values.OrderByDescending(g => g.Defs).First());
            }

            int total = 0;
            foreach (int r in rawStream) total += r == 0 ? 1 : rawParts[r].Length;
            T = new int[total]; R = new int[total]; P = new byte[total];
            sCount = sStart.Count; sAt = new int[sCount + 1];
            int si = 0, o = 0;
            for (int i = 0; i < rawStream.Count; i++)
            {
                while (si < sCount && sStart[si] == i) sAt[si++] = o;
                int r = rawStream[i];
                if (r == 0) { o++; continue; }
                int[] parts = rawParts[r];
                for (int k = 0; k < parts.Length; k++) { T[o] = parts[k]; R[o] = r; P[o] = (byte)(parts.Length == 1 ? 0 : k == 0 ? 1 : k == parts.Length - 1 ? 3 : 2); o++; }
            }
            sAt[sCount] = total;
            rawStream = null;
            sDoc = sDocL.ToArray();

            int words = normWords.Count;
            cls = new ushort[words];
            // how often a word is written with a capital inside a sentence: names of people and places
            var cap = new double[words]; var all = new double[words];
            for (int i = 1; i < n; i++)
            {
                if (rawParts[i].Length != 1) continue;
                int id = rawParts[i][0]; string w = rawShow[i];
                all[id] += rawCount[i];
                if (!normAbbr[id] && char.IsUpper(w[0])) cap[id] += rawCount[i];
            }
            proper = new double[words];
            for (int id = 1; id < words; id++) proper[id] = all[id] > 0 ? cap[id] / all[id] : 0;
            for (int id = 1; id < words; id++) cls[id] = ClassOf(normWords[id], normAbbr[id], proper[id]);
        }

        static ushort ClassOf(string w, bool abbr, double properShare)
        {
            if (abbr) return Lexicon.Stop.Contains(w.ToLowerInvariant()) || Units.Contains(w.ToLowerInvariant()) ? STOP : ABBR;
            if (w == "of") return OF;
            if (Det.Contains(w)) return (ushort)(DET | STOP);
            if (Lexicon.Stop.Contains(w) || Lexicon.VerbForms.Contains(w) || Units.Contains(w)) return STOP;
            if (w.Length < 3 && properShare <= 0.5) return STOP;                 // a symbol of a formula
            foreach (char ch in w) if (char.IsDigit(ch)) return STOP;
            ushort c = 0;
            int dash = w.LastIndexOf('-');
            if (dash >= 0)
            {
                string head = w.Substring(0, w.IndexOf('-')), tail = w.Substring(dash + 1);
                if (NumberWords.Contains(head) || Lexicon.Stop.Contains(head) || Words.Describing(tail) || tail.EndsWith("ing") || tail.EndsWith("ed") || tail == "like" || tail == "wise") c |= DESC;
            }
            else if (Words.Describing(w)) c |= DESC;
            if (Lexicon.Generic.Contains(w)) c |= GENERIC;
            if (Lexicon.Vague.Contains(w)) c |= VAGUE;
            if (Lexicon.BadFirst.Contains(w)) c |= BADFIRST;
            if (Lexicon.WeakTail.Contains(w)) c |= WEAKTAIL;
            return c;
        }

        // ---------- 3. counting ----------

        void Count()
        {
            int total = T.Length;
            sUnit = new int[sCount];
            if (docCount >= 5) { for (int s = 0; s < sCount; s++) sUnit[s] = sDoc[s]; units = docCount; }
            else
            {   // a few long documents: every stretch of about 4,000 words counts as one unit
                int u = 0, start = 0, last = -1;
                for (int s = 0; s < sCount; s++)
                {
                    if (sDoc[s] != last) { if (last >= 0) u++; last = sDoc[s]; start = sAt[s]; }
                    else if (sAt[s] - start > 4000) { u++; start = sAt[s]; }
                    sUnit[s] = u;
                }
                units = u + 1;
            }
            double w = Math.Max(1, WordsRead);
            minMulti = (int)Math.Max(2, Math.Min(12, Math.Floor(2 + Math.Log(w / 30000.0, 2))));
            minSingle = 2 * minMulti;
            minUnits = Math.Min(units, Math.Max(2, (int)Math.Round(0.04 * units)));

            int words = normWords.Count;
            f1 = new int[words]; u1 = new int[words];
            var seen = new int[words];
            run = new byte[total + 1]; nb = new byte[total + 1];
            for (int i = total - 1; i >= 0; i--)
            {
                int t = T[i];
                run[i] = (byte)(t == 0 || (cls[t] & STOP) != 0 ? 0 : Math.Min(MaxN, run[i + 1] + 1));
            }
            for (int i = 1; i < total; i++) if (P[i] >= 2) nb[i] = (byte)Math.Min(250, nb[i - 1] + 1);
            for (int s = 0; s < sCount; s++)
            {
                int unit = sUnit[s] + 1;
                for (int i = sAt[s]; i < sAt[s + 1]; i++)
                {
                    int t = T[i];
                    if (t == 0) continue;
                    f1[t]++;
                    if (seen[t] != unit) { seen[t] = unit; u1[t]++; }
                }
            }

            // groups of two to five words; a group is only counted when the groups it is made of are frequent themselves
            grams = new Dictionary<ulong, Stat>[MaxN + 1];
            int bits = Math.Max(20, Math.Min(26, (int)Math.Ceiling(Math.Log(total + 2, 2)) + 1));
            var rough = new byte[1 << bits]; ulong mask = (1UL << bits) - 1;
            for (int n = 2; n <= MaxN; n++)
            {
                Say("Counting groups of " + n + " words", 0.40 + 0.05 * (n - 2));
                Array.Clear(rough, 0, rough.Length);
                var prev = grams[n - 1];
                for (int i = 0; i + n <= total; i++)
                {
                    if (run[i] < n || !Extends(i, n, prev)) continue;
                    int k = (int)(Hash(T, i, n) & mask);
                    if (rough[k] < 255) rough[k]++;
                }
                var d = new Dictionary<ulong, Stat>();
                for (int s = 0; s < sCount; s++)
                {
                    int unit = sUnit[s] + 1, end = sAt[s + 1] - n;
                    for (int i = sAt[s]; i <= end; i++)
                    {
                        if (run[i] < n || !Extends(i, n, prev)) continue;
                        ulong h = Hash(T, i, n);
                        if (rough[(int)(h & mask)] < minMulti) continue;
                        Stat st; d.TryGetValue(h, out st);
                        st.C++;
                        if (st.Last != unit) { st.Last = unit; st.U++; }
                        d[h] = st;
                    }
                }
                var keep = new Dictionary<ulong, Stat>();
                foreach (var kv in d) if (kv.Value.C >= minMulti) keep[kv.Key] = kv.Value;
                grams[n] = keep;
            }
        }

        bool Extends(int i, int n, Dictionary<ulong, Stat> prev)
        {
            if ((cls[T[i]] & OF) != 0) return false;
            if (n == 2) return f1[T[i]] >= minMulti && f1[T[i + 1]] >= minMulti;
            if (!prev.ContainsKey(Hash(T, i, n - 1))) return false;
            return (cls[T[i + 1]] & OF) != 0 || prev.ContainsKey(Hash(T, i + 1, n - 1));
        }

        // ---------- 4. which groups of words can be terms ----------

        // Why the n words at t[i] cannot be a term; null when they can.
        string Why(int[] t, int i, int n, int f, int u)
        {
            int first = t[i], last = t[i + n - 1];
            int a = cls[first], z = cls[last];
            if ((a & OF) != 0 || (z & OF) != 0) return "begins or ends with of";
            if ((z & DESC) != 0) return "ends with a word that describes";
            if ((z & WEAKTAIL) != 0) return "ends with a filler word";
            if (n > 1 && normWords[last].Length == 1) return "ends with a symbol";       // length L, matrix A, point P
            if (n == 1)
            {
                if ((a & ABBR) != 0) return null;
                if ((a & (VAGUE | BADFIRST)) != 0) return "a vague word";
                if (normWords[first].Length < 3) return "too short";
                if (proper[first] > 0.5) return "a name";
                if (WordLevel(first) >= 3 && (normWords[first].Length < 4 || (units >= 20 && u * 100 < units * 8))) return "a rare short word, perhaps a symbol";
                bool vowel = false;
                foreach (char ch in normWords[first]) if ("aeiouy".IndexOf(ch) >= 0) vowel = true;
                return vowel ? null : "not a word";
            }
            if ((a & BADFIRST) != 0) return "begins with a counting or pointing word";
            if ((a & DESC) != 0 && normWords[first].EndsWith("ly")) return "begins with an adverb";
            int ofAt = -1, plain = 0, names = 0, describing = 0, telling = 0;
            for (int k = 0; k < n; k++)
            {
                int id = t[i + k], c = cls[id];
                if ((c & OF) != 0) { if (ofAt >= 0) return "of twice"; ofAt = k; plain++; continue; }
                if ((c & (VAGUE | DESC)) != 0) plain++;
                if ((c & DESC) != 0) { describing++; if ((c & GENERIC) == 0) telling++; }
                if ((c & ABBR) == 0 && proper[id] > 0.7) names++;
            }
            // "large number" and "important role" name nothing; "moist region" does, and so does "growth rate" when the two words belong together
            if (plain == n && telling == 0 && !(n == 2 && describing == 0 && Bound(t, i, f))) return "only vague and judging words";
            if (names == n && units >= 8 && u * 100 < units * 15) return "only names";
            if (ofAt > 0)
            {
                if ((cls[t[i + ofAt - 1]] & (VAGUE | DESC)) != 0) return "a vague word before of";
                Stat st;
                if (grams[ofAt + 1].TryGetValue(Hash(t, i, ofAt + 1), out st) && f * 5 < st.C) return "of: not a fixed group";
            }
            return null;
        }

        // two words that stand together far more often than chance would have it
        bool Bound(int[] t, int i, int f)
        {
            double total = Math.Max(1, WordsRead), pab = f / total, pa = f1[t[i]] / total, pb = f1[t[i + 1]] / total;
            return Math.Log(pab / (pa * pb)) / -Math.Log(pab) >= 0.45;
        }

        Dictionary<ulong, Cand>[] table;                    // every frequent group; null: it cannot be a term
        readonly Dictionary<int, Cand> abbrOwner = new Dictionary<int, Cand>();

        List<Cand> Candidates()
        {
            int total = T.Length;
            table = new Dictionary<ulong, Cand>[MaxN + 1];
            for (int n = 1; n <= MaxN; n++) table[n] = new Dictionary<ulong, Cand>();
            var list = new List<Cand>();
            var verbNoun = new bool[f1.Length];
            for (int id = 1; id < f1.Length; id++) verbNoun[id] = normWords[id] != null && VerbNoun.Contains(normWords[id]);
            for (int i = 0; i < total; i++)
            {
                int r = run[i];
                if (r == 0 || (cls[T[i]] & OF) != 0) continue;
                for (int n = 1; n <= r; n++)
                {
                    ulong h = Hash(T, i, n);
                    int f, u;
                    if (n == 1) { f = f1[T[i]]; u = u1[T[i]]; if (f < minMulti) break; }
                    else { Stat st; if (!grams[n].TryGetValue(h, out st)) break; f = st.C; u = st.U; }
                    Cand c;
                    if (!table[n].TryGetValue(h, out c))
                    {
                        c = null;
                        if (f >= (n == 1 ? minSingle : minMulti) && u >= minUnits && Why(T, i, n, f, u) == null)
                        {
                            c = new Cand { N = n, F = f, All = f, U = u, Ids = new int[n] };
                            Array.Copy(T, i, c.Ids, 0, n);
                            list.Add(c);
                        }
                        table[n][h] = c;
                    }
                    if (c == null) continue;
                    c.Seen++;
                    int after = T[i + n];
                    if ((cls[after] & DET) != 0) c.FollowDet++;
                    if (after != 0 && (cls[after] & (STOP | OF)) == 0) c.FollowWord++;
                    if (after != 0 && normWords[after].Length == 1) c.FollowSym++;
                    if (P[i] >= 2 || P[i + n - 1] == 1 || P[i + n - 1] == 2) c.Cut++;
                    if (n > 1 && verbNoun[T[i + n - 1]] && PluralAt(i + n - 1)) c.VerbS++;
                    else if (n > 1 && P[i + n - 1] == 3) { int j = i + n - 1; while (j > i && P[j] != 1) j--; if (P[j] == 1) c.Hyph++; }   // ends with a whole word written with a hyphen
                    ulong fh = Hash(R, i, n) ^ ((ulong)nb[i] * 0x9E3779B97F4A7C15UL);
                    int[] fs;
                    if (c.FormsAt.TryGetValue(fh, out fs)) fs[0]++; else c.FormsAt[fh] = new[] { 1, i };
                }
            }
            // "convection increases the ...": a group that is mostly followed by the, a, this ends with a verb
            foreach (var c in list)
            {
                if (c.FollowDet * 5 > c.Seen * 2) { c.Dead = true; c.Verdict = "ends with a verb"; }
                // "temperature increases (with height)": nearly always with the s of the verb, hardly ever "temperature increase"
                else if (c.VerbS * 5 >= c.Seen * 4) { c.Dead = true; c.Verdict = "ends with a verb"; }
                // "polynomial of degree (n)", "circle of radius (r)": a group with of that mostly waits for a symbol
                else if (c.N > 2 && c.FollowSym * 3 >= c.Seen && c.Ids.Any(id => (cls[id] & OF) != 0)) { c.Dead = true; c.Verdict = "mostly in front of a symbol"; }
                // "scale motion" out of "synoptic-scale motion": mostly cut out of a word written with a hyphen
                else if (c.N > 1 && c.Cut * 2 > c.Seen) { c.Dead = true; c.Verdict = "cut out of a hyphenated word"; }
                // "sea surface", "synoptic-scale", "longwave": nearly always in front of another word, so no term by itself
                else if (c.FollowWord * 100 >= c.Seen * Front(c)) { c.Dead = true; c.Verdict = "mostly in front of another word (" + 100 * c.FollowWord / c.Seen + " %)"; }
            }

            // an abbreviation and what it stands for are one term
            foreach (var d in abbrLong)
            {
                int ab;
                if (!normIds.TryGetValue(d.Ab, out ab) || ab >= f1.Length || !normAbbr[ab]) continue;
                if (NoAbbr.Contains(d.Ab.ToLowerInvariant())) continue;          // the ISBN of a book is no term of its field
                int n = d.Ids.Length; bool countable = n <= MaxN;
                ulong h = Hash(d.Ids, 0, n);
                Cand c = null;
                if (countable) table[n].TryGetValue(h, out c);
                // an abbreviation that one document defines for itself and hardly uses does not belong to the name of the term
                bool known = d.Docs >= 2 || docCount < 5;
                if (d.Ab.Any(char.IsDigit)) continue;                         // "CMIP5", "ERA5": the number is not part of what the letters stand for
                if (c == null || c.Dead)
                {
                    if (f1[ab] + d.Defs < minMulti || u1[ab] < minUnits || !(known || f1[ab] >= minSingle)) continue;
                    int f = 0; Stat st;
                    if (countable && grams[n] != null && grams[n].TryGetValue(h, out st)) f = st.C;
                    var forms = c != null ? c.FormsAt : null;
                    c = new Cand { N = n, F = Math.Max(f, d.Defs), U = u1[ab], Ids = d.Ids, Made = true };
                    if (forms != null) c.FormsAt = forms;
                    list.Add(c);
                    if (countable) table[n][h] = c;
                }
                if (c.AbbId != 0 || !(known || f1[ab] * 5 >= c.F) || f1[ab] * 8 < c.F) continue;   // "Kelvin wave (KW)": hardly ever abbreviated
                c.Abb = d.Ab; c.AbbId = ab; c.AbbSurface = d.Surface; c.Usual = f1[ab] >= c.F;
                c.All = c.F + f1[ab];
                c.U = Math.Max(c.U, u1[ab]);
                abbrOwner[ab] = c;
                Cand single;
                if (table[1].TryGetValue(Hash(new[] { ab }, 0, 1), out single) && single != null) { single.Dead = true; single.Verdict = "abbreviation of " + d.Surface; }
            }

            // pieces of longer terms: "static energy" is nearly always part of "moist static energy"
            foreach (var c in list.OrderByDescending(x => x.N).ToList())
            {
                if (c.Dead) continue;
                if (c.N > 1 && !c.Made && c.MaxSuper * 4 >= c.All * 3) { c.Dead = true; c.Verdict = "a piece of a longer term"; continue; }
                if (c.N == 1 && c.MaxSuper * 100 >= c.All * 85) { c.Dead = true; c.Verdict = "a piece of a longer term"; continue; }
                for (int len = 1; len < c.N && len <= MaxN; len++)
                    for (int o = 0; o + len <= c.N; o++)
                    {
                        Cand sub = null;
                        if (!(len == 1 && abbrOwner.TryGetValue(c.Ids[o], out sub))) table[len].TryGetValue(Hash(c.Ids, o, len), out sub);
                        if (sub == null || sub.Dead || sub == c) continue;
                        sub.Nested += c.F; sub.Supers++;
                        if (c.F > sub.MaxSuper) sub.MaxSuper = c.F;
                    }
            }
            // C-value (Frantzi, Ananiadou and Mima, 2000), weighted by how widely the term is used
            foreach (var c in list)
            {
                c.Key = KeyOfIds(c.Ids);
                if (c.Dead) continue;
                double f = c.All - (c.Supers > 0 ? c.Nested / c.Supers : 0);
                c.C = Math.Log(Math.Min(c.N, MaxN) + 1, 2) * f;
                c.Score = c.C * (0.5 + 0.5 * Math.Sqrt(Math.Min(1.0, (double)c.U / units)));
                if (c.Score <= 0) { c.Dead = true; c.Verdict = "only used inside longer terms"; }
            }
            return list;
        }

        string KeyOfIds(int[] ids) { return string.Join(" ", ids.Select(i => normWords[i]).ToArray()); }

        // ---------- 5. choosing ----------

        List<Cand> pool;

        List<Cand> Select(List<Cand> cands)
        {
            pool = cands;
            var multi = cands.Where(c => !c.Dead && c.N > 1).OrderByDescending(c => c.Score).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            var single = cands.Where(c => !c.Dead && c.N == 1).ToList();
            int all = (int)Math.Round(Wanted * 1.15), wantM = (int)Math.Round(all * MultiShare);
            var picked = multi.Take(wantM).ToList();
            picked.AddRange(Singles(single, picked).Take(all - picked.Count));
            if (picked.Count < all) picked.AddRange(multi.Skip(wantM).Take(all - picked.Count));
            return picked;
        }

        const double MultiShare = 0.65;
        // In how many of 100 uses a candidate may stand in front of another word. A group with a vague last word
        // (synoptic scale) or with "of" (surfaces of constant) is given less room, and so is a word of the field (longwave).
        int Front(Cand c)
        {
            if (c.N == 1) return normAbbr[c.Ids[0]] ? 101 : WordLevel(c.Ids[0]) >= 3 ? 75 : 90;
            if (c.Hyph * 2 > c.Seen) return 55;                               // "planetary-scale", "low-frequency": written as one describing word
            int last = c.Ids[c.N - 1];
            if (proper[last] > 0.5 && !normAbbr[last]) return 70;             // "equatorial Rossby" (wave)
            bool loose = (cls[last] & VAGUE) != 0;
            foreach (int id in c.Ids) if ((cls[id] & OF) != 0) loose = true;
            return loose ? 75 : 82;
        }

        // The single words worth a place: words that carry terms, and technical words.
        List<Cand> Singles(List<Cand> single, List<Cand> multi)
        {
            var support = new Dictionary<int, int>();
            foreach (var m in multi) foreach (int id in m.Ids.Distinct()) { int c; support.TryGetValue(id, out c); support[id] = c + 1; }
            var r = new List<Cand>();
            foreach (var c in single)
            {
                int s; support.TryGetValue(c.Ids[0], out s);
                c.Support = s;
                if (s == 0 && WordLevel(c.Ids[0]) < 2) continue;          // an everyday word on which no term is built
                c.Rank = c.Score * (1 + 0.35 * Math.Min(s, 6)) * (WordLevel(c.Ids[0]) >= 3 ? 1.5 : 1);    // a word of the field counts more than a general word
                r.Add(c);
            }
            return r.OrderByDescending(c => c.Rank).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        }

        readonly Dictionary<int, int> wordLevels = new Dictionary<int, int>();

        // 1: an everyday word, 2: a word of general science, 3: a word of the field, 4: an abbreviation
        int WordLevel(int id)
        {
            int lv;
            if (wordLevels.TryGetValue(id, out lv)) return lv;
            string w = normWords[id];
            if (normAbbr[id]) lv = 4;
            else
            {
                int dash = w.LastIndexOf('-');
                if (dash >= 0) w = w.Substring(dash + 1);
                lv = Lexicon.Everyday.Contains(w) ? 1 : Lexicon.Science.Contains(w) ? 2 : 3;
                if (lv == 3 && (Lexicon.Adjectives.Contains(w) || Lexicon.Generic.Contains(w) || Lexicon.Vague.Contains(w) || Lexicon.BadFirst.Contains(w) || Lexicon.WeakTail.Contains(w) || Lexicon.Stop.Contains(w))) lv = 1;
                if (lv == 3 && w.Length >= 5)
                {   // convective is as advanced as convection
                    foreach (string s in Lexicon.Science) if (s.Length >= 4 && s[0] == w[0] && Words.Family(w, s)) { lv = 2; break; }
                    foreach (string s in Lexicon.Everyday) if (s.Length >= 4 && s[0] == w[0] && Words.Family(w, s)) { lv = 1; break; }
                }
                if (lv == 3 && Words.Describing(w)) lv = 2;                 // vertical, tropical, explicit
            }
            wordLevels[id] = lv;
            return lv;
        }

        class TermIndex
        {
            readonly Dictionary<ulong, int>[] by = new Dictionary<ulong, int>[10];
            readonly Dictionary<int, int> abbr = new Dictionary<int, int>();
            public TermIndex(List<Cand> terms)
            {
                for (int i = 0; i < by.Length; i++) by[i] = new Dictionary<ulong, int>();
                for (int t = 0; t < terms.Count; t++)
                {
                    var c = terms[t];
                    if (c.Ids.Length < by.Length) by[c.Ids.Length][Hash(c.Ids, 0, c.Ids.Length)] = t;
                    if (c.AbbId > 0) abbr[c.AbbId] = t;
                }
            }
            public int Find(int[] ids, int o, int len)
            {
                int t;
                if (len == 1 && abbr.TryGetValue(ids[o], out t)) return t;
                if (len < by.Length && by[len].TryGetValue(Hash(ids, o, len), out t)) return t;
                return -1;
            }
        }

        // After a first reading with the chosen terms: a group that hardly ever stands by itself is dropped.
        List<Cand> Refine(List<Cand> terms, Tagged tag)
        {
            var ix = new TermIndex(terms);
            var inside = new int[terms.Count];
            for (int t = 0; t < terms.Count; t++)
            {
                var c = terms[t];
                var seen = new HashSet<int>();
                for (int len = 1; len < c.N; len++)
                    for (int o = 0; o + len <= c.N; o++) { int sub = ix.Find(c.Ids, o, len); if (sub >= 0 && sub != t && seen.Add(sub)) inside[sub]++; }
            }
            var multi = new List<Cand>(); var single = new List<Cand>();
            for (int t = 0; t < terms.Count; t++)
            {
                var c = terms[t]; c.Free = tag.Free[t];
                if (c.N == 1) { single.Add(c); continue; }
                if (!c.Made && inside[t] < 3 && c.Free * 4 < tag.All[t]) { c.Dead = true; c.Verdict = "nearly always inside a longer term"; continue; }
                multi.Add(c);
            }
            multi = multi.OrderByDescending(c => c.Score).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            int wantM = (int)Math.Round(Wanted * MultiShare);
            var picked = multi.Take(wantM).ToList();
            picked.AddRange(Singles(single, picked).Take(Wanted - picked.Count));
            if (picked.Count < Wanted) picked.AddRange(multi.Skip(wantM).Take(Wanted - picked.Count));
            return picked.OrderByDescending(c => c.Score).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        }

        // ---------- 6. reading the text with the terms ----------

        class Tagged
        {
            public int[] Free, All, Sents;              // per term: uses as the longest term at its place; all uses; sentences
            public Dictionary<int, int>[] Docs;         // per term: uses per document
            public int[][] Best, BestScore;             // per term: the sentences that show it best
            public Dictionary<long, int[]> Pairs = new Dictionary<long, int[]>();   // two terms in one sentence: count, units, last unit, sentence, its score
            public Dictionary<long, int[]> Isa = new Dictionary<long, int[]>();     // general term, example: count, sentence, its length, pattern
        }

        int Word(string w) { int id; return normIds.TryGetValue(w, out id) ? id : -1; }
        HashSet<int> WordSet(string words) { var r = new HashSet<int>(); foreach (string w in words.Split(' ')) { int id = Word(w); if (id > 0) r.Add(id); } return r; }

        int wSuch, wAs, wAnd, wOr, wOther, wIs, wAre, wA, wAn, wThe, wOf, wTo;
        HashSet<int> wIncluding, wKind, wDefines, wNamed, wSaid;

        static void Insert(Dictionary<long, int> next, List<int> terminal, int[] ids, int term)
        {
            int node = 0;
            foreach (int id in ids)
            {
                long key = ((long)node << 32) | (uint)id; int to;
                if (!next.TryGetValue(key, out to)) { to = terminal.Count; terminal.Add(-1); next[key] = to; }
                node = to;
            }
            if (terminal[node] < 0) terminal[node] = term;
        }

        static void Offer(Tagged g, int term, int sentence, int score)
        {
            int[] best = g.Best[term], sc = g.BestScore[term];
            for (int k = 0; k < best.Length; k++) if (best[k] == sentence) return;
            for (int k = 0; k < best.Length; k++)
            {
                if (best[k] >= 0 && sc[k] >= score) continue;
                for (int j = best.Length - 1; j > k; j--) { best[j] = best[j - 1]; sc[j] = sc[j - 1]; }
                best[k] = sentence; sc[k] = score;
                return;
            }
        }

        // What the words between two terms say: 1 "A such as B", 2 "B and other A", 3 "B is a A", 4 "A including B"; 0: nothing of the kind.
        int Between(int from, int to)
        {
            int p = from;
            if (p < to && T[p] == 0) p++;                                   // a comma
            if (p >= to) return 0;
            int w = T[p], kind;
            if (w == wSuch && p + 1 < to && T[p + 1] == wAs) { kind = 1; p += 2; }
            else if (wIncluding.Contains(w)) { kind = 4; p++; }
            else if ((w == wAnd || w == wOr) && p + 1 < to && T[p + 1] == wOther) { kind = 2; p += 2; }
            else if (w == wIs && p + 1 < to && (T[p + 1] == wA || T[p + 1] == wAn))
            {
                kind = 3; p += 2;
                if (p + 1 < to && wKind.Contains(T[p]) && T[p + 1] == wOf) p += 2;
            }
            else return 0;
            for (; p < to; p++) if ((cls[T[p]] & DET) == 0) return 0;       // only the, a, this may still come
            return kind;
        }

        // does the term that ends before this place stand at the end of its group of words (not "wind" in "wind shear")
        bool Closed(int end) { int t = T[end]; return t == 0 || (cls[t] & (STOP | OF)) != 0; }

        bool PluralAt(int at) { string w = NoPoss(rawShow[R[at]]).ToLowerInvariant(); return Words.Singular(w) != w; }

        // ", B", ", and B", "and B", "or B" continue a list
        bool ListGap(int from, int to)
        {
            int p = from;
            if (p < to && T[p] == 0) p++;
            if (p < to && (T[p] == wAnd || T[p] == wOr)) p++;
            if (p == from) return false;
            for (; p < to; p++) if ((cls[T[p]] & DET) == 0) return false;
            return true;
        }

        static void Note(Tagged g, int general, int example, int sentence, int length, int kind, int n, bool plural)
        {
            if (general == example) return;
            long key = (long)general * n + example; int[] st;
            if (!g.Isa.TryGetValue(key, out st)) { st = new[] { 0, sentence, length, kind, 0 }; g.Isa[key] = st; }
            st[0]++;
            if (plural && kind <= 2) st[4]++;
            if (length < st[2] && length >= 8) { st[1] = sentence; st[2] = length; }
            if (kind < st[3]) st[3] = kind;
        }

        Tagged Tag(List<Cand> terms, bool full)
        {
            int n = terms.Count;
            var next = new Dictionary<long, int>(); var terminal = new List<int> { -1 };
            for (int t = 0; t < n; t++)
            {
                Insert(next, terminal, terms[t].Ids, t);
                if (terms[t].AbbId > 0) Insert(next, terminal, new[] { terms[t].AbbId }, t);
            }
            var g = new Tagged { Free = new int[n], All = new int[n], Sents = new int[n], Docs = new Dictionary<int, int>[n], Best = new int[n][], BestScore = new int[n][] };
            if (full) for (int t = 0; t < n; t++) { g.Docs[t] = new Dictionary<int, int>(); g.Best[t] = new[] { -1, -1, -1, -1, -1, -1 }; g.BestScore[t] = new int[6]; }
            wSuch = Word("such"); wAs = Word("as"); wAnd = Word("and"); wOr = Word("or"); wOther = Word("other"); wIs = Word("is"); wAre = Word("are");
            wA = Word("a"); wAn = Word("an"); wThe = Word("the"); wOf = Word("of"); wTo = Word("to");
            wIncluding = WordSet("including especially particularly notably namely"); wKind = WordSet("kind type form class sort");
            wDefines = WordSet("refers refer denotes denote describes describe means represents represent"); wNamed = WordSet("called termed named");
            wSaid = WordSet("defined called known termed");
            var ms = new List<int>(); var distinct = new List<int>(); var lastDoc = new int[n];
            for (int s = 0; s < sCount; s++)
            {
                if ((s & 8191) == 0) Say(full ? "Looking for connections" : "Checking the terms against the text", (full ? 0.80 : 0.70) + 0.10 * s / sCount);
                int a = sAt[s], b = sAt[s + 1], doc = sDoc[s];
                ms.Clear();
                int free = a;
                for (int i = a; i < b; i++)
                {
                    if (T[i] == 0) { if (free <= i) free = i + 1; continue; }
                    int node = 0, best = -1, bestLen = 0;
                    for (int k = 0; i + k < b; k++)
                    {
                        int id = T[i + k];
                        if (id == 0 || !next.TryGetValue(((long)node << 32) | (uint)id, out node)) break;
                        int term = terminal[node];
                        if (term < 0) continue;
                        best = term; bestLen = k + 1;
                        g.All[term]++;
                        if (full) { int dc; g.Docs[term].TryGetValue(doc, out dc); g.Docs[term][doc] = dc + 1; }
                    }
                    if (i < free) continue;
                    if (best < 0) { free = i + 1; continue; }
                    ms.Add(best); ms.Add(i); ms.Add(i + bestLen);
                    g.Free[best]++;
                    free = i + bestLen;
                }
                int count = ms.Count / 3;
                if (!full || count == 0) continue;
                int len = b - a;
                for (int m = 0; m < count; m++)
                {   // how well the sentence shows the term: a sentence that says what the term is, of middling length
                    int term = ms[3 * m], at = ms[3 * m + 1], end = ms[3 * m + 2];
                    int score = len < 8 ? -30 : len > 60 ? -20 - (len - 60) / 4 : -Math.Abs(len - 26) / 3;
                    if (at - a <= 2) score += 6;
                    int x = end < b ? T[end] : 0, y = end + 1 < b ? T[end + 1] : 0;
                    if ((x == wIs || x == wAre) && (y == wA || y == wAn || y == wThe || wSaid.Contains(y))) score += 30;
                    else if (wDefines.Contains(x)) score += 30;
                    int p1 = at - 1 >= a ? T[at - 1] : 0, p2 = at - 2 >= a ? T[at - 2] : 0;
                    if (wNamed.Contains(p1) || (p1 == wAs && (wSaid.Contains(p2) || p2 == wTo))) score += 25;
                    if (lastDoc[term] != doc + 1) { lastDoc[term] = doc + 1; score += 4; }
                    Offer(g, term, s, score);
                }
                distinct.Clear();
                for (int m = 0; m < count; m++) if (!distinct.Contains(ms[3 * m])) distinct.Add(ms[3 * m]);
                foreach (int t in distinct) g.Sents[t]++;
                if (distinct.Count >= 2 && distinct.Count <= 12)
                {
                    int unit = sUnit[s] + 1, sc = -Math.Abs(len - 22);
                    for (int x = 0; x < distinct.Count; x++)
                        for (int y = x + 1; y < distinct.Count; y++)
                        {
                            int p = Math.Min(distinct[x], distinct[y]), q = Math.Max(distinct[x], distinct[y]);
                            long key = (long)p * n + q; int[] st;
                            if (!g.Pairs.TryGetValue(key, out st)) { st = new[] { 0, 0, 0, -1, int.MinValue }; g.Pairs[key] = st; }
                            st[0]++;
                            if (st[2] != unit) { st[2] = unit; st[1]++; }
                            if (sc > st[4]) { st[4] = sc; st[3] = s; }
                        }
                }
                for (int m = 0; m + 1 < count; m++)
                {
                    int kind = Between(ms[3 * m + 2], ms[3 * (m + 1) + 1]);
                    if (kind == 0) continue;
                    int first = ms[3 * m], second = ms[3 * (m + 1)], secondEnd = ms[3 * (m + 1) + 2];
                    if (!Closed(secondEnd)) continue;
                    if (kind == 2 || kind == 3) { Note(g, second, first, s, len, kind, n, PluralAt(secondEnd - 1)); continue; }
                    bool plural = PluralAt(ms[3 * m + 2] - 1);
                    Note(g, first, second, s, len, kind, n, plural);
                    for (int k = m + 1; k + 1 < count && k < m + 6; k++)
                    {
                        if (!ListGap(ms[3 * k + 2], ms[3 * (k + 1) + 1]) || !Closed(ms[3 * (k + 1) + 2])) break;
                        Note(g, first, ms[3 * (k + 1)], s, len, kind, n, plural);
                    }
                }
            }
            return g;
        }

        // ---------- 7. the graph ----------

        // the words of the text at a place, as written
        string Surface(int pos, int n)
        {
            var sb = new StringBuilder();
            for (int k = 0; k < n; k++)
            {
                int i = pos + k; string w = rawShow[R[i]];
                if (P[i] != 0) { string[] parts = w.Split('-'); w = nb[i] < parts.Length ? parts[nb[i]] : normWords[T[i]]; }
                if (k > 0) sb.Append(P[i] >= 2 ? '-' : ' ');
                sb.Append(w);
            }
            return sb.ToString();
        }

        static string LastWord(string s) { int i = s.LastIndexOfAny(new[] { ' ', '-' }); return i < 0 ? s : s.Substring(i + 1); }
        static bool IsPlural(string low) { string w = LastWord(low); return Words.Singular(w) != w; }
        static string NoNumber(string low) { return string.Join(" ", low.Split(' ').Select(w => w.IndexOf('\'') >= 0 || w.IndexOf('\u2019') >= 0 ? w : Words.Singular(w)).ToArray()); }

        // The name of a term: the way the documents write it most often, in the singular where they use it.
        string NameOf(Cand c)
        {
            c.Other = new List<string>();
            if (c.N == 1 && normAbbr[c.Ids[0]]) return normWords[c.Ids[0]];
            string name;
            if (c.FormsAt.Count > 0)
            {
                var groups = new Dictionary<string, int>(StringComparer.Ordinal);
                var exact = new Dictionary<string, List<KeyValuePair<string, int>>>(StringComparer.Ordinal);
                foreach (var f in c.FormsAt.Values)
                {
                    string s = NoPoss(Surface(f[1], c.N)), low = s.ToLowerInvariant();
                    Add(groups, low, f[0]);
                    List<KeyValuePair<string, int>> l;
                    if (!exact.TryGetValue(low, out l)) { l = new List<KeyValuePair<string, int>>(); exact[low] = l; }
                    l.Add(new KeyValuePair<string, int>(s, f[0]));
                }
                var order = groups.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
                // the capitals of a way of writing: those that most of its uses have
                Func<string, string> cased = delegate(string form)
                {
                    char[] chars = form.ToCharArray(); int total = 0; var upper = new int[chars.Length];
                    foreach (var e in exact[form])
                    {
                        total += e.Value;
                        for (int i = 0; i < chars.Length && i < e.Key.Length; i++) if (char.IsUpper(e.Key[i])) upper[i] += e.Value;
                    }
                    for (int i = 0; i < chars.Length; i++) if (upper[i] * 2 > total) chars[i] = char.ToUpperInvariant(chars[i]);
                    return new string(chars);
                };
                string top = order[0].Key, shown = top, single = null;
                string topEnd = LastWord(cased(top));
                bool nameEnd = char.IsUpper(topEnd[0]) && !IsAbbr(SingleAbbr(topEnd));      // "United States", "Great Plains": the s is part of the name
                if (IsPlural(top) && !nameEnd)
                {
                    foreach (var kv in order)
                        if (!IsPlural(kv.Key) && NoNumber(kv.Key) == NoNumber(top)) { shown = kv.Key; single = ""; break; }
                    if (single == null) { string s = Words.Singular(LastWord(top)); if (lowerCount.ContainsKey(s)) single = s; }
                }
                name = cased(shown);
                if (!string.IsNullOrEmpty(single)) name = SingularEnd(name, single);
                string same = NoNumber(top);
                foreach (var kv in order)
                    if (kv.Value >= 2 && c.Other.Count < 4 && NoNumber(kv.Key) != same && !c.Other.Contains(NoNumber(kv.Key))) c.Other.Add(NoNumber(kv.Key));
            }
            else if (c.AbbSurface != null)
            {
                // the words in front of "(CCKWs)" are often in the plural: convectively coupled Kelvin waves.
                // A name keeps its s: European Centre for Medium-Range Weather Forecasts.
                name = Decap(c.AbbSurface);
                string last = LastWord(name), one = Words.Singular(last);
                if (char.IsLower(last[0]) && one != last && lowerCount.ContainsKey(one)) name = SingularEnd(name, one);
            }
            else name = c.Key;
            if (c.Abb != null) name += " (" + c.Abb + ")";
            return name;
        }

        // the last word of a name in the singular, with the capitals it has: "Kelvin Waves" as "Kelvin Wave", "CCKWs" as "CCKW"
        static string SingularEnd(string name, string single)
        {
            string w = LastWord(name), head = name.Substring(0, name.Length - w.Length);
            if (w.Length >= single.Length && string.Compare(w, 0, single, 0, single.Length, StringComparison.OrdinalIgnoreCase) == 0) return head + w.Substring(0, single.Length);
            return head + (char.IsUpper(w[0]) ? char.ToUpperInvariant(single[0]) + single.Substring(1) : single);
        }

        // "Top Of the Atmosphere" as "top of the atmosphere"; names keep their capital
        string Decap(string surface)
        {
            string[] words = Dashes(surface).Split(' ');
            int capitals = 0, counted = 0;
            foreach (string w in words) if (!Small.Contains(w.ToLowerInvariant())) { counted++; if (char.IsUpper(w[0])) capitals++; }
            if (capitals * 2 > counted) return string.Join(" ", words);          // a name: National Center for Atmospheric Research
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (w.Length < 2 || !char.IsUpper(w[0]) || IsAbbr(w)) continue;
                bool name = false;
                foreach (string part in w.ToLowerInvariant().Split('-'))
                {
                    int id;
                    if (!normIds.TryGetValue(NormWord(part), out id) || id >= proper.Length || proper[id] > 0.5) name = true;
                }
                if (!name) words[i] = w.ToLowerInvariant();
            }
            return string.Join(" ", words);
        }

        public List<string> TermKeys = new List<string>();

        Graph Assemble(List<Cand> terms, Tagged tag, string folder, string title)
        {
            int n = terms.Count;
            var ix = new TermIndex(terms);
            var taken = new HashSet<string>(StringComparer.Ordinal);
            for (int t = 0; t < n; t++)
            {
                var c = terms[t]; c.Index = t; c.Name = NameOf(c);
                var names = Graph.Aliases(c.Name);
                foreach (string a in names) if (taken.Contains(a)) c.Hidden = true;      // two groups of words that are written alike
                if (!c.Hidden) foreach (string a in names) taken.Add(a);
            }

            // what a term is built on: the longest terms inside its wording, and the words its describing words come from
            var parents = new List<int>[n]; var labels = new List<string>[n];
            var singles = new List<int>();
            for (int t = 0; t < n; t++) if (terms[t].N == 1 && !terms[t].Hidden && !normAbbr[terms[t].Ids[0]]) singles.Add(t);
            for (int t = 0; t < n; t++)
            {
                var c = terms[t]; parents[t] = new List<int>(); labels[t] = new List<string>();
                if (c.Hidden) continue;
                if (c.N == 1)
                {
                    string w = normWords[c.Ids[0]]; int dash = w.LastIndexOf('-');
                    if (dash > 0 && !normAbbr[c.Ids[0]])
                    {
                        string tail = w.Substring(dash + 1);
                        foreach (int s in singles) if (s != t && normWords[terms[s].Ids[0]] == tail) { parents[t].Add(s); labels[t].Add("a kind of"); break; }
                    }
                    continue;
                }
                int ofAt = -1;
                for (int k = 0; k < c.N; k++) if ((cls[c.Ids[k]] & OF) != 0) { ofAt = k; break; }
                int headEnd = ofAt > 0 ? ofAt : c.N;
                var found = new List<int[]>();                  // start, length, term
                for (int len = c.N - 1; len >= 1; len--)
                    for (int o = 0; o + len <= c.N; o++)
                    {
                        int sub = ix.Find(c.Ids, o, len);
                        if (sub < 0 || sub == t || terms[sub].Hidden) continue;
                        bool within = false;
                        foreach (var f in found) if (o >= f[0] && o + len <= f[0] + f[1]) { within = true; break; }
                        if (!within) found.Add(new[] { o, len, sub });
                    }
                var covered = new bool[c.N];
                foreach (var f in found.OrderByDescending(f => f[0] + f[1] == headEnd ? 1 : 0).ThenByDescending(f => f[1]).ThenBy(f => f[0]).ToList())
                {
                    for (int k = f[0]; k < f[0] + f[1]; k++) covered[k] = true;
                    if (parents[t].Count >= 3 || parents[t].Contains(f[2])) continue;
                    parents[t].Add(f[2]); labels[t].Add(f[0] + f[1] == headEnd ? "a kind of" : "refers to");
                }
                for (int k = 0; k < c.N && parents[t].Count < 3; k++)
                {
                    if (covered[k] || (cls[c.Ids[k]] & (OF | STOP | ABBR)) != 0) continue;
                    string w = normWords[c.Ids[k]];
                    if (w.Length < 5) continue;
                    foreach (int s in singles)
                    {
                        if (s == t || parents[t].Contains(s) || !Words.Family(w, normWords[terms[s].Ids[0]])) continue;
                        parents[t].Add(s); labels[t].Add("refers to");
                        break;
                    }
                }
            }

            // levels: a word by the word lists; a term one above the most advanced thing in it
            var wordLv = new string[n]; var doing = new bool[n];
            Func<int, int> level = null;
            level = t =>
            {
                var c = terms[t];
                if (c.Level > 0 || doing[t]) return c.Base;
                doing[t] = true;
                int top = 0; var lv = new List<string>();
                foreach (int id in c.Ids)
                {
                    if ((cls[id] & (OF | STOP)) != 0) continue;
                    int l = c.N > 1 && abbrOwner.ContainsKey(id) ? 0 : WordLevel(id);
                    lv.Add(l.ToString());
                    top = Math.Max(top, l);
                }
                wordLv[t] = string.Join("", lv.ToArray());
                foreach (int p in parents[t]) top = Math.Max(top, level(p));
                c.Base = c.N == 1 && parents[t].Count == 0 ? Math.Max(1, top) : Math.Max(2, Math.Min(5, top + 1));
                c.Level = c.Usual && c.Base < 4 ? c.Base + 1 : c.Base;        // a term that is mostly written as its abbreviation: one level up
                return c.Base;
            };
            for (int t = 0; t < n; t++) level(t);

            var g = new Graph();
            g.D.Title = title ?? ""; g.D.Folder = folder ?? ""; g.D.Scanned = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            g.D.LevelNames = (string[])Graph.DefaultLevels.Clone();
            for (int d = 0; d < docCount; d++) g.D.Sources.Add(new Source { Path = docs[d].Path, Pages = docs[d].Pages, Words = docWords[d], Read = docs[d].Read ?? "text" });

            var linked = new HashSet<long>();
            var why = new List<KeyValuePair<GEdge, int>>();
            Func<int, int, long> pair = (x, y) => (long)Math.Min(x, y) * n + Math.Max(x, y);
            for (int t = 0; t < n; t++)
                for (int k = 0; k < parents[t].Count; k++)
                {
                    int p = parents[t][k];
                    if (linked.Add(pair(p, t))) g.D.Edges.Add(new GEdge { From = p + 1, To = t + 1, Kind = "builds", Label = labels[t][k] });
                }
            int built = g.D.Edges.Count;

            var above = new HashSet<int>[n];
            Func<int, HashSet<int>> up = null;
            up = t =>
            {
                if (above[t] != null) return above[t];
                var r = new HashSet<int>(); above[t] = r;
                foreach (int p in parents[t]) { r.Add(p); foreach (int q in up(p)) r.Add(q); }
                return r;
            };

            // "feedbacks such as the cloud feedback": what the text itself names as an example of what
            var isa = new List<int[]>();
            foreach (var kv in tag.Isa)
            {
                int a = (int)(kv.Key / n), b = (int)(kv.Key % n); int[] st = kv.Value;
                if (terms[a].Hidden || terms[b].Hidden || linked.Contains(pair(a, b))) continue;
                if (!(st[4] > 0 || st[0] >= 2)) continue;                   // said once, it must be said plainly: "feedbacks such as ..."
                int[] back;
                if (tag.Isa.TryGetValue((long)b * n + a, out back) && (back[0] > st[0] || (back[0] == st[0] && b < a))) continue;
                if (up(a).Contains(b)) continue;
                isa.Add(new[] { a, b, st[0], st[1] });
            }
            var perExample = new int[n]; var perGeneral = new int[n]; int room = (int)Math.Round(0.3 * n);
            foreach (var e in isa.OrderByDescending(e => e[2]).ThenBy(e => e[0]).ThenBy(e => e[1]).ToList())
            {
                if (room <= 0) break;
                if (perExample[e[1]] >= 2 || perGeneral[e[0]] >= 6 || !linked.Add(pair(e[0], e[1]))) continue;
                perExample[e[1]]++; perGeneral[e[0]]++; room--;
                var edge = new GEdge { From = e[0] + 1, To = e[1] + 1, Kind = "example", Label = "an example of", Count = e[2] };
                g.D.Edges.Add(edge); why.Add(new KeyValuePair<GEdge, int>(edge, e[3]));
            }
            int examples = g.D.Edges.Count - built;

            // terms that the text uses in the same sentence far more often than chance would have it
            var kids = new HashSet<int>[n];
            for (int t = 0; t < n; t++) kids[t] = new HashSet<int>();
            for (int t = 0; t < n; t++) foreach (int p in parents[t]) kids[p].Add(t);
            double S = Math.Max(1, sCount);
            int minCo = Math.Max(3, minMulti);
            var co = new List<KeyValuePair<double, int[]>>();
            foreach (var kv in tag.Pairs)
            {
                int a = (int)(kv.Key / n), b = (int)(kv.Key % n); int[] st = kv.Value;
                if (st[0] < minCo || st[1] < Math.Min(2, units)) continue;
                if (terms[a].Hidden || terms[b].Hidden || linked.Contains(kv.Key)) continue;
                if (up(a).Contains(b) || up(b).Contains(a) || kids[a].Overlaps(kids[b])) continue;
                double pab = st[0] / S, pa = tag.Sents[a] / S, pb = tag.Sents[b] / S;
                double npmi = Math.Log(pab / (pa * pb)) / -Math.Log(pab);
                if (npmi < 0.25) continue;
                double weight = npmi * Math.Log(1 + st[0]);
                if (terms[a].N == 1 && terms[a].Level <= 2) weight *= 0.6;
                if (terms[b].N == 1 && terms[b].Level <= 2) weight *= 0.6;
                co.Add(new KeyValuePair<double, int[]>(weight, new[] { a, b, st[0], st[3] }));
            }
            co = co.OrderByDescending(x => x.Key).ThenBy(x => x.Value[0]).ThenBy(x => x.Value[1]).ToList();
            var deg = new int[n]; var coDeg = new int[n];
            foreach (var e in g.D.Edges) { deg[e.From - 1]++; deg[e.To - 1]++; }
            int budget = Math.Max((int)Math.Round(0.10 * n), Math.Min((int)Math.Round(0.40 * n), (int)Math.Round(LinksPerTerm * n) - g.D.Edges.Count));
            for (int round = 0; round < 2; round++)
                foreach (var x in co)
                {
                    int a = x.Value[0], b = x.Value[1];
                    if (budget <= 0) break;
                    if (round == 0 && deg[a] > 0 && deg[b] > 0) continue;              // first the terms that have no link yet
                    if (coDeg[a] >= 2 || coDeg[b] >= 2 || !linked.Add(pair(a, b))) continue;
                    bool ab = terms[a].Level < terms[b].Level || (terms[a].Level == terms[b].Level && tag.All[a] >= tag.All[b]);
                    var edge = new GEdge { From = (ab ? a : b) + 1, To = (ab ? b : a) + 1, Kind = "cooc", Label = "used together", Count = x.Value[2] };
                    g.D.Edges.Add(edge); why.Add(new KeyValuePair<GEdge, int>(edge, x.Value[3]));
                    deg[a]++; deg[b]++; coDeg[a]++; coDeg[b]++; budget--;
                }
            int together = g.D.Edges.Count - built - examples;

            // the sentences that show the terms and the links
            var show = new List<int>[n]; var wanted = new HashSet<int>();
            for (int t = 0; t < n; t++)
            {
                show[t] = new List<int>(); var seenDocs = new HashSet<int>();
                foreach (int s in tag.Best[t]) if (s >= 0 && show[t].Count < 3 && seenDocs.Add(sDoc[s])) show[t].Add(s);
                foreach (int s in tag.Best[t]) if (s >= 0 && show[t].Count < 3 && !show[t].Contains(s)) show[t].Add(s);
                foreach (int s in show[t]) wanted.Add(s);
            }
            // a term that the documents use only inside longer terms (convection, always deep or shallow convection): the sentences of those
            for (int t = 0; t < n; t++)
            {
                if (show[t].Count > 0) continue;
                int self = t;
                foreach (int kid in Enumerable.Range(0, n).Where(q => parents[q].Contains(self)).OrderByDescending(q => tag.All[q]).ToList())
                    foreach (int s in show[kid]) if (show[t].Count < 3 && !show[t].Contains(s)) show[t].Add(s);
            }
            foreach (var kv in why) if (kv.Value >= 0) wanted.Add(kv.Value);
            var text = Fetch(wanted);
            foreach (var kv in why)
            {
                string s;
                if (kv.Value >= 0 && text.TryGetValue(kv.Value, out s)) kv.Key.Why = new Example { Text = s, Doc = sDoc[kv.Value], Page = sPageL[kv.Value] };
            }
            for (int t = 0; t < n; t++)
            {
                var c = terms[t];
                if (c.Hidden) continue;
                var node = new GNode { Id = t + 1, Name = c.Name, Level = c.Level, Freq = tag.All[t] };
                Graph.Scatter(node);
                node.Docs = tag.Docs[t].OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => new[] { kv.Key, kv.Value }).ToList();
                node.Examples = new List<Example>();
                foreach (int s in show[t]) { string x; if (text.TryGetValue(s, out x)) node.Examples.Add(new Example { Text = x, Doc = sDoc[s], Page = sPageL[s] }); }
                if (c.Other.Count > 0) node.Forms = c.Other;
                g.D.Nodes.Add(node);
                TermKeys.Add(c.Key);
                if (c.AbbId > 0) TermKeys.Add(normWords[c.AbbId]);
            }
            g.D.Edges.RemoveAll(e => terms[e.From - 1].Hidden || terms[e.To - 1].Hidden);
            g.Reindex();

            Report.AppendLine("documents\t" + docCount + "\twords\t" + WordsRead + "\tsentences\t" + sCount + "\tunits\t" + units);
            Report.AppendLine("minimum uses\tword " + minSingle + "\tgroup " + minMulti + "\tunits " + minUnits);
            Report.AppendLine("candidates\t" + pool.Count + "\tof which usable\t" + pool.Count(c => !c.Dead));
            Report.AppendLine("terms\t" + g.D.Nodes.Count + "\tlinks\t" + g.D.Edges.Count + "\tbuilt on\t" + built + "\texample of\t" + examples + "\tused together\t" + together);
            Report.AppendLine();
            Report.AppendLine("TERM\tname\tkey\twords\tuses\tunits\tscore\tlevel\tword levels\tbuilt on\tbefore a word %");
            for (int t = 0; t < n; t++)
            {
                var c = terms[t];
                if (c.Hidden) continue;
                Report.AppendLine("TERM\t" + c.Name + "\t" + c.Key + "\t" + c.N + "\t" + tag.All[t] + "\t" + c.U + "\t" + c.Score.ToString("0.0") + "\t" + c.Level + "\t" + wordLv[t] + "\t" + string.Join("; ", parents[t].Select(p => terms[p].Name).ToArray()) + "\t" + (c.Seen > 0 ? 100 * c.FollowWord / c.Seen : 0));
            }
            Report.AppendLine();
            foreach (var e in g.D.Edges)
                if (e.Kind != "builds") Report.AppendLine("LINK\t" + e.Kind + "\t" + terms[e.From - 1].Name + "\t" + terms[e.To - 1].Name + "\t" + e.Count + "\t" + (e.Why != null ? e.Why.Text : ""));
            Report.AppendLine();
            var chosen = new HashSet<Cand>(terms);
            foreach (var c in pool.Where(c => !c.Dead && !chosen.Contains(c)).OrderByDescending(c => c.Score).Take(80))
                Report.AppendLine("NEXT\t" + c.Key + "\t" + c.All + "\t" + c.U + "\t" + c.Score.ToString("0.0") + "\t" + c.Support);
            Report.AppendLine();
            foreach (var c in pool.Where(c => c.Dead && c.Verdict != null).OrderByDescending(c => c.All).Take(80))
                Report.AppendLine("DROPPED\t" + c.Key + "\t" + c.All + "\t" + c.Verdict);
            return g;
        }

        public static double LinksPerTerm = 1.35;



        Dictionary<int, string> Fetch(IEnumerable<int> sentences)
        {
            var byDoc = new Dictionary<int, Dictionary<int, List<int>>>();          // document, paragraph, sentences
            foreach (int s in sentences)
            {
                Dictionary<int, List<int>> paras; List<int> l;
                if (!byDoc.TryGetValue(sDoc[s], out paras)) { paras = new Dictionary<int, List<int>>(); byDoc[sDoc[s]] = paras; }
                if (!paras.TryGetValue(sParaL[s], out l)) { l = new List<int>(); paras[sParaL[s]] = l; }
                l.Add(s);
            }
            var r = new Dictionary<int, string>();
            foreach (var kv in byDoc)
            {
                string file = docs[kv.Key].TextFile;
                if (!File.Exists(file)) continue;
                int para = -1;
                foreach (string line in File.ReadLines(file, Encoding.UTF8))
                {
                    para++;
                    List<int> l;
                    if (!kv.Value.TryGetValue(para, out l)) continue;
                    var sents = SplitSentences(line.Substring(line.IndexOf('\t') + 1));
                    foreach (int s in l) if (sIdxL[s] < sents.Count) r[s] = Clean(sents[sIdxL[s]]);
                }
            }
            return r;
        }

        static string Clean(string s)
        {
            // a sign that the font of a PDF left without meaning (a degree sign that is read as a control character) becomes a space
            s = Regex.Replace(s.Replace("\u00ad", ""), @"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F-\x9F]", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length > 420) s = s.Substring(0, char.IsHighSurrogate(s[399]) ? 399 : 400).TrimEnd() + " \u2026";
            return s;
        }

        // for testing: what became of a group of words
        public string Explain(string name)
        {
            var m = Regex.Match(name, @"^(.*?)\s*\(([^)]+)\)\s*$");
            int known = f1.Length;
            int[] ids = IdsOf(m.Success ? m.Groups[1].Value : name);
            if (ids == null) return "cannot be read as words";
            foreach (int id in ids) if (id >= known) return "has a word the documents do not use";
            int n = ids.Length;
            if (n > MaxN) return "longer than " + MaxN + " words";
            int f, u;
            if (n == 1) { f = f1[ids[0]]; u = u1[ids[0]]; }
            else
            {
                Stat st;
                if (!grams[n].TryGetValue(Hash(ids, 0, n), out st)) return "used fewer than " + minMulti + " times as a group";
                f = st.C; u = st.U;
            }
            string head = f + " uses, " + u + " units: ";
            Cand c;
            table[n].TryGetValue(Hash(ids, 0, n), out c);
            if (c == null)
            {
                if (f < (n == 1 ? minSingle : minMulti)) return head + "too rare";
                if (u < minUnits) return head + "in too few documents";
                return head + (Why(ids, 0, n, f, u) ?? "never met as a group");
            }
            if (c.Dead) return head + c.Verdict;
            int rank = 1 + pool.Count(x => !x.Dead && (x.N > 1) == (c.N > 1) && x.Score > c.Score);
            return head + "usable, score " + c.Score.ToString("0.0") + ", place " + rank + (n == 1 ? " among words, carries " + c.Support + " terms" : " among groups");
        }
    }
}
