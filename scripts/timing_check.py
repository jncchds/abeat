#!/usr/bin/env python3
"""Check the analysis toolchain's timing against human maps: the beat grid, the bar phase (downbeats) and the
section boundaries, using the reference maps the web app holds (official game levels and the curated maps, as
light_music_survey.py reads them). The human map's grid and lightshow are an independent reference: a mapper
tunes the offset by ear and lights the song's parts by hand, so a disagreement points at the analysis (or at a
loose live recording) rather than at the generator.

    python3 scripts/timing_check.py                 # -> work/timing-check/{songs.csv,summary.txt}
    python3 scripts/timing_check.py --song RE       # one song (title or id), with every boundary listed

Per song (the hardest Standard difficulty in the map's main environment; beats timed by the map's own tempo map:
BPMInfo.dat regions, BPM events or the info BPM, see environment_prior.TempoMap):
- grid: each analysis beat against the nearest human grid line (the human beat, or its half / double when the
  analysis counts at another tempo): median offset in ms (analysis - human), spread (MAD), drift (median of the
  last third minus the first third) and the share within 20 ms. ratio: analysis BPM / map BPM.
- bar phase: where the analysis downbeats fall in the human bar (human beat mod 4, scaled by the ratio); 0 means
  both agree on the bar, 1..3 an analysis bar shifted by that many beats. Human scene changes (below) have a phase
  too: mappers nearly always change scenes on their beat 0 mod 4, so `scene_phase` != 0 flags a map whose own
  grid is off by beats, not the analysis.
- scenes: the human lightshow's own boundaries, independent of the analysis: a checkerboard novelty over a
  per-beat description of the lightshow (events per light, colour mix, boost), peaks at least 8 beats apart,
  each snapped to the strongest moment (most lights changing at once) within 2 beats. Boost toggles count too.
- sections: each analysis section start (the first excluded) against the nearest human scene change, signed, in
  human beats: on (<= 1/4 beat), beat (off by 1-3 beats), bar (off by a multiple of 4 beats, up to 16), miss (none
  within 16 beats); and the share of human scene changes that have an analysis section start within 1 and 4 beats.
  peak_* (threshold-free, the more reliable of the two): where within +-8 beats of each section start the human
  lightshow's novelty peaks: on (0), bar (+-4 / +-8), beat (other); dbpeak_*: the same around other downbeats,
  the base rate. peak_clear: share of starts with a clear peak (>= 1.5 x the song's median novelty).
  `burst_at_sections` / `burst_at_downbeats`: share of section starts / other downbeats where >= 3 lights change
  within 1/8 beat (the survey's section_hit and its base rate: section starts should clearly beat downbeats).
"""
import argparse
import bisect
import collections
import csv
import json
import math
import os
import re
import statistics
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import environment_prior as ep  # noqa: E402
import light_music_survey as ls  # noqa: E402

OUT = os.path.join(ep.ROOT, "work", "timing-check")


def med(v):
    return statistics.median(v) if v else None


def near(sorted_vals, x):
    """The value of sorted_vals nearest x (None when empty)."""
    k = bisect.bisect_left(sorted_vals, x)
    best = None
    for i in (k - 1, k):
        if 0 <= i < len(sorted_vals) and (best is None or abs(sorted_vals[i] - x) < abs(best - x)):
            best = sorted_vals[i]
    return best


def grid_scale(ratio):
    """Human beats per analysis beat, when the analysis counts at a simple multiple of the map's tempo."""
    for s in (1, 0.5, 2, 1 / 3, 3, 2 / 3, 1.5, 0.25, 4):
        if abs(ratio * s - 1) < 0.03:
            return s
    return None


def scene_changes(events, first, last, classic):
    """Human lightshow boundaries in human beats: novelty peaks over per-beat light activity, plus boost toggles.
    Also returns burst(b): how many distinct lights change within 1/8 beat of b."""
    play = [e for e in events if first - 1 <= e[0] <= last + 1 and e[2] in ("color", "move", "boost")]
    chans = sorted({e[1] for e in play if e[2] != "boost"}, key=str)
    if not chans:
        return [], (lambda b: 0), [], 0
    ci = {c: i for i, c in enumerate(chans)}
    b0 = math.floor(first)
    n = int(math.ceil(last)) - b0 + 1
    width = len(chans) + 4
    feat = [[0.0] * width for _ in range(n)]
    boost_on = False
    boosts = []
    times = collections.defaultdict(set)
    for e in sorted(play, key=lambda e: e[0]):
        i = int(math.floor(e[0])) - b0
        if not 0 <= i < n:
            continue
        if e[2] == "boost":
            on = bool(e[3][0])
            if on != boost_on:
                boosts.append(e[0])
            boost_on = on
            continue
        times[round(e[0] * 8) / 8].add(e[1])
        feat[i][ci[e[1]]] += 1
        if e[2] == "color":
            col = e[3][1]
            if e[3][0] > ep.LIT and col in (0, 1, 2):
                feat[i][len(chans) + col] += 1
    # boost state as a feature (carried forward)
    state, bi = False, 0
    bsorted = sorted((e[0], bool(e[3][0])) for e in play if e[2] == "boost")
    for i in range(n):
        while bi < len(bsorted) and bsorted[bi][0] < b0 + i + 1:
            state = bsorted[bi][1]
            bi += 1
        feat[i][-1] = 2.0 if state else 0.0
    # normalise each beat (summing each with its neighbours first blurred the peaks: fewer on the boundaries)
    sm = []
    for i in range(n):
        row = feat[i]
        nrm = math.sqrt(sum(x * x for x in row)) or 1
        sm.append([x / nrm for x in row])
    k = 8
    win = [math.sin(math.pi * (j + 0.5) / (2 * k)) for j in range(2 * k)]
    nov = [0.0] * n
    for i in range(k, n - k):
        s = 0.0
        for a in range(2 * k):
            ra = sm[i - k + a]
            for b in range(2 * k):
                rb = sm[i - k + b]
                sim = sum(x * y for x, y in zip(ra, rb))
                same = (a < k) == (b < k)
                s += win[a] * win[b] * (sim if same else -sim)
        nov[i] = max(0.0, s)
    thr = sorted(nov)[int(0.7 * (len(nov) - 1))] if nov else 0
    peaks = []
    for i in sorted(range(n), key=lambda i: -nov[i]):
        if nov[i] <= thr or nov[i] <= 0:
            break
        if all(abs(i - p) >= 8 for p in peaks):
            peaks.append(i)

    def burst(b):
        return len(set().union(*(times.get(round((b + d / 8) * 8) / 8, set()) for d in (-1, 0, 1))))

    out = []
    for p in peaks:
        c = b0 + p
        cands = [c + d / 4 for d in range(-8, 9)]
        best = max(cands, key=lambda b: (burst(b), -abs(b - c)))
        out.append(best if burst(best) >= 2 else float(c))
    for b in boosts:
        if all(abs(b - x) > 1 for x in out):
            out.append(b)
    return sorted(out), burst, nov, b0


def check_song(song, label, files, ap, verbose=False):
    env = ls.main_environment(files)
    if not env or env not in ep.ENVIRONMENTS:
        return None
    picked = ls.pick_difficulty(files, env)
    if not picked:
        return None
    j, lsd, diff = picked
    tm = ep.TempoMap.of(files, j)
    bpm = tm.bpm
    a = json.load(open(ap))
    pad = a["audio"].get("padSec", 0)
    notes = ls.note_beats(j)
    if len(notes) < 32:
        return None
    first, last = notes[0], notes[-1]
    to_hb = lambda t: tm.beat(t - pad)         # noqa: E731
    to_t = lambda b: tm.sec(b) + pad           # noqa: E731
    beats = a["tempo"]["beats"]
    downs = a["tempo"]["downbeats"]
    ratio = a["tempo"]["bpm"] / bpm
    scale = grid_scale(ratio)
    r = {"song": song, "label": label, "env": env, "diff": diff, "map_bpm": round(bpm, 3),
         "tempo": "const" if tm.constant else f"{len(tm.anchors)} spans",
         "bpm": a["tempo"]["bpm"], "ratio": round(ratio, 3), "backend": a["tempo"].get("backend")}

    # grid
    in_span = [t for t in beats if first <= to_hb(t) <= last]
    if scale and in_span:
        step = min(1.0, scale)            # human-beat spacing of the lines to compare against
        offs = [(t - to_t(round(to_hb(t) / step) * step)) * 1000 for t in in_span]
        m = med(offs)
        r["grid_ms"] = round(m, 1)
        r["grid_mad_ms"] = round(med([abs(o - m) for o in offs]), 1)
        third = max(1, len(offs) // 3)
        r["drift_ms"] = round(med(offs[-third:]) - med(offs[:third]), 1)
        r["within20"] = round(sum(abs(o) <= 20 for o in offs) / len(offs), 3)
        # referee: which grid lands on the music? share of grid lines with a kick (drum layer) within 35 ms,
        # and the mean strength of the strongest mix onset within 35 ms
        layers = a.get("layers") or {}
        kicks = sorted(o["t"] for o in layers.get("drums", []) if "k" in str(o.get("k", "")) and o.get("s", 0) >= 0.2)
        mix = sorted((o["t"], o.get("s", 0)) for o in layers.get("mix", []))
        mix_t = [x[0] for x in mix]

        def score(times):
            kick = sum(abs((near(kicks, t) or -9) - t) <= 0.035 for t in times) / len(times) if kicks else None
            st = []
            for t in times:
                k0, k1 = bisect.bisect_left(mix_t, t - 0.035), bisect.bisect_right(mix_t, t + 0.035)
                st.append(max((mix[i][1] for i in range(k0, k1)), default=0))
            return kick, statistics.mean(st)
        human_lines = [to_t(b) for b in (math.ceil(first / step) * step + i * step
                                         for i in range(int((last - first) / step) + 1))]
        (ko, so), (kh, sh) = score(in_span), score(human_lines)
        r["kick_ours"], r["kick_human"] = (round(ko, 3) if ko is not None else None), (round(kh, 3) if kh is not None else None)
        r["onset_ours"], r["onset_human"] = round(so, 3), round(sh, 3)

    # bar phase of the analysis downbeats, in human beats mod 4
    if scale:
        ph = collections.Counter()
        for t in downs:
            hb = to_hb(t)
            if first <= hb <= last:
                ph[round(hb) % 4] += 1
        if ph:
            mode, cnt = ph.most_common(1)[0]
            r["bar_phase"] = mode
            r["bar_phase_share"] = round(cnt / sum(ph.values()), 3)

    # human scene changes
    classic = ep.ENVIRONMENTS.index(env) < ep.ENVIRONMENTS.index("WeaveEnvironment")
    events = ls.light_events(j, lsd, classic)
    scenes, burst, nov, nb0 = scene_changes(events, first, last, classic)
    r["scenes"] = len(scenes)
    if scenes:
        sp = collections.Counter(round(b) % 4 for b in scenes)
        mode, cnt = sp.most_common(1)[0]
        r["scene_phase"] = mode
        r["scene_phase_share"] = round(cnt / len(scenes), 3)

    # analysis section starts against the human scene changes
    starts = [to_hb(s["start"]) for s in a["sections"][1:] if first + 4 <= to_hb(s["start"]) <= last - 4]
    r["sections"] = len(starts)
    detail = []
    if starts and scenes:
        cats = collections.Counter()
        for sb in starts:
            h = near(scenes, sb)
            d = sb - h
            ad = abs(d)
            cat = ("on" if ad <= 0.25 else "beat" if ad <= 3.25 and abs(ad - round(ad)) <= 0.25 and round(ad) % 4
                   else "bar" if ad <= 16.25 and abs(ad / 4 - round(ad / 4)) * 4 <= 0.25 else
                   "miss" if ad > 16.25 else "odd")
            cats[cat] += 1
            detail.append((sb, d, cat, burst(sb)))
        for c in ("on", "beat", "bar", "odd", "miss"):
            r[f"sec_{c}"] = round(cats[c] / len(starts), 3)
        r["scene_recall1"] = round(sum(abs(near(starts, h) - h) <= 1 for h in scenes) / len(scenes), 3)
        r["scene_recall4"] = round(sum(abs(near(starts, h) - h) <= 4.25 for h in scenes) / len(scenes), 3)
        offs = [d for _, d, c, _ in detail if c in ("on", "beat", "bar", "odd")]
        r["sec_off_beats"] = round(med(offs), 2) if offs else None
    # local test, free of any threshold: where within +-8 beats of a boundary does the human lightshow change most
    # (the novelty's peak)? 0 = on the boundary, +-4 / +-8 = a bar off, else beats off. Counted where the peak is
    # clear (>= 1.5 x the song's median novelty); other downbeats give the base rate.
    pos = sorted(x for x in nov if x > 0)
    base = pos[len(pos) // 2] if pos else 0

    def shift(b):
        c = round(b) - nb0
        if base <= 0 or c - 8 < 0 or c + 8 >= len(nov):
            return None
        d = max(range(-8, 9), key=lambda d: (nov[c + d], -abs(d)))
        return d if nov[c + d] >= 1.5 * base else None

    def shift_stats(points, prefix):
        sh = [shift(b) for b in points]
        clear = [d for d in sh if d is not None]
        if not points:
            return
        r[f"{prefix}_clear"] = round(len(clear) / len(points), 3)
        if clear:
            r[f"{prefix}_on"] = round(sum(abs(d) <= 0 for d in clear) / len(clear), 3)
            r[f"{prefix}_bar"] = round(sum(abs(d) in (4, 8) for d in clear) / len(clear), 3)
            r[f"{prefix}_beat"] = round(sum(abs(d) not in (0, 4, 8) for d in clear) / len(clear), 3)
        return sh
    sec_shifts = shift_stats(starts, "peak")
    downs_hb = [to_hb(t) for t in downs if first + 4 <= to_hb(t) <= last - 4]
    shift_stats([b for b in downs_hb if all(abs(b - s) > 2 for s in starts)], "dbpeak")
    if verbose and sec_shifts:
        print("novelty peak near each analysis section start (beats; None = no clear change):",
              [d for d in sec_shifts])
    if starts:
        r["burst_at_sections"] = round(sum(burst(round(sb * 4) / 4) >= 3 for sb in starts) / len(starts), 3)
        sset = [round(sb) for sb in starts]
        other = [to_hb(t) for t in downs if first + 4 <= to_hb(t) <= last - 4 and round(to_hb(t)) not in sset]
        if other:
            r["burst_at_downbeats"] = round(sum(burst(round(b * 4) / 4) >= 3 for b in other) / len(other), 3)
    if verbose:
        print(json.dumps(r, indent=1))
        print("analysis section starts (human beat, time, nearest human scene offset, category, lights changing):")
        for sb, d, cat, bu in detail:
            print(f"  beat {sb:8.2f}  {to_t(sb):7.2f} s  {d:+6.2f}  {cat:5s} {bu}")
        print("human scene changes (human beat, time, lights changing, nearest analysis start):")
        for h in scenes:
            ns = near(starts, h)
            print(f"  beat {h:8.2f}  {to_t(h):7.2f} s  {burst(h):3d}  " + (f"{ns - h:+6.2f}" if ns is not None else "-"))
    return r


def summarise(rows):
    lines = [f"songs: {len(rows)}"]

    def dist(key, fmt="{:.2f}"):
        v = [r[key] for r in rows if r.get(key) is not None]
        if not v:
            return f"{key:20s} -"
        q = sorted(v)
        p = lambda x: q[min(len(q) - 1, int(x * len(q)))]  # noqa: E731
        return (f"{key:20s} n {len(v):3d}  p10 {fmt.format(p(0.1))}  median {fmt.format(p(0.5))}  "
                f"p90 {fmt.format(p(0.9))}  mean {fmt.format(statistics.mean(v))}")
    ratios = collections.Counter(r["ratio"] if grid_scale(r["ratio"]) is None else grid_scale(r["ratio"]) for r in rows)
    lines.append("human beats per analysis beat: " + ", ".join(f"{k}: {v}" for k, v in ratios.most_common(8)))
    for k in ("grid_ms", "grid_mad_ms", "drift_ms", "within20"):
        lines.append(dist(k, "{:.1f}" if k.endswith("ms") else "{:.2f}"))
    bp = collections.Counter(r.get("bar_phase") for r in rows if r.get("bar_phase") is not None)
    lines.append("analysis bar phase (human beat mod 4): " + ", ".join(f"{k}: {v}" for k, v in sorted(bp.items())))
    sp = collections.Counter(r.get("scene_phase") for r in rows if r.get("scene_phase") is not None)
    lines.append("human scene phase (human beat mod 4):  " + ", ".join(f"{k}: {v}" for k, v in sorted(sp.items())))
    both = [r for r in rows if r.get("bar_phase") is not None and r.get("scene_phase") == 0]
    lines.append(f"  of maps whose scenes sit on their beat 0: analysis bar agrees {sum(r['bar_phase'] == 0 for r in both)}"
                 f" / {len(both)}")
    for k in ("peak_clear", "peak_on", "peak_bar", "peak_beat", "dbpeak_clear", "dbpeak_on", "dbpeak_bar", "dbpeak_beat",
              "sec_on", "sec_beat", "sec_bar", "sec_odd", "sec_miss", "scene_recall1", "scene_recall4",
              "burst_at_sections", "burst_at_downbeats"):
        lines.append(dist(k))
    # pooled section categories
    tot = collections.Counter()
    for r in rows:
        for c in ("on", "beat", "bar", "odd", "miss"):
            tot[c] += r.get(f"sec_{c}", 0) * r.get("sections", 0)
    n = sum(tot.values()) or 1
    lines.append("all section starts: " + ", ".join(f"{c} {tot[c] / n:.0%}" for c in ("on", "beat", "bar", "odd", "miss")))
    by_backend = collections.defaultdict(list)
    for r in rows:
        if r.get("sec_on") is not None:
            by_backend[r.get("backend")].append(r)
    for b, rs in sorted(by_backend.items(), key=lambda x: str(x[0])):
        lines.append(f"  backend {b}: {len(rs)} songs, sec_on median {med([x['sec_on'] for x in rs]):.2f}, "
                     f"grid within20 median {med([x['within20'] for x in rs if 'within20' in x]) or 0:.2f}")
    lines.append("")
    shifted = [r for r in rows if "grid_ms" in r and abs(r["grid_ms"]) > 40 and r["grid_mad_ms"] < 20]
    ours = [r for r in shifted if r["onset_ours"] > r["onset_human"] + 0.03]
    theirs = [r for r in shifted if r["onset_human"] > r["onset_ours"] + 0.03]
    lines.append(f"grids shifted by a constant > 40 ms: {len(shifted)}; on stronger onsets: analysis {len(ours)}, "
                 f"human map {len(theirs)}, unclear {len(shifted) - len(ours) - len(theirs)}")
    lines.append("worst grids (lowest within20); kick / onset = share of grid lines on a kick / mean onset strength, "
                 "analysis vs human:")
    for r in sorted((r for r in rows if "within20" in r), key=lambda r: r["within20"])[:25]:
        k = (f"kick {r['kick_ours']:.2f}/{r['kick_human']:.2f}" if r.get("kick_ours") is not None else "kick -")
        lines.append(f"  {r['label'][:44]:44s} within20 {r['within20']:.2f} grid {r['grid_ms']:+6.1f} ms "
                     f"mad {r['grid_mad_ms']:5.1f} drift {r['drift_ms']:+6.1f} ratio {r['ratio']:<6} {k} "
                     f"onset {r['onset_ours']:.2f}/{r['onset_human']:.2f}")
    lines.append("analysis bar shifted against the human bar (scenes on beat 0, downbeats not):")
    for r in both:
        if r["bar_phase"] != 0:
            lines.append(f"  {r['label'][:48]:48s} bar phase {r['bar_phase']} ({r['bar_phase_share']:.0%})  "
                         f"ratio {r['ratio']}")
    lines.append("sections furthest from the human scenes (lowest on + bar):")
    for r in sorted((r for r in rows if r.get("sec_on") is not None),
                    key=lambda r: r["sec_on"] + r["sec_bar"])[:15]:
        lines.append(f"  {r['label'][:48]:48s} on {r['sec_on']:.2f} beat {r['sec_beat']:.2f} bar {r['sec_bar']:.2f} "
                     f"miss {r['sec_miss']:.2f}  recall4 {r['scene_recall4']:.2f}  ({r['sections']} starts, "
                     f"{r['scenes']} scenes)")
    return "\n".join(lines)


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--song", help="only songs whose title or id matches this regex; prints the boundaries")
    a = p.parse_args()
    rows = []
    for s in ls.songs():
        if a.song and not re.search(a.song, s[0] + " " + s[1], re.I):
            continue
        try:
            r = check_song(*s, verbose=bool(a.song))
        except Exception as ex:  # noqa: BLE001 - a broken map should not stop the check
            print(f"skip {s[1]}: {ex}", file=sys.stderr)
            continue
        if r:
            rows.append(r)
    if a.song:
        return
    os.makedirs(OUT, exist_ok=True)
    keys = list(dict.fromkeys(k for r in rows for k in r))
    with open(os.path.join(OUT, "songs.csv"), "w", newline="") as f:
        w = csv.DictWriter(f, fieldnames=keys)
        w.writeheader()
        w.writerows(rows)
    text = summarise(rows)
    open(os.path.join(OUT, "summary.txt"), "w").write(text + "\n")
    print(text)


if __name__ == "__main__":
    main()
