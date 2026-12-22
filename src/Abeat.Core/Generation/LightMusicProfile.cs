using System.Text.Json;

namespace Abeat.Core.Generation;

/// <summary>Where a moment sits in the song for the lights: a section's energy relative to the loudest one
/// (quiet &lt; 0.6, mid, loud &gt;= 0.85), a build-up, or the bar after a drop.</summary>
public enum LightClass { Quiet, Mid, Loud, Build, Drop }

/// <summary>How the human lightshows of one environment behave in one <see cref="LightClass"/>, learned by
/// <c>scripts/light_music_survey.py</c> (medians over maps): colour events per beat, the share of time a light
/// is lit, the share of lights switched on in white, the share of beats with a light switched &gt;= 4 times,
/// changes between the two colours per light and bar, basic moves (ring spins / zooms, set pieces) per beat,
/// the median beats between a moving group's keyframes, the share of notes that get a light, and how lights
/// are switched (shares of off / on / flash / fade / transition events), and how far moving groups go from their
/// usual pose (mean distance from the median keyframe as a share of the 90th-percentile distance: rotations, rails).</summary>
public sealed record LightClassStats(double ColorRate, double Lit, double White, double Strobe, double ColorChanges,
    double MoveRate, double? RotationGap, double? TranslationGap, double NoteLit,
    double Off, double On, double Flash, double Fade, double Transition, double? RotationReach = null, double? TranslationReach = null)
{
    /// <summary>Used when nothing was learned: the old behaviour (hits flash, no white, no strobes).</summary>
    public static readonly LightClassStats Neutral = new(0, 0.5, 0, 0, 0.5, 0.3, null, null, 1, 0, 0.5, 0.5, 0, 0);

    /// <summary>Hits go out after their flash (fade, or on + off) rather than staying lit (flash).</summary>
    public bool HitsFade => Fade + Off > Flash;
}

/// <summary>The learned <see cref="LightClassStats"/> per class of one environment (or of its lighting system's
/// environments when it has under three human maps), plus the share of drops with a white flash.</summary>
public sealed record LightMusicProfile(int Maps, double DropWhite, IReadOnlyDictionary<LightClass, LightClassStats> Classes)
{
    public static readonly LightMusicProfile Neutral = new(0, 1, new Dictionary<LightClass, LightClassStats>());

    public LightClassStats this[LightClass c] =>
        Classes.TryGetValue(c, out var s) ? s : Classes.GetValueOrDefault(LightClass.Loud) ?? LightClassStats.Neutral;

    /// <summary>The class of a section by its energy relative to the loudest section.</summary>
    public static LightClass ClassOf(double rel) => rel >= 0.85 ? LightClass.Loud : rel >= 0.6 ? LightClass.Mid : LightClass.Quiet;

    /// <summary>White counts as a colour of its own in this environment's lightshows.</summary>
    public bool UsesWhite(LightClass c) => this[c].White >= 0.1;

    static readonly Lazy<Dictionary<string, LightMusicProfile>> Prior = new(Load);

    /// <summary>The profile of an environment id, falling back to its lighting system's median.</summary>
    public static LightMusicProfile For(string id, LightingSystem system) =>
        Prior.Value.GetValueOrDefault(id) ?? Prior.Value.GetValueOrDefault(system == LightingSystem.Groups ? "_groups" : "_classic") ?? Neutral;

    static Dictionary<string, LightMusicProfile> Load()
    {
        using var s = typeof(LightMusicProfile).Assembly.GetManifestResourceStream("Abeat.Core.light-music-prior.json");
        if (s == null) return [];
        var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(s) ?? [];
        var names = new Dictionary<string, LightClass>
        {
            ["quiet"] = LightClass.Quiet, ["mid"] = LightClass.Mid, ["loud"] = LightClass.Loud, ["build"] = LightClass.Build, ["drop"] = LightClass.Drop,
        };
        double D(JsonElement e, string k, double dflt = 0) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : dflt;
        double? N(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        var outp = new Dictionary<string, LightMusicProfile>();
        foreach (var (id, e) in raw)
        {
            var classes = new Dictionary<LightClass, LightClassStats>();
            foreach (var (name, c) in names)
                if (e.TryGetProperty(name, out var x))
                    classes[c] = new LightClassStats(D(x, "colorRate"), D(x, "lit", 0.5), D(x, "white"), D(x, "strobe"), D(x, "colorChanges", 0.5),
                        D(x, "moveRate"), N(x, "rotationGap"), N(x, "translationGap"), D(x, "noteLit", 1),
                        D(x, "off"), D(x, "on"), D(x, "flash"), D(x, "fade"), D(x, "transition"), N(x, "rotationReach"), N(x, "translationReach"));
            outp[id] = new LightMusicProfile((int)D(e, "maps"), D(e, "dropWhite"), classes);
        }
        return outp;
    }
}
