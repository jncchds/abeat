using Abeat.Core.Analysis;
using Abeat.Core.Model;

namespace Abeat.Core.Evaluation;

/// <summary>One bar of the analysis grid: its energy and how many note moments (doubles count once) a map has in it.</summary>
public sealed record DensityBar(double Start, double End, double LocalEnergy, double SectionEnergy, int Moments)
{
    public double Nps => Moments / Math.Max(1e-6, End - Start);
}

/// <param name="Empty">Share of bars (between the map's first and last note) with at most one note moment.</param>
/// <param name="Sparse">Share of bars with less than a quarter of the map's median bar density.</param>
/// <param name="QuietRatio">Density of the quietest quarter of bars (by energy) over that of the loudest quarter.</param>
/// <param name="OnMelody">Share of note moments within 40 ms of an onset of the melody line (the "melody" layer, else
/// the vocals stem); NaN when the song has neither.</param>
public sealed record DensityReport(double Empty, double Sparse, double QuietRatio, IReadOnlyList<DensityBar> Bars, double OnMelody = double.NaN)
{
    /// <summary>Per onset layer: how many of its onsets (inside the map's span) have a note within 40 ms, how many
    /// notes have one of its onsets, and the counts.</summary>
    public Dictionary<string, LayerMatch> Layers { get; init; } = [];
}

/// <param name="Precision">Share of the layer's onsets with a note within 40 ms.</param>
/// <param name="Recall">Share of the map's note moments with an onset of the layer within 40 ms.</param>
public sealed record LayerMatch(double Precision, double Recall, int Onsets, int Notes);

/// <summary>How a map's note density follows the song's energy, bar by bar on the analysis grid. Human maps
/// leave calm stretches nearly empty; a density that only leans on energy keeps playing through them.</summary>
public static class DensityAnalyzer
{
    /// <param name="toAnalysisSec">Maps a map beat to seconds on the analysis' (padded) timeline.</param>
    public static DensityReport Analyze(DifficultyMap map, SongAnalysis a, Func<double, double> toAnalysisSec)
    {
        var times = map.Notes.Select(n => Math.Round(n.Beat, 3)).Distinct().Select(toAnalysisSec).Order().ToArray();
        if (times.Length < 2) return new DensityReport(0, 0, 0, []);
        double onMelody = double.NaN;
        if ((a.Layers.GetValueOrDefault(Generation.RhythmSelector.MelodyLayer) is { Count: > 0 } m ? m : a.Layers.GetValueOrDefault("vocals")) is { Count: > 0 } line)
        {
            var lt = line.Select(o => o.T).Order().ToArray();
            onMelody = times.Count(t =>
            {
                int i = Array.BinarySearch(lt, t);
                if (i < 0) i = ~i;
                return (i < lt.Length && lt[i] - t < 0.04) || (i > 0 && t - lt[i - 1] < 0.04);
            }) / (double)times.Length;
        }
        var bars = new List<DensityBar>();
        int phase = a.DownbeatPhase;
        double first = a.SecondsToBeat(times[0]);
        double b = Math.Floor((first - phase) / 4) * 4 + phase;
        int idx = 0;
        for (; ; b += 4)
        {
            double t0 = a.BeatToSeconds(b), t1 = a.BeatToSeconds(b + 4);
            if (t0 > times[^1]) break;
            int n = 0;
            while (idx < times.Length && times[idx] < t1) { if (times[idx] >= t0) n++; idx++; }
            double mid = (t0 + t1) / 2;
            bars.Add(new DensityBar(t0, t1, a.EnergyAt(mid), a.SectionAt(mid).Energy, n));
        }
        var layers = new Dictionary<string, LayerMatch>();
        foreach (var (name, onsets) in a.Layers)
        {
            var lt = onsets.Select(o => o.T).Where(t => t >= times[0] - 0.05 && t <= times[^1] + 0.05).Order().ToArray();
            if (lt.Length == 0) continue;
            int hit = lt.Count(t => Near(times, t)), got = times.Count(t => Near(lt, t));
            layers[name] = new LayerMatch(hit / (double)lt.Length, got / (double)times.Length, lt.Length, times.Length);
        }
        if (bars.Count < 4) return new DensityReport(0, 0, 0, bars, onMelody) { Layers = layers };
        double median = bars.Select(x => x.Nps).Order().ElementAt(bars.Count / 2);
        var byEnergy = bars.OrderBy(x => 0.5 * x.LocalEnergy + 0.5 * x.SectionEnergy).ToList();
        int q = Math.Max(1, bars.Count / 4);
        double quiet = byEnergy.Take(q).Average(x => x.Nps), loud = byEnergy.TakeLast(q).Average(x => x.Nps);
        return new DensityReport(
            bars.Count(x => x.Moments <= 1) / (double)bars.Count,
            bars.Count(x => x.Nps < 0.25 * median) / (double)bars.Count,
            loud > 0 ? quiet / loud : 0,
            bars, onMelody) { Layers = layers };
    }

    static bool Near(double[] sorted, double t)
    {
        int i = Array.BinarySearch(sorted, t);
        if (i < 0) i = ~i;
        return (i < sorted.Length && sorted[i] - t < 0.04) || (i > 0 && t - sorted[i - 1] < 0.04);
    }
}
