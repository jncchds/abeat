using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Abeat.Core.Analysis;
using Abeat.Core.Evaluation;
using Abeat.Core.Generation;
using Abeat.Core.Model;
using Abeat.Core.Packaging;

namespace Abeat.Web;

public static class MapEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/defaults", () => new
        {
            settings = new GeneratorSettings(),
            profiles = Enum.GetValues<DifficultyName>().ToDictionary(d => d.ToString(), DifficultyProfile.Default),
            environments = EnvironmentCatalog.All.Select(e => new { e.Id, e.Name, system = e.System.ToString() }),
        });

        // the style prior's vocabularies (figures, moves, stacks, double shapes) for the Vocabulary page
        api.MapGet("/vocabulary", () =>
            typeof(StylePrior).Assembly.GetManifestResourceStream("Abeat.Core.style-prior.json") is { } s
                ? Results.Stream(s, "application/json") : Results.NotFound());

        api.MapGet("/songs", (SongStore store) => store.All.Select(m => m with { LastGeneratedUtc = Generations.Latest(store, m.Id)?.CreatedUtc }));

        api.MapPost("/songs", async (HttpRequest req, SongStore store, AnalysisQueue queue) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest("multipart form expected");
            var form = await req.ReadFormAsync();
            var file = form.Files.FirstOrDefault();
            if (file == null || file.Length == 0) return Results.BadRequest("no file");
            var options = new AnalysisOptions(
                form["beats"].FirstOrDefault() ?? "auto",
                form["stems"].FirstOrDefault() == "true",
                VocalOnsets: VocalOption(form["vocals"].FirstOrDefault()));
            if (Path.GetExtension(file.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string zip = store.IncomingPath("map.zip");
                try
                {
                    await using (var f = File.Create(zip)) await file.CopyToAsync(f);
                    // BeatSaver names downloads "1a2b3 (Song - Mapper).zip"; fetch-maps names them "1a2b3.zip"
                    var key = System.Text.RegularExpressions.Regex.Match(Path.GetFileNameWithoutExtension(file.FileName), @"^([0-9a-f]{1,8})(\s*\(.*\))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    return ImportMap(store, queue, zip, options, key.Success ? $"https://beatsaver.com/maps/{key.Groups[1].Value.ToLowerInvariant()}" : null);
                }
                finally { File.Delete(zip); }
            }
            await using var s = file.OpenReadStream();
            var meta = await store.AddAsync(file.FileName, s, options);
            queue.Enqueue(meta.Id);
            return Results.Ok(meta);
        }).DisableAntiforgery();

        api.MapPost("/songs/url", async (UrlRequest req, SongStore store, AnalysisQueue queue, CancellationToken ct) =>
        {
            if (BeatSaverClient.ParseKey(req.Url ?? "") is { } key)
            {
                var options = new AnalysisOptions(req.Beats ?? "auto", req.Stems, VocalOnsets: VocalOption(req.Vocals));
                using var bs = new BeatSaverClient();
                string zip = store.IncomingPath($"{key}.zip");
                try
                {
                    if (await bs.ByKeyAsync(key, ct) is not { } map) return Results.NotFound($"BeatSaver has no map {key}");
                    await bs.DownloadAsync(map, zip, ct);
                    return ImportMap(store, queue, zip, options, $"https://beatsaver.com/maps/{key}");
                }
                catch (HttpRequestException e) { return Results.Problem($"BeatSaver: {e.Message}", statusCode: 502); }
                finally { File.Delete(zip); }
            }
            if (!Uri.TryCreate(req.Url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                return Results.BadRequest("expected an http(s) link (YouTube, YouTube Music) or a BeatSaver map link or key");
            var meta = store.AddUrl(uri.ToString(), new AnalysisOptions(req.Beats ?? "auto", req.Stems, VocalOnsets: VocalOption(req.Vocals)));
            queue.Enqueue(meta.Id);
            return Results.Ok(meta);
        });

        // bulk import of local analyses / human maps; only from this machine (it reads server paths)
        api.MapPost("/admin/import", async (ImportRequest req, HttpContext ctx, SongStore store, AnalysisQueue queue) =>
        {
            if (ctx.Connection.RemoteIpAddress is not { } ip || !System.Net.IPAddress.IsLoopback(ip)) return Results.Forbid();
            var meta = store.Import(req.Path);
            if (meta.Status == SongStatus.Queued) queue.Enqueue(meta.Id);
            else if (queue.AutoGenerate)
            {
                var a = store.Analysis(meta.Id)!;
                var settings = store.Settings(meta.Id);
                var result = await Task.Run(() => MapGenerator.Generate(a, settings));
                Generations.Save(store, meta.Id, a, settings, result, draft: false);
            }
            return Results.Ok(meta);
        });

        api.MapGet("/songs/{id}", (string id, SongStore store) =>
            store.Get(id) is { } m ? Results.Ok(new { meta = m, log = store.Log(id).Snapshot(), customCover = store.CustomCover(id) != null }) : Results.NotFound());

        api.MapDelete("/songs/{id}", (string id, SongStore store) =>
        {
            store.Delete(id);
            return Results.NoContent();
        });

        api.MapPost("/songs/{id}/cancel", (string id, SongStore store, AnalysisQueue queue) =>
            store.Get(id) is null ? Results.NotFound() : queue.Cancel(id) ? Results.Ok(store.Get(id)) : Results.Conflict("nothing running"));

        api.MapPost("/songs/{id}/reanalyze", (string id, AnalysisOptions options, SongStore store, AnalysisQueue queue) =>
        {
            if (store.Get(id) is not { } m) return Results.NotFound();
            return Reanalyze(store, queue, m, options) ? Results.Ok(m) : Results.Conflict("already queued or running");
        });

        api.MapGet("/songs/{id}/lyrics", (string id, SongStore store) =>
            store.Get(id) is null ? Results.NotFound()
            : Results.Ok(new { text = store.LyricsFile(id) is { } f ? File.ReadAllText(f) : "" }));

        api.MapPut("/songs/{id}/lyrics", (string id, LyricsRequest req, SongStore store) =>
        {
            if (store.Get(id) is null) return Results.NotFound();
            File.WriteAllText(store.LyricsPath(id), req.Text ?? "");
            return Results.NoContent();
        });

        api.MapGet("/songs/{id}/taps", (string id, SongStore store) =>
            store.Get(id) is null ? Results.NotFound()
            : File.Exists(store.TapsPath(id)) ? Results.Text(File.ReadAllText(store.TapsPath(id)), "application/json")
            : Results.Ok(new TapsRequest([])));

        api.MapPut("/songs/{id}/taps", (string id, TapsRequest req, SongStore store) =>
        {
            if (store.Get(id) is null) return Results.NotFound();
            var runs = (req.Runs ?? []).Take(2)
                .Select(r => r with
                {
                    Taps = Clean(r.Taps),
                    Appended = r.Appended?.Select(b => b with { Taps = Clean(b.Taps) }).Where(b => b.Taps!.Length > 0).ToArray(),
                })
                .ToArray();
            File.WriteAllText(store.TapsPath(id), JsonSerializer.Serialize(new TapsRequest(runs), JsonSerializerOptions.Web));
            store.InvalidateAnalysis(id); // re-aligns the taps layer
            return Results.NoContent();
        });

        // The human map's notes of one difficulty become the tap runs (right hand, left hand), replacing any
        // recorded ones: the generator then remakes that map, or builds easier levels on its rhythm.
        api.MapPost("/songs/{id}/taps/from-human/{difficulty}", (string id, string difficulty, SongStore store) =>
        {
            if (store.Analysis(id) is not { } a || HumanDifficulties(store, id, a) is not { } human) return Results.NotFound();
            if (human.FirstOrDefault(d => d.Difficulty.ToString().Equals(difficulty, StringComparison.OrdinalIgnoreCase)) is not { } map)
                return Results.NotFound();
            double[] Times(Hand h) => [.. map.Notes.Where(n => n.Hand == h).Select(n => Math.Round(a.BeatToSeconds(n.Beat), 4)).Distinct().Order()];
            var now = DateTime.UtcNow;
            var req = new TapsRequest([new TapRun(now, Times(Hand.Right), a.Audio.PadSec, true), new TapRun(now, Times(Hand.Left), a.Audio.PadSec, true)]);
            File.WriteAllText(store.TapsPath(id), JsonSerializer.Serialize(req, JsonSerializerOptions.Web));
            store.InvalidateAnalysis(id);
            return Results.Ok(req);
        });

        api.MapGet("/songs/{id}/analysis", (string id, SongStore store) =>
            store.Analysis(id) is { } a ? Results.Ok(a) : Results.NotFound());

        api.MapGet("/songs/{id}/audio", (string id, SongStore store) =>
        {
            var a = store.Analysis(id);
            if (a == null) return Results.NotFound();
            return Results.File(Path.Combine(a.Directory, a.Audio.File), "audio/ogg", enableRangeProcessing: true);
        });

        api.MapGet("/songs/{id}/cover", (string id, SongStore store, HttpContext ctx) =>
        {
            var a = store.Analysis(id);
            if (a == null) return Results.NotFound();
            var path = Path.Combine(a.Directory, a.Cover);
            if (!File.Exists(path)) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-cache"; // revalidate: the cover can be replaced
            return Results.File(path, path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg",
                lastModified: File.GetLastWriteTimeUtc(path));
        });

        // Replace the cover with an uploaded JPEG or PNG (new versions use it; colours follow it).
        api.MapPost("/songs/{id}/cover", async (string id, HttpRequest req, SongStore store) =>
        {
            if (store.Get(id) == null) return Results.NotFound();
            if (!req.HasFormContentType) return Results.BadRequest("multipart form expected");
            var file = (await req.ReadFormAsync()).Files.FirstOrDefault();
            if (file == null || file.Length == 0) return Results.BadRequest("no file");
            if (file.Length > 10 << 20) return Results.BadRequest("the image is larger than 10 MB");
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var data = ms.ToArray();
            string? ext = data is [0x89, 0x50, 0x4E, 0x47, ..] ? ".png" : data is [0xFF, 0xD8, 0xFF, ..] ? ".jpg" : null;
            if (ext == null) return Results.BadRequest("Beat Saber covers must be JPEG or PNG");
            try { StbImageSharp.ImageInfo.FromStream(new MemoryStream(data)); }
            catch (Exception) { return Results.BadRequest("the image could not be read"); }
            store.SaveCustomCover(id, data, ext);
            return Results.NoContent();
        });

        api.MapDelete("/songs/{id}/cover", (string id, SongStore store) =>
        {
            if (store.Get(id) == null) return Results.NotFound();
            store.DeleteCustomCover(id);
            return Results.NoContent();
        });

        // debug: separated stems kept by the worker, and the raw analysis
        api.MapGet("/songs/{id}/stems", (string id, SongStore store) =>
        {
            var dir = Path.Combine(store.WorkDir(id), "stems");
            return Directory.Exists(dir)
                ? Results.Ok(Directory.EnumerateFiles(dir, "*.flac").Select(f => new { name = Path.GetFileNameWithoutExtension(f), file = Path.GetFileName(f), bytes = new FileInfo(f).Length }).OrderBy(x => x.name))
                : Results.Ok(Array.Empty<object>());
        });

        api.MapGet("/songs/{id}/stems/{file}", (string id, string file, SongStore store) =>
        {
            if (file != Path.GetFileName(file)) return Results.BadRequest();
            var path = Path.Combine(store.WorkDir(id), "stems", file);
            if (!File.Exists(path) || store.Get(id) is not { } m) return Results.NotFound();
            string name = $"{(string.IsNullOrWhiteSpace(m.Artist) ? "" : m.Artist + " - ")}{m.Title} [{Path.GetFileNameWithoutExtension(file)}]{Path.GetExtension(file)}";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return Results.File(path, "audio/flac", name, enableRangeProcessing: true);
        });

        api.MapGet("/songs/{id}/analysis.json", (string id, SongStore store) =>
        {
            var path = Path.Combine(store.WorkDir(id), "analysis.json");
            return File.Exists(path) ? Results.File(path, "application/json", $"{id}-analysis.json") : Results.NotFound();
        });

        // How well each environment suits the song (best first) and what "Auto" picks with this seed.
        api.MapGet("/songs/{id}/environments", (string id, int? seed, SongStore store) =>
        {
            var a = store.Analysis(id);
            if (a == null) return Results.NotFound();
            var c = SongShape.Character(a);
            var ranked = SongShape.RankEnvironments(c, seed ?? 1).Take(8).Select(x => new { x.Env.Id, x.Env.Name, score = Math.Round(x.Score, 3) }).ToList();
            return Results.Ok(new
            {
                character = new { drive = Math.Round(c.Drive, 2), intensity = Math.Round(c.Intensity, 2), darkness = Math.Round(c.Darkness, 2), bpm = Math.Round(c.Bpm, 1) },
                auto = ranked[0].Id,
                ranked,
            });
        });

        // The colour scheme taken from the song's cover (null when the cover has almost no colour) and the
        // game's default colours, the bases hand-set colours apply over.
        api.MapGet("/songs/{id}/colors", (string id, SongStore store) =>
        {
            var a = store.Analysis(id);
            if (a == null) return Results.NotFound();
            static Dictionary<string, string> Hex(ColorScheme c) => CoverPalette.Slots.Zip(new[]
                { c.SaberLeft, c.SaberRight, c.EnvLeft, c.EnvRight, c.EnvLeftBoost, c.EnvRightBoost, c.Obstacles, c.EnvWhite }).ToDictionary(x => x.First, x => x.Second.Hex);
            var cover = CoverPalette.FromFile(Path.Combine(a.Directory, a.Cover));
            return Results.Ok(new { cover = cover == null ? null : Hex(cover), game = Hex(CoverPalette.GameDefault) });
        });

        api.MapGet("/songs/{id}/settings", (string id, SongStore store) =>
            store.Get(id) is null ? Results.NotFound() : Results.Ok(store.Settings(id)));

        // Speed and density limits that let Expert+ use every tap (the others scaled alike); nothing is saved,
        // the UI puts them into the settings. 404 without taps.
        api.MapPost("/songs/{id}/fit-taps", (string id, GeneratorSettings settings, SongStore store) =>
            store.Analysis(id) is { } a && TapFit.Fit(a, settings) is { } fit ? Results.Ok(fit) : Results.NotFound());

        // Generate with the given settings and save them as the song's settings. Appends a new version;
        // draft=true (auto-regenerate) replaces the newest version if it is a draft too.
        api.MapPost("/songs/{id}/generate", async (string id, GeneratorSettings settings, bool? draft, SongStore store) =>
        {
            var a = store.Analysis(id);
            if (a == null) return Results.NotFound();
            var result = await Task.Run(() => MapGenerator.Generate(a, settings));
            store.SaveSettings(id, settings);
            var gen = Generations.Save(store, id, a, settings, result, draft ?? false);
            return Results.Ok(new
            {
                version = VersionDto(store, id, a, gen, HumanDifficulties(store, id, a)),
                difficulties = result.Difficulties.Select(d => DifficultyDto(a, d.Map, d.Report, d.Events)),
            });
        });

        // Versions: every saved generation (newest first) plus "human" for an imported reference map.
        api.MapGet("/songs/{id}/versions", (string id, SongStore store) =>
        {
            var a = store.Analysis(id);
            if (a == null) return Results.NotFound();
            var human = HumanDifficulties(store, id, a);
            var list = new List<object>();
            if (human != null && store.Get(id) is { } m)
                list.Add(new { id = HumanId, kind = "human", label = $"Human · {HumanMapper(store, id) ?? m.ReferenceMapper}", difficulties = human.Select(d => d.Difficulty.ToString()),
                    zip = File.Exists(store.SourcePath(m)) });
            list.AddRange(Generations.List(store, id).Select(g => VersionDto(store, id, a, g, human)));
            return Results.Ok(list);
        });

        api.MapGet("/songs/{id}/versions/{version}", (string id, string version, SongStore store) =>
        {
            var a = store.Analysis(id);
            if (a == null || ReadVersion(store, id, version, a) is not { } maps) return Results.NotFound();
            return Results.Ok(new { difficulties = maps.Select(d => DifficultyDto(a, d, FlowAnalyzer.Analyze(d, a.TempoMap), null)) });
        });

        api.MapDelete("/songs/{id}/versions/{version}", (string id, string version, SongStore store) =>
            Generations.Delete(store, id, version) ? Results.NoContent() : Results.NotFound());

        api.MapGet("/songs/{id}/versions/{version}/settings", (string id, string version, SongStore store) =>
            Generations.Settings(store, id, version) is { } s ? Results.Ok(s) : Results.NotFound());

        // Any two (version, difficulty) pairs; B is treated as the reference for precision/recall.
        api.MapGet("/songs/{id}/compare", (string id, string a, string ad, string b, string bd, SongStore store) =>
        {
            var an = store.Analysis(id);
            if (an == null) return Results.NotFound();
            var ma = ReadVersion(store, id, a, an)?.FirstOrDefault(d => d.Difficulty.ToString() == ad);
            var mb = ReadVersion(store, id, b, an)?.FirstOrDefault(d => d.Difficulty.ToString() == bd);
            if (ma == null || mb == null) return Results.NotFound();
            return Results.Ok(ComparisonDto(MapComparer.Compare(mb, an.TempoMap, ma, an.TempoMap, 0)));
        });

        // ArcViewer (a public https page) fetches the zip directly with ?noProxy=true. Browsers send a
        // private-network preflight before a public site may read from a LAN address.
        api.MapMethods("/songs/{id}/map.zip", ["OPTIONS"], (HttpContext ctx) =>
        {
            ctx.Response.Headers.AccessControlAllowOrigin = "*";
            ctx.Response.Headers.AccessControlAllowMethods = "GET, OPTIONS";
            ctx.Response.Headers.AccessControlAllowHeaders = "*";
            ctx.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
            return Results.NoContent();
        });

        api.MapGet("/songs/{id}/map.zip", (string id, string? version, SongStore store, HttpContext ctx) =>
        {
            var m = store.Get(id);
            if (m == null) return Results.NotFound();
            var zip = version == HumanId ? HumanZip(store, m)
                : (version ?? Generations.Latest(store, id)?.Id) is { } gen ? Generations.Zip(store, id, gen) : null;
            if (zip == null) return Results.NotFound();
            ctx.Response.Headers.AccessControlAllowOrigin = "*";
            ctx.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
            string name = string.IsNullOrWhiteSpace(m.Artist) ? m.Title : $"{m.Artist} - {m.Title}";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return Results.File(zip, "application/zip", $"{name}.zip");
        });
    }

    static IResult ImportMap(SongStore store, AnalysisQueue queue, string zip, AnalysisOptions options, string? referenceUrl)
    {
        try
        {
            var meta = store.ImportMapZip(zip, options, referenceUrl);
            queue.Enqueue(meta.Id);
            return Results.Ok(meta);
        }
        catch (InvalidDataException e) { return Results.BadRequest(e.Message); }
    }

    public sealed record UrlRequest(string? Url, string? Beats, bool Stems, string? Vocals);

    static string VocalOption(string? v) => v is "flux" or "lyrics" ? v : "notes";

    /// <summary>Queues a re-analysis of the song with these options; false while it is already queued or running.</summary>
    public static bool Reanalyze(SongStore store, AnalysisQueue queue, SongMeta m, AnalysisOptions options)
    {
        if (m.Status is SongStatus.Queued or SongStatus.Analyzing or SongStatus.Generating) return false;
        options = options with { VocalOnsets = VocalOption(options.VocalOnsets) };
        Generations.List(store, m.Id); // moves a legacy map into the history while its grid still matches
        m.Analysis = options;
        m.Status = SongStatus.Queued;
        store.Save(m);
        queue.Enqueue(m.Id);
        return true;
    }
    public sealed record ImportRequest(string Path);
    public sealed record LyricsRequest(string? Text);
    /// <summary>PadSec: song.egg padding when recorded; a re-analysis can change it, the UI shifts the taps.
    /// Exact: the taps are a map's note times (no latency or snapping when aligned); null for recorded runs.
    /// Appended: batches recorded later from the playhead, each aligned with its own latency.</summary>
    public sealed record TapRun(DateTime RecordedUtc, double[]? Taps, double? PadSec, bool? Exact = null, TapBatch[]? Appended = null);
    public sealed record TapBatch(DateTime RecordedUtc, double[]? Taps);
    public sealed record TapsRequest(TapRun[]? Runs);
    static double[] Clean(double[]? taps) => [.. (taps ?? []).Where(t => double.IsFinite(t) && t >= 0).Order()];

    const string HumanId = "human";

    /// <summary>The imported human map's playable difficulties on the analysis grid, or null.</summary>
    /// <summary>Mapper of the reference map, read from its Info.dat (the name stored at import came from
    /// an older reader, which labelled v4 maps "ABeat by CHDS").</summary>
    static string? HumanMapper(SongStore store, string id)
    {
        var dir = store.ReferenceDir(id);
        if (!Directory.Exists(dir)) return null;
        try { return Abeat.Core.Formats.MapReader.Read(dir).LevelAuthor is { Length: > 0 } a ? a : "unknown mapper"; }
        catch (Exception) { return null; }
    }

    static List<DifficultyMap>? HumanDifficulties(SongStore store, string id, SongAnalysis a)
    {
        var dir = store.ReferenceDir(id);
        if (!Directory.Exists(dir)) return null;
        var human = Abeat.Core.Formats.MapReader.Read(dir);
        return [.. human.Difficulties.Where(d => d.Notes.Count > 0).Select(d => Generations.OnGrid(d, human.Tempo, 0, a))];
    }

    /// <summary>The imported human map as a playable zip: its own .dat files with the original audio (as
    /// uploaded, without the analysis padding) and its cover; built once, null without the original audio.</summary>
    static string? HumanZip(SongStore store, SongMeta m)
    {
        string dir = store.ReferenceDir(m.Id), audio = store.SourcePath(m), zip = Path.Combine(store.Dir(m.Id), "reference.zip");
        if (File.Exists(zip)) return zip;
        var infoFile = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.dat")
            .FirstOrDefault(f => Path.GetFileName(f).Equals("Info.dat", StringComparison.OrdinalIgnoreCase)) : null;
        if (infoFile == null || !File.Exists(audio)) return null;
        var info = JsonNode.Parse(File.ReadAllText(infoFile));
        string songFile = (string?)info?["_songFilename"] ?? (string?)info?["audio"]?["songFilename"] ?? Path.GetFileName(audio);
        string? coverFile = (string?)info?["_coverImageFilename"] ?? (string?)info?["coverImageFilename"];
        string tmp = zip + ".tmp";
        using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.dat"))
                z.CreateEntryFromFile(f, Path.GetFileName(f));
            z.CreateEntryFromFile(audio, Path.GetFileName(songFile));
            // the map's own cover (kept since imports copy it), else the song's
            string? cover = string.IsNullOrEmpty(coverFile) ? null : Path.Combine(dir, Path.GetFileName(coverFile));
            if (cover != null && !File.Exists(cover))
                cover = store.Analysis(m.Id) is { } a && File.Exists(Path.Combine(a.Directory, a.Cover)) ? Path.Combine(a.Directory, a.Cover) : null;
            if (cover != null) z.CreateEntryFromFile(cover, Path.GetFileName(coverFile!));
        }
        File.Move(tmp, zip, overwrite: true);
        return zip;
    }

    static List<DifficultyMap>? ReadVersion(SongStore store, string id, string version, SongAnalysis a) =>
        version == HumanId ? HumanDifficulties(store, id, a)
        : Generations.Get(store, id, version) is { } g ? Generations.Read(store, id, g, a) : null;

    /// <summary>A generation for the versions list, with note-timing F1 against the human map per difficulty.</summary>
    static object VersionDto(SongStore store, string id, SongAnalysis a, GenerationMeta g, List<DifficultyMap>? human)
    {
        Dictionary<string, double>? vsHuman = null;
        if (human != null)
        {
            vsHuman = [];
            foreach (var d in Generations.Read(store, id, g, a))
                if (human.FirstOrDefault(h => h.Difficulty == d.Difficulty) is { } h)
                    vsHuman[d.Difficulty.ToString()] = Math.Round(MapComparer.Compare(h, a.TempoMap, d, a.TempoMap, 0).F1, 3);
        }
        return new { g.Id, kind = "abeat", g.CreatedUtc, g.Draft, g.AppVersion, g.Difficulties, vsHuman,
            environment = g.Environment is { } e ? EnvironmentCatalog.Find(e)?.Name ?? e : null };
    }

    static object ComparisonDto(Comparison c) => new
    {
        f1 = c.F1, c.Precision, c.Recall, c.OffsetMs, c.DirectionDistance, c.PositionDistance,
        aDoubles = c.GeneratedDoubles, bDoubles = c.HumanDoubles, aNps = c.GeneratedNps, bNps = c.HumanNps,
    };

    static object DifficultyDto(SongAnalysis a, DifficultyMap d, FlowReport report, IReadOnlyList<RhythmEvent>? events) => new
    {
        name = d.Difficulty.ToString(),
        njs = d.NoteJumpSpeed,
        offset = d.NoteJumpOffset,
        jumpDistance = Math.Round(MapGenerator.JumpDistance(a.Tempo.Bpm, d.NoteJumpSpeed, d.NoteJumpOffset), 2),
        notes = d.Notes.Select(n => new { b = n.Beat, x = n.X, y = n.Y, c = (int)n.Hand, d = (int)n.Direction, a = n.AngleOffset }),
        arcs = d.Arcs.Select(x => new { b = x.Beat, x = x.X, y = x.Y, c = (int)x.Hand, tb = x.TailBeat, tx = x.TailX, ty = x.TailY }),
        chains = d.Chains.Select(x => new { b = x.Beat, x = x.X, y = x.Y, c = (int)x.Hand, tb = x.TailBeat, tx = x.TailX, ty = x.TailY, sc = x.Segments }),
        bombs = d.Bombs.Select(n => new { b = n.Beat, x = n.X, y = n.Y }),
        walls = d.Obstacles.Select(o => new { b = o.Beat, d = o.Duration, x = o.X, y = o.Y, w = o.Width, h = o.Height }),
        events = events?.Select(e => new { b = e.Beat, s = Math.Round(e.Strength, 3), dbl = e.IsDouble, layer = e.Layer }),
        report = new
        {
            report.Notes, report.Nps, report.PeakNps, report.Resets, report.BombResets, report.VisionBlocks,
            report.Crossovers, report.HandClashes, report.WallClashes, report.BombHits, report.MeanCost, report.FlowScore, report.LeftShare, lights = d.Lights.Count,
            movement = new
            {
                strain = Math.Round(report.Movement.StrainP90, 2), rank = Math.Round(report.Movement.MovementRank, 1),
                playsLike = report.Movement.MovementDifficulty.ToString(), spikes = report.StrainSpikes,
                angle = Math.Round(report.Movement.AngleMean, 1), travel = Math.Round(report.Movement.TravelMean, 2),
                sharpTurns = Math.Round(report.Movement.SharpTurns, 3),
            },
            issues = report.Issues.Select(i => new { b = i.Beat, hand = (int)i.Hand, kind = i.Kind.ToString(), cost = Math.Round(i.Cost, 2) }),
        },
    };
}
