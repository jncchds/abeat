using Abeat.Core.Model;

namespace Abeat.Core.Generation;

/// <summary>Assigns hand, grid position and cut direction to every rhythm event by beam search over
/// both sabers' states, minimizing <see cref="SwingCostModel"/> over the whole song. Because every
/// candidate is scored against where each saber actually is, parity and flow are built in rather
/// than repaired afterwards.</summary>
/// <param name="oneSaber">One Saber mode: every note goes to the right saber, which covers the whole grid.</param>
/// <param name="dropHand">Hand that leads the loud sections (see <see cref="HandRoles"/>).</param>
public sealed class FlowPlanner(SwingCostModel model, DifficultyProfile profile, int beamWidth, int seed, bool oneSaber = false, Hand dropHand = Hand.Left)
{
    readonly StylePrior? style = StylePrior.For(profile.Name);
    readonly MovementPrior? movement = MovementPrior.For(profile.Name);

    /// <summary>Offset of the movement buckets in <see cref="Node.Counts"/>.</summary>
    const int MoveBase = 33;
    /// <summary>Offset of the strain buckets in <see cref="Node.Counts"/>.</summary>
    static readonly int StrainBase = MoveBase + MovementPrior.Buckets;

    /// <summary>A swing: its first note, and for a stack the number of notes lined up along the cut.</summary>
    readonly record struct Cut(Hand Hand, int X, int Y, CutDirection Dir, int Notes = 1)
    {
        public (int X, int Y) Step => Swing.Vector(Dir) is var v ? (Math.Sign(Math.Round(v.X, 3)), Math.Sign(Math.Round(v.Y, 3))) : default;
        public IEnumerable<(int X, int Y)> Cells
        {
            get
            {
                var (x, y, (sx, sy)) = (X, Y, Step);
                return Enumerable.Range(0, Notes).Select(k => (x + k * sx, y + k * sy));
            }
        }
        public (int X, int Y) Last => (X + (Notes - 1) * Step.X, Y + (Notes - 1) * Step.Y);
    }

    sealed class Node
    {
        public HandState Left, Right;
        public double Cost;
        public Node? Parent;
        public Cut A;
        public Cut? B; // second note for doubles
        public Hand LastHand;
        public CutDirection LastDirL = CutDirection.Any, LastDirR = CutDirection.Any;
        /// <summary>Running style counts on this path: [0..8] directions, [9..20] left cells, [21..32] right cells,
        /// then the <see cref="MovementPrior"/> move and strain buckets.</summary>
        public int[] Counts = new int[StrainBase + MovementPrior.StrainBuckets];
        public int NotesL, NotesR, Moves, Stacked;
        /// <summary>Each hand's last figures (oldest first, up to <see cref="StylePrior.MaxStreak"/> - 1) since its
        /// last pause, for the streak vocabulary. Never changed in place: shared with the parent until the hand cuts.</summary>
        public int[] HistL = [], HistR = [];
        /// <summary>Cuts that had three earlier figures since the hand's pause, and those of them completing a known 4-note streak.</summary>
        public int StreakEligible, StreakKnown;
        /// <summary>The path's last note moments of both hands (<see cref="StylePrior.PairToken"/>, oldest first,
        /// up to <see cref="StylePrior.PairLength"/> - 1) since the last pause, and when the last one was.</summary>
        public int[] HistJ = [];
        public double MomentT = double.NegativeInfinity;
        /// <summary>Moments completing a two-hand 4-window (both hands in it), and those of them that are known two-hand streaks.</summary>
        public int PairEligible, PairKnown;

        public HandState State(Hand h) => h == Hand.Left ? Left : Right;
    }

    /// <summary>Hand that should play each event's layer under the hand-role split, or null for events
    /// that belong to neither role.</summary>
    (Hand? Hand, bool Melody)[] roles = [];

    /// <summary>Cuts each event should copy (pattern memory), from <see cref="RepeatReference"/>.</summary>
    Dictionary<int, List<Cut>> reference = [];

    /// <param name="previous">An earlier plan of the same events: repeated sections are pulled towards the
    /// cuts their first occurrence got there (see <see cref="FlowWeights.Repetition"/>).</param>
    public List<ColorNote> Plan(IReadOnlyList<RhythmEvent> events, IReadOnlyList<ColorNote>? previous = null)
    {
        var w = model.Weights;
        roles = Roles(events, dropHand, model.Weights.MelodyHand > 0);
        reference = previous is null ? [] : RepeatReference(events, previous);
        var beam = new List<Node> { new() { Left = HandState.Initial(Hand.Left), Right = HandState.Initial(Hand.Right), LastHand = Hand.Left } };

        for (int i = 0; i < events.Count; i++)
        {
            var e = events[i];
            var next = new Dictionary<long, Node>();
            foreach (var node in beam)
            {
                if (e.IsDouble) ExpandDouble(node, e, i, next);
                else ExpandSingle(node, e, i, next);
            }
            beam = next.Values.OrderBy(n => n.Cost).Take(beamWidth).ToList();
            if (beam.Count == 0) throw new InvalidOperationException($"beam died at event {i}");
        }

        var best = beam.MinBy(n => n.Cost)!;
        var notes = new List<ColorNote>();
        for (int i = events.Count - 1; best.Parent != null; i--, best = best.Parent)
        {
            foreach (var cut in best.B is { } b ? new[] { best.A, b } : [best.A])
                foreach (var (x, y) in cut.Cells.Reverse())
                    notes.Add(new ColorNote(events[i].Beat, x, y, cut.Hand, cut.Dir));
        }
        notes.Reverse();
        return notes;
    }

    /// <summary>Candidate cuts for one hand, scored on their own (physical + musical + noise).</summary>
    IEnumerable<(Cut cut, double cost, Vec2 swing)> Candidates(Node node, Hand hand, RhythmEvent e, int eventIndex)
    {
        var s = node.State(hand);
        var other = node.State(hand == Hand.Left ? Hand.Right : Hand.Left);
        bool mustFlip = s.Active && e.Time - s.Time < SwingCostModel.ResetGapSec;
        var lastDir = hand == Hand.Left ? node.LastDirL : node.LastDirR;
        var target = oneSaber ? PhraseTargets.ForOneSaber(e, seed, style) : PhraseTargets.For(hand, e, seed, style);
        var streak = StreakPrefixes(node, hand, e.Time);
        // a double's two-hand streak is scored once both cuts are paired (ExpandDouble)
        var pair = e.IsDouble ? null : PairPrefix(node, e.Time);

        foreach (var d in Swing.Directional.Append(CutDirection.Any))
        {
            var v = SwingCostModel.EffectiveSwing(s, d);
            // prune hard parity breaks early; the cost model would reject them anyway
            if (mustFlip && SwingCostModel.IsReset(hand, s, v)) continue;
            for (int x = 0; x < 4; x++)
            {
                for (int y = 0; y < 3; y++)
                {
                    var phys = model.Physical(hand, s, other, e.Time, x, y, d, profile.MinSameHandGapSec, profile.BurstGapSec, profile.BurstNotes);
                    if (phys.HandClash) continue; // the other saber is still in this cell
                    double c = phys.Total + model.Musical(e.Strength, d);
                    if (d == CutDirection.Any) c += profile.DotCost;
                    if (s.Active && s.X == x && s.Y == y && d == lastDir) c += model.Weights.Repeat;
                    c += model.Stagnation(s, x, y) + model.Target(target, x, y) + model.Dynamics(s, e.Intensity, x, y);
                    if (streak is { } sp)
                    {
                        // the longest known streak this cut completes; tails of known streaks are known, so stop at the first miss
                        int fig = StylePrior.Figure(x, y, d), best = 0;
                        for (int k = 0; k < sp.Lengths; k++)
                        {
                            if (!style!.HasStreak(hand, StylePrior.StreakLengths[k], StylePrior.StreakStep(sp.Prefix[k], fig))) break;
                            best = StylePrior.StreakLengths[k];
                        }
                        if (sp.Lengths >= 2) // three earlier figures: the 4-note share applies
                            c += model.Weights.Streak * (best >= 4
                                ? StylePrior.MatchCost(node.StreakKnown, node.StreakEligible, style!.StreakShare)
                                : StylePrior.MatchCost(node.StreakEligible - node.StreakKnown, node.StreakEligible, 1 - style!.StreakShare));
                        if (best >= 6) c -= model.Weights.Streak * 0.5 * (Math.Log2(best) - 2);
                    }
                    if (pair is { } pp) c += PairCost(node, pp, StylePrior.PairToken(hand, StylePrior.Figure(x, y, d)));
                    if (style != null)
                    {
                        int handNotes = hand == Hand.Left ? node.NotesL : node.NotesR;
                        int cellBase = hand == Hand.Left ? 9 : 21;
                        // one saber plays both sides of the grid: the two hands' cell shares, averaged
                        double cellShare = oneSaber ? (style.Cells[0][y * 4 + x] + style.Cells[1][y * 4 + x]) / 2 : style.Cells[(int)hand][y * 4 + x];
                        c += model.Weights.StyleCell * StylePrior.MatchCost(node.Counts[cellBase + y * 4 + x], handNotes, cellShare);
                        c += model.Weights.StyleDirection * StylePrior.MatchCost(node.Counts[(int)d], node.NotesL + node.NotesR, style.Directions[(int)d]);
                        bool known = oneSaber ? style.HasFigure(Hand.Left, x, y, d) || style.HasFigure(Hand.Right, x, y, d) : style.HasFigure(hand, x, y, d);
                        if (!known) c += model.Weights.Figure;
                        if (!oneSaber && s.Active && !style.HasMove(hand, s.X, s.Y, lastDir, x, y, d)) c += model.Weights.Move;
                    }
                    if (movement != null && Move(s, e.Time, x, y, v) is var (bucket, strain))
                    {
                        c += model.Weights.MovementStyle * StylePrior.MatchCost(node.Counts[MoveBase + bucket], node.Moves, movement.Moves[bucket]);
                        int sb = MovementPrior.StrainBucket(strain);
                        c += model.Weights.Effort * StylePrior.MatchCost(node.Counts[StrainBase + sb], node.Moves, movement.Strain[sb]);
                        if (strain > movement.StrainP98) c += model.Weights.Strain * 4 * (strain / movement.StrainP98 - 1);
                    }
                    c += model.Weights.Noise * Noise(eventIndex, hand, x, y, d);
                    if (reference.TryGetValue(eventIndex, out var refCuts) && refCuts.Contains(new Cut(hand, x, y, d))) c -= model.Weights.Repetition;
                    yield return (new Cut(hand, x, y, d), c, v);
                    if (style?.Stacks is null || oneSaber || d == CutDirection.Any) continue;
                    for (int len = 2; len <= 3; len++)
                    {
                        var stack = new Cut(hand, x, y, d, len);
                        var (lx, ly) = stack.Last;
                        if (lx is < 0 or > 3 || ly is < 0 or > 2 || !style.HasStack(hand, x, y, d, len)) break;
                        // the rest of the stack must not run into where the other saber just was
                        if (other.Active && e.Time - other.Time < SwingCostModel.SameCellSec && stack.Cells.Skip(1).Contains((other.X, other.Y))) break;
                        int notes = node.NotesL + node.NotesR;
                        double sc = 1.5 * StylePrior.MatchCost(node.Stacked + len, notes + len, style.Stacked)
                                  + model.Weights.StackAccent * Math.Max(0, 0.6 - e.Strength);
                        yield return (stack, c + sc, v);
                    }
                }
            }
        }
    }

    /// <summary>Hashes of the hand's last (length - 1) figures for each streak length its history covers.</summary>
    readonly record struct StreakPrefix(ulong[] Prefix, int Lengths);

    StreakPrefix? StreakPrefixes(Node node, Hand hand, double t)
    {
        if (oneSaber || style?.Streaks is null || model.Weights.Streak == 0) return null;
        var s = node.State(hand);
        var hist = hand == Hand.Left ? node.HistL : node.HistR;
        if (!s.Active || t - s.Time > Evaluation.MovementAnalyzer.MaxGapSec || hist.Length < StylePrior.StreakLengths[0] - 1) return null;
        var prefix = new ulong[StylePrior.StreakLengths.Length];
        int n = 0;
        foreach (int len in StylePrior.StreakLengths)
        {
            if (hist.Length < len - 1) break;
            ulong h = StylePrior.StreakSeed;
            for (int i = hist.Length - (len - 1); i < hist.Length; i++) h = StylePrior.StreakStep(h, hist[i]);
            prefix[n++] = h;
        }
        return new StreakPrefix(prefix, n);
    }

    /// <summary>Hash of the path's last 3 note moments when a cut here completes a 4-window, and which hands
    /// they hold (bit 0 left, bit 1 right; a double both).</summary>
    readonly record struct PairPrefixes(ulong Prefix, int Hands);

    PairPrefixes? PairPrefix(Node node, double t)
    {
        if (oneSaber || style?.PairStreaks is null || model.Weights.PairStreak == 0) return null;
        if (node.HistJ.Length < StylePrior.PairLength - 1 || t - node.MomentT > Evaluation.MovementAnalyzer.MaxGapSec) return null;
        int hands = 0;
        foreach (int tok in node.HistJ) hands |= tok >= 216 ? 3 : tok >= 108 ? 2 : 1;
        return new PairPrefixes(StylePrior.StreakHash(node.HistJ), hands);
    }

    /// <summary>Two-hand streaks: the share of moments completing a known one is matched to curated maps,
    /// for windows with both hands in them.</summary>
    double PairCost(Node node, PairPrefixes p, int token)
    {
        if ((p.Hands | (token >= 216 ? 3 : token >= 108 ? 2 : 1)) != 3) return 0;
        double share = style!.PairStreakShare;
        return model.Weights.PairStreak * (style.HasPairStreak(StylePrior.StreakStep(p.Prefix, token))
            ? StylePrior.MatchCost(node.PairKnown, node.PairEligible, share)
            : StylePrior.MatchCost(node.PairEligible - node.PairKnown, node.PairEligible, 1 - share));
    }

    static int Token(Cut a, Cut? b) => b is not { } bb ? StylePrior.PairToken(a.Hand, StylePrior.Figure(a.X, a.Y, a.Dir))
        : a.Hand == Hand.Left ? StylePrior.PairDoubleToken(StylePrior.Figure(a.X, a.Y, a.Dir), StylePrior.Figure(bb.X, bb.Y, bb.Dir))
        : StylePrior.PairDoubleToken(StylePrior.Figure(bb.X, bb.Y, bb.Dir), StylePrior.Figure(a.X, a.Y, a.Dir));

    /// <summary>Movement bucket and strain of the move from the hand's last swing to this cut, or null when
    /// the hand is idle or resting (see <see cref="Evaluation.MovementAnalyzer"/>).</summary>
    static (int bucket, double strain)? Move(HandState s, double t, int x, int y, Vec2 v)
    {
        double gap = t - s.Time;
        if (!s.Active || gap > Evaluation.MovementAnalyzer.MaxGapSec) return null;
        double angle = v.AngleTo(-s.Swing);
        double travel = (new Vec2(x, y) - v * SwingCostModel.HalfSwing - s.Exit).Length;
        return (MovementPrior.Bucket(angle, travel), Evaluation.MovementAnalyzer.Strain(angle, travel, gap));
    }

    /// <summary>For every event in a section whose label came before, the cuts at the same beat of the
    /// label's first occurrence in <paramref name="previous"/>; events of first occurrences keep their own
    /// cuts, so the second pass doesn't drift away from what is being copied.</summary>
    static Dictionary<int, List<Cut>> RepeatReference(IReadOnlyList<RhythmEvent> events, IReadOnlyList<ColorNote> previous)
    {
        var cuts = previous.GroupBy(n => Math.Round(n.Beat, 4)).ToDictionary(g => g.Key, g => g.Select(n => new Cut(n.Hand, n.X, n.Y, n.Direction)).ToList());
        // notes sit at their onset times, so the matching event is found by grid position
        var beatAtGrid = events.GroupBy(e => Math.Round(e.GridBeat * 24)).ToDictionary(g => g.Key, g => Math.Round(g.First().Beat, 4));
        var firstStart = new Dictionary<string, double>();
        foreach (var e in events)
            if (!firstStart.ContainsKey(e.Section)) firstStart[e.Section] = Math.Round(e.GridBeat - e.BeatInSection);
        var result = new Dictionary<int, List<Cut>>();
        for (int i = 0; i < events.Count; i++)
        {
            var e = events[i];
            double at = firstStart[e.Section] + e.BeatInSection;
            if (beatAtGrid.TryGetValue(Math.Round(at * 24), out var beat) && cuts.TryGetValue(beat, out var c)) result[i] = c;
        }
        return result;
    }

    /// <summary>Sections whose share of melody events lies in this range split the hands into a melody
    /// hand and a rhythm hand; with less melody there is nothing to follow, with more there is no rhythm
    /// left for the other hand.</summary>
    public const double MinMelodyShare = 0.2, MaxMelodyShare = 0.8;

    /// <summary>Most of the song's notes one hand's roles may claim before the split evens out.</summary>
    const double MaxLeadShare = 0.6;

    /// <summary>Notes closer than this to a neighbour are a quick passage the hands take turns on.</summary>
    const double QuickSec = 0.2;

    /// <summary>Lead/support split, as players tap along: one hand leads the loud sections (drops) and the
    /// other leads the rest, so the hands swap places where the song changes character. In a section with
    /// a melody to follow (<see cref="MinMelodyShare"/>..<see cref="MaxMelodyShare"/> of its events), the
    /// lead hand is the melody hand: it takes the melody / vocal notes and the other hand the rest (beat,
    /// bass, drums); elsewhere the support hand takes the bar downbeats.</summary>
    /// <param name="melodyHand">Whether to split sections into melody and rhythm hands (weight
    /// <see cref="FlowWeights.MelodyHand"/> &gt; 0).</param>
    public static Hand?[] HandRoles(IReadOnlyList<RhythmEvent> events, Hand dropHand, bool melodyHand = true) =>
        Roles(events, dropHand, melodyHand).Select(r => r.Hand).ToArray();

    /// <summary><see cref="HandRoles"/> with whether each role comes from the melody split.</summary>
    public static (Hand? Hand, bool Melody)[] Roles(IReadOnlyList<RhythmEvent> events, Hand dropHand, bool melodyHand = true)
    {
        var roles = new (Hand?, bool)[events.Count];
        if (events.Count == 0) return roles;
        var runs = new List<(int Start, int End, double Energy)>();
        for (int i = 1, start = 0; i <= events.Count; i++)
        {
            if (i < events.Count && events[i].Section == events[start].Section) continue;
            runs.Add((start, i, events.Skip(start).Take(i - start).Average(e => e.Energy)));
            start = i;
        }
        double loud = 0.8 * runs.Max(r => r.Energy);
        foreach (var (start, end, energy) in runs)
        {
            var lead = energy >= loud ? dropHand : Other(dropHand);
            double melody = (double)Enumerable.Range(start, end - start).Count(i => events[i].Melody) / (end - start);
            bool split = melodyHand && melody >= MinMelodyShare && melody <= MaxMelodyShare;
            for (int i = start; i < end; i++)
            {
                // quick passages are split note by note (human maps alternate 80-100 % of main-part notes under
                // 0.2 s apart): no role there, flow decides
                if ((i > 0 && events[i].Time - events[i - 1].Time < QuickSec) || (i + 1 < events.Count && events[i + 1].Time - events[i].Time < QuickSec))
                    continue;
                if (split) { roles[i] = (events[i].Melody ? lead : Other(lead), true); continue; }
                double inBar = ((events[i].BeatInSection % 4) + 4) % 4;
                roles[i] = (Math.Min(inBar, 4 - inBar) < 0.05 ? Other(lead) : lead, false);
            }
        }
        // one hand leading most of the song (a long loud part next to sparse calm ones): its support hand
        // also takes the half-bar beats where it leads by downbeats, so both hands keep playing
        int left = roles.Count(r => r.Item1 == Hand.Left), right = roles.Count(r => r.Item1 == Hand.Right);
        if (Math.Max(left, right) > MaxLeadShare * (left + right))
        {
            var busy = left > right ? Hand.Left : Hand.Right;
            for (int i = 0; i < roles.Length; i++)
            {
                if (roles[i] is not ({ } h, false) || h != busy) continue;
                double inBar = ((events[i].BeatInSection % 4) + 4) % 4;
                if (Math.Abs(inBar - 2) < 0.05) roles[i] = (Other(busy), false);
            }
        }
        return roles;
    }

    static Hand Other(Hand h) => h == Hand.Left ? Hand.Right : Hand.Left;

    /// <summary>Only the cheapest few continuations of a node can survive the beam; scoring all but
    /// allocating nodes for just these keeps the search fast.</summary>
    const int PerNodeSingle = 16;

    void ExpandSingle(Node node, RhythmEvent e, int i, Dictionary<long, Node> next)
    {
        foreach (var hand in oneSaber ? [Hand.Right] : new[] { Hand.Left, Hand.Right })
        {
            foreach (var (cut, cost, swing) in Candidates(node, hand, e, i).OrderBy(c => c.cost).Take(PerNodeSingle))
            {
                double total = node.Cost + cost;
                if (roles[i] is ({ } role, var melody) && role != hand) total += melody ? model.Weights.MelodyHand : model.Weights.HandRole;
                Add(next, node, total, cut, null, e.Time, swing, default);
            }
        }
    }

    void ExpandDouble(Node node, RhythmEvent e, int i, Dictionary<long, Node> next)
    {
        const int perHand = 10;
        var left = Candidates(node, Hand.Left, e, i).OrderBy(c => c.cost).Take(perHand).ToList();
        var right = Candidates(node, Hand.Right, e, i).OrderBy(c => c.cost).Take(perHand).ToList();
        var pp = PairPrefix(node, e.Time);
        foreach (var l in left)
        foreach (var r in right)
        {
            double pair = PairCost(l.cut, r.cut, l.swing, r.swing);
            if (double.IsPositiveInfinity(pair)) continue;
            if (style != null && !style.HasDouble(l.cut.X, l.cut.Y, l.cut.Dir, r.cut.X, r.cut.Y, r.cut.Dir)) pair += model.Weights.Figure;
            if (pp is { } p) pair += PairCost(node, p, Token(l.cut, r.cut));
            Add(next, node, node.Cost + l.cost + r.cost + pair, l.cut, r.cut, e.Time, l.swing, r.swing);
        }
    }

    /// <summary>Doubles should be parallel or mirrored, side by side, and must never collide.</summary>
    static double PairCost(Cut l, Cut r, Vec2 lv, Vec2 rv)
    {
        if (l.Cells.Intersect(r.Cells).Any()) return double.PositiveInfinity;
        double c = 0;
        if (l.X > r.X) c += 12; // crossed doubles
        else if (l.X == r.X) c += 4; // stacked in one column
        c += 0.5 * Math.Abs(l.Y - r.Y);
        double clash = SwingCostModel.DoubleClash(l.X, l.Y, lv, r.X, r.Y, rv);
        if (double.IsPositiveInfinity(clash)) return clash;
        c += clash;
        // both swinging inward collides even with a column between them
        if (lv.X > 0.5 && rv.X < -0.5) c += 10;
        double parallel = lv.AngleTo(rv);
        double mirrored = lv.AngleTo(new Vec2(-rv.X, rv.Y));
        double dev = Math.Min(parallel, mirrored);
        if (dev > 1) c += 2 + dev / 45.0;
        return c;
    }

    void Add(Dictionary<long, Node> next, Node parent, double cost, Cut a, Cut? b, double t, Vec2 sa, Vec2 sb)
    {
        var n = new Node
        {
            Left = parent.Left, Right = parent.Right, Cost = cost, Parent = parent, A = a, B = b,
            LastHand = a.Hand, LastDirL = parent.LastDirL, LastDirR = parent.LastDirR,
            Counts = (int[])parent.Counts.Clone(), NotesL = parent.NotesL, NotesR = parent.NotesR, Moves = parent.Moves, Stacked = parent.Stacked,
            HistL = parent.HistL, HistR = parent.HistR, StreakEligible = parent.StreakEligible, StreakKnown = parent.StreakKnown,
            HistJ = parent.HistJ, MomentT = t, PairEligible = parent.PairEligible, PairKnown = parent.PairKnown,
        };
        Apply(n, a, t, sa);
        if (b is { } bb) Apply(n, bb, t, sb);
        if (!oneSaber && style?.PairStreaks is not null)
        {
            // a pause ends the two-hand streak
            var hist = t - parent.MomentT <= Evaluation.MovementAnalyzer.MaxGapSec ? parent.HistJ : [];
            int[] window = [.. hist, Token(a, b)];
            if (window.Length == StylePrior.PairLength && StylePrior.BothHands(window))
            {
                n.PairEligible++;
                if (style.HasPairStreak(StylePrior.StreakHash(window))) n.PairKnown++;
            }
            n.HistJ = window.Length < StylePrior.PairLength ? window : window[1..];
        }

        long key = Key(n);
        if (!next.TryGetValue(key, out var existing) || existing.Cost > cost) next[key] = n;
    }

    void Apply(Node n, Cut c, double t, Vec2 swing)
    {
        if (!oneSaber && style?.Streaks is not null)
        {
            // a pause ends the hand's streak
            var prev = n.State(c.Hand);
            var hist = prev.Active && t - prev.Time <= Evaluation.MovementAnalyzer.MaxGapSec ? (c.Hand == Hand.Left ? n.HistL : n.HistR) : [];
            int keep = Math.Min(hist.Length, StylePrior.MaxStreak - 2);
            int[] next = [.. hist.AsSpan(hist.Length - keep), StylePrior.Figure(c.X, c.Y, c.Dir)];
            if (next.Length >= 4)
            {
                n.StreakEligible++;
                if (style!.HasStreak(c.Hand, 4, StylePrior.StreakHash(next.Skip(next.Length - 4)))) n.StreakKnown++;
            }
            if (c.Hand == Hand.Left) n.HistL = next; else n.HistR = next;
        }
        if (Move(n.State(c.Hand), t, c.X, c.Y, swing) is var (bucket, strain))
        {
            n.Counts[MoveBase + bucket]++;
            n.Counts[StrainBase + MovementPrior.StrainBucket(strain)]++;
            n.Moves++;
        }
        foreach (var (x, y) in c.Cells)
        {
            n.Counts[(int)c.Dir]++;
            n.Counts[(c.Hand == Hand.Left ? 9 : 21) + y * 4 + x]++;
        }
        if (c.Hand == Hand.Left) n.NotesL += c.Notes; else n.NotesR += c.Notes;
        if (c.Notes > 1) n.Stacked += c.Notes;
        // a stack's swing leaves from its last note
        var (ex, ey) = c.Last;
        var s = n.State(c.Hand).After(t, ex, ey, c.Dir, swing, c.Hand, profile.MinSameHandGapSec);
        if (c.Hand == Hand.Left) { n.Left = s; n.LastDirL = c.Dir; }
        else { n.Right = s; n.LastDirR = c.Dir; }
    }

    /// <summary>States that will behave identically from here on are merged (keep the cheaper one).</summary>
    static long Key(Node n)
    {
        static long H(HandState s) => s.Active ? (1 + s.X + 4 * (s.Y + 3 * ((int)SwingDir(s) + 9 * (int)(s.Parity ?? (Parity)2)))) * 8 + Math.Min(s.BurstRun, 7) : 0;
        return H(n.Left) * 100_000 + H(n.Right) * 2 + (int)n.LastHand;
    }

    static CutDirection SwingDir(HandState s) => Swing.FromVector(s.Swing);

    double Noise(int eventIndex, Hand h, int x, int y, CutDirection d)
    {
        // deterministic hash noise in 0..1 so results are reproducible per seed
        ulong k = (ulong)seed * 0x9E3779B97F4A7C15UL ^ (ulong)eventIndex * 0xBF58476D1CE4E5B9UL
                  ^ (ulong)((int)h * 1000 + x * 100 + y * 10 + (int)d) * 0x94D049BB133111EBUL;
        k ^= k >> 31; k *= 0xD6E8FEB86659FD93UL; k ^= k >> 32;
        return (k & 0xFFFFFF) / (double)0xFFFFFF;
    }
}
