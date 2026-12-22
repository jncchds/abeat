using Abeat.Core.Analysis;
using Abeat.Core.Model;

namespace Abeat.Core.Generation;

/// <summary>v3 group lightshow for any group-lighting environment, laid out from how curated maps use its
/// light groups (<see cref="EnvironmentCatalog"/>). Neighbouring look-alike groups pair up as left/right units;
/// units get musical roles by prominence (kicks, ambient section wash, note flashes per hand, snares,
/// melody, downbeat chases, hats) and groups that turn or move get choreography that follows the song:
/// slow drifts in quiet parts, swings on downbeats in loud parts, lights folding together over a
/// build-up and bursting open on the drop, and a group tracing the melody's contour. Groups mappers switch
/// on far less often than the rest (Pyro's fire) go off on the big moments only, and the environment's
/// basic light types (Pyro's runway and projectors) wash along with the sections.</summary>
public static class GroupLightshow
{
    const int Red = 0, Blue = 1, White = 2;

    enum Role { Kick, Ambient, Notes, Snare, Melody, Chase, Hats }

    /// <summary>One or two groups (left, right) lit together.</summary>
    sealed record Unit(LightGroupInfo[] Groups)
    {
        public double Color => Groups.Max(g => g.Color);
        public int Lights => Groups.Max(g => g.Lights);
        public double? Rate => Groups.All(g => g.Rate > 0) ? Groups.Max(g => g.Rate!.Value) : null;
    }

    public static void Generate(SongAnalysis a, DifficultyMap map, IReadOnlyList<RhythmEvent> events, EnvironmentInfo env)
    {
        var lit = env.Groups.Where(g => g.Color >= 0.3).ToList();
        if (lit.Count == 0) lit = env.Groups.Where(g => g.Color > 0).ToList();
        if (lit.Count == 0) return;
        // groups switched on under a quarter as often as the typical lit group (Pyro's fire jets) are set
        // pieces, not lights: they take no role and go off on the big moments only
        var rates = lit.Where(g => g.Rate > 0).Select(g => g.Rate!.Value).Order().ToList();
        var accents = rates.Count >= 4 ? lit.Where(g => g.Rate < 0.25 * rates[rates.Count / 2]).ToList() : [];
        if (accents.Count < lit.Count) lit = lit.Except(accents).ToList();
        else accents = [];
        var units = Pair(lit).OrderByDescending(u => u.Color).ThenByDescending(u => u.Lights).ToList();
        var roles = AssignRoles(units);
        Unit? For(Role r) => roles.GetValueOrDefault(r);
        // more units than roles: the rest join the downbeat chases, each about as often as curated maps switch
        // it on (a power of two of bars from its rate against the typical lit group's: Rock Mixtape's eyes and
        // equalizer every fourth bar, taking turns; the same in build-up chase steps)
        var extras = units.Skip(Enum.GetValues<Role>().Length).Select((u, i) =>
        {
            int every = u.Rate > 0 && rates.Count > 0
                ? (int)Math.Pow(2, Math.Clamp(Math.Round(Math.Log2(rates[rates.Count / 2] / u.Rate.Value)), 0, 3)) : 1;
            return (Unit: u, Every: every, Phase: i % every);
        }).ToList();

        var lights = map.GroupLights;
        double maxEnergy = a.Sections.Count > 0 ? a.Sections.Max(s => s.Energy) : 1;
        double end = map.Notes.Count > 0 ? map.Notes.Max(n => n.Beat) + 2 : 0;
        var labelColor = new Dictionary<string, int>();
        var drums = (a.Layers.GetValueOrDefault("drums") ?? []).Where(o => o.K is { Length: > 0 } && o.S >= 0.3).ToList();
        var downbeats = a.Tempo.Downbeats.Select(a.SecondsToBeat).ToList();
        var dropTimes = SongShape.Drops(a);
        var drops = dropTimes.Select(t => Math.Round(a.SecondsToBeat(t))).ToList();
        var builds = SongShape.BuildUps(a, dropTimes);
        bool InBuild(double b) => builds.Any(x => b >= x.Start && b < x.Drop);
        var prof = env.Lighting;
        var cls = LightingGenerator.Classifier(a, dropTimes, maxEnergy);
        // human lightshows keep a light's colour for bars and vary it with white where the environment uses white
        // (Dragons 2, Weave: about a fifth of the lights switched on), rarely swapping the two colours
        int Accent(int color, double beat) => prof.UsesWhite(cls(beat)) ? White : color;

        void Light(Unit? u, double beat, Func<int, LightBox> box)
        {
            if (u == null || beat >= end) return;
            for (int k = 0; k < u.Groups.Length; k++) lights.Add(new LightGroupEvent(beat, u.Groups[k].Id, [box(k)]));
        }
        static LightBox Flash(int color, double brightness, double fade, double spread = 0, bool reverse = false, int sections = 1, int part = 0, int strobe = 0) =>
            new(sections, part, reverse, spread, 0, [new(0, color, brightness, Strobe: strobe), new(fade, color, 0, Transition: 1)]);

        foreach (var sec in a.Sections)
        {
            double b0 = Math.Round(a.SecondsToBeat(sec.Start)), b1 = a.SecondsToBeat(sec.End);
            if (b0 >= end) break;
            if (!labelColor.TryGetValue(sec.Label, out int color)) labelColor[sec.Label] = color = labelColor.Count % 2 == 0 ? Blue : Red;
            int other = color == Blue ? Red : Blue;
            double rel = maxEnergy > 0 ? sec.Energy / maxEnergy : 0.5;

            // ambient wash in the section colour: fades in, and breathes every two bars in quiet parts
            Light(For(Role.Ambient), b0, _ => new LightBox(1, 0, false, 0, 0.3, [new(0, color, 0.1), new(1, color, 0.25 + 0.5 * rel, Transition: 1)]));
            if (rel < 0.45)
                foreach (var db in downbeats.Where(b => b > b0 + 0.01 && b < b1 - 0.01).Where((_, i) => i % 2 == 1))
                    Light(For(Role.Ambient), db, _ => new LightBox(1, 0, false, 2, 0.4, [new(0, color, 0.15, Transition: 1), new(4, color, 0.4, Transition: 1)]));

            // downbeat chases running outwards, direction alternating per bar
            if (rel >= 0.4)
            {
                int bar = 0;
                foreach (var db in downbeats.Where(b => b >= b0 - 0.01 && b < b1 - 0.01 && !InBuild(b)))
                {
                    int cc = bar % 2 == 0 ? color : Accent(color, db);
                    Light(For(Role.Chase), db, _ => Flash(cc, 1, 1, spread: 1, reverse: bar++ % 2 == 1));
                    int n = downbeats.IndexOf(db);
                    foreach (var x in extras.Where(x => n % x.Every == x.Phase))
                        Light(x.Unit, db, side => Flash((n / x.Every + side) % 2 == 0 ? color : Accent(color, db), 1, 1, spread: 1, reverse: (n / x.Every + side) % 2 == 1));
                }
            }

            // the drummer: kicks pulse the kick unit, snares flash white, hats flicker a quarter of the lights
            if (drums.Count > 0)
            {
                double lastHat = double.NegativeInfinity;
                int hatPart = 0;
                foreach (var o in drums)
                {
                    double b = Math.Round(a.SecondsToBeat(o.T) * 48) / 48;
                    if (b < b0 || b >= b1) continue;
                    switch (o.K![0])
                    {
                        case 'k' when rel >= 0.3:
                            Light(For(Role.Kick), b, _ => Flash(color, 0.5 + 0.5 * o.S, 0.5));
                            break;
                        case 's':
                            Light(For(Role.Snare), b, _ => Flash(White, 0.6 + 0.4 * o.S, 0.4));
                            break;
                        case 'h' when rel >= 0.7 && b - lastHat >= 0.25:
                            lastHat = b;
                            int part = hatPart++ % 4;
                            Light(For(Role.Hats), b, side => Flash(Accent(other, b), 0.3 + 0.3 * o.S, 0.25, sections: 4, part: side == 0 ? part : 3 - part));
                            break;
                    }
                }
            }
            else if (rel >= 0.3)
            {
                // no drum stem: pulse the beats instead, accenting the downbeats
                foreach (var beat in SongShape.GridBeats(a).Where(b => b >= b0 && b < b1))
                {
                    bool down = downbeats.Any(d => Math.Abs(d - beat) < 0.05);
                    Light(For(Role.Kick), beat, _ => Flash(color, down ? 1 : 0.6, 0.5));
                }
            }
        }

        // build-ups: chases speed up (bar, half bar, beat, half beat) and brighten, the ambient wash
        // strobes faster towards the drop
        foreach (var bu in builds)
        {
            double len = bu.Drop - bu.Start;
            int i = 0;
            for (double b = bu.Start; b < bu.Drop - 0.01; i++)
            {
                double prog = (b - bu.Start) / len;
                double step = prog < 0.5 ? 2 : 1;
                if (len < 8) step /= 2;
                int sc = a.Sections.Count > 0 ? labelColor.GetValueOrDefault(a.SectionAt(a.BeatToSeconds(b)).Label, Blue) : Blue;
                int c = i % 2 == 0 ? sc : Accent(sc, b);
                Light(For(Role.Chase), b, side => Flash(c, 0.5 + 0.7 * prog, step, spread: step, reverse: (i + side) % 2 == 1));
                foreach (var x in extras.Where(x => i % x.Every == x.Phase))
                    Light(x.Unit, b, side => Flash(c, 0.5 + 0.7 * prog, step, spread: step, reverse: (i + side) % 2 == 1));
                b += step;
            }
            double rise = len * 0.75;
            Light(For(Role.Ambient), bu.Start, _ => new LightBox(1, 0, false, 0, 0,
                [new(0, White, 0.1), new(rise, White, 0.5, Transition: 1), new(len, White, 1, Transition: 1, Strobe: 4)]));
        }
        // drops: everything flashes (white where the environment's lightshows flash white on drops) and settles
        // into the section colour
        foreach (var d in drops)
        {
            int c = a.Sections.Count > 0 ? labelColor.GetValueOrDefault(a.SectionAt(a.BeatToSeconds(d) + 0.1).Label, Blue) : Blue;
            int flash = prof.DropWhite >= 0.5 ? White : c;
            foreach (var u in units)
                Light(u, d, _ => new LightBox(1, 0, false, 0.5, 0, [new(0, flash, 1.5), new(2, c, 0.6, Transition: 1)]));
        }

        // notes flash their hand's half (or their hand's group of a pair) in the saber colour
        // as many notes as human lightshows light in each class (about four in five), every note's hand alternately skipped
        var noteAcc = new Dictionary<LightClass, double>();
        bool Lit(double beat)
        {
            var c = cls(beat);
            double acc = noteAcc.GetValueOrDefault(c) + Math.Clamp(prof[c].NoteLit, 0.5, 1);
            noteAcc[c] = acc >= 1 ? acc - 1 : acc;
            return acc >= 1;
        }
        if (For(Role.Notes) is { } notes)
            foreach (var n in map.Notes.Where(n => Lit(n.Beat)))
            {
                int c = n.Hand == Hand.Left ? Red : Blue;
                if (notes.Groups.Length == 2) lights.Add(new LightGroupEvent(n.Beat, notes.Groups[(int)n.Hand].Id, [Flash(c, 1, 0.5)]));
                else lights.Add(new LightGroupEvent(n.Beat, notes.Groups[0].Id, [Flash(c, 1, 0.5, sections: 2, part: (int)n.Hand)]));
            }
        var melody = events.Where(e => e.Melody).ToList();
        var pitch = SongShape.RelativePitch(melody);
        foreach (var e in melody)
        {
            double hold = Math.Clamp(a.SecondsToBeat(e.Time + Math.Max(0.2, e.Sustain)) - e.Beat, 0.25, 4);
            int sc = a.Sections.Count > 0 ? labelColor.GetValueOrDefault(a.SectionAt(e.Time).Label, Blue) : Blue;
            int c = pitch(e) > 0 ? (prof.UsesWhite(cls(e.Beat)) ? White : sc) : sc;
            Light(For(Role.Melody), e.Beat, side => new LightBox(1, 0, side == 1, 0.5, 0.5, [new(0, c, 0.4 + 0.6 * e.Intensity), new(hold, c, 0, Transition: 1)]));
        }

        Glow(a, lights, units.Where(u => u != For(Role.Ambient)), end, maxEnergy, labelColor);
        int outroColor = map.Notes.Count > 0 && a.Sections.Count > 0
            ? labelColor.GetValueOrDefault(a.SectionAt(a.BeatToSeconds(end - 2)).Label, Blue) : Blue;
        Motion(a, map, env, end, maxEnergy, downbeats, drops, builds, melody, cls);
        Accents(a, map, Pair(accents), end, maxEnergy, downbeats, drops);
        Steps(a, map, env, end, maxEnergy, downbeats, drops, builds);
        BasicLights(a, map, env, end, maxEnergy, drops, labelColor);

        // environment special events (40-43: set-piece animations) go off on the drops, with the value
        // curated maps use most
        foreach (int t in Enumerable.Range(40, 4).Where(env.Has))
        {
            int v = env.BasicValues.TryGetValue(t, out var vals) && vals.Length >= 3 ? vals[2] : 0;
            foreach (var d in drops.Where(d => d < end)) map.Lights.Add(new LightEvent(d, t, v));
        }

        // after the last note the stage holds in the last section's colour and dims with the music (the ambient
        // wash brightest); set pieces go out
        if (end > 0)
        {
            var outro = SongShape.Outro(a, end);
            foreach (var u in units)
            {
                double scale = u == For(Role.Ambient) ? 1 : 0.5;
                var fade = outro.Select((p, i) => new LightColorEvent(p.Beat - end, outroColor, Math.Round(p.Level * scale, 2), Transition: i == 0 ? 0 : 1)).ToList();
                foreach (var g in u.Groups) lights.Add(new LightGroupEvent(end, g.Id, [new LightBox(1, 0, false, 0, 0, fade)]));
            }
            foreach (var g in accents)
                lights.Add(new LightGroupEvent(end, g.Id, [new LightBox(1, 0, false, 0, 0, [new(0, Blue, 0)])]));
        }

        // one event per group and beat (later rules win)
        var unique = lights.GroupBy(l => (Math.Round(l.Beat, 4), l.Group)).Select(g => g.Last()).OrderBy(l => l.Beat).ToList();
        lights.Clear();
        lights.AddRange(unique);
    }

    /// <summary>Groups curated maps keep lit at least half the playing time (<see cref="LightGroupInfo.Lit"/>: runways,
    /// floors, Collider's runway 0.91) glow in the section colour between their flashes instead of going dark. The
    /// glow covers about that share of the song, loudest sections first, brighter with energy: there the flashes
    /// fade down to it, and it fades in over a beat at the section start (and out where the next section is dark).
    /// Groups mappers mostly flash keep flashing out to dark.</summary>
    static void Glow(SongAnalysis a, List<LightGroupEvent> lights, IEnumerable<Unit> units, double end, double maxEnergy,
        Dictionary<string, int> labelColor)
    {
        var secs = a.Sections.Select(s => (B0: Math.Round(a.SecondsToBeat(s.Start)), B1: Math.Min(a.SecondsToBeat(s.End), end),
                Rel: maxEnergy > 0 ? s.Energy / maxEnergy : 0.5, Color: labelColor.GetValueOrDefault(s.Label, Blue)))
            .Where(s => s.B0 < end && s.B1 > s.B0).ToList();
        double total = secs.Sum(s => s.B1 - s.B0);
        if (total <= 0) return;
        foreach (var u in units)
        {
            double lit = u.Groups.Max(g => g.Lit ?? 0);
            if (lit < GlowLit) continue;
            var glowing = new HashSet<int>();
            double covered = 0;
            foreach (int i in Enumerable.Range(0, secs.Count).OrderByDescending(i => secs[i].Rel).ThenBy(i => i))
            {
                if (covered >= lit * total) break;
                glowing.Add(i);
                covered += secs[i].B1 - secs[i].B0;
            }
            double Level(int i) => Math.Round(0.25 + 0.35 * secs[i].Rel, 2);
            int SectionOf(double beat) => secs.FindIndex(s => beat >= s.B0 && beat < s.B1);
            var ids = u.Groups.Select(g => g.Id).ToHashSet();
            for (int k = 0; k < lights.Count; k++)
            {
                var e = lights[k];
                if (!ids.Contains(e.Group) || e.Beat >= end) continue;
                lights[k] = e with
                {
                    Boxes = e.Boxes.Select(box => box with
                    {
                        Events = box.Events.Select(ev => SectionOf(e.Beat + ev.Beat) is var i && glowing.Contains(i) && ev.Brightness < Level(i)
                            ? ev with { Brightness = Level(i), Color = secs[i].Color } : ev).ToList(),
                    }).ToList(),
                };
            }
            // inserted first so a flash on the same beat wins
            var starts = new List<LightGroupEvent>();
            for (int i = 0; i < secs.Count; i++)
            {
                bool on = glowing.Contains(i);
                if (!on && !(i > 0 && glowing.Contains(i - 1))) continue;
                var fade = new LightColorEvent(1, secs[i].Color, on ? Level(i) : 0, Transition: 1);
                starts.AddRange(u.Groups.Select(g => new LightGroupEvent(secs[i].B0, g.Id, [new LightBox(1, 0, false, 0, 0, [fade])])));
            }
            lights.InsertRange(0, starts);
        }
    }

    /// <summary>Groups curated maps keep lit at least this share of the playing time get a resting glow.</summary>
    public const double GlowLit = 0.5;

    /// <summary>Set-piece groups (<paramref name="units"/>, e.g. Pyro's fire) burst as often as curated maps
    /// fire them (<see cref="LightGroupInfo.Rate"/> of the song's beats): on the drops first, then the starts
    /// of loud sections and the downbeats of the loudest ones, at least a bar apart. Each burst is a
    /// switch on and, a beat later, off (fire effects start on any lit event and end on a dark one).</summary>
    static void Accents(SongAnalysis a, DifficultyMap map, List<Unit> units, double end, double maxEnergy,
        List<double> downbeats, List<double> drops)
    {
        if (units.Count == 0 || end <= 0) return;
        double rate = units.SelectMany(u => u.Groups).Select(g => g.Rate ?? 0).Order().ElementAt(units.Sum(u => u.Groups.Length) / 2);
        int target = Math.Max(drops.Count, (int)Math.Round(rate * end));
        var candidates = drops.Select(d => (Beat: d, Rank: 0, Energy: 1.0)).ToList();
        foreach (var sec in a.Sections)
        {
            double b0 = Math.Round(a.SecondsToBeat(sec.Start)), b1 = a.SecondsToBeat(sec.End);
            double rel = maxEnergy > 0 ? sec.Energy / maxEnergy : 0.5;
            if (rel < 0.6) continue;
            var bars = downbeats.Where(b => b >= b0 - 0.01 && b < b1 - 0.01).ToList();
            if (bars.Count > 0) candidates.Add((bars[0], 1, rel));
            candidates.AddRange(bars.Skip(1).Select((b, i) => (b, rel >= 0.8 && i % 2 == 1 ? 2 : 3, rel)));
        }
        var chosen = new List<double>();
        foreach (var c in candidates.OrderBy(c => c.Rank).ThenByDescending(c => c.Energy).ThenBy(c => c.Beat))
        {
            if (chosen.Count >= target) break;
            if (c.Beat < end - 1 && chosen.All(b => Math.Abs(b - c.Beat) >= 4)) chosen.Add(c.Beat);
        }
        foreach (var b in chosen.Order())
            foreach (var g in units.SelectMany(u => u.Groups))
                map.GroupLights.Add(new LightGroupEvent(b, g.Id, [new LightBox(1, 0, false, 0, 0, [new(0, Red, 1), new(1, Red, 0)])]));
    }

    /// <summary>Step types (<see cref="EnvironmentInfo.Steps"/>, The Second's ring spacing) as curated maps pulse
    /// them: quiet sections rest at the low step, louder ones alternate high and low from the downbeats about as
    /// often as the maps change the type (twice as often in the loudest sections), build-ups step down from
    /// high to low on the beats and the drops jump to high; low after the last note.</summary>
    static void Steps(SongAnalysis a, DifficultyMap map, EnvironmentInfo env, double end, double maxEnergy,
        List<double> downbeats, List<double> drops, List<BuildUp> builds)
    {
        foreach (var t in env.Steps ?? [])
        {
            void Add(double beat, int value) { if (beat <= end) map.EnvironmentLights.Add(new LightEvent(beat, t.Type, value)); }
            bool InBuild(double b) => builds.Any(x => b >= x.Start && b < x.Drop);
            double step = Math.Pow(2, Math.Clamp(Math.Round(Math.Log2(1 / Math.Max(t.Rate, 1e-3))), -1, 4));
            Add(0, t.Low);
            foreach (var sec in a.Sections)
            {
                double b0 = Math.Round(a.SecondsToBeat(sec.Start)), b1 = Math.Min(a.SecondsToBeat(sec.End), end);
                if (b0 >= end) break;
                double rel = maxEnergy > 0 ? sec.Energy / maxEnergy : 0.5;
                if (rel < 0.45) { Add(b0, t.Low); continue; }
                double s = rel >= 0.8 ? step / 2 : step;
                double first = downbeats.FirstOrDefault(b => b >= b0 - 0.01 && b < b1, b0);
                int k = 0;
                for (double b = first; b < b1 - 0.01; b += s)
                    if (!InBuild(b)) Add(b, k++ % 2 == 0 ? t.High : t.Low);
            }
            foreach (var bu in builds)
            {
                // from high down to low by the drop, one step at a time (at most one per beat)
                int n = Math.Max(1, Math.Min((int)Math.Floor(bu.Drop - bu.Start), Math.Abs(t.High - t.Low) + 1));
                for (int i = 0; i < n; i++)
                    Add(bu.Start + i * (bu.Drop - bu.Start) / n, (int)Math.Round(t.High + (t.Low - t.High) * (double)i / Math.Max(1, n - 1)));
            }
            foreach (var d in drops) Add(d, t.High);
            Add(end, t.Low);
        }
    }

    /// <summary>The environment's basic light types (<see cref="EnvironmentInfo.BasicLights"/>) as curated maps
    /// light them next to the groups: one event per step (as often as the maps fire the type, half as often in
    /// quiet sections), each section starting "on" in its colour and the following events switching on or
    /// fading ("transition") to the other colour or white in the learned proportions, brighter with energy;
    /// white on the drops, off after the last note. Mirrored types get identical events.</summary>
    static void BasicLights(SongAnalysis a, DifficultyMap map, EnvironmentInfo env, double end, double maxEnergy,
        List<double> drops, Dictionary<string, int> labelColor)
    {
        var types = env.BasicLights ?? [];
        foreach (var t in types)
        {
            bool paired = t.Mirror is int m && types.Any(x => x.Type == m);
            if (paired && t.Mirror < t.Type) continue; // written with its partner
            int[] ids = paired ? [t.Type, t.Mirror!.Value] : [t.Type];
            void Add(double beat, int value, double f)
            {
                if (beat > end) return;
                foreach (int id in ids) map.EnvironmentLights.Add(new LightEvent(beat, id, value, Math.Round(f, 2)));
            }
            // a power of two between half a beat and 32 beats, as often as curated maps fire the type
            double step = Math.Pow(2, Math.Clamp(Math.Round(Math.Log2(1 / Math.Max(t.Rate, 1e-3))), -1, 5));
            double fades = t.On + t.Transition > 0 ? t.Transition / (t.On + t.Transition) : 0;
            double accFade = 0, accWhite = 0;
            foreach (var sec in a.Sections)
            {
                double b0 = Math.Round(a.SecondsToBeat(sec.Start)), b1 = Math.Min(a.SecondsToBeat(sec.End), end);
                if (b0 >= end) break;
                int color = labelColor.GetValueOrDefault(sec.Label, Blue);
                double rel = maxEnergy > 0 ? sec.Energy / maxEnergy : 0.5;
                double s = rel < 0.45 ? step * 2 : step;
                int k = 0;
                for (double b = b0; b < b1 - 0.01; b += s, k++)
                {
                    accWhite += t.White;
                    bool white = accWhite >= 1;
                    if (white) accWhite--;
                    int c = white ? White : k % 2 == 0 ? color : 1 - color;
                    int on = c == Red ? LightValue.RedOn : c == Blue ? LightValue.BlueOn : LightValue.WhiteOn;
                    if (k == 0) { Add(b, color == Red ? LightValue.RedOn : LightValue.BlueOn, 0.4 + 0.6 * rel); continue; }
                    accFade += fades;
                    bool fade = accFade >= 1;
                    if (fade) accFade--;
                    // a transition value fades from the previous event to this colour
                    Add(b, fade ? on + 3 : on, fade ? 0.2 + 0.5 * rel : 0.4 + 0.6 * rel);
                }
            }
            foreach (var d in drops) Add(d, LightValue.WhiteOn, 1.2);
            // dim with the music after the last note, in the last section's colour
            if (end > 0)
            {
                int on = a.Sections.Count > 0 && labelColor.GetValueOrDefault(a.SectionAt(a.BeatToSeconds(end - 2)).Label, Blue) == Red ? LightValue.RedOn : LightValue.BlueOn;
                foreach (var (p, i) in SongShape.Outro(a, end).Select((p, i) => (p, i)))
                    foreach (int id in ids) map.EnvironmentLights.Add(new LightEvent(p.Beat, id, i == 0 ? on : on + 3, Math.Round(p.Level, 2)));
            }
        }
        // one event per type and beat (later rules win)
        var unique = map.EnvironmentLights.GroupBy(l => (Math.Round(l.Beat, 4), l.Type)).Select(g => g.Last()).OrderBy(l => l.Beat).ToList();
        map.EnvironmentLights.Clear();
        map.EnvironmentLights.AddRange(unique);
    }

    /// <summary>Rotation and translation choreography for every group curated maps move, between the poses
    /// mappers use for that group (turns and rails on every axis mappers use) (<see cref="LightGroupInfo.RotationPoses"/>, <see cref="LightGroupInfo.TranslationValues"/>):
    /// every moving group starts at its home pose (the most used one), quiet sections drift to a nearby
    /// pose and back, louder ones swing between learned poses on downbeats (further from home with energy, as
    /// often as curated maps turn the group),
    /// over a build-up the lights return home and they burst out to their widest pose on the drop. Mirror
    /// partners get identical events (the game mirrors the other side). With two or more rotating units the
    /// most often turned one traces the melody instead: higher sounds turn it further from home.</summary>
    static void Motion(SongAnalysis a, DifficultyMap map, EnvironmentInfo env, double end, double maxEnergy,
        List<double> downbeats, List<double> drops, List<BuildUp> builds, List<RhythmEvent> melody, Func<double, LightClass> cls)
    {
        var prof = env.Lighting;
        double channels = 1; // keyframe channels of all moving groups, counted below
        // the beats a moving group swings on in a section: from its first downbeat, every power of two of beats
        // near the human lightshows' keyframe gap for that class (falling back to the curated maps' turn rate),
        // the move easing in to arrive on the beat as mappers key it
        List<double> SwingBeats(double b0, double b1, double? learned, double fallbackBars)
        {
            double first = downbeats.FirstOrDefault(b => b >= b0 - 0.01 && b < b1 - 0.01, b0);
            var c = cls(first + 0.01);
            double gap = learned is > 0 ? learned.Value : fallbackBars * 4;
            // all moving groups together key no more moves per beat than the human lightshows do in this class
            if (prof[c].MoveRate > 0) gap = Math.Max(gap, channels / prof[c].MoveRate);
            double step = Math.Clamp(Math.Pow(2, Math.Round(Math.Log2(gap))), 0.5, 16);
            if (c == LightClass.Quiet) step = Math.Max(step, 2);
            var outp = new List<double>();
            for (double b = first; b < b1 - 0.01; b += step) outp.Add(b);
            return outp;
        }
        var rotating = MotionUnits(env.Groups.Where(g => g.Rotation >= 0.3 && g.RotationAxes.Length > 0))
            .OrderByDescending(u => u.Groups[0].Rotation).ThenBy(u => u.Groups[0].Id).ToList();
        var moving = MotionUnits(env.Groups.Where(g => g.Translation >= 0.3 && g.TranslationAxes.Length > 0))
            .OrderByDescending(u => u.Groups[0].Translation).ThenBy(u => u.Groups[0].Id).ToList();
        // the tracer is the unit curated maps turn most often (Lizzo's top lasers, not its rarely lit end lasers)
        var tracer = rotating.Count >= 2 && melody.Count >= 16 ? rotating.MaxBy(u => u.Groups[0].RotationRate ?? 0) : null;
        double barBeats = downbeats.Count >= 2 ? downbeats.Zip(downbeats.Skip(1), (x, y) => y - x).Order().ElementAt((downbeats.Count - 1) / 2) : 4;
        var pitch = SongShape.RelativePitch(melody);
        bool InBuild(double b) => builds.Any(x => b >= x.Start && b < x.Drop + 0.01);
        // swings and pumps take as long as curated maps' eased moves in this environment
        double turn = Math.Clamp(env.RotationEase ?? 1, 0.25, 4), push = Math.Clamp(env.TranslationEase ?? 1, 0.25, 4);
        double start = a.Sections.Count > 0 ? Math.Max(0, Math.Round(a.SecondsToBeat(a.Sections[0].Start))) : 0;
        // keyframe channels: each group of a rotating unit on its main axis plus, every other swing, its further
        // axes; each group of a moving unit on every axis
        channels = Math.Max(1, rotating.Sum(u => u.Groups.Length * (1 + 0.5 * u.Groups[0].RotationAxes.Skip(1).Count(ax => u.Groups[0].PosesOn(ax) is { Length: > 0 })))
            + moving.Sum(u => u.Groups.Length * u.Groups[0].TranslationAxes.Length));

        foreach (var (u, ui) in rotating.Select((u, i) => (u, i)))
        {
            var g = u.Groups[0];
            int axis = g.RotationAxes[0];
            var p = RotationPoses.Of(g.RotationPoses, g.RotationRange);
            // further axes mappers turn the group about (Weave's lights also turn about y), between their own
            // learned poses: they join every other swing and follow the builds and drops
            var extra = g.RotationAxes.Skip(1).Where(ax => g.PosesOn(ax) is { Length: > 0 })
                .Select(ax => (ax, p: RotationPoses.Of(g.PosesOn(ax), g.RotationRange))).ToList();
            // neighbouring units swing in opposite phase so their beams cross
            bool flip = ui % 2 == 1;
            void Turn(double beat, int ax, double deg, double spread, double dur, double wave)
            {
                if (beat >= end) return;
                double norm = ((deg % 360) + 360) % 360;
                foreach (var x in u.Groups) map.GroupRotations.Add(new LightRotation(beat, x.Id, ax, norm, spread, dur, BeatSpread: wave));
            }
            void Rot(double beat, double deg, double spread, double dur, double wave = 0) => Turn(beat, axis, deg, spread, dur, wave);
            void Extra(double beat, Func<RotationPoses, double> to, double dur, double wave = 0)
            {
                foreach (var (ax, q) in extra) Turn(beat, ax, to(q), 0, dur, wave);
            }
            Rot(start, p.Home, 0, 0);
            Extra(start, q => q.Home, 0);
            if (u == tracer)
            {
                double last = double.NegativeInfinity;
                // no more often than about twice the rate curated maps turn it
                double gap = g.RotationRate > 0 ? Math.Clamp(0.5 / g.RotationRate.Value, 0.5, 4) : 0.5;
                foreach (var e in melody.Where(e => e.Beat - last >= gap && !InBuild(e.Beat)))
                {
                    last = e.Beat;
                    Rot(e.Beat, p.Toward(pitch(e)), p.Reach * 0.15, 0.5);
                }
            }
            else
                foreach (var sec in a.Sections)
                {
                    double b0 = Math.Round(a.SecondsToBeat(sec.Start)), b1 = a.SecondsToBeat(sec.End);
                    if (b0 >= end) break;
                    double rel = maxEnergy > 0 ? sec.Energy / maxEnergy : 0.5;
                    // swings between a learned pose and its counterpart, as often as human lightshows key the
                    // environment's turns in this class (quiet parts at most every other beat), further from home and
                    // fanned wider with energy; each turn eases in to land on its beat
                    int every = (g.RotationRate > 0 ? (int)Math.Pow(2, Math.Clamp(Math.Round(Math.Log2(1 / (g.RotationRate.Value * barBeats))), 0, 3)) : 1)
                        * (rel >= 0.8 ? 1 : 2);
                    var c = LightMusicProfile.ClassOf(rel);
                    var beats = SwingBeats(b0, b1, prof[c].RotationGap, every);
                    double dur = beats.Count >= 2 ? Math.Min(turn, beats[1] - beats[0]) : turn;
                    // how far: the learned mean distance from the usual pose in this class (human lightshows swing about
                    // as far in quiet parts as in loud ones; groups returning home between swings go twice as far),
                    // else further with energy
                    double share = prof[c].RotationReach is double rr ? Math.Clamp(rr * (g.HomeShare >= 0.5 ? 2 : 1), 0.1, 1) : 0.3 + 0.7 * rel;
                    var (out1, out2) = p.Swing(share);
                    // groups curated maps mostly leave at home (EDM's circle rotations) come back home between swings
                    double[] seq = g.HomeShare >= 0.5 ? [out1, p.Home, out2, p.Home] : [out1, out2];
                    double fan = Math.Abs(Angle(out1 - p.Home)) * 0.3 * rel;
                    for (int k = 0; k < beats.Count; k++)
                    {
                        // the first swing of a section cannot ease in before it starts: it starts on its beat
                        double at = beats[k] - dur >= b0 - 0.01 ? beats[k] - dur : beats[k], len = beats[k] - at > 0 ? beats[k] - at : dur;
                        Rot(at, seq[(k + (flip ? seq.Length / 2 : 0)) % seq.Length], fan, len, 0.5);
                        if (k % 2 == 0)
                            Extra(at, q =>
                            {
                                var (x1, x2) = q.Swing(share);
                                double[] xs = g.HomeShare >= 0.5 ? [x1, q.Home, x2, q.Home] : [x1, x2];
                                return xs[(k / 2 + (flip ? xs.Length / 2 : 0)) % xs.Length];
                            }, len, 0.5);
                    }
                }
            foreach (var d in drops)
            {
                Rot(d, p.Wide, p.Reach * 0.5, 1, 0.25); // burst out from the drop to the widest pose by the next beat
            }
            Rot(end - 2, p.Home, 0, 2); // settle home after the last note
            Extra(end - 2, q => q.Home, 2);
        }

        // the song first opens up: its first loud section or drop
        double reveal = a.Sections.Where(s => (maxEnergy > 0 ? s.Energy / maxEnergy : 0.5) >= 0.45)
            .Select(s => Math.Round(a.SecondsToBeat(s.Start))).Concat(drops).DefaultIfEmpty(end).Min();
        foreach (var u in moving)
        {
            var g = u.Groups[0];
            // every axis mappers move the group on, the main one first: home = the median distance, the far
            // side = the percentile further from it. Mappers set the axes together (Lattice's cube clusters sit
            // out, down and forward), so all axes go home at the start, follow the drops and builds, and the
            // others join the main axis' bar pumps at half size.
            double range = g.TranslationRange > 0.01 ? g.TranslationRange : 1;
            var axes = g.TranslationAxes.Select((axis, i) => (axis, v: g.TranslationValues?.GetValueOrDefault(axis) is { Length: 3 } tv ? tv : i == 0 ? [0, 0, range] : null))
                .Where(x => x.v != null).Select(x =>
                {
                    double home = x.v![1];
                    double lo = Math.Clamp(x.v[0], home - range, home + range), hi = Math.Clamp(x.v[2], home - range, home + range);
                    double far = Math.Abs(hi - home) >= Math.Abs(lo - home) ? hi : lo;
                    return (x.axis, home, far, near: far == hi ? lo : hi);
                }).ToList();
            // rails curated maps start away from home (The Weeknd's lamp poles and buildings start lowered) hold
            // that intro pose until the song opens up and rise home over two beats
            var intro = g.TranslationIntro is { Count: > 0 } ti && axes.Any(x => ti.ContainsKey(x.axis)) ? ti : null;
            double rise = Math.Max(start, reveal);
            void Move(double beat, Func<(int axis, double home, double far, double near), int, double> to, double spread, double dur,
                double wave = 0, bool force = false)
            {
                if (beat >= end || intro != null && beat < rise + 2 && !force) return;
                foreach (var (ax, i) in axes.Select((x, i) => (x, i)))
                {
                    double d = to(ax, i), sp = spread * (ax.far - ax.home) * (i == 0 ? 1 : 0.5);
                    foreach (var x in u.Groups) map.GroupTranslations.Add(new LightTranslation(beat, x.Id, ax.axis, d, sp, dur, wave));
                }
            }
            if (intro != null)
            {
                Move(0, (x, _) => intro.GetValueOrDefault(x.axis, x.home), 0, 0, force: true);
                Move(rise, (x, _) => x.home, 0, 2, force: true);
            }
            else Move(start, (x, _) => x.home, 0, 0);
            foreach (var sec in a.Sections)
            {
                double b0 = Math.Round(a.SecondsToBeat(sec.Start)), b1 = a.SecondsToBeat(sec.End);
                if (b0 >= end) break;
                double rel = maxEnergy > 0 ? sec.Energy / maxEnergy : 0.5;
                // how far: the learned mean distance from the usual pose in this class, else further with energy
                // (quiet sections resting at home)
                double? learnedReach = prof[LightMusicProfile.ClassOf(rel)].TranslationReach;
                if (learnedReach == null && rel < 0.45) { Move(b0, (x, _) => x.home, 0, 4); continue; }
                double reachT = learnedReach is double lr ? Math.Clamp(lr, 0.1, 0.7) : rel;
                // pump: out towards the far side, partly back on the next pump, as often as human lightshows key the
                // environment's moves in this class (falling back to the curated maps' move rate: Rock Mixtape's
                // back lasers every few bars, its eyes every bar), each move easing in to land on its beat
                int every = g.TranslationRate > 0
                    ? (int)Math.Pow(2, Math.Clamp(Math.Round(Math.Log2(1 / (g.TranslationRate.Value * barBeats))), 0, 3)) * (rel >= 0.8 ? 1 : 2)
                    : 1;
                var pumps = SwingBeats(b0, b1, prof[LightMusicProfile.ClassOf(rel)].TranslationGap, every);
                double dur = pumps.Count >= 2 ? Math.Min(push, pumps[1] - pumps[0]) : push;
                for (int i = 0; i < pumps.Count; i++)
                {
                    double k = reachT * (i % 2 == 0 ? 1.4 : 0.6), at = pumps[i] - dur >= b0 - 0.01 ? pumps[i] - dur : pumps[i];
                    if (at < start + 0.5) continue; // the rails settle home first
                    Move(at, (x, ai) => x.home + (x.far - x.home) * k * (ai == 0 ? 1 : 0.5), 0.3 * rel, pumps[i] - at > 0 ? pumps[i] - at : dur, 0.25);
                }
            }
            foreach (var d in drops)
                Move(d, (x, _) => x.far, 0.5, 1, 0.5); // and burst out from the drop
            Move(end - 2, (x, _) => x.home, 0, 2);
        }

        // one motion per group and beat (later rules win)
        var rot = map.GroupRotations.GroupBy(r => (Math.Round(r.Beat, 4), r.Group, r.Axis)).Select(x => x.Last()).OrderBy(r => r.Beat).ToList();
        map.GroupRotations.Clear();
        map.GroupRotations.AddRange(rot);
        var tr = map.GroupTranslations.GroupBy(t => (Math.Round(t.Beat, 4), t.Group, t.Axis)).Select(x => x.Last()).OrderBy(t => t.Beat).ToList();
        map.GroupTranslations.Clear();
        map.GroupTranslations.AddRange(tr);
    }

    /// <summary>Signed angle -180..180.</summary>
    static double Angle(double deg) => ((deg % 360) + 540) % 360 - 180;

    /// <summary>The angles a group turns between, from the poses mappers use (fallback: ±range/2 about 0).</summary>
    sealed record RotationPoses(double Home, double[] Others)
    {
        public static RotationPoses Of(int[]? learned, double range)
        {
            var poses = learned is { Length: > 0 } rp ? rp.Select(x => (double)x).ToArray() : [];
            if (poses.Length == 0)
            {
                double r = range >= 5 ? Math.Min(range, 90) : 30;
                return new(0, [r / 2, -r / 2]);
            }
            double home = poses[0];
            // the common poses (first 5) within 135° of home: further turns read as a flip, not a sweep
            var others = poses.Skip(1).Take(5).Where(x => Math.Abs(Angle(x - home)) <= 135).ToArray();
            return new(home, others.Length > 0 ? others : [home + 45, home - 45]);
        }

        double Delta(double x) => Angle(x - Home);

        /// <summary>Largest turn from home among the poses.</summary>
        public double Reach => Others.Max(x => Math.Abs(Delta(x)));

        /// <summary>The pose closest to home.</summary>
        public double Near => Others.MinBy(x => Math.Abs(Delta(x)));

        /// <summary>The pose furthest from home.</summary>
        public double Wide => Others.MaxBy(x => Math.Abs(Delta(x)));

        /// <summary>The pose that turns about <paramref name="share"/> of <see cref="Reach"/> from home, and its
        /// counterpart: the pose nearest the mirrored turn (home when there is none within 30°).</summary>
        public (double, double) Swing(double share)
        {
            double want = share * Reach;
            double a = Others.MinBy(x => Math.Abs(Math.Abs(Delta(x)) - want));
            double mirror = Home - Delta(a);
            double b = Others.Where(x => x != a).DefaultIfEmpty(Home).MinBy(x => Math.Abs(Angle(x - mirror)));
            return (a, Math.Abs(Angle(b - mirror)) <= 30 ? b : Home);
        }

        /// <summary>A turn for <paramref name="t"/> in -1..1: 0 is home, ±1 the furthest pose on that side
        /// (the widest pose either way when the group only turns to one side).</summary>
        public double Toward(double t)
        {
            var side = Others.Where(x => Math.Sign(Delta(x)) == Math.Sign(t)).ToArray();
            double reach = side.Length > 0 ? side.Max(x => Math.Abs(Delta(x))) * Math.Sign(t) : Delta(Wide);
            return Home + Math.Abs(t) * reach;
        }
    }

    /// <summary>Groups that move together: mirror partners (the lower id first), every other group alone.</summary>
    static List<Unit> MotionUnits(IEnumerable<LightGroupInfo> groups)
    {
        var list = groups.ToList();
        var ids = list.Select(g => g.Id).ToHashSet();
        var units = new List<Unit>();
        foreach (var g in list.OrderBy(g => g.Id))
        {
            if (g.Mirror is int m && ids.Contains(m))
            {
                if (m < g.Id) continue;
                units.Add(new Unit([g, list.First(h => h.Id == m)]));
            }
            else units.Add(new Unit([g]));
        }
        return units;
    }

    /// <summary>Left/right pairs: mirror partners learned from curated maps, otherwise neighbouring groups
    /// (consecutive ids) that curated maps use alike.</summary>
    static List<Unit> Pair(List<LightGroupInfo> groups)
    {
        var units = new List<Unit>();
        var byId = groups.ToDictionary(g => g.Id);
        var taken = new HashSet<int>();
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            if (!taken.Add(g.Id)) continue;
            if (g.Mirror is int m && byId.TryGetValue(m, out var partner) && taken.Add(m))
                units.Add(new Unit(g.Id < m ? [g, partner] : [partner, g]));
            else if (g.Mirror == null && i + 1 < groups.Count && groups[i + 1] is var h && h.Id == g.Id + 1 && h.Mirror == null && Alike(g, h) && taken.Add(h.Id))
                units.Add(new Unit([g, h]));
            else units.Add(new Unit([g]));
        }
        return units;
    }

    static bool Alike(LightGroupInfo g, LightGroupInfo h) =>
        Math.Abs(g.Color - h.Color) <= 0.25
        && (g.Rotation >= 0.3) == (h.Rotation >= 0.3)
        && (g.Translation >= 0.3) == (h.Translation >= 0.3)
        && (g.Lights == 0 || h.Lights == 0 || Math.Max(g.Lights, h.Lights) <= 2 * Math.Min(g.Lights, h.Lights));

    /// <summary>The most prominent units take the roles; among them the busier roles (notes, kicks, melody,
    /// snares, chases, hats, then the ambient wash) go to the groups curated maps switch on more often (when
    /// every rate is known; else in order of prominence). With fewer units than roles the later roles share a
    /// unit: snares flash the kick unit, melody the ambient one, hats the chase (or notes) one.</summary>
    static Dictionary<Role, Unit> AssignRoles(List<Unit> units)
    {
        var order = new[] { Role.Kick, Role.Ambient, Role.Notes, Role.Snare, Role.Melody, Role.Chase, Role.Hats };
        var busy = new[] { Role.Notes, Role.Kick, Role.Melody, Role.Snare, Role.Chase, Role.Hats, Role.Ambient };
        var roles = new Dictionary<Role, Unit>();
        int n = Math.Min(order.Length, units.Count);
        if (units.Take(n).All(u => u.Rate != null))
        {
            var present = busy.Where(r => Array.IndexOf(order, r) < n).ToList();
            var byRate = units.Take(n).OrderByDescending(u => u.Rate).ToList();
            for (int i = 0; i < n; i++) roles[present[i]] = byRate[i];
        }
        else
            for (int i = 0; i < n; i++) roles[order[i]] = units[i];
        var fallback = new (Role Role, Role[] From)[]
        {
            (Role.Ambient, [Role.Kick]), (Role.Notes, [Role.Kick]), (Role.Snare, [Role.Kick]), (Role.Melody, [Role.Ambient]),
            (Role.Chase, [Role.Ambient]), (Role.Hats, [Role.Chase, Role.Notes]),
        };
        foreach (var (role, from) in fallback)
            if (!roles.ContainsKey(role) && from.Select(roles.GetValueOrDefault).FirstOrDefault(u => u != null) is { } u)
                roles[role] = u;
        return roles;
    }
}
