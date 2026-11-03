using Abeat.Core.Analysis;
using Abeat.Core.Model;

namespace Abeat.Core.Evaluation;

/// <param name="MelodyShare">Share of single-hand note moments within 40 ms of a main-part onset (the "melody" layer, the
/// leading voice or instrument, and the vocals).</param>
/// <param name="SameSlow">Consecutive main-part notes 0.4-1.5 s apart on the same hand: one hand carries the tune.</param>
/// <param name="SameMid">The same for 0.2-0.4 s apart.</param>
/// <param name="AltFast">Consecutive main-part notes under 0.2 s apart on alternating hands: quick passages split note by note.</param>
/// <param name="Support">Notes off the main part between two same-hand main-part notes (within 1.5 s) that the other hand plays.</param>
/// <param name="RunLength">Mean main-part notes in a row on one hand (a pause over 1.5 s or a hand switch ends a run).</param>
/// <param name="Dominance">Per 4 s window with 3+ main-part notes: share of them on the hand that plays most of them.</param>
/// <param name="Split">Per 4 s window: how much more of one hand's notes are main part than the other's (0 = both hands
/// mix the same, 1 = one hand plays only the main part and the other only support).</param>
/// <param name="SplitChance">The same with the window's hands shuffled: what the split is without any role.</param>
/// <param name="MoverShare">Per 4 s window: share of the grid travel (cells between a hand's consecutive notes) done by the
/// hand that moves most (0.5 = both alike, 1 = one hand still).</param>
/// <param name="MoverIsMain">Windows where the hand that moves most is also the one with the larger main-part share.</param>
/// <param name="Contour">Main-part notes on one hand following the tune: correlation of the hand's height change (row) with
/// the main part's pitch change between its consecutive main-part notes (within 1.5 s).</param>
public sealed record MelodyHandReport(double MelodyShare, double SameSlow, double SameMid, double AltFast, double Support, double RunLength,
    double Dominance = double.NaN, double Split = double.NaN, double SplitChance = double.NaN,
    double MoverShare = double.NaN, double MoverIsMain = double.NaN, double Contour = double.NaN);

/// <summary>Whether a map shows one hand following the main part at a time while the other supports it (beats, bass,
/// backing vocals), switching now and then and splitting quick passages note by note.</summary>
public static class MelodyHandAnalyzer
{
    const double Near = 0.04, Phrase = 1.5;

    /// <param name="toAnalysisSec">Maps a map beat to seconds on the analysis' (padded) timeline.</param>
    public static MelodyHandReport? Analyze(DifficultyMap map, SongAnalysis a, Func<double, double> toAnalysisSec)
    {
        if (a.Layers.GetValueOrDefault(Generation.RhythmSelector.MelodyLayer) is not { Count: > 0 } line) return null;
        // the main part: the melody line and the vocals
        var lt = line.Concat(a.Layers.GetValueOrDefault("vocals") ?? []).Select(o => o.T).Order().ToArray();
        // single-hand moments only: a double is both hands at once
        var moments = map.Notes.GroupBy(n => Math.Round(n.Beat, 3))
            .Where(g => g.Select(n => n.Hand).Distinct().Count() == 1)
            .Select(g => (T: toAnalysisSec(g.Key), Hand: g.First().Hand, X: g.Min(n => n.X), Y: g.Min(n => n.Y)))
            .OrderBy(m => m.T).ToList();
        if (moments.Count < 8) return null;
        var onLine = moments.Select(m => IsNear(lt, m.T)).ToArray();
        int mel = onLine.Count(x => x);
        if (mel < 4) return null;

        int slow = 0, slowSame = 0, mid = 0, midSame = 0, fast = 0, fastAlt = 0, sup = 0, supOther = 0;
        var runs = new List<int>();
        int run = 0, prev = -1;
        for (int i = 0; i < moments.Count; i++)
        {
            if (!onLine[i]) continue;
            if (prev >= 0)
            {
                double gap = moments[i].T - moments[prev].T;
                bool same = moments[i].Hand == moments[prev].Hand;
                if (gap < 0.2) { fast++; if (!same) fastAlt++; }
                else if (gap < 0.4) { mid++; if (same) midSame++; }
                else if (gap <= Phrase) { slow++; if (same) slowSame++; }
                if (gap <= Phrase && same)
                {
                    run++;
                    for (int j = prev + 1; j < i; j++) { sup++; if (moments[j].Hand != moments[i].Hand) supOther++; }
                }
                else { runs.Add(run); run = 1; }
            }
            else run = 1;
            prev = i;
        }
        runs.Add(run);

        // phrases: 4 s windows; does one hand carry the main part while the other supports?
        var dom = new List<double>(); var split = new List<double>(); var chance = new List<double>();
        var rng = new Random(1);
        double SplitOf(IReadOnlyList<(bool Main, Hand Hand)> w)
        {
            var l = w.Where(x => x.Hand == Hand.Left).ToList(); var r = w.Where(x => x.Hand == Hand.Right).ToList();
            return Math.Abs(l.Count(x => x.Main) / (double)l.Count - r.Count(x => x.Main) / (double)r.Count);
        }
        for (double t0 = moments[0].T; t0 < moments[^1].T; t0 += 4)
        {
            var w = Enumerable.Range(0, moments.Count).Where(i => moments[i].T >= t0 && moments[i].T < t0 + 4).Select(i => (Main: onLine[i], moments[i].Hand)).ToList();
            var main = w.Where(x => x.Main).ToList();
            if (main.Count >= 3) dom.Add(Math.Max(main.Count(x => x.Hand == Hand.Left), main.Count(x => x.Hand == Hand.Right)) / (double)main.Count);
            if (w.Count(x => x.Hand == Hand.Left) < 2 || w.Count(x => x.Hand == Hand.Right) < 2 || main.Count < 2 || main.Count == w.Count) continue;
            split.Add(SplitOf(w));
            var hands = w.Select(x => x.Hand).OrderBy(_ => rng.Next()).ToList();
            chance.Add(SplitOf(w.Select((x, k) => (x.Main, hands[k])).ToList()));
        }
        // motion: which hand travels in each window, and is it the one on the main part
        var mover = new List<double>(); int moverMain = 0, moverN = 0;
        for (double t0 = moments[0].T; t0 < moments[^1].T; t0 += 4)
        {
            var idx = Enumerable.Range(0, moments.Count).Where(i => moments[i].T >= t0 && moments[i].T < t0 + 4).ToList();
            double Travel(Hand h)
            {
                var hs = idx.Where(i => moments[i].Hand == h).ToList();
                return hs.Zip(hs.Skip(1), (p, q) => Math.Abs(moments[q].X - moments[p].X) + Math.Abs(moments[q].Y - moments[p].Y)).Sum();
            }
            double tl = Travel(Hand.Left), tr = Travel(Hand.Right);
            if (tl + tr < 2) continue;
            mover.Add(Math.Max(tl, tr) / (tl + tr));
            double MainShare(Hand h) { var hs = idx.Where(i => moments[i].Hand == h).ToList(); return hs.Count == 0 ? 0 : hs.Count(i => onLine[i]) / (double)hs.Count; }
            double ml = MainShare(Hand.Left), mr = MainShare(Hand.Right);
            if (tl == tr || ml == mr) continue;
            moverN++;
            if ((tl > tr) == (ml > mr)) moverMain++;
        }
        // contour: the hand's row follows the main part's pitch (brightness of the nearest main-part onset)
        var pitchAt = line.Select(o => (o.T, o.Br)).OrderBy(o => o.T).ToArray();
        var pts = pitchAt.Select(p => p.T).ToArray();
        double Pitch(double t)
        {
            int i = Array.BinarySearch(pts, t); if (i < 0) i = ~i;
            int best = i < pts.Length && (i == 0 || pts[i] - t < t - pts[i - 1]) ? i : i - 1;
            return Math.Abs(pts[best] - t) < Near ? pitchAt[best].Br : double.NaN;
        }
        var dy = new List<double>(); var dp = new List<double>();
        foreach (var h in new[] { Hand.Left, Hand.Right })
        {
            int last = -1;
            for (int i = 0; i < moments.Count; i++)
            {
                if (moments[i].Hand != h || !onLine[i] || double.IsNaN(Pitch(moments[i].T))) continue;
                if (last >= 0 && moments[i].T - moments[last].T <= Phrase)
                {
                    double d = Pitch(moments[i].T) - Pitch(moments[last].T);
                    if (Math.Abs(d) > 1e-3) { dy.Add(moments[i].Y - moments[last].Y); dp.Add(d); }
                }
                last = i;
            }
        }
        static double Share(int k, int n) => n > 0 ? k / (double)n : double.NaN;
        static double Mean(List<double> v) => v.Count > 0 ? v.Average() : double.NaN;
        static double Corr(List<double> a, List<double> b)
        {
            if (a.Count < 5) return double.NaN;
            double ma = a.Average(), mb = b.Average();
            double c = a.Zip(b, (x, y) => (x - ma) * (y - mb)).Sum(), va = a.Sum(x => (x - ma) * (x - ma)), vb = b.Sum(y => (y - mb) * (y - mb));
            return va > 0 && vb > 0 ? c / Math.Sqrt(va * vb) : double.NaN;
        }
        return new MelodyHandReport(mel / (double)moments.Count, Share(slowSame, slow), Share(midSame, mid), Share(fastAlt, fast),
            Share(supOther, sup), runs.Average(), Mean(dom), Mean(split), Mean(chance), Mean(mover), Share(moverMain, moverN), Corr(dy, dp));
    }

    static bool IsNear(double[] sorted, double t)
    {
        int i = Array.BinarySearch(sorted, t);
        if (i < 0) i = ~i;
        return (i < sorted.Length && sorted[i] - t < Near) || (i > 0 && t - sorted[i - 1] < Near);
    }
}
