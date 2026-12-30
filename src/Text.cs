using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace TermRing
{
    // The word lists of words\*.txt. build.cmd builds them into the program; a program built without them reads the files.
    public static class Lexicon
    {
        public static HashSet<string> Stop, Verbs, VerbForms, Adjectives, Generic, BadFirst, Vague, WeakTail, Nouns, Everyday, Science;
        static bool loaded;
        static readonly object gate = new object();

        public static void Load()
        {
            lock (gate)
            {
                if (loaded) return;
                Stop = Read("stop"); Verbs = Read("verbs"); Adjectives = Read("adjectives"); Generic = Read("generic"); BadFirst = Read("badfirst"); Vague = Read("vague");
                WeakTail = Read("weaktail"); Nouns = Read("nouns"); Everyday = Read("everyday"); Science = Read("science");
                VerbForms = new HashSet<string>();
                if (Stop.Count == 0 || Everyday.Count == 0) throw new InvalidOperationException("The word lists (the folder \"words\") are missing.");
                foreach (string v in Verbs) { VerbForms.Add(v); VerbForms.Add(Words.ThirdPerson(v)); }
                loaded = true;
            }
        }

        static HashSet<string> Read(string name)
        {
            string text = null;
            var asm = Assembly.GetExecutingAssembly();
            using (var s = asm.GetManifestResourceStream("words." + name + ".txt"))
                if (s != null) using (var r = new StreamReader(s, Encoding.UTF8)) text = r.ReadToEnd();
            string dir = Path.GetDirectoryName(asm.Location);
            for (int i = 0; i < 3 && dir != null && text == null; i++, dir = Path.GetDirectoryName(dir))
            {
                string f = Path.Combine(dir, "words", name + ".txt");
                if (File.Exists(f)) text = File.ReadAllText(f, Encoding.UTF8);
            }
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (text == null) return set;
            foreach (string line in text.Split('\n'))
            {
                string l = line.Trim();
                if (l.Length == 0 || l[0] == '#') continue;
                foreach (string w in l.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)) set.Add(w.ToLowerInvariant());
            }
            return set;
        }
    }

    // What the program knows about English words: plural and singular, British and American spelling, which words
    // describe and which name, and which words belong to one family (convection, convective).
    public static class Words
    {
        static Dictionary<string, string> Map(string pairs)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            string[] p = pairs.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < p.Length; i += 2) d[p[i]] = p[i + 1];
            return d;
        }

        static HashSet<string> Set(string words) { return new HashSet<string>(words.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal); }

        static bool IsVowel(char c) { return c == 'a' || c == 'e' || c == 'i' || c == 'o' || c == 'u'; }

        public static string ThirdPerson(string v)
        {
            int n = v.Length;
            if (n > 2 && v[n - 1] == 'y' && !IsVowel(v[n - 2])) return v.Substring(0, n - 1) + "ies";
            if (v.EndsWith("s") || v.EndsWith("x") || v.EndsWith("z") || v.EndsWith("ch") || v.EndsWith("sh") || v.EndsWith("o")) return v + "es";
            return v + "s";
        }

        static readonly Dictionary<string, string> Irregular = Map("vortices vortex indices index matrices matrix vertices vertex appendices appendix equilibria equilibrium maxima maximum minima minimum spectra spectrum extrema extremum strata stratum phenomena phenomenon criteria criterion nuclei nucleus radii radius cumuli cumulus foci focus loci locus stimuli stimulus formulae formula analyses analysis hypotheses hypothesis axes axis theses thesis syntheses synthesis crises crisis emphases emphasis parentheses parenthesis feet foot men man women woman children child mice mouse teeth tooth larvae larva algae alga quanta quantum momenta momentum antennae antenna vertebrae vertebra gases gas biases bias lenses lens buses bus viruses virus statuses status focuses focus campuses campus bonuses bonus choruses chorus leaves leaf halves half shelves shelf lives life knives knife wolves wolf selves self means mean shoes shoe toes toe canoes canoe foes foe");
        static readonly HashSet<string> Keep = Set("chaos cosmos kudos pathos ethos lens always perhaps news series species atlas canvas alias christmas texas pancreas whereas alas yes");
        static readonly string[] Fields = { "physics", "dynamics", "mechanics", "statics", "matics", "kinetics", "optics", "oustics", "tistics", "nomics", "tronics", "netics", "ethics", "politics", "getics", "numerics", "lytics", "botics", "mantics", "guistics", "gistics", "graphics", "tonics", "tropics", "basics", "thetics", "raulics" };

        // clouds -> cloud, anomalies -> anomaly, vortices -> vortex; dynamics, analysis and radius stay
        public static string Singular(string w)
        {
            int n = w.Length;
            if (n <= 3) return w;
            string r;
            if (Irregular.TryGetValue(w, out r)) return r;
            if (w[n - 1] != 's') return w;
            if (w.EndsWith("ss") || w.EndsWith("us") || w.EndsWith("is") || Keep.Contains(w)) return w;
            if (w.EndsWith("ics")) foreach (string f in Fields) if (w.EndsWith(f)) return w;
            if (w.EndsWith("yses")) return w.Substring(0, n - 2) + "is";                 // analyses, reanalyses
            if (w.EndsWith("ies")) return n > 4 ? w.Substring(0, n - 3) + "y" : w;
            if (w.EndsWith("sses") || w.EndsWith("xes") || w.EndsWith("ches") || w.EndsWith("shes") || w.EndsWith("zzes")) return w.Substring(0, n - 2);
            if (w.EndsWith("oes") && n > 4) return w.Substring(0, n - 2);
            return w.Substring(0, n - 1);
        }

        static readonly Dictionary<string, string> Variant = Map("vapour vapor colour color behaviour behavior neighbour neighbor favour favor flavour flavor labour labor harbour harbor honour honor humour humor tumour tumor armour armor odour odor vigour vigor rigour rigor centre center metre meter kilometre kilometer fibre fiber litre liter theatre theater calibre caliber grey gray sulphur sulfur aluminium aluminum programme program analogue analog catalogue catalog dialogue dialog artefact artifact judgement judgment ageing aging defence defense offence offense licence license practise practice focussed focused focussing focusing modelling modeling modelled modeled modeller modeler travelling traveling travelled traveled labelling labeling labelled labeled channelling channeling signalling signaling cancelling canceling levelling leveling tunnelling tunneling analyse analyze analysed analyzed analysing analyzing paralyse paralyze catalyse catalyze neighbouring neighboring favourable favorable parametrization parameterization parametrisation parameterization parameterisation parameterization parametrized parameterized parametrised parameterized parameterised parameterized skilful skillful fulfil fulfill enrol enroll");
        static readonly HashSet<string> IseWords = Set("precise concise exercise otherwise likewise paradise premise promise expertise franchise enterprise surprise comprise compromise sunrise advertise supervise televise improvise despise disguise merchandise treatise demise excise incise revise advise devise arise");

        // one spelling for British and American forms: vapour -> vapor, organisation -> organization
        public static string American(string w)
        {
            string r;
            if (Variant.TryGetValue(w, out r)) return r;
            int n = w.Length;
            if (n >= 9 && w.EndsWith("isation")) return w.Substring(0, n - 7) + "ization";
            if (n >= 8 && w.EndsWith("ised") && !IseWords.Contains(w.Substring(0, n - 1))) return w.Substring(0, n - 4) + "ized";
            if (n >= 9 && w.EndsWith("ising") && !IseWords.Contains(w.Substring(0, n - 3) + "e")) return w.Substring(0, n - 5) + "izing";
            if (n >= 8 && w.EndsWith("ise") && !w.EndsWith("wise") && !w.EndsWith("rise") && !w.EndsWith("oise") && !w.EndsWith("aise") && !IseWords.Contains(w)) return w.Substring(0, n - 3) + "ize";
            return w;
        }

        // A word that describes (deep, convective, organized, slowly): it may begin a term but neither ends one nor is one.
        public static bool Describing(string w)
        {
            if (Lexicon.Nouns.Contains(w)) return false;
            if (Lexicon.Adjectives.Contains(w)) return true;
            int n = w.Length;
            if (n > 4 && w.EndsWith("ly")) return true;
            if (n > 4 && w.EndsWith("ous")) return true;
            if (n > 5 && w.EndsWith("ive")) return true;
            if (n > 4 && w.EndsWith("al") && !w.EndsWith("ll")) return true;
            if (n > 4 && w.EndsWith("ic")) return true;
            if (n > 5 && w.EndsWith("ary")) return true;
            if (n > 4 && w.EndsWith("ed") && !w.EndsWith("eed")) return true;
            if (n > 5 && (w.EndsWith("able") || w.EndsWith("ible"))) return true;
            if (n > 5 && (w.EndsWith("ful") || w.EndsWith("less") || w.EndsWith("wise") || w.EndsWith("ward") || w.EndsWith("wards"))) return true;
            if (n > 5 && w.EndsWith("ing") && VerbIng(w)) return true;
            return false;
        }

        // the -ing form of a verb that names no thing (showing, depending); forcing and heating are not such forms
        static bool VerbIng(string w)
        {
            string stem = w.Substring(0, w.Length - 3);
            if (Lexicon.Verbs.Contains(stem) || Lexicon.Verbs.Contains(stem + "e")) return true;
            int n = stem.Length;
            return n > 2 && stem[n - 1] == stem[n - 2] && Lexicon.Verbs.Contains(stem.Substring(0, n - 1));
        }

        static readonly HashSet<string> Endings = Set("e s y al ic ive ion ity ous ary ate ant ent ing ed er or ly ness iness ment ence ance ency ancy ation ition ative itive ical ically ally ization ize ized izing ial ual ar ure ory ism ist able ible ble ful less en ening ened ty cy tion sion eous ious ular etic etics es ed");

        static string Unfold(string w) { return w.Length > 7 && w.EndsWith("bility") ? w.Substring(0, w.Length - 6) + "ble" : w; }

        // Words of one family: they share their beginning and differ only by endings (convection, convective; moist, moisture).
        public static bool Family(string a, string b)
        {
            if (a == b) return true;
            a = Unfold(a); b = Unfold(b);
            if (a == b) return true;
            int min = Math.Min(a.Length, b.Length), p = 0;
            while (p < min && a[p] == b[p]) p++;
            int least = Math.Max(4, (min + 1) / 2);
            for (int q = p; q >= least; q--)
            {
                string ea = a.Substring(q), eb = b.Substring(q);
                if ((ea.Length == 0 || Endings.Contains(ea)) && (eb.Length == 0 || Endings.Contains(eb))) return true;
            }
            return false;
        }
    }
}
