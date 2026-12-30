using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TermRing
{
    // The canvas: the graph arranged in rings (or in layers, or by its links alone), pan / zoom, hover highlight, drag to move,
    // right-drag to link. Without a window (no handle) it is only the arrangement and the drawing: that is how a scan lays
    // a graph out on its worker thread, and how a picture is written.
    public class GraphView : Control
    {
        public Graph G;
        public GNode Selected, Hover;
        public GEdge SelEdge;
        public const int Rings = 0, Layers = 1, Free = 2;
        public static readonly string[] ArrangeNames = { "rings", "layers", "free" };
        public int Arrange = Rings;   // how the graph is arranged
        public string ArrangeName { get { return ArrangeNames[Arrange]; } }
        public HashSet<string> HiddenKinds = new HashSet<string>();
        public string SearchText = "";

        public Action SelectionChanged;
        public Action BeforeChange, AfterChange;
        public Action<GNode, Point> NodeMenu;
        public Action<GEdge, Point> EdgeMenu;
        public Action<PointF, Point> CanvasMenu;
        public Action<PointF> AddWordAt;
        public Action<GNode, PointF> AddLinkedWordAt;
        public Action<GNode> RenameRequested;
        public Func<string> DefaultKind;

        double camX, camY, zoom = 1.0, alpha = 1.0;
        Timer timer = new Timer();
        GNode dragNode, linkFrom;
        bool panning, dragMoved;
        Point downPt, lastPt, curPt;
        HashSet<int> lineage; GNode lineageOf; int lineageStamp = -1, stamp = 0;
        float lastDpi = 1;
        Random rnd = new Random(11);
        int layouts;      // how often the arrangement was worked out afresh: the first time always from the same start
        int maxFreq;      // as drawn last: the size of a dot shows how often the documents use the term

        public static readonly Color[] LevelColors = {
            Color.FromArgb(125, 211, 252), Color.FromArgb(134, 239, 172), Color.FromArgb(253, 224, 71),
            Color.FromArgb(251, 146, 60), Color.FromArgb(244, 114, 182) };
        static readonly Color Bg = Color.FromArgb(30, 30, 34);
        static readonly Color Ink = Color.FromArgb(226, 226, 232);

        public static Color KindColor(string kind)
        {
            switch (kind)
            {
                case "builds": return Color.FromArgb(148, 163, 184);
                case "example": return Color.FromArgb(45, 212, 191);
                case "cooc": return Color.FromArgb(128, 128, 140);
                case "wording": return Color.FromArgb(192, 132, 252);
                case "abbr": return Color.FromArgb(45, 212, 191);
                case "math": return Color.FromArgb(96, 165, 250);
                case "physics": return Color.FromArgb(251, 146, 60);
                default: return Color.FromArgb(148, 163, 184);
            }
        }

        static Color Mix(Color a, Color b, double t) { return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }
        static int Lv(GNode n) { return Math.Max(1, Math.Min(5, n.Level)); }

        public GraphView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Bg;
            timer.Interval = 16;
            timer.Tick += delegate { if (Step()) Invalidate(); };
        }

        // the arrangement moves by itself only in a window
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); timer.Start(); }
        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }

        public void Touch() { stamp++; Invalidate(); }
        public void Reheat(double a) { if (alpha < a) alpha = a; }
        public void Freeze() { alpha = 0; }

        // ---------- coordinates ----------
        PointF ToScreen(double x, double y) { return new PointF((float)((x - camX) * zoom + Width / 2.0), (float)((y - camY) * zoom + Height / 2.0)); }
        public PointF ToWorld(Point p) { return new PointF((float)((p.X - Width / 2.0) / zoom + camX), (float)((p.Y - Height / 2.0) / zoom + camY)); }
        // A dot is larger the more links its term has and the more often the documents use it.
        float Radius(GNode n)
        {
            double r = 4.5 + 1.7 * Math.Sqrt(n.Deg);
            if (maxFreq > 0) { double f = Math.Log(1 + Math.Max(0, n.Freq)) / Math.Log(1 + maxFreq); r = 3.2 + 1.3 * Math.Sqrt(n.Deg) + 6.5 * f * f; }
            return (float)(r * Math.Max(0.55, Math.Min(1.6, Math.Sqrt(zoom))));
        }

        public void Fit()
        {
            if (G == null || G.Nodes.Count == 0) { camX = camY = 0; zoom = 1; Invalidate(); return; }
            double x0 = G.Nodes.Min(n => n.X), x1 = G.Nodes.Max(n => n.X), y0 = G.Nodes.Min(n => n.Y), y1 = G.Nodes.Max(n => n.Y);
            if (Arrange == Rings)
            {   // the rings are shown whole, also where no word lies near their edge
                Shape(); double r = ringOut[5] + RingPad;
                x0 = Math.Min(x0, -r * RingAspect); x1 = Math.Max(x1, r * RingAspect); y0 = Math.Min(y0, -r); y1 = Math.Max(y1, r);
            }
            double keep = LegendHeight(legendRows, lastDpi);   // the legend along the lower edge stays free
            double zx = (Width - (Arrange == Rings ? 60 : 140)) / Math.Max(50, x1 - x0), zy = (Height - keep - (Arrange == Rings ? 50 : 90)) / Math.Max(50, y1 - y0);
            zoom = Math.Max(0.08, Math.Min(2.0, Math.Min(zx, zy)));
            camX = (x0 + x1) / 2; camY = (y0 + y1) / 2 + keep / 2 / zoom;
            Invalidate();
        }

        public void CenterOn(GNode n)
        {
            camX = n.X; camY = n.Y;
            if (zoom < 0.9) zoom = 0.9;
            Invalidate();
        }

        // ---------- the shape of the graph ----------
        // Rings: the plain words fill the middle and every further level lies round it as a ring, theory / framework outermost,
        // so that a chain of words runs outward from the middle. A ring is as large as its share of the words asks for, so that
        // the words lie equally dense in all of them.
        // Layers: every level has its own horizontal band, plain words at the top, theory at the bottom.
        readonly double[] ringIn = new double[6], ringOut = new double[6];
        double discR = 1;
        string shapeKey = "";
        void Shape()
        {
            var cnt = new int[6];
            if (G != null) foreach (var n in G.Nodes) cnt[Lv(n)]++;
            string key = string.Join(",", cnt.Select(x => x.ToString()).ToArray());
            if (key == shapeKey) return;
            shapeKey = key;
            double grow = Math.Sqrt(Math.Max(1.0, cnt.Sum() / 245.0));
            double r = 0, each = RingArea * grow; bool first = true;
            discR = 1;
            for (int l = 1; l <= 5; l++)
            {
                if (cnt[l] == 0) { ringIn[l] = ringOut[l] = r; continue; }
                double inner = first ? 0 : r + RingGap;
                double outer = Math.Sqrt(inner * inner + cnt[l] * each / Math.PI);
                if (outer - inner < RingMin) outer = inner + RingMin;
                ringIn[l] = inner; ringOut[l] = outer; r = outer;
                if (first) discR = outer;
                first = false;
            }
        }
        const double RingArea = 2600, RingGap = 40, RingMin = 40, RingPad = 15, LinkPull = 0.06, DiscPull = 0.009, Spread = 0.12, SpreadPitch = 60;
        const double TabHalf = 130, TabIn = 16, TabOut = 6;   // the room kept free for the name of a ring: half its width, and how far into the two rings it reaches
        const double RingAspect = 1.3; // the rings are drawn wider than tall: a name is wider than it is tall, and so is the window

        double Wide { get { return Math.Sqrt(Math.Max(1.0, (G == null ? 0 : G.Nodes.Count) / 245.0)); } }
        double LayerGap { get { return 300 * Wide; } }
        double LayerHalf { get { return 105 * Wide; } }
        double LayerY(int level) { return (level - 3) * LayerGap; }

        // true when every word that the layout may move lies inside the ring or the band of its level
        public bool InPlace()
        {
            if (G == null) return true;
            Shape();
            foreach (var n in G.Nodes)
            {
                if (double.IsNaN(n.X) || double.IsNaN(n.Y) || double.IsInfinity(n.X) || double.IsInfinity(n.Y)) return false;
                if (n.Pinned) continue;
                int l = Lv(n);
                if (Arrange == Rings) { double x = n.X / RingAspect, r = Math.Sqrt(x * x + n.Y * n.Y); if (r < ringIn[l] - 0.5 || r > ringOut[l] + 0.5) return false; }
                else if (Arrange == Layers) { if (Math.Abs(n.Y - LayerY(l)) > LayerHalf + 0.5) return false; }
            }
            return true;
        }

        // ---------- physics ----------
        public bool Step()
        {
            if (G == null || alpha < 0.02) return false;
            if (G.Nodes.Count == 0) return false;
            if (Arrange == Rings) StepRings(); else StepFlat(Arrange == Layers);
            alpha *= 0.992;
            return true;
        }

        // Layers (byLevel), or no levels at all.
        void StepFlat(bool byLevel)
        {
            var N = G.Nodes; int c = N.Count;
            double big = Math.Max(1.0, c / 245.0); // larger graphs get more room
            var fx = new double[c]; var fy = new double[c];
            var idx = new Dictionary<int, int>(c);
            for (int i = 0; i < c; i++) idx[N[i].Id] = i;
            for (int i = 0; i < c; i++)
                for (int j = i + 1; j < c; j++)
                {
                    double dx = N[i].X - N[j].X, dy = N[i].Y - N[j].Y;
                    double d2 = dx * dx + dy * dy;
                    if (d2 < 1) { dx = (i % 7) - 3 + 0.5; dy = (j % 5) - 2 + 0.5; d2 = dx * dx + dy * dy; }
                    if (d2 > 640000) continue;
                    double f = 5200.0 * big / d2;
                    double d = Math.Sqrt(d2);
                    fx[i] += dx / d * f; fy[i] += dy / d * f; fx[j] -= dx / d * f; fy[j] -= dy / d * f;
                }
            foreach (var e in G.Edges)
            {
                int a, b;
                if (!idx.TryGetValue(e.From, out a) || !idx.TryGetValue(e.To, out b)) continue;
                double dx = N[b].X - N[a].X, dy = N[b].Y - N[a].Y;
                double d = Math.Sqrt(dx * dx + dy * dy) + 0.01;
                double rest = e.Kind == "wording" ? 80 : 115;
                double f = (d - rest) * 0.045;
                if (byLevel)
                {   // linked words line up above one another; the layers, not the links, decide the height
                    double fxl = dx * 0.02, fyl = N[a].Level == N[b].Level ? dy / d * f : dy * 0.004;
                    if (N[a].Level == N[b].Level) { fxl = dx / d * f; double want = 60 - dy; if (want > 0) { fy[a] -= want * 0.02; fy[b] += want * 0.02; } } // advanced word below
                    fx[a] += fxl; fy[a] += fyl; fx[b] -= fxl; fy[b] -= fyl;
                }
                else { fx[a] += dx / d * f; fy[a] += dy / d * f; fx[b] -= dx / d * f; fy[b] -= dy / d * f; }
            }
            for (int i = 0; i < c; i++)
            {
                var n = N[i];
                fx[i] -= n.X * (byLevel ? 0.0012 : 0.006) / big;
                if (byLevel) fy[i] += (LayerY(n.Level) - n.Y) * 0.05; else fy[i] -= n.Y * 0.006 / big;
                if (n == dragNode || n.Pinned) { n.VX = n.VY = 0; continue; }
                n.VX = (n.VX + fx[i]) * 0.78; n.VY = (n.VY + fy[i]) * 0.78;
                double sp = Math.Sqrt(n.VX * n.VX + n.VY * n.VY);
                if (sp > 40) { n.VX *= 40 / sp; n.VY *= 40 / sp; }
                n.X += n.VX * alpha; n.Y += n.VY * alpha;
                if (byLevel)
                {   // keep the word inside the band of its level
                    double c0 = LayerY(n.Level), h = LayerHalf;
                    if (n.Y < c0 - h) { n.Y = c0 - h; n.VY = 0; } else if (n.Y > c0 + h) { n.Y = c0 + h; n.VY = 0; }
                }
            }
        }

        // Rings. The forces are worked out on a round disc; the picture is that disc drawn wider (RingAspect).
        void StepRings()
        {
            var N = G.Nodes; int c = N.Count;
            double big = Math.Max(1.0, c / 245.0); // larger graphs get more room
            var fx = new double[c]; var fy = new double[c];
            Shape();
            double ax = RingAspect;
            var px = new double[c]; var py = new double[c]; var rad = new double[c]; var ang = new double[c];
            var idx = new Dictionary<int, int>(c);
            for (int i = 0; i < c; i++)
            {
                idx[N[i].Id] = i;
                px[i] = N[i].X / ax; py[i] = N[i].Y;
                rad[i] = Math.Sqrt(px[i] * px[i] + py[i] * py[i]); ang[i] = Math.Atan2(py[i], px[i]);
            }
            for (int i = 0; i < c; i++)
                for (int j = i + 1; j < c; j++)
                {
                    if (N[i].Level != N[j].Level) continue; // the rings keep the levels apart; words push only the words of their own level
                    double dx = px[i] - px[j], dy = py[i] - py[j];
                    double d2 = dx * dx + dy * dy;
                    if (d2 < 1) { dx = (i % 7) - 3 + 0.5; dy = (j % 5) - 2 + 0.5; d2 = dx * dx + dy * dy; }
                    if (d2 > 640000) continue;
                    double f = 5200.0 * big / d2;
                    double d = Math.Sqrt(d2);
                    fx[i] += dx / d * f; fy[i] += dy / d * f; fx[j] -= dx / d * f; fy[j] -= dy / d * f;
                }
            foreach (var e in G.Edges)
            {
                int a, b;
                if (!idx.TryGetValue(e.From, out a) || !idx.TryGetValue(e.To, out b)) continue;
                double dx = px[b] - px[a], dy = py[b] - py[a];
                double d = Math.Sqrt(dx * dx + dy * dy) + 0.01;
                double rest = e.Kind == "wording" ? 80 : 115;
                if (Lv(N[a]) == Lv(N[b]))
                {   // in one ring linked words stay near each other, the more advanced word further out
                    double fs = (d - rest) * 0.012, want = 46 - (rad[b] - rad[a]);
                    fx[a] += dx / d * fs; fy[a] += dy / d * fs; fx[b] -= dx / d * fs; fy[b] -= dy / d * fs;
                    if (want > 0)
                    {
                        if (rad[a] > 1) { fx[a] -= px[a] / rad[a] * want * 0.02; fy[a] -= py[a] / rad[a] * want * 0.02; }
                        if (rad[b] > 1) { fx[b] += px[b] / rad[b] * want * 0.02; fy[b] += py[b] / rad[b] * want * 0.02; }
                    }
                }
                else
                {   // A word is drawn toward the direction of the words it is linked with in other rings, equally strongly whether
                    // it has two links or twenty. In the middle disc it moves freely, in a ring it moves round the ring.
                    // A linked word near the middle has no direction worth following, so it counts for less.
                    for (int k = 0; k < 2; k++)
                    {
                        int i = k == 0 ? a : b, j = k == 0 ? b : a, l = Lv(N[i]);
                        double share = 1.0 / Math.Max(1, N[i].Deg);
                        if (ringIn[l] <= 0) { fx[i] += (px[j] - px[i]) * DiscPull * share; fy[i] += (py[j] - py[i]) * DiscPull * share; continue; }
                        double dth = ang[j] - ang[i];
                        if (dth > Math.PI) dth -= 2 * Math.PI; else if (dth < -Math.PI) dth += 2 * Math.PI;
                        double p = rad[i] * dth * LinkPull * share * Math.Min(1.0, rad[j] / discR);
                        fx[i] -= Math.Sin(ang[i]) * p; fy[i] += Math.Cos(ang[i]) * p;
                    }
                }
            }
            // Round a ring the words keep even distances: the links decide the order of the words, not how tightly they crowd.
            for (int l = 1; l <= 5; l++)
            {
                if (ringIn[l] <= 0) continue;
                var ring = new List<int>();
                for (int i = 0; i < c; i++) if (Lv(N[i]) == l) ring.Add(i);
                int m = ring.Count;
                if (m < 2) continue;
                ring.Sort(delegate(int p, int q) { return ang[p].CompareTo(ang[q]); });
                double sx = 0, sy = 0;
                for (int k = 0; k < m; k++) { double dk = ang[ring[k]] - 2 * Math.PI * k / m; sx += Math.Cos(dk); sy += Math.Sin(dk); }
                double start = Math.Atan2(sy, sx);   // the even places turned so that they fit the words as they lie
                double full = Math.Min(1.0, m * SpreadPitch / (Math.PI * (ringIn[l] + ringOut[l])));   // a ring with few words need not be filled all round
                for (int k = 0; k < m; k++)
                {
                    int i = ring[k];
                    double dth = start + 2 * Math.PI * k / m - ang[i];
                    while (dth > Math.PI) dth -= 2 * Math.PI;
                    while (dth < -Math.PI) dth += 2 * Math.PI;
                    double p = rad[i] * dth * Spread * full;
                    fx[i] -= Math.Sin(ang[i]) * p; fy[i] += Math.Cos(ang[i]) * p;
                }
            }
            for (int i = 0; i < c; i++)
            {
                var n = N[i]; int l = Lv(n);
                // toward the middle line of its ring; in the middle disc, weakly toward the centre
                double r = rad[i], pull = ringIn[l] > 0 ? ((ringIn[l] + ringOut[l]) / 2 - r) * 0.03 : -r * 0.004;
                if (r > 1e-6) { fx[i] += px[i] / r * pull; fy[i] += py[i] / r * pull; }
                if (n == dragNode || n.Pinned) { n.VX = n.VY = 0; continue; }
                n.VX = (n.VX + fx[i]) * 0.78; n.VY = (n.VY + fy[i]) * 0.78;
                double sp = Math.Sqrt(n.VX * n.VX + n.VY * n.VY);
                if (sp > 40) { n.VX *= 40 / sp; n.VY *= 40 / sp; }
                double x = px[i] + n.VX * alpha, y = py[i] + n.VY * alpha, rr = Math.Sqrt(x * x + y * y);
                if (rr < 1e-6) { x = 1; y = 0; rr = 1; }
                double lo = ringIn[l], hi = ringOut[l];
                if (y < 0 && Math.Abs(x) < TabHalf)
                {   // the name of a level stands on the upper edge of its ring, above the middle: no word lies under it
                    hi -= TabIn; if (lo > 0) lo += TabOut;
                    if (hi < lo) lo = hi = (ringIn[l] + ringOut[l]) / 2;
                }
                if (rr > hi || rr < lo)
                {   // keep the word inside the ring of its level
                    double to = rr > hi ? hi : lo, ux = x / rr, uy = y / rr, vr = n.VX * ux + n.VY * uy;
                    x = ux * to; y = uy * to; n.VX -= vr * ux; n.VY -= vr * uy;
                }
                n.X = x * ax; n.Y = y;
            }
        }

        public void Settle(int steps) { alpha = 1; for (int i = 0; i < steps; i++) Step(); }

        // Lets two words of one level change places wherever that makes their links shorter, until no change helps. The places stay
        // the same, the words find better ones: from a random start the forces alone leave many words far from the words they are
        // linked with, because a word cannot pass through its crowded ring. Returns the number of changes.
        public int Untangle()
        {
            if (G == null || Arrange == Free) return 0;
            var N = G.Nodes; int c = N.Count;
            double ax = Arrange == Rings ? RingAspect : 1;
            var x = new double[c]; var y = new double[c]; var adj = new List<int>[c];
            var idx = new Dictionary<int, int>(c);
            for (int i = 0; i < c; i++) { idx[N[i].Id] = i; x[i] = N[i].X / ax; y[i] = N[i].Y; adj[i] = new List<int>(); }
            foreach (var e in G.Edges)
            {
                int a, b;
                if (idx.TryGetValue(e.From, out a) && idx.TryGetValue(e.To, out b)) { adj[a].Add(b); adj[b].Add(a); }
            }
            int changes = 0;
            for (int pass = 0; pass < 80; pass++)
            {
                int before = changes;
                for (int i = 0; i < c; i++)
                {
                    if (N[i].Pinned || adj[i].Count == 0) continue;
                    for (int j = i + 1; j < c; j++)
                    {
                        if (N[j].Pinned || N[i].Level != N[j].Level) continue;
                        // the length of the links of both words as they lie, and with the two places exchanged
                        double now = 0, then = 0;
                        foreach (int k in adj[i]) { now += Dist(x[i], y[i], x[k], y[k]); then += k == j ? Dist(x[j], y[j], x[i], y[i]) : Dist(x[j], y[j], x[k], y[k]); }
                        foreach (int k in adj[j]) { now += Dist(x[j], y[j], x[k], y[k]); then += k == i ? Dist(x[i], y[i], x[j], y[j]) : Dist(x[i], y[i], x[k], y[k]); }
                        if (then < now - 0.5)
                        {
                            double t = x[i]; x[i] = x[j]; x[j] = t; t = y[i]; y[i] = y[j]; y[j] = t;
                            changes++;
                        }
                    }
                }
                if (changes == before) break;
            }
            for (int i = 0; i < c; i++) { N[i].X = x[i] * ax; N[i].Y = y[i]; N[i].VX = N[i].VY = 0; }
            return changes;
        }
        static double Dist(double x0, double y0, double x1, double y1) { return Math.Sqrt((x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1)); }

        // Starts the arrangement again from random places and works it out: rounds of forces, and of words changing places.
        public void Relayout(int rounds)
        {
            rnd = new Random(11 + 7919 * layouts++);
            Rescatter();
            if (Arrange == Free) return;   // without levels the forces do it alone, on screen
            Settle(600);
            for (int round = 0; round < rounds; round++) { Untangle(); Settle(400); }
            alpha = 0.3;
        }

        // ---------- changing the arrangement ----------
        // Puts every word that is not pinned at a random place of its ring (or band), and lets the layout start again from there.
        public void Rescatter()
        {
            if (G == null) return;
            Shape();
            foreach (var n in G.Nodes)
            {
                if (n.Pinned) continue;
                if (Arrange == Rings)
                {
                    int l = Lv(n);
                    double th = rnd.NextDouble() * 2 * Math.PI, r = Math.Sqrt(ringIn[l] * ringIn[l] + rnd.NextDouble() * (ringOut[l] * ringOut[l] - ringIn[l] * ringIn[l]));
                    n.X = r * Math.Cos(th) * RingAspect; n.Y = r * Math.Sin(th);
                }
                else { n.X = (rnd.NextDouble() - 0.5) * 3600; n.Y = (Lv(n) - 3) * 300 + (rnd.NextDouble() - 0.5) * 240; }
                n.VX = n.VY = 0;
            }
            alpha = 1;
        }

        // Puts one new term at a random place of its ring (or band); the layout takes it from there.
        public void Place(GNode n)
        {
            if (Arrange == Rings)
            {
                shapeKey = ""; Shape();   // the rings as they are with the new term
                int l = Lv(n);
                double th = rnd.NextDouble() * 2 * Math.PI, r = Math.Sqrt(ringIn[l] * ringIn[l] + rnd.NextDouble() * (ringOut[l] * ringOut[l] - ringIn[l] * ringIn[l]));
                n.X = r * Math.Cos(th) * RingAspect; n.Y = r * Math.Sin(th);
            }
            else { n.X = (rnd.NextDouble() - 0.5) * 3600; n.Y = Arrange == Layers ? LayerY(Lv(n)) + (rnd.NextDouble() - 0.5) * LayerHalf : (rnd.NextDouble() - 0.5) * 1200; }
            n.VX = n.VY = 0;
        }

        // Carries the places over from one arrangement to another: left-to-right in the layers becomes round-the-circle in the rings
        // and back, so that words which lay near each other still do. A pinned word is carried over too, and stays pinned there.
        void Remap(int from, int to)
        {
            if (G == null || G.Nodes.Count == 0 || from == to || from == Free || to == Free) return;
            shapeKey = ""; Shape();
            var N = G.Nodes;
            if (to == Rings)
            {
                var lo = new double[6]; var hi = new double[6];
                for (int l = 1; l <= 5; l++) { lo[l] = double.MaxValue; hi[l] = double.MinValue; }
                double x0 = N.Min(n => n.X), x1 = N.Max(n => n.X), w = Math.Max(1, x1 - x0);
                foreach (var n in N) { int l = Lv(n); lo[l] = Math.Min(lo[l], n.Y); hi[l] = Math.Max(hi[l], n.Y); }
                foreach (var n in N)
                {
                    int l = Lv(n);
                    double th = -Math.PI / 2 + 2 * Math.PI * 0.97 * ((n.X - x0) / w - 0.5), part = hi[l] > lo[l] ? (n.Y - lo[l]) / (hi[l] - lo[l]) : 0.5;
                    double r = ringIn[l] + part * (ringOut[l] - ringIn[l]);
                    n.X = r * Math.Cos(th) * RingAspect; n.Y = r * Math.Sin(th); n.VX = n.VY = 0;
                }
            }
            else
            {
                double wide = 80 * Math.Sqrt(N.Count);
                foreach (var n in N)
                {
                    int l = Lv(n);
                    double x = n.X / RingAspect, r = Math.Sqrt(x * x + n.Y * n.Y), th = Math.Atan2(n.Y, x) + Math.PI / 2;
                    if (th > Math.PI) th -= 2 * Math.PI;
                    double part = ringOut[l] > ringIn[l] ? Math.Max(0, Math.Min(1, (r - ringIn[l]) / (ringOut[l] - ringIn[l]))) : 0.5;
                    n.X = th / Math.PI * wide; n.Y = LayerY(l) + (part - 0.5) * 2 * LayerHalf; n.VX = n.VY = 0;
                }
            }
        }

        public void SetArrange(int to)
        {
            if (to < 0 || to > 2 || to == Arrange) return;
            int from = Arrange;
            Arrange = to;
            Remap(from, to);
            Settle(400);
            if (Untangle() > 0) Settle(300);
            Fit();
        }

        // The places of a graph that was just read belong to the arrangement it was saved in (a file from before the rings: layers).
        // They are carried over when the graph is shown in another arrangement: the one on screen (keep), or else the one it was
        // saved in, rings for an older file.
        public void Adopt(string saved, bool keep)
        {
            int from = Array.IndexOf(ArrangeNames, saved ?? "");
            int to = keep ? Arrange : from < 0 ? Rings : from;
            if (from < 0) from = Layers;
            Arrange = to; shapeKey = "";
            if (from != to) { Remap(from, to); Settle(500); if (Untangle() > 0) Settle(300); }
        }

        // ---------- hit testing ----------
        GNode NodeAt(Point p)
        {
            GNode best = null; float bd = float.MaxValue;
            foreach (var n in G.Nodes)
            {
                var s = ToScreen(n.X, n.Y); float r = Radius(n) + 5;
                float d = (s.X - p.X) * (s.X - p.X) + (s.Y - p.Y) * (s.Y - p.Y);
                if (d <= r * r && d < bd) { bd = d; best = n; }
            }
            return best;
        }

        GEdge EdgeAt(Point p)
        {
            GEdge best = null; double bd = 6;
            foreach (var e in G.Edges)
            {
                if (HiddenKinds.Contains(e.Kind)) continue;
                var a = G.Get(e.From); var b = G.Get(e.To);
                if (a == null || b == null) continue;
                var s = ToScreen(a.X, a.Y); var t = ToScreen(b.X, b.Y);
                double vx = t.X - s.X, vy = t.Y - s.Y, len2 = vx * vx + vy * vy;
                if (len2 < 1) continue;
                double u = Math.Max(0, Math.Min(1, ((p.X - s.X) * vx + (p.Y - s.Y) * vy) / len2));
                double dx = s.X + u * vx - p.X, dy = s.Y + u * vy - p.Y;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d < bd) { bd = d; best = e; }
            }
            return best;
        }

        // ---------- mouse ----------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            downPt = lastPt = curPt = e.Location; dragMoved = false;
            var n = NodeAt(e.Location);
            if (e.Button == MouseButtons.Left)
            {
                if (n != null)
                {
                    if ((ModifierKeys & Keys.Shift) != 0 && Selected != null && Selected != n)
                    {
                        if (BeforeChange != null) BeforeChange();
                        G.AddEdge(Selected, n, DefaultKind != null ? DefaultKind() : "builds", "");
                        if (AfterChange != null) AfterChange();
                    }
                    Select(n, null);
                    dragNode = n;
                }
                else
                {
                    var ed = EdgeAt(e.Location);
                    if (ed != null) Select(null, ed); else { panning = true; }
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                if (n != null) { linkFrom = n; Select(n, null); }
            }
            else if (e.Button == MouseButtons.Middle) panning = true;
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            curPt = e.Location;
            if (Math.Abs(e.X - downPt.X) + Math.Abs(e.Y - downPt.Y) > 5) dragMoved = true;
            if (dragNode != null)
            {
                var w = ToWorld(e.Location); dragNode.X = w.X; dragNode.Y = w.Y; dragNode.VX = dragNode.VY = 0;
                Reheat(0.35); Invalidate();
            }
            else if (panning)
            {
                camX -= (e.X - lastPt.X) / zoom; camY -= (e.Y - lastPt.Y) / zoom; Invalidate();
            }
            else if (linkFrom != null) Invalidate();
            else
            {
                var n = G != null ? NodeAt(e.Location) : null;
                if (n != Hover) { Hover = n; Cursor = n != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
            }
            lastPt = e.Location;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (!dragMoved && dragNode == null && panning && EdgeAt(e.Location) == null) Select(null, null);
                dragNode = null; panning = false;
            }
            else if (e.Button == MouseButtons.Middle) panning = false;
            else if (e.Button == MouseButtons.Right)
            {
                var from = linkFrom; linkFrom = null;
                if (from != null && dragMoved)
                {
                    var target = NodeAt(e.Location);
                    if (target != null && target != from)
                    {
                        if (BeforeChange != null) BeforeChange();
                        G.AddEdge(from, target, DefaultKind != null ? DefaultKind() : "builds", "");
                        if (AfterChange != null) AfterChange();
                    }
                    else if (target == null && AddLinkedWordAt != null) AddLinkedWordAt(from, ToWorld(e.Location));
                }
                else if (from != null) { if (NodeMenu != null) NodeMenu(from, e.Location); }
                else
                {
                    var ed = EdgeAt(e.Location);
                    if (ed != null) { Select(null, ed); if (EdgeMenu != null) EdgeMenu(ed, e.Location); }
                    else if (CanvasMenu != null) CanvasMenu(ToWorld(e.Location), e.Location);
                }
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                var n = NodeAt(e.Location);
                if (n != null) { if (RenameRequested != null) RenameRequested(n); }
                else if (EdgeAt(e.Location) == null && AddWordAt != null) AddWordAt(ToWorld(e.Location));
            }
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            var before = ToWorld(e.Location);
            zoom = Math.Max(0.08, Math.Min(4.0, zoom * Math.Pow(1.0015, e.Delta)));
            var after = ToWorld(e.Location);
            camX += before.X - after.X; camY += before.Y - after.Y;
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnMouseLeave(EventArgs e) { if (Hover != null) { Hover = null; Invalidate(); } base.OnMouseLeave(e); }

        public void Select(GNode n, GEdge ed)
        {
            Selected = n; SelEdge = ed;
            if (SelectionChanged != null) SelectionChanged();
            Invalidate();
        }

        // ---------- painting ----------
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); }

        // scale: 2 draws the same view with twice as many dots, for a picture that stays sharp
        public void RenderTo(Bitmap bmp, float scale)
        {
            using (var g = Graphics.FromImage(bmp)) { if (scale != 1) g.ScaleTransform(scale, scale); Draw(g); }
        }

        public string EmptyHint = "File > Scan a folder of PDFs  (Ctrl+N)  reads the PDF files of a folder and draws their terms as rings.\nFile > Import graph  (Ctrl+O)  opens a graph that was exported before.\nA folder or a graph file can also be dropped on this window.";

        void DrawEmpty(Graphics g)
        {
            using (var big = new Font("Segoe UI", 15f))
            using (var small = new Font("Segoe UI", 10f))
            using (var b1 = new SolidBrush(Ink))
            using (var b2 = new SolidBrush(Color.FromArgb(150, 150, 160)))
            {
                var fmt = new StringFormat { Alignment = StringAlignment.Center };
                float y = Height / 2f - 70;
                g.DrawString("No graph yet", big, b1, Width / 2f, y, fmt);
                g.DrawString(EmptyHint, small, b2, new RectangleF(30, y + 46, Math.Max(10, Width - 60), 200), fmt);
            }
        }

        // Rings: how strongly the links show while no word is picked out. Enough to see where they run, not enough to hide the words.
        const int RestAlpha = 80;

        void Draw(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Bg);
            if (G == null) return;
            if (G.Nodes.Count == 0) { DrawEmpty(g); return; }
            float dpi = g.DpiX / 96f; lastDpi = dpi;
            maxFreq = 0;
            foreach (var n in G.Nodes) if (n.Freq > maxFreq) maxFreq = n.Freq;
            tabs.Clear(); tabOf.Clear();
            if (Arrange == Layers) DrawLayers(g); else if (Arrange == Rings) { DrawRings(g); PlaceTabs(g); }

            // hi: the words that stand out. near: the word under the mouse (or else the selected word) and the words linked with it directly.
            HashSet<int> hi = null, near = null; bool hoverMode = false;
            GNode focus = Hover ?? Selected;
            if (focus != null)
            {
                near = new HashSet<int>(); near.Add(focus.Id);
                foreach (var ed in G.Edges) { if (HiddenKinds.Contains(ed.Kind)) continue; if (ed.From == focus.Id) near.Add(ed.To); if (ed.To == focus.Id) near.Add(ed.From); }
            }
            if (Hover != null) { hoverMode = true; hi = near; }
            else if (Selected != null)
            {
                if (lineageOf != Selected || lineageStamp != stamp) { lineage = G.Lineage(Selected); lineageOf = Selected; lineageStamp = stamp; }
                hi = lineage;
            }
            string q = Graph.Norm(SearchText);

            // edges
            foreach (var ed in G.Edges)
            {
                if (HiddenKinds.Contains(ed.Kind)) continue;
                var a = G.Get(ed.From); var b = G.Get(ed.To);
                if (a == null || b == null) continue;
                var s = ToScreen(a.X, a.Y); var t = ToScreen(b.X, b.Y);
                if ((s.X < -50 && t.X < -50) || (s.Y < -50 && t.Y < -50) || (s.X > Width + 50 && t.X > Width + 50) || (s.Y > Height + 50 && t.Y > Height + 50)) continue;
                bool lit = hi != null && hi.Contains(a.Id) && hi.Contains(b.Id) && (!hoverMode || a == Hover || b == Hover);
                bool sel = ed == SelEdge;
                Color col = KindColor(ed.Kind);
                int al = sel ? 255 : hi == null ? (Arrange == Rings ? RestAlpha : 120) : lit ? 235 : 28;
                if (lit && !hoverMode) col = Color.FromArgb(250, 204, 21);
                using (var pen = new Pen(Color.FromArgb(al, col), (sel ? 2.6f : lit ? 1.8f : 1.1f) * dpi))
                {
                    if (ed.Kind == "wording") pen.DashStyle = DashStyle.Dash;
                    if (ed.Kind == "cooc") pen.DashStyle = DashStyle.Dot;
                    float dx = t.X - s.X, dy = t.Y - s.Y; float len = (float)Math.Sqrt(dx * dx + dy * dy);
                    if (len < 2) continue;
                    float ux = dx / len, uy = dy / len;
                    float rb = Radius(b) * dpi + 2, ra = Radius(a) * dpi;
                    var p1 = new PointF(s.X + ux * ra, s.Y + uy * ra); var p2 = new PointF(t.X - ux * rb, t.Y - uy * rb);
                    g.DrawLine(pen, p1, p2);
                    // in the rings every link runs outward, so the arrowheads wait until they can be told apart: on the links that stand out, or after zooming in
                    if ((Arrange != Rings || sel || lit || zoom > 0.75) && zoom > 0.32 && len > ra + rb + 8)
                    {
                        float ah = (float)(6.5 * dpi * Math.Max(0.7, Math.Min(1.4, zoom)));
                        var pts = new[] { p2, new PointF(p2.X - ux * ah - uy * ah * 0.45f, p2.Y - uy * ah + ux * ah * 0.45f), new PointF(p2.X - ux * ah + uy * ah * 0.45f, p2.Y - uy * ah - ux * ah * 0.45f) };
                        using (var br = new SolidBrush(Color.FromArgb(al, col))) g.FillPolygon(br, pts);
                    }
                    if ((sel || (lit && hoverMode)) && ed.Label.Length > 0 && zoom > 0.5)
                        using (var f = new Font("Segoe UI", 7.5f))
                        using (var br = new SolidBrush(Color.FromArgb(200, 200, 205)))
                            g.DrawString(ed.Label, f, br, (s.X + t.X) / 2 + 4, (s.Y + t.Y) / 2 + 2);
                }
            }

            if (linkFrom != null && dragMoved)
            {
                var s = ToScreen(linkFrom.X, linkFrom.Y);
                using (var pen = new Pen(Color.FromArgb(250, 204, 21), 1.6f * dpi)) { pen.DashStyle = DashStyle.Dash; pen.EndCap = LineCap.ArrowAnchor; g.DrawLine(pen, s, curPt); }
            }

            if (Arrange == Rings) DrawTabs(g, hi != null);

            // nodes and names
            float fs = (float)(8.5 * Math.Max(0.85, Math.Min(1.35, zoom)));
            using (var font = new Font("Segoe UI", fs))
            using (var fontB = new Font("Segoe UI", fs, FontStyle.Bold))
            {
                var fmt = new StringFormat { Alignment = StringAlignment.Center };
                var named = new List<GNode>();
                foreach (var n in G.Nodes.OrderBy(x => hi != null && hi.Contains(x.Id) ? 1 : 0))
                {
                    var s = ToScreen(n.X, n.Y);
                    if (s.X < -80 || s.Y < -40 || s.X > Width + 80 || s.Y > Height + 40) continue;
                    float r = Radius(n) * dpi;
                    bool lit = hi == null || hi.Contains(n.Id);
                    bool match = q.Length > 0 && Graph.Norm(n.Name).Contains(q);
                    Color c = LevelColors[Lv(n) - 1];
                    using (var br = new SolidBrush(Color.FromArgb(lit ? 255 : 45, c))) g.FillEllipse(br, s.X - r, s.Y - r, 2 * r, 2 * r);
                    if (n.Pinned) using (var br = new SolidBrush(Color.FromArgb(lit ? 230 : 60, Bg))) g.FillEllipse(br, s.X - r * 0.35f, s.Y - r * 0.35f, r * 0.7f, r * 0.7f);
                    if (n == Selected) using (var pen = new Pen(Color.White, 2f * dpi)) g.DrawEllipse(pen, s.X - r - 3, s.Y - r - 3, 2 * r + 6, 2 * r + 6);
                    else if (match) using (var pen = new Pen(Color.FromArgb(250, 204, 21), 1.6f * dpi)) g.DrawEllipse(pen, s.X - r - 3, s.Y - r - 3, 2 * r + 6, 2 * r + 6);
                    if (n == Selected || n == Hover || match || lit) named.Add(n);
                }
                // The names. Always written: the selected word, the word under the mouse, the words linked with it directly and the words
                // found by the search. The other names follow, the best connected words first, and a name that would cover another one or
                // the name of a ring is left out until there is room for it (zoom in).
                var taken = new List<RectangleF>(tabs);
                float nameH = font.GetHeight(g);
                foreach (var n in named.OrderBy(x => x == Hover || x == Selected ? 0 : near != null && near.Contains(x.Id) ? 1 : q.Length > 0 && Graph.Norm(x.Name).Contains(q) ? 2 : 3).ThenByDescending(x => x.Deg).ThenByDescending(x => x.Freq))
                {
                    var s = ToScreen(n.X, n.Y); float r = Radius(n) * dpi;
                    bool strong = n == Selected || n == Hover, lit = hi == null || hi.Contains(n.Id);
                    bool must = strong || (near != null && near.Contains(n.Id)) || (q.Length > 0 && Graph.Norm(n.Name).Contains(q));
                    float w = g.MeasureString(n.Name, strong ? fontB : font).Width;
                    var box = new RectangleF(s.X - w / 2, s.Y + r + 2, w, nameH);
                    if (!must && Covered(taken, box, 9, 3)) continue;   // names keep some air between them: fewer of them, but each can be read
                    taken.Add(box);
                    using (var br = new SolidBrush(Color.FromArgb(lit ? (strong ? 255 : 215) : 70, Ink)))
                        g.DrawString(n.Name, strong ? fontB : font, br, s.X, box.Top, fmt);
                }
            }
            using (var f = new Font("Segoe UI", 8f))
            {
                int rows;
                var legend = LegendFlow(g, f, dpi, Arrange == Rings ? "arrows run outward: simpler term  \u2192  more advanced term" : Arrange == Layers ? "arrows run downward: simpler term  \u2192  more advanced term" : "an arrow: simpler term  \u2192  more advanced term", out rows);
                using (var strip = new SolidBrush(Color.FromArgb(215, Bg))) g.FillRectangle(strip, 0, Height - LegendHeight(rows, dpi), Width, LegendHeight(rows, dpi));
                DrawLegendFlow(g, f, dpi, legend, rows);
            }
        }

        // air: how much room a text keeps free round itself
        static bool Covered(List<RectangleF> taken, RectangleF r, float airX, float airY)
        {
            r.Inflate(airX, airY);
            foreach (var t in taken) if (t.IntersectsWith(r)) return true;
            return false;
        }

        void DrawLayers(Graphics g)
        {
            using (var f = new Font("Segoe UI", 9f, FontStyle.Bold))
                for (int i = 0; i < 5; i++)
                {
                    float pad = (float)(26 * zoom);
                    float y0 = ToScreen(0, LayerY(i + 1) - LayerHalf).Y - pad, y1 = ToScreen(0, LayerY(i + 1) + LayerHalf).Y + pad;
                    if (y1 < 0 || y0 > Height) continue;
                    using (var b = new SolidBrush(Color.FromArgb(16, LevelColors[i]))) g.FillRectangle(b, 0, y0, Width, y1 - y0);
                    using (var pen = new Pen(Color.FromArgb(60, LevelColors[i]))) { g.DrawLine(pen, 0, y0, Width, y0); g.DrawLine(pen, 0, y1, Width, y1); }
                    using (var b = new SolidBrush(Color.FromArgb(200, LevelColors[i]))) g.DrawString((i + 1) + "  " + G.LevelName(i + 1), f, b, 8, Math.Max(y0 + 4, 2));
                }
        }

        // The rings, lightly tinted.
        void DrawRings(Graphics g)
        {
            Shape();
            var c = ToScreen(0, 0);
            for (int l = 5; l >= 1; l--)
            {
                if (ringOut[l] <= ringIn[l]) continue;   // no word of this level
                float rx = (float)((ringOut[l] + RingPad) * RingAspect * zoom), ry = (float)((ringOut[l] + RingPad) * zoom);
                using (var b = new SolidBrush(Mix(Bg, LevelColors[l - 1], 0.065))) g.FillEllipse(b, c.X - rx, c.Y - ry, 2 * rx, 2 * ry);
                using (var pen = new Pen(Color.FromArgb(60, LevelColors[l - 1]))) g.DrawEllipse(pen, c.X - rx, c.Y - ry, 2 * rx, 2 * ry);
                if (ringIn[l] <= 0) continue;
                float ix = (float)((ringIn[l] - RingPad) * RingAspect * zoom), iy = (float)((ringIn[l] - RingPad) * zoom);
                using (var b = new SolidBrush(Bg)) g.FillEllipse(b, c.X - ix, c.Y - iy, 2 * ix, 2 * iy);
                using (var pen = new Pen(Color.FromArgb(60, LevelColors[l - 1]))) g.DrawEllipse(pen, c.X - ix, c.Y - iy, 2 * ix, 2 * iy);
            }
        }

        // Where the name of each level stands: on the upper edge of its ring, above the middle. The layout keeps the words out of
        // that place (see TabHalf in StepRings).
        void PlaceTabs(Graphics g)
        {
            tabs.Clear(); tabOf.Clear();
            Shape();
            var c = ToScreen(0, 0);
            using (var f = new Font("Segoe UI", 9f, FontStyle.Bold))
                for (int l = 1; l <= 5; l++)
                {
                    if (ringOut[l] <= ringIn[l]) continue;
                    var sz = g.MeasureString(l + "  " + G.LevelName(l), f);
                    float y = c.Y - (float)((ringOut[l] + RingPad) * zoom);
                    var tab = new RectangleF(c.X - sz.Width / 2 - 4, y - sz.Height / 2 + 1, sz.Width + 8, sz.Height - 2);
                    if (tab.Bottom < 0 || tab.Top > Height) continue;
                    tabs.Add(tab); tabOf.Add(l);
                }
        }

        // The names of the levels: over the links, under the words. dim: a word is selected or pointed at, and the names step back
        // like everything that is not linked with it.
        void DrawTabs(Graphics g, bool dim)
        {
            using (var f = new Font("Segoe UI", 9f, FontStyle.Bold))
                for (int i = 0; i < tabs.Count; i++)
                {
                    if (!dim) using (var b = new SolidBrush(Bg)) g.FillRectangle(b, tabs[i]);
                    using (var b = new SolidBrush(Color.FromArgb(dim ? 70 : 215, LevelColors[tabOf[i] - 1]))) g.DrawString(tabOf[i] + "  " + G.LevelName(tabOf[i]), f, b, tabs[i].Left + 4, tabs[i].Top - 1);
                }
        }
        readonly List<int> tabOf = new List<int>();   // the level each of those names belongs to
        readonly List<RectangleF> tabs = new List<RectangleF>();   // where the names of the rings stand
        public int RingNamesShown { get { return tabs.Count; } }   // as drawn last

        // ---------- the legend: one flowing line along the lower edge ----------
        class Key { public int Row; public float X; public string Text, Kind; public Color C; }
        static float TextW(Graphics g, Font f, string s) { return g.MeasureString(s, f).Width; }

        // The levels, the types of link that the graph holds, and a closing remark; wrapped into as many rows as the width asks for.
        List<Key> LegendFlow(Graphics g, Font f, float u, string more, out int rows)
        {
            var keys = new List<Key>();
            for (int i = 0; i < 5; i++) { int lv = i + 1; if (G.Nodes.Any(n => Lv(n) == lv)) keys.Add(new Key { Text = G.LevelName(lv), C = LevelColors[i] }); }
            foreach (string k in G.Edges.Select(e => e.Kind).Distinct().OrderBy(q => { int at = Array.IndexOf(Graph.Kinds, q); return at < 0 ? 99 : at; }).Take(8)) keys.Add(new Key { Text = Graph.KindName(k), Kind = k, C = KindColor(k) });
            if (more != null) keys.Add(new Key { Text = more, Kind = "" });
            float x = 12 * u; rows = 1;
            foreach (var k in keys)
            {
                float wd = (k.Kind == null ? 13 : k.Kind.Length == 0 ? 8 : 28) * u + TextW(g, f, k.Text) + 10 * u;
                if (x + wd > Width - 8 * u && x > 12 * u) { rows++; x = 12 * u; }
                k.Row = rows - 1; k.X = x; x += wd;
            }
            return keys;
        }

        static float LegendHeight(int rows, float u) { return rows * 17 * u + 12 * u; }
        int legendRows = 2;   // as drawn last; Zoom to fit keeps that much free

        void DrawLegendFlow(Graphics g, Font f, float u, List<Key> keys, int rows)
        {
            legendRows = rows;
            using (var br = new SolidBrush(Color.FromArgb(170, 170, 178)))
                foreach (var k in keys)
                {
                    float y = Height - 8 * u - (rows - k.Row) * 17 * u;
                    if (k.Kind != null && k.Kind.Length == 0) g.DrawString(k.Text, f, br, k.X + 8 * u, y);
                    else if (k.Kind == null)
                    {
                        using (var b = new SolidBrush(k.C)) g.FillEllipse(b, k.X, y + 3 * u, 9 * u, 9 * u);
                        g.DrawString(k.Text, f, br, k.X + 13 * u, y);
                    }
                    else
                    {
                        using (var pen = new Pen(k.C, 1.6f * u))
                        {
                            if (k.Kind == "wording") pen.DashStyle = DashStyle.Dash;
                            if (k.Kind == "cooc") pen.DashStyle = DashStyle.Dot;
                            g.DrawLine(pen, k.X, y + 8 * u, k.X + 24 * u, y + 8 * u);
                        }
                        g.DrawString(k.Text, f, br, k.X + 28 * u, y);
                    }
                }
        }
    }
}
