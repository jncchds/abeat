using System.Text.Json.Nodes;
using Abeat.Core.Analysis;
using Abeat.Core.Evaluation;
using Abeat.Core.Formats;
using Abeat.Core.Generation;
using Abeat.Core.Model;

namespace Abeat.Core.Tests;

public class PlanningTests
{
    [Theory]
    [InlineData(DifficultyName.Normal)]
    [InlineData(DifficultyName.Expert)]
    public void StreaksComeFromTheVocabulary(DifficultyName d)
    {
        var a = TestSongs.Fake();
        StreakReport Streaks(double w)
        {
            var r = MapGenerator.GenerateDifficulty(a, new GeneratorSettings { Weights = new FlowWeights { Streak = w } }, d);
            Assert.Equal(0, r.Report.Resets + r.Report.WallClashes + r.Report.BombHits);
            return StreakAnalyzer.Analyze(r.Map, a.TempoMap)!;
        }
        var prior = StylePrior.For(d)!;
        Assert.Contains(8, prior.Streaks![1].Keys);
        Assert.True(prior.Streaks[1][4].Count > 100);
        StreakReport off = Streaks(0), on = Streaks(1);
        // matched to curated maps, not maximised: closer to their share than without streaks, never far above it
        double target = prior.StreakShare;
        Assert.True(Math.Abs(on.Known4 - target) < Math.Abs(off.Known4 - target), $"known 4-streaks {off.Known4:P0} -> {on.Known4:P0}, curated {target:P0}");
        Assert.InRange(on.Known4, target - 0.15, target + 0.1);
        Assert.True(on.Long > off.Long, $"notes in 8+ runs {off.Long:P0} -> {on.Long:P0}");
    }

    [Theory]
    [InlineData(DifficultyName.Normal)]
    [InlineData(DifficultyName.Expert)]
    public void PairStreaksComeFromTheVocabulary(DifficultyName d)
    {
        var a = TestSongs.Fake();
        StreakReport Streaks(double w)
        {
            var r = MapGenerator.GenerateDifficulty(a, new GeneratorSettings { Weights = new FlowWeights { PairStreak = w } }, d);
            Assert.Equal(0, r.Report.Resets + r.Report.WallClashes + r.Report.BombHits);
            return StreakAnalyzer.Analyze(r.Map, a.TempoMap)!;
        }
        var prior = StylePrior.For(d)!;
        Assert.True(prior.PairStreaks!.Count > 500);
        StreakReport off = Streaks(0), on = Streaks(new FlowWeights().PairStreak);
        Assert.True(on.PairWindows > 50, $"{on.PairWindows} two-hand windows");
        // matched to curated maps, not maximised: closer to their share than without, never far above it
        double target = prior.PairStreakShare;
        Assert.True(Math.Abs(on.Pair4 - target) < Math.Abs(off.Pair4 - target), $"known two-hand streaks {off.Pair4:P0} -> {on.Pair4:P0}, curated {target:P0}");
        Assert.InRange(on.Pair4, target - 0.1, target + 0.1);
    }

    [Theory]
    [InlineData(DifficultyName.Easy)]
    [InlineData(DifficultyName.Hard)]
    [InlineData(DifficultyName.ExpertPlus)]
    public void GeneratedMapsFlow(DifficultyName d)
    {
        var a = TestSongs.Fake();
        var r = MapGenerator.GenerateDifficulty(a, new GeneratorSettings(), d);
        Assert.NotEmpty(r.Map.Notes);
        Assert.Equal(0, r.Report.Resets);
        Assert.Equal(0, r.Report.Crossovers);
        Assert.Equal(0, r.Report.HandClashes);
        Assert.InRange(r.Report.LeftShare, 0.35, 0.65);
        Assert.All(r.Map.Notes, n => Assert.InRange(n.X, 0, 3));
        Assert.All(r.Map.Notes, n => Assert.InRange(n.Y, 0, 2));
    }


    [Fact]
    public void HarderDifficultiesMoveHarder()
    {
        var a = TestSongs.Fake();
        var ranks = new[] { DifficultyName.Easy, DifficultyName.Hard, DifficultyName.ExpertPlus }
            .Select(d => MapGenerator.GenerateDifficulty(a, new GeneratorSettings(), d).Report.Movement.MovementRank).ToList();
        Assert.True(ranks[0] < ranks[1] && ranks[1] < ranks[2], string.Join(", ", ranks));
    }


    [Fact]
    public void SameSeedSameMap()
    {
        var a = TestSongs.Fake();
        var s = new GeneratorSettings { Seed = 42 };
        var m1 = MapGenerator.GenerateDifficulty(a, s, DifficultyName.Expert).Map.Notes;
        var m2 = MapGenerator.GenerateDifficulty(a, s, DifficultyName.Expert).Map.Notes;
        Assert.Equal(m1, m2);
        var m3 = MapGenerator.GenerateDifficulty(a, s with { Seed = 43 }, DifficultyName.Expert).Map.Notes;
        Assert.NotEqual(m1, m3);
    }


    [Fact]
    public void LoudMomentsSwingBigger()
    {
        var a = TestSongs.Fake();
        double Size(GeneratorSettings s)
        {
            var r = MapGenerator.GenerateDifficulty(a, s, DifficultyName.Expert);
            var loud = r.Events.Where(e => e.Intensity > 0.7).Select(e => e.Beat).ToHashSet();
            var notes = r.Map.Notes.Where(n => loud.Contains(n.Beat)).ToList();
            return notes.Average(n => Math.Abs(n.X - 1.5) + Math.Abs(n.Y - 1));
        }
        var on = new GeneratorSettings();
        var off = on with { Weights = on.Weights with { Dynamics = 0 } };
        Assert.True(Size(on) > Size(off), $"{Size(on)} vs {Size(off)}");
    }

    /// <summary>Two A sections and a B: the second A plays more of the first A's cuts with pattern memory on.</summary>
    [Fact]
    public void RepeatedSectionsEchoTheFirst()
    {
        var a = TestSongs.Fake();
        double end = a.Audio.DurationSec;
        a.Sections = [
            new Section { Start = 0, End = end / 3, Label = "A", Energy = 0.7 },
            new Section { Start = end / 3, End = 2 * end / 3, Label = "B", Energy = 0.7 },
            new Section { Start = 2 * end / 3, End = end, Label = "A", Energy = 0.7 },
        ];
        double Same(double w)
        {
            // the fake song's even eighths (0.23 s) fit one hand at Expert's gap, which leaves the hand choice
            // so free that the second A rarely lines up with the first; real songs echo at either gap
            var s = new GeneratorSettings { ProfileOverrides = { [DifficultyName.Expert] = new ProfileOverride { MinSameHandGapSec = 0.25 } } };
            // streaks off: on this flat song the streak share pulls the second A its own way (on real songs the
            // bench's repeat share stayed at 17-18 % on Expert/Expert+ with streaks on)
            var r = MapGenerator.GenerateDifficulty(a, s with { Weights = s.Weights with { Repetition = w, Streak = 0 } }, DifficultyName.Expert);
            Assert.Equal(0, r.Report.Resets);
            return RepetitionAnalyzer.Analyze(r.Map, a).Same;
        }
        double off = Same(0), on = Same(0.5);
        // the fake song's flat audio gives repeats no other reason to match since rows stopped following
        // brightness; on the bench's real songs the pass still makes 21 % of repeated moments exact copies
        Assert.True(on > off + 0.02, $"{on} vs {off}");
    }

    /// <summary>The loud section is led by the drop hand and the quiet one by the other; bar downbeats go to the support hand.</summary>
    [Fact]
    public void HandRolesSwapBetweenQuietAndLoudSections()
    {
        var a = TestSongs.Fake();
        // without rests the two sections are about even, so the lead hands stay as assigned
        var events = RhythmSelector.Select(a, DifficultyProfile.Default(DifficultyName.Expert), new GeneratorSettings { Calm = 0 });
        var roles = FlowPlanner.HandRoles(events, Hand.Left);
        for (int i = 0; i < events.Count; i++)
        {
            var lead = events[i].Section == "B" ? Hand.Left : Hand.Right;
            double inBar = events[i].BeatInSection % 4;
            bool downbeat = Math.Min(inBar, 4 - inBar) < 0.05;
            if (Math.Abs(inBar - 2) < 0.05) continue; // half-bar beats may go to the support hand (balance)
            Assert.Equal(downbeat ? (lead == Hand.Left ? Hand.Right : Hand.Left) : lead, roles[i]);
        }
    }

    /// <summary>A loud part much longer than the calm ones would leave its lead hand most notes: the support
    /// hand then also takes the half-bar beats there, which evens the split out a little.</summary>
    [Fact]
    public void HandRolesStayBalancedWhenOneHandLeadsMost()
    {
        var a = TestSongs.Fake();
        var events = RhythmSelector.Select(a, DifficultyProfile.Default(DifficultyName.Expert), new GeneratorSettings { Calm = 0 });
        // everything loud: one lead hand for the whole song
        events = events.Select(e => e with { Section = "B", Melody = false }).ToList();
        var roles = FlowPlanner.HandRoles(events, Hand.Left);
        double left = roles.Count(r => r == Hand.Left) / (double)roles.Length;
        double unbalanced = events.Count(e => Math.Min(e.BeatInSection % 4, 4 - e.BeatInSection % 4) >= 0.05) / (double)events.Count;
        Assert.True(left < unbalanced - 0.05, $"left share {unbalanced:P0} -> {left:P0}");
        Assert.All(Enumerable.Range(0, events.Count).Where(i => Math.Abs(events[i].BeatInSection % 4 - 2) < 0.05), i => Assert.Equal(Hand.Right, roles[i]));
    }

    /// <summary>A section with a melody to follow splits the hands: the lead hand takes the melody notes,
    /// the other hand the rhythm; the planner follows it, and weight 0 turns it off.</summary>
    [Fact]
    public void MelodyHandFollowsTheMelody()
    {
        var a = TestSongs.Fake();
        double spb = 60 / a.Tempo.Bpm;
        // a held line on the offbeats of every other beat, louder than the hats there
        a.Layers["mid"] = [.. Enumerable.Range(2, 98).Select(i => new Onset { T = (2 * i + 0.5) * spb, S = 1, Br = 0.2 + 0.1 * (i % 5) })];
        var p = DifficultyProfile.Default(DifficultyName.Expert);
        var events = RhythmSelector.Select(a, p, new GeneratorSettings());
        var roles = FlowPlanner.Roles(events, Hand.Left);
        Assert.Contains(roles, r => r.Melody);
        for (int i = 0; i < events.Count; i++)
        {
            if (!roles[i].Melody) continue;
            var lead = events[i].Section == "B" ? Hand.Left : Hand.Right;
            Assert.Equal(events[i].Melody ? lead : (lead == Hand.Left ? Hand.Right : Hand.Left), roles[i].Hand);
        }
        Assert.DoesNotContain(FlowPlanner.Roles(events, Hand.Left, melodyHand: false), r => r.Melody);

        var gen = MapGenerator.GenerateDifficulty(a, new GeneratorSettings(), DifficultyName.Expert);
        Assert.Equal(0, gen.Report.Resets);
        Assert.NotNull(gen.MelodyHandShare);
        Assert.True(gen.MelodyHandShare > 0.6, $"melody/rhythm hands kept {gen.MelodyHandShare:0.00}");
        var off = MapGenerator.GenerateDifficulty(a, new GeneratorSettings { Weights = new FlowWeights { MelodyHand = 0 } }, DifficultyName.Expert);
        Assert.Null(off.MelodyHandShare);
    }

    /// <summary>The planner follows the roles: the drop hand plays most single notes of the loud section,
    /// the same for every difficulty, and the default seed makes it the left hand.</summary>
    [Fact]
    public void DropHandLeadsTheLoudSection()
    {
        var a = TestSongs.Fake();
        foreach (var d in new[] { DifficultyName.Expert, DifficultyName.ExpertPlus })
        {
            var r = MapGenerator.GenerateDifficulty(a, new GeneratorSettings(), d);
            Assert.Equal(0, r.Report.Resets);
            double mid = a.Audio.DurationSec / 2;
            var singles = r.Map.Notes.GroupBy(n => n.Beat).Where(g => g.Count() == 1 && a.BeatToSeconds(g.Key) > mid).Select(g => g.First()).ToList();
            double left = singles.Count(n => n.Hand == Hand.Left) / (double)singles.Count;
            Assert.True(left > 0.6, $"{d}: left share {left:0.00}");
        }
    }

    /// <summary>Same-hand gaps of the planned notes (stacks and windows under 0.09 s count as one swing).</summary>
    static List<(ColorNote From, ColorNote To, double Gap)> SameHandGaps(DifficultyMap m, TempoMap tempo) =>
        m.Notes.GroupBy(n => n.Hand).SelectMany(g =>
        {
            var ns = g.OrderBy(n => n.Beat).ToList();
            return ns.Zip(ns.Skip(1), (a, b) => (a, b, tempo.Seconds(a.Beat, b.Beat)));
        }).Where(x => x.Item3 >= SwingCostModel.SliderGapSec).ToList();

    [Fact]
    public void BurstsAreShortCleanFlips()
    {
        var a = TestSongs.Fake(); // 128 BPM: eighths are 0.23 s, under Hard's 0.24 s same-hand gap
        var p = DifficultyProfile.Default(DifficultyName.Hard);
        var r = MapGenerator.GenerateDifficulty(a, new GeneratorSettings(), DifficultyName.Hard);
        var fast = SameHandGaps(r.Map, a.TempoMap).Where(x => x.Gap < p.MinSameHandGapSec - 1e-6).ToList();
        Assert.NotEmpty(fast);
        foreach (var (from, to, gap) in fast)
        {
            Assert.True(gap >= p.BurstGapSec - 1e-6);
            if (from.Direction != CutDirection.Any && to.Direction != CutDirection.Any)
                Assert.True(Swing.Vector(to.Direction).AngleTo(-Swing.Vector(from.Direction)) <= 45, $"flip at {to.Beat}");
        }
        // at most BurstNotes notes in a row of one hand under the regular gap
        foreach (var hand in new[] { Hand.Left, Hand.Right })
        {
            var ns = r.Map.Notes.Where(n => n.Hand == hand).OrderBy(n => n.Beat).ToList();
            int run = 1;
            for (int i = 1; i < ns.Count; i++)
            {
                double gap = a.TempoMap.Seconds(ns[i - 1].Beat, ns[i].Beat);
                run = gap < p.MinSameHandGapSec - 1e-6 && gap >= SwingCostModel.SliderGapSec ? run + 1 : 1;
                Assert.True(run <= p.BurstNotes, $"run of {run} at {ns[i].Beat}");
            }
        }
        Assert.Equal(0, r.Report.Resets);

        // a burst gap equal to the same-hand gap turns bursts off (the soft too-fast cost still lets a rare
        // note land just under the limit, as before bursts existed)
        var off = new GeneratorSettings { ProfileOverrides = { [DifficultyName.Hard] = new ProfileOverride { BurstGapSec = p.MinSameHandGapSec } } };
        var r2 = MapGenerator.GenerateDifficulty(a, off, DifficultyName.Hard);
        Assert.True(SameHandGaps(r2.Map, a.TempoMap).Count(x => x.Gap < p.MinSameHandGapSec - 1e-6) * 2 < fast.Count);
    }
}
