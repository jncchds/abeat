using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Abeat.Core.Analysis;
using Abeat.Core.Formats;
using Abeat.Core.Generation;
using Abeat.Core.Model;
using Abeat.Core.Packaging;

namespace Abeat.Web;

/// <summary>One saved generation of a song: data/songs/{id}/generations/{genId}/ holds generation.json,
/// settings.json and the map folder without its audio (<see cref="Generations.AudioPath"/>).</summary>
public sealed record GenerationMeta
{
    public required string Id { get; init; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    /// <summary>Made by auto-regenerate: the next auto-regenerate replaces it instead of appending.</summary>
    public bool Draft { get; init; }
    public string AppVersion { get; init; } = "";
    /// <summary>Grid the map was written on; older generations are re-timed if the song was re-analyzed.</summary>
    public double Bpm { get; init; }
    public double PadSec { get; init; }
    public List<string> Difficulties { get; init; } = [];
    /// <summary>Environment the map was made for (what "Auto" resolved to).</summary>
    public string? Environment { get; init; }
}

/// <summary>Generation history of a song. The newest generation is what "the map" (download, ArcViewer)
/// means when no generation is named. The song audio is stored once per song: a version's map folder holds
/// its .dat files and cover, and zips are put together on download with the song's song.egg (or, for
/// versions made before a re-analysis changed the padding, the earlier song.egg kept in songs/{id}/audio/).</summary>
public static class Generations
{
    public static readonly string AppVersion =
        typeof(MapGenerator).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";
    static readonly JsonSerializerOptions Json = GeneratorSettings.JsonOptions;

    static string Root(SongStore store, string id) => Path.Combine(store.Dir(id), "generations");
    public static string Dir(SongStore store, string id, string gen) => Path.Combine(Root(store, id), gen);
    public static string MapDir(SongStore store, string id, string gen) => Path.Combine(Dir(store, id, gen), "map");

    static bool ValidId(string gen) => gen.Length > 0 && gen.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>Newest first. Moves a pre-history single map (songs/{id}/map) into the history once.</summary>
    public static List<GenerationMeta> List(SongStore store, string id)
    {
        MigrateLegacy(store, id);
        var root = Root(store, id);
        if (!Directory.Exists(root)) return [];
        var list = new List<GenerationMeta>();
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var f = Path.Combine(dir, "generation.json");
            if (!File.Exists(f)) continue;
            try { list.Add(JsonSerializer.Deserialize<GenerationMeta>(File.ReadAllText(f), Json)!); }
            catch { /* skip broken entries */ }
        }
        return [.. list.OrderByDescending(g => g.CreatedUtc)];
    }

    public static GenerationMeta? Get(SongStore store, string id, string gen) =>
        ValidId(gen) ? List(store, id).FirstOrDefault(g => g.Id == gen) : null;

    /// <summary>ABEAT_MARK_AI=true: the level author of new generations ends in " (AI)". Beat Saber maps have
    /// no AI flag of their own; BeatSaver asks on upload and shows the author name everywhere.</summary>
    static readonly bool MarkAi = Environment.GetEnvironmentVariable("ABEAT_MARK_AI") is { } v && (v == "1" || bool.TryParse(v, out var b) && b);
    const string AiSuffix = " (AI)";

    public static GenerationMeta? Latest(SongStore store, string id) => List(store, id).FirstOrDefault();

    /// <summary>Saves a generation. A draft replaces the newest generation if that one is a draft too,
    /// so auto-regenerate while tweaking settings does not flood the history.</summary>
    public static GenerationMeta Save(SongStore store, string id, SongAnalysis a, GeneratorSettings s, GenerationResult r, bool draft)
    {
        if (draft && Latest(store, id) is { Draft: true } old) Delete(store, id, old.Id);
        var now = DateTime.UtcNow;
        var meta = new GenerationMeta
        {
            Id = $"{now:yyyyMMdd-HHmmss-fff}",
            CreatedUtc = now,
            Draft = draft,
            AppVersion = AppVersion,
            Bpm = a.Tempo.Bpm,
            PadSec = a.Audio.PadSec,
            Difficulties = [.. r.Difficulties.Select(d => d.Map.Difficulty.ToString())],
            Environment = r.Map.Environment,
        };
        var dir = Dir(store, id, meta.Id);
        Directory.CreateDirectory(dir);
        if (MarkAi && !r.Map.LevelAuthor.EndsWith(AiSuffix)) r.Map.LevelAuthor += AiSuffix;
        MapPackager.Write(r.Map, a, MapDir(store, id, meta.Id), zip: false, audio: false);
        s.Save(Path.Combine(dir, "settings.json"));
        File.WriteAllText(Path.Combine(dir, "generation.json"), JsonSerializer.Serialize(meta, Json));
        return meta;
    }

    public static bool Delete(SongStore store, string id, string gen)
    {
        if (!ValidId(gen)) return false;
        var dir = Dir(store, id, gen);
        if (!Directory.Exists(dir)) return false;
        Directory.Delete(dir, recursive: true);
        PruneAudio(store, id);
        return true;
    }

    public static GeneratorSettings? Settings(SongStore store, string id, string gen)
    {
        var f = Path.Combine(Dir(store, id, gen), "settings.json");
        return ValidId(gen) && File.Exists(f) ? GeneratorSettings.Load(f) : null;
    }

    /// <summary>The version as a Beat Saber map zip, built from its map folder and audio; null when either is missing.</summary>
    public static byte[]? Zip(SongStore store, string id, string gen) =>
        Get(store, id, gen) is { } g && Files(store, id, g) is { } files ? MapPackager.Zip(files) : null;

    /// <summary>The files of the version's map folder as the game expects them: (name in the map, file on disk),
    /// the audio included. Null when the map or its audio is missing.</summary>
    public static List<(string Name, string Path)>? Files(SongStore store, string id, GenerationMeta g)
    {
        var dir = MapDir(store, id, g.Id);
        var info = Path.Combine(dir, "Info.dat");
        if (!File.Exists(info) || AudioPath(store, id, g) is not { } audio) return null;
        string song = SongFileName(info);
        var files = Directory.EnumerateFiles(dir).Select(f => (Name: Path.GetFileName(f), Path: f))
            .Where(f => !f.Name.Equals(song, StringComparison.OrdinalIgnoreCase)).ToList();
        files.Add((song, audio));
        return files;
    }

    /// <summary>The audio the version was timed on: the song's current song.egg while the analysis padding
    /// is the one the version was written with, else the earlier song.egg kept for it.</summary>
    public static string? AudioPath(SongStore store, string id, GenerationMeta g)
    {
        var own = Path.Combine(MapDir(store, id, g.Id), SongFileName(Path.Combine(MapDir(store, id, g.Id), "Info.dat")));
        if (File.Exists(own)) return own; // not compacted yet
        var current = Path.Combine(store.WorkDir(id), "song.egg");
        if (CurrentPad(store, id) is { } pad && SamePad(pad, g.PadSec) && File.Exists(current)) return current;
        var kept = KeptAudio(store, id, g.PadSec);
        return File.Exists(kept) ? kept : null;
    }

    static bool SamePad(double a, double b) => Math.Abs(a - b) < 1e-6;
    static string KeptAudioDir(SongStore store, string id) => Path.Combine(store.Dir(id), "audio");
    static string KeptAudio(SongStore store, string id, double pad) =>
        Path.Combine(KeptAudioDir(store, id), $"pad-{pad.ToString("0.0000", CultureInfo.InvariantCulture)}.egg");

    static string SongFileName(string infoFile)
    {
        try
        {
            if (File.Exists(infoFile) && (string?)JsonNode.Parse(File.ReadAllText(infoFile))?["_songFilename"] is { Length: > 0 } name)
                return Path.GetFileName(name);
        }
        catch (JsonException) { }
        return "song.egg";
    }

    /// <summary>audio.padSec of the song's current analysis, read without loading the whole analysis.</summary>
    static double? CurrentPad(SongStore store, string id) => Pad(store.WorkDir(id));

    static double? Pad(string workDir)
    {
        var f = Path.Combine(workDir, "analysis.json");
        if (!File.Exists(f)) return null;
        try
        {
            using var stream = File.OpenRead(f);
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.TryGetProperty("audio", out var audio) && audio.TryGetProperty("padSec", out var pad) ? pad.GetDouble() : 0;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Called before a re-analysis in <paramref name="newWork"/> replaces <paramref name="oldWork"/>: when the
    /// padding changes, the old song.egg is kept (moved, once) for the versions written on it.</summary>
    public static void KeepAudioForVersions(SongStore store, string id, string oldWork, string newWork)
    {
        if (Pad(oldWork) is not { } oldPad || Pad(newWork) is not { } newPad || SamePad(oldPad, newPad)) return;
        var egg = Path.Combine(oldWork, "song.egg");
        var kept = KeptAudio(store, id, oldPad);
        if (!File.Exists(egg) || File.Exists(kept) || !List(store, id).Any(g => SamePad(g.PadSec, oldPad))) return;
        Directory.CreateDirectory(KeptAudioDir(store, id));
        File.Move(egg, kept);
    }

    /// <summary>Deletes kept earlier song.eggs that no version needs any more (none written on that padding, or
    /// it is the current analysis's padding again).</summary>
    public static long PruneAudio(SongStore store, string id)
    {
        var dir = KeptAudioDir(store, id);
        if (!Directory.Exists(dir)) return 0;
        var pad = CurrentPad(store, id);
        var needed = List(store, id).Select(g => g.PadSec).Where(p => pad is not { } c || !SamePad(c, p))
            .Select(p => Path.GetFileName(KeptAudio(store, id, p))).ToHashSet();
        long freed = 0;
        foreach (var f in Directory.EnumerateFiles(dir).Where(f => !needed.Contains(Path.GetFileName(f))))
        {
            freed += new FileInfo(f).Length;
            File.Delete(f);
        }
        if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        return freed;
    }

    /// <summary>Removes the copies older versions of the app stored: each version's map.zip and the song.egg in its
    /// map folder (the one copy needed for versions on an earlier padding is kept in songs/{id}/audio/), and the
    /// cached reference.zip of the human map. Returns the bytes freed; songs without an analysis are left alone.</summary>
    public static long Compact(SongStore store, string id)
    {
        long freed = 0;
        void Remove(string f)
        {
            if (!File.Exists(f)) return;
            freed += new FileInfo(f).Length;
            File.Delete(f);
        }
        Remove(Path.Combine(store.Dir(id), "reference.zip"));
        if (!Directory.Exists(Root(store, id)) || CurrentPad(store, id) is not { } pad) return freed;
        foreach (var g in List(store, id))
        {
            var map = MapDir(store, id, g.Id);
            Remove(map + ".zip");
            var egg = Path.Combine(map, SongFileName(Path.Combine(map, "Info.dat")));
            if (!File.Exists(egg)) continue;
            var kept = KeptAudio(store, id, g.PadSec);
            if (SamePad(pad, g.PadSec) || File.Exists(kept)) Remove(egg);
            else
            {
                Directory.CreateDirectory(KeptAudioDir(store, id));
                File.Move(egg, kept);
            }
        }
        return freed + PruneAudio(store, id);
    }

    /// <summary>The generation's difficulties on the song's current beat grid.</summary>
    public static List<DifficultyMap> Read(SongStore store, string id, GenerationMeta g, SongAnalysis a)
    {
        var set = MapReader.Read(MapDir(store, id, g.Id));
        return [.. set.Difficulties.Where(d => d.Notes.Count > 0).Select(d => OnGrid(d, set.Tempo, g.PadSec, a))];
    }

    /// <summary>Re-times a map written with <paramref name="tempo"/> and <paramref name="padSec"/> of padding
    /// in front of the original audio (0 for human maps) onto the analysis grid.</summary>
    public static DifficultyMap OnGrid(DifficultyMap m, TempoMap tempo, double padSec, SongAnalysis a)
    {
        if (tempo.SameAs(a.TempoMap) && Math.Abs(padSec - a.Audio.PadSec) < 1e-6) return m;
        double B(double beat) => a.SecondsToBeat(tempo.BeatToSeconds(beat) - padSec + a.Audio.PadSec);
        return new DifficultyMap
        {
            Difficulty = m.Difficulty,
            NoteJumpSpeed = m.NoteJumpSpeed,
            NoteJumpOffset = m.NoteJumpOffset,
            Notes = [.. m.Notes.Select(n => n with { Beat = B(n.Beat) })],
            Bombs = [.. m.Bombs.Select(n => n with { Beat = B(n.Beat) })],
            Arcs = [.. m.Arcs.Select(x => x with { Beat = B(x.Beat), TailBeat = B(x.TailBeat) })],
            Chains = [.. m.Chains.Select(x => x with { Beat = B(x.Beat), TailBeat = B(x.TailBeat) })],
            Obstacles = [.. m.Obstacles.Select(o => o with { Beat = B(o.Beat), Duration = B(o.Beat + o.Duration) - B(o.Beat) })],
            Lights = [.. m.Lights.Select(l => l with { Beat = B(l.Beat) })],
        };
    }

    static void MigrateLegacy(SongStore store, string id)
    {
        var legacy = Path.Combine(store.Dir(id), "map");
        if (!File.Exists(Path.Combine(legacy, "Info.dat")) || store.Analysis(id) is not { } a) return;
        var created = File.GetLastWriteTimeUtc(Path.Combine(legacy, "Info.dat"));
        var set = MapReader.Read(legacy);
        var meta = new GenerationMeta
        {
            Id = $"{created:yyyyMMdd-HHmmss-fff}",
            CreatedUtc = created,
            AppVersion = "older",
            Bpm = set.Bpm,
            PadSec = a.Audio.PadSec, // written with the analysis of that time; assume it is unchanged
            Difficulties = [.. set.Difficulties.Where(d => d.Notes.Count > 0).Select(d => d.Difficulty.ToString())],
        };
        var dir = Dir(store, id, meta.Id);
        Directory.CreateDirectory(dir);
        Directory.Move(legacy, Path.Combine(dir, "map"));
        if (File.Exists(legacy + ".zip")) File.Delete(legacy + ".zip");
        store.Settings(id).Save(Path.Combine(dir, "settings.json"));
        File.WriteAllText(Path.Combine(dir, "generation.json"), JsonSerializer.Serialize(meta, Json));
        // its song.egg matches the current analysis (assumed above), which already holds the audio
        var egg = Path.Combine(dir, "map", SongFileName(Path.Combine(dir, "map", "Info.dat")));
        if (File.Exists(egg) && File.Exists(Path.Combine(store.WorkDir(id), "song.egg"))) File.Delete(egg);
    }
}
