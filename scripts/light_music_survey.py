#!/usr/bin/env python3
"""Survey how lightshows follow the music: per environment, what the lights do in quiet / mid / loud sections,
over build-ups and on drops, and where in the beat they fire, for the human reference maps the web app holds
(the official game levels and the curated maps, as environment_prior.py reads them) and for maps the generator
made for the same songs, measured the same way so the two can be compared.

    python3 scripts/light_music_survey.py human            # -> work/light-survey/human.json
    python3 scripts/light_music_survey.py gen [--jobs 4]   # generate every song in its human map's environment
                                                           #    (work/light-survey/gen/<song>/), then survey them
    python3 scripts/light_music_survey.py compare [--env RE]   # side-by-side table of human.json and gen.json
    python3 scripts/light_music_survey.py export           # human.json -> src/Abeat.Core/Generation/light-music-prior.json

Every light event is put in its musical context through the song's analysis (work/analysis.json): the section's
energy relative to the song's loudest section (quiet < 0.6, mid, loud >= 0.85), build-ups (the 16 beats before a
drop) and drops (downbeats where the mean energy over 2 s jumps by >= 0.3 into >= 0.6, as SongShape.Drops),
and its place in the beat (on a downbeat, another beat, the off-beat eighth, a sixteenth, a triplet, elsewhere;
from the map's own grid, downbeats from the analysis).

Measured per environment and section class (medians over maps, each map weighs once):
- rate: light events (distinct beat per light / group / basic type) per beat, split into colour (lights going on,
  off, flashing), movement (rotation / translation keyframes, ring spins / zooms) and speed (laser speeds);
- phase: where colour events start in the beat;
- notes: share of colour events on a note (within 1/16 beat), and share of note times that get a colour event;
- lit: share of the time the map's lights (each one it ever lights) are on, white: share of "on" events in white;
- strobe: share of beats with a light switched >= 4 times within the beat;
- colours: changes between the two colours per bar (on events of one light, white not counted);
- movement: moves per bar, share starting on a downbeat, median ease length (beats) and turn size (degrees);
- sections / drops: share of section starts and drops where >= 3 lights change within 1/8 beat, and of drops with
  white (or every light) flashing within half a beat.
"""
import argparse
import collections
import concurrent.futures
import json
import math
import os
import re
import statistics
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import environment_prior as ep  # noqa: E402

ROOT = ep.ROOT
DATA = os.path.join(ROOT, "src", "Abeat.Web", "data")
OUT = os.path.join(ROOT, "work", "light-survey")
CLI = os.path.join(ROOT, "src", "Abeat.Cli", "bin", "Release", "net10.0", "abeat.dll")
CLASSES = ("quiet", "mid", "loud", "build", "drop")
PHASES = ("down", "beat", "8th", "16th", "trip", "other")
LIGHT_TYPES = {0, 1, 2, 3, 4, 6, 7, 10, 11}       # classic basic types that are lights
MOVE_TYPES = {8, 9, 16, 17, 18, 19}                # ring spin / zoom, set pieces
SPEED_TYPES = {12, 13}
DIFF_ORDER = ["ExpertPlus", "Expert", "Hard", "Normal", "Easy"]


# ---------------------------------------------------------------- reading maps

def light_events(j, ls, classic):
    """Uniform light events of one difficulty (+ v4 lightshow): (beat, channel, kind, info). kind is "color"
    (info: (brightness, colour 0/1/2 white or -1, transition)), "move" (info: (axis, value, ease beats)),
    "speed" or "boost". classic: the environment lights through basic events only (group events ignored)."""
    out = []
    v = str(j.get("version") or j.get("_version") or "2")
    src = ls or j

    def basic(t, val, f, b):
        if t in LIGHT_TYPES or (not classic and 0 <= t <= 12 and t not in (5, 8, 9) and val <= 12 and t not in SPEED_TYPES):
            if val == 0:
                out.append((b, ("b", t), "color", (0.0, -1, 0)))
            else:
                col = 2 if val >= 9 else (0 if val >= 5 else 1)
                kind = (val - 1) % 4        # 0 on, 1 flash, 2 fade, 3 transition
                out.append((b, ("b", t), "color", (f if f is not None else 1.0, col, {0: 0, 1: 3, 2: 4, 3: 1}[kind])))
        elif t in MOVE_TYPES:
            out.append((b, ("b", t), "move", (0, val, 0)))
        elif t in SPEED_TYPES:
            out.append((b, ("b", t), "speed", (0, val, 0)))
        elif t == 5:
            out.append((b, ("b", 5), "boost", (val,)))

    if v.startswith("2"):
        for e in j.get("_events", []):
            basic(e.get("_type", 0), e.get("_value", 0), e.get("_floatValue"), e.get("_time", 0))
        return out
    if v.startswith("3"):
        for e in j.get("basicBeatmapEvents", []):
            basic(e.get("et", 0), e.get("i", 0), e.get("f"), e.get("b", 0))
        for e in j.get("colorBoostBeatmapEvents", []):
            out.append((e.get("b", 0), ("b", 5), "boost", (1 if e.get("o") else 0,)))
        if classic:
            return out
        for g in j.get("lightColorEventBoxGroups", []):
            for box in g.get("e", []):
                for e in box.get("e", []):
                    out.append((g.get("b", 0) + e.get("b", 0), ("g", g.get("g", 0)), "color",
                                (e.get("s", 1), e.get("c", 0), e.get("i", 0), e.get("f", 0), box.get("w", 0))))
        for key, kind, field in (("lightRotationEventBoxGroups", "rot", "r"), ("lightTranslationEventBoxGroups", "tra", "t")):
            for g in j.get(key, []):
                for box in g.get("e", []):
                    evs = sorted(box.get("l", []), key=lambda e: e.get("b", 0))
                    for k, e in enumerate(evs):
                        if e.get("p", 0) == 1:
                            continue          # extend: holds the previous value
                        nxt = evs[k + 1].get("b", 0) - e.get("b", 0) if k + 1 < len(evs) else 0
                        out.append((g.get("b", 0) + e.get("b", 0), ("g", g.get("g", 0), kind, box.get("a", 0)), "move",
                                    (box.get("a", 0), e.get(field, 0), e.get("e", -1), box.get("w", 0))))
        return out
    # v4
    data = src.get("basicEventsData", [])
    for e in src.get("basicEvents", []):
        d = data[e.get("i", 0)] if e.get("i", 0) < len(data) else {}
        basic(d.get("t", 0), d.get("i", 0), d.get("f"), e.get("b", 0))
    bdata = src.get("colorBoostEventsData", [])
    for e in src.get("colorBoostEvents", []):
        d = bdata[e.get("i", 0)] if e.get("i", 0) < len(bdata) else {}
        out.append((e.get("b", 0), ("b", 5), "boost", (d.get("b", 0),)))
    if classic:
        return out
    cboxes, rboxes, tboxes = src.get("lightColorEventBoxes", []), src.get("lightRotationEventBoxes", []), src.get("lightTranslationEventBoxes", [])
    cev, rev, tev = src.get("lightColorEvents", []), src.get("lightRotationEvents", []), src.get("lightTranslationEvents", [])
    for g in src.get("eventBoxGroups", []):
        gid, typ, gb = g.get("g", 0), g.get("t", 1), g.get("b", 0)
        for box in g.get("e", []):
            bi = box.get("e", 0)
            if typ == 1 and bi < len(cboxes):
                for x in box.get("l", []):
                    if x.get("i", 0) < len(cev):
                        e = cev[x.get("i", 0)]
                        out.append((gb + x.get("b", 0), ("g", gid), "color",
                                    (e.get("b", 1), e.get("c", 0), e.get("p", 0), e.get("f", 0), cboxes[bi].get("w", 0))))
            elif typ in (2, 3):
                boxes, evs_all, field = (rboxes, rev, "r") if typ == 2 else (tboxes, tev, "t")
                if bi >= len(boxes):
                    continue
                items = sorted((x for x in box.get("l", []) if x.get("i", 0) < len(evs_all)), key=lambda x: x.get("b", 0))
                for k, x in enumerate(items):
                    e = evs_all[x.get("i", 0)]
                    if e.get("p", 0) == 1:
                        continue
                    out.append((gb + x.get("b", 0), ("g", gid, "rot" if typ == 2 else "tra", boxes[bi].get("a", 0)), "move",
                                (boxes[bi].get("a", 0), e.get(field, 0), e.get("e", -1), boxes[bi].get("w", 0))))
    return out


def bpm_changes(j, ls, info_bpm):
    v = str(j.get("version") or j.get("_version") or "2")
    if v.startswith("2"):
        vals = [e.get("_BPM") or e.get("_bpm") for e in j.get("_BPMChanges", [])]
        vals += [e.get("_floatValue") for e in j.get("_events", []) if e.get("_type") == 100]
    elif v.startswith("3"):
        vals = [e.get("m") for e in j.get("bpmEvents", [])]
    else:
        vals = []
    return any(x and abs(x - info_bpm) > 0.01 for x in vals)


def note_beats(j):
    bs = [n.get("_time", 0) for n in j.get("_notes", []) if n.get("_type", 0) != 3]
    bs += [n.get("b", 0) for n in j.get("colorNotes", [])]
    return sorted(set(round(b, 4) for b in bs))


def pick_difficulty(files, env):
    """(difficulty json, lightshow json, characteristic+difficulty) of the hardest Standard difficulty played in env."""
    f = ep.ci(files)
    if "info.dat" not in f:
        return None
    info = json.loads(f["info.dat"].decode("utf-8-sig"))
    cands = []
    if "_difficultyBeatmapSets" in info:
        names = info.get("_environmentNames") or []
        for s in info["_difficultyBeatmapSets"]:
            if s["_beatmapCharacteristicName"] != "Standard":
                continue
            for d in s["_difficultyBeatmaps"]:
                idx = d.get("_environmentNameIdx")
                e = names[idx] if idx is not None and idx < len(names) else info.get("_environmentName")
                fn = d["_beatmapFilename"].lower()
                if e == env and fn in f:
                    cands.append((d["_difficulty"], fn, None))
    else:
        names = info.get("environmentNames") or []
        for d in info.get("difficultyBeatmaps", []):
            if d.get("characteristic", "Standard") != "Standard":
                continue
            idx = d.get("environmentNameIdx", 0)
            if idx < len(names) and names[idx] == env:
                fn, ln = d.get("beatmapDataFilename", "").lower(), d.get("lightshowDataFilename", "").lower()
                if fn in f:
                    cands.append((d.get("difficulty"), fn, ln if ln in f else None))
    if not cands:
        return None
    cands.sort(key=lambda c: DIFF_ORDER.index(c[0]) if c[0] in DIFF_ORDER else 9)
    d, fn, ln = cands[0]
    return json.loads(f[fn].decode("utf-8-sig")), json.loads(f[ln].decode("utf-8-sig")) if ln else None, d


def main_environment(files):
    f = ep.ci(files)
    if "info.dat" not in f:
        return None
    info = json.loads(f["info.dat"].decode("utf-8-sig"))
    if "_difficultyBeatmapSets" in info:
        return info.get("_environmentName")
    names = info.get("environmentNames") or []
    return names[0] if names else None


# ---------------------------------------------------------------- musical context

class Context:
    def __init__(self, a):
        self.a = a
        self.beats = a["tempo"]["beats"]
        self.downbeats = a["tempo"]["downbeats"]
        self.secs = a["sections"]
        mx = max((s["energy"] for s in self.secs), default=1) or 1
        self.rel = [s["energy"] / mx for s in self.secs]
        en, hop = a["energy"]["values"], a["energy"]["hopSec"]
        self.en, self.hop = en, hop

        def mean(t0, t1):
            i0, i1 = max(0, int(t0 / hop)), min(len(en), int(t1 / hop))
            return sum(en[i0:i1]) / (i1 - i0) if i1 > i0 else 0

        self.drops = []
        for db in self.downbeats:
            after, before = mean(db, db + 2), mean(db - 2, db)
            if after - before >= 0.3 and after >= 0.6 and (not self.drops or db - self.drops[-1] > 16 * self.beat_len(db)):
                self.drops.append(db)
        self.builds = [(d - 16 * self.beat_len(d), d) for d in self.drops]

    def beat_len(self, t):
        bpm = self.a["tempo"]["bpm"]
        return 60 / bpm

    def section_of(self, t):
        for i, s in enumerate(self.secs):
            if s["start"] <= t < s["end"]:
                return i
        return len(self.secs) - 1 if self.secs and t >= self.secs[-1]["end"] else None

    def cls(self, t):
        bl = self.beat_len(t)
        for d in self.drops:
            if d - 0.25 * bl <= t < d + 4 * bl:
                return "drop"
        for b0, b1 in self.builds:
            if b0 <= t < b1 - 0.25 * bl:
                return "build"
        i = self.section_of(t)
        if i is None:
            return None
        r = self.rel[i]
        return "loud" if r >= 0.85 else "mid" if r >= 0.6 else "quiet"

    def is_downbeat(self, t, tol=0.06):
        import bisect
        k = bisect.bisect_left(self.downbeats, t)
        return any(0 <= i < len(self.downbeats) and abs(self.downbeats[i] - t) < tol for i in (k - 1, k))


KINDS = ("off", "on", "flash", "fade", "trans", "extend", "strobe")
GAPS = ("<1/4", "1/4", "1/2", "1", "2", "4", ">4")


def gap_class(d):
    """Gap between a light's consecutive events in beats, to the nearest power of two (1/4 .. 4)."""
    if d < 0.19:
        return "<1/4"
    if d > 6:
        return ">4"
    k = round(math.log2(d))
    return {-2: "1/4", -1: "1/2", 0: "1", 1: "2", 2: "4"}[max(-2, min(2, k))]


class NullContext:
    """For maps without an analysed song: every beat counts as one class ("loud"), downbeats every four beats
    of the map's grid, no sections or drops."""
    secs, drops = [], []

    def __init__(self, bpm, offset=0.0):
        self.bpm, self.offset = bpm, offset

    def cls(self, t):
        return "loud"

    def is_downbeat(self, t, tol=0.06):
        b = (t - self.offset) * self.bpm / 60
        return abs(b / 4 - round(b / 4)) * 4 < tol * self.bpm / 60


def phase(beat, t, ctx):
    fr = beat % 1
    d = min(fr, 1 - fr)
    if d < 0.06:
        return "down" if ctx.is_downbeat(t) else "beat"
    if abs(fr - 0.5) < 0.06:
        return "8th"
    if min(abs(fr - 0.25), abs(fr - 0.75)) < 0.05:
        return "16th"
    if min(abs(fr - 1 / 3), abs(fr - 2 / 3)) < 0.04:
        return "trip"
    return "other"


# ---------------------------------------------------------------- per-map measures

def measure(events, notes, bpm, offset, ctx, classic):
    """Per-class measures of one map. Time of beat b: b * 60 / bpm + offset."""
    sec = lambda b: b * 60 / bpm + offset
    first, last = (notes[0], notes[-1]) if notes else (0, 0)
    if last - first < 32:
        return None
    # beats of playing time per class (sampled every quarter beat between the first and last note)
    span = collections.Counter()
    b = first
    while b < last:
        c = ctx.cls(sec(b))
        if c:
            span[c] += 0.25
        b += 0.25
    play = [e for e in events if first - 1 <= e[0] <= last + 1]
    m = {c: collections.Counter() for c in CLASSES}
    ph = {c: collections.Counter() for c in CLASSES}
    by_ch = collections.defaultdict(list)
    for e in play:
        by_ch[(e[1], e[2])].append(e)
    distinct = collections.defaultdict(set)     # (class, kind) -> {(channel, beat)}
    gaps = {c: collections.Counter() for c in CLASSES}
    mph = {c: collections.Counter() for c in CLASSES}
    color_times = set()
    kinds = {c: collections.Counter() for c in CLASSES}
    for (ch, kind), evs in by_ch.items():
        for e in evs:
            c = ctx.cls(sec(e[0]))
            if not c:
                continue
            key = (ch, round(e[0], 3))
            if key in distinct[(c, kind)]:
                continue
            distinct[(c, kind)].add(key)
            if kind == "color":
                br, trans = e[3][0], e[3][2]
                kinds[c]["off" if br <= ep.LIT and trans != 1 else
                         {0: "on", 1: "trans", 2: "extend", 3: "flash", 4: "fade"}.get(trans, "on")] += 1
                if len(e[3]) > 3 and e[3][3]:
                    kinds[c]["strobe"] += 1
                ph[c][phase(e[0], sec(e[0]), ctx)] += 1
                color_times.add(round(e[0], 3))
            elif kind == "move":
                mph[c][phase(e[0], sec(e[0]), ctx)] += 1
        if kind == "color":
            bts = sorted({round(e[0], 3) for e in evs})
            for b0, b1 in zip(bts, bts[1:]):
                c = ctx.cls(sec(b1))
                if c:
                    gaps[c][gap_class(b1 - b0)] += 1
    res = {}
    note_set = notes
    import bisect

    def near_note(bt, tol=1 / 16):
        k = bisect.bisect_left(note_set, bt - tol)
        return k < len(note_set) and note_set[k] <= bt + tol

    color_sorted = sorted(color_times)

    def near_color(bt, tol=1 / 16):
        k = bisect.bisect_left(color_sorted, bt - tol)
        return k < len(color_sorted) and color_sorted[k] <= bt + tol

    # lit / strobe / colour changes per class from colour timelines per channel
    lit_t, white_on, all_on = collections.Counter(), collections.Counter(), collections.Counter()
    strobe_beats, beats_seen = collections.Counter(), collections.Counter()
    col_changes = collections.Counter()
    chan_count = 0
    switch_per_beat = collections.defaultdict(collections.Counter)  # class -> {(ch, beat int): n}
    for (ch, kind), evs in by_ch.items():
        if kind != "color":
            continue
        evs = sorted(evs, key=lambda e: e[0])
        if not any(e[3][0] > ep.LIT for e in evs):
            continue
        chan_count += 1
        last_col, level, k = None, 0.0, 0
        fade = 1.5 * bpm / 60
        steps = []
        for e in evs:
            br, col, trans = e[3][0], e[3][1], e[3][2]
            if trans == 2 and steps:          # extend
                br = steps[-1][1]
            steps.append((e[0], br))
            if trans == 4:                     # basic fade: dark after 1.5 s
                steps.append((e[0] + fade, 0.0))
            elif trans == 3:                   # basic flash: back to on level ~ hold
                pass
            c = ctx.cls(sec(e[0]))
            if c and br > ep.LIT:
                all_on[c] += 1
                if col == 2:
                    white_on[c] += 1
                elif col in (0, 1):
                    if last_col is not None and col != last_col:
                        col_changes[c] += 1
                    last_col = col
            if c:
                switch_per_beat[c][(ch, int(e[0]))] += 1
        steps.sort()
        b = first
        while b < last:
            while k < len(steps) and steps[k][0] <= b:
                level = steps[k][1]
                k += 1
            c = ctx.cls(sec(b))
            if c:
                lit_t[c] += 0.25 * (level > ep.LIT)
            b += 0.25
    for c in CLASSES:
        strobe_beats[c] = len({bt for (ch, bt), n in switch_per_beat[c].items() if n >= 4})
    # reach: how far a moving group is from its usual pose (the median of its keyframes) as a share of the
    # furthest it goes (90th percentile of those distances), per class
    reach = {c: collections.defaultdict(list) for c in CLASSES}
    for (ch, kind), evs in by_ch.items():
        if kind != "move" or ch[0] != "g" or len(evs) < 8:
            continue
        rot = ch[2] == "rot"
        vals = [((e[3][1] + 180) % 360 - 180) if rot else e[3][1] for e in evs]
        home = statistics.median(vals)
        dev = [abs(((v - home) + 180) % 360 - 180) if rot else abs(v - home) for v in vals]
        scale = sorted(dev)[int(0.9 * (len(dev) - 1))]
        if scale < (1 if rot else 1e-3):
            continue
        for e, d in zip(evs, dev):
            c = ctx.cls(sec(e[0]))
            if c:
                reach[c]["rot" if rot else "tra"].append(min(1.0, d / scale))
    # moves
    move_info = collections.defaultdict(list)
    for (ch, kind), evs in by_ch.items():
        if kind != "move" or ch[0] != "g":
            continue
        evs = sorted(evs, key=lambda e: e[0])
        for e0, e1 in zip(evs, evs[1:]):
            c = ctx.cls(sec(e1[0]))
            if not c:
                continue
            dur = e1[0] - e0[0]
            if ch[2] == "rot":
                d = abs(((e1[3][1] - e0[3][1]) + 180) % 360 - 180)
                if d > 0.5:
                    move_info[c].append(("rot", min(dur, 16), d, ctx.is_downbeat(sec(e1[0]))))
            else:
                if abs(e1[3][1] - e0[3][1]) > 1e-3:
                    move_info[c].append(("tra", min(dur, 16), abs(e1[3][1] - e0[3][1]), ctx.is_downbeat(sec(e1[0]))))
    for c in CLASSES:
        n = span[c]
        if n < 8:
            continue
        r = {}
        r["beats"] = n
        col_n = len(distinct[(c, "color")])
        r["color_rate"] = col_n / n
        r["move_rate"] = len(distinct[(c, "move")]) / n
        r["speed_rate"] = len(distinct[(c, "speed")]) / n
        tot = sum(ph[c].values())
        if tot >= 8:
            r["phase"] = {p: ph[c][p] / tot for p in PHASES}
        tot = sum(v for k, v in kinds[c].items() if k != "strobe")
        if tot >= 8:
            r["kind"] = {k: kinds[c][k] / tot for k in KINDS}
        tot = sum(mph[c].values())
        if tot >= 8:
            r["move_phase"] = {p: mph[c][p] / tot for p in PHASES}
        tot = sum(gaps[c].values())
        if tot >= 8:
            r["gap"] = {g: gaps[c][g] / tot for g in GAPS}
        evc = [bt for (ch, bt) in distinct[(c, "color")]]
        if evc:
            r["on_note"] = sum(near_note(bt) for bt in evc) / len(evc)
        nts = [bt for bt in notes if ctx.cls(sec(bt)) == c]
        if nts:
            r["note_lit"] = sum(near_color(bt) for bt in nts) / len(nts)
        if chan_count:
            r["lit"] = lit_t[c] / n / chan_count
            r["strobe"] = strobe_beats[c] / n
        if all_on[c] >= 4:
            r["white"] = white_on[c] / all_on[c]
        r["color_changes_per_bar"] = col_changes[c] / n * 4 / max(1, chan_count)
        mv = move_info[c]
        if mv:
            r["moves_per_bar"] = len(mv) / n * 4
            r["move_down"] = sum(x[3] for x in mv) / len(mv)
            r["move_len"] = statistics.median(x[1] for x in mv)
            rots = [x[2] for x in mv if x[0] == "rot"]
            if rots:
                r["turn_deg"] = statistics.median(rots)
                r["rot_len"] = statistics.median(x[1] for x in mv if x[0] == "rot")
            tras = [x[1] for x in mv if x[0] == "tra"]
            if tras:
                r["tra_len"] = statistics.median(tras)
        for kind in ("rot", "tra"):
            if len(reach[c][kind]) >= 4:
                r[f"{kind}_reach"] = statistics.mean(reach[c][kind])
        res[c] = r
    # section starts and drops: how many lights change at once

    def hits_at(t):
        b0 = (t - offset) * bpm / 60
        return len({e[1] for e in play if e[2] in ("color", "move") and abs(e[0] - b0) <= 0.125})

    sec_starts = [s["start"] for s in ctx.secs[1:] if sec(first) < s["start"] < sec(last)]
    if sec_starts:
        res["section_hit"] = sum(hits_at(t) >= 3 for t in sec_starts) / len(sec_starts)
        res["section_lights"] = statistics.median(hits_at(t) for t in sec_starts)
    drops = [d for d in ctx.drops if sec(first) < d < sec(last)]
    if drops:
        res["drop_hit"] = sum(hits_at(t) >= 3 for t in drops) / len(drops)

        def white_at(t):
            b0 = (t - offset) * bpm / 60
            return any(e[2] == "color" and e[3][1] == 2 and e[3][0] > ep.LIT and abs(e[0] - b0) <= 0.5 for e in play)
        res["drop_white"] = sum(white_at(t) for t in drops) / len(drops)
    res["lights"] = chan_count
    return res


# ---------------------------------------------------------------- drivers

def songs(data_dir=DATA):
    """(song id, label, files, analysis, meta) of every reference song with an analysis."""
    out = []
    for pat, kind in ((ep.GAME_FOLDERS, "game"), (ep.CURATED_FOLDERS, "curated")):
        folders = {f["id"]: f for f in json.load(open(os.path.join(data_dir, "folders.json")))}

        def path(i):
            parts = []
            while i:
                parts.append(folders[i]["name"])
                i = folders[i]["parentId"]
            return "/".join(reversed(parts))
        for song in sorted(os.listdir(os.path.join(data_dir, "songs"))):
            d = os.path.join(data_dir, "songs", song)
            try:
                meta = json.load(open(os.path.join(d, "meta.json")))
            except (OSError, ValueError):
                continue
            fid = meta.get("folderId")
            if fid not in folders or not re.search(pat, path(fid)) or not os.path.isdir(os.path.join(d, "reference")):
                continue
            ap = os.path.join(d, "work", "analysis.json")
            if not os.path.exists(ap):
                continue
            ref = os.path.join(d, "reference")
            files = {n: open(os.path.join(ref, n), "rb").read() for n in os.listdir(ref) if n.lower().endswith(".dat")}
            out.append((song, f"{kind}:{meta.get('title') or song}", files, ap))
    return out


def survey_one(song, label, files, ap, gen_dir=None):
    env = main_environment(files)
    if not env or env not in ep.ENVIRONMENTS:
        return None
    a = json.load(open(ap))
    ctx = Context(a)
    classic = ep.ENVIRONMENTS.index(env) < ep.ENVIRONMENTS.index("WeaveEnvironment")
    if gen_dir:
        gd = os.path.join(gen_dir, song)
        if not os.path.exists(os.path.join(gd, "Info.dat")):
            return None
        gfiles = {n: open(os.path.join(gd, n), "rb").read() for n in os.listdir(gd) if n.lower().endswith(".dat")}
        picked = pick_difficulty(gfiles, env)
        if not picked:
            return None
        j, ls, diff = picked
        bpm, offset = ep.bpm_of(gfiles), 0.0
    else:
        picked = pick_difficulty(files, env)
        if not picked:
            return None
        j, ls, diff = picked
        bpm, offset = ep.bpm_of(files), a["audio"].get("padSec", 0)
        if bpm_changes(j, ls, bpm):
            return None
    evs = light_events(j, ls, classic)
    m = measure(evs, note_beats(j), bpm, offset, ctx, classic)
    if not m:
        return None
    return {"song": song, "label": label, "env": env, "diff": diff, "m": m}


def aggregate(rows):
    by_env = collections.defaultdict(list)
    for r in rows:
        by_env[r["env"]].append(r["m"])
    out = {}
    for env, ms in sorted(by_env.items()):
        e = {"maps": len(ms)}
        for c in CLASSES:
            per = [m[c] for m in ms if c in m]
            if not per:
                continue
            agg = {"maps": len(per)}
            keys = {k for p in per for k in p if k not in ("phase", "move_phase", "gap", "kind")}
            for k in sorted(keys):
                vals = [p[k] for p in per if k in p]
                if vals:
                    agg[k] = round(statistics.median(vals), 3)
            for key, names in (("phase", PHASES), ("move_phase", PHASES), ("gap", GAPS), ("kind", KINDS)):
                phs = [p[key] for p in per if key in p]
                if phs:
                    agg[key] = {q: round(statistics.mean(p[q] for p in phs), 3) for q in names}
            e[c] = agg
        for k in ("section_hit", "section_lights", "drop_hit", "drop_white", "lights"):
            vals = [m[k] for m in ms if k in m]
            if vals:
                e[k] = round(statistics.median(vals), 3)
        out[env] = e
    return out


def run_survey(gen_dir=None):
    rows = []
    for s in songs():
        try:
            r = survey_one(*s, gen_dir=gen_dir)
        except Exception as ex:  # noqa: BLE001 - a broken map should not stop the survey
            print(f"skip {s[1]}: {ex}", file=sys.stderr)
            continue
        if r:
            rows.append(r)
    return rows


def generate(jobs, only_env=None, limit=None, gen=None):
    gen = gen or os.path.join(OUT, "gen")
    os.makedirs(gen, exist_ok=True)
    todo = []
    per_env = collections.Counter()
    for song, label, files, ap in songs():
        env = main_environment(files)
        if not env or env not in ep.ENVIRONMENTS or (only_env and not re.search(only_env, env)):
            continue
        if limit and per_env[env] >= limit:
            continue
        per_env[env] += 1
        todo.append((song, env, os.path.dirname(ap)))

    def one(t):
        song, env, work = t
        out = os.path.join(gen, song)
        r = subprocess.run(["dotnet", CLI, "generate", work, "-d", "expertplus", "--environment", env, "-o", out, "--no-zip"],
                           capture_output=True, text=True)
        if r.returncode:
            return f"FAILED {song} {env}: {r.stderr.strip()[-200:]}"
        for n in os.listdir(out):
            if n.lower().endswith((".egg", ".ogg", ".jpg", ".png")):
                os.remove(os.path.join(out, n))
        return None

    with concurrent.futures.ThreadPoolExecutor(jobs) as ex:
        for k, err in enumerate(ex.map(one, todo)):
            if err:
                print(err, file=sys.stderr)
            if k % 20 == 0:
                print(f"generated {k + 1}/{len(todo)}", file=sys.stderr, flush=True)


def fmt(v, pct=True):
    if v is None:
        return "   -"
    return f"{v * 100:4.0f}" if pct else f"{v:4.2f}"


def compare(env_re=None, name="gen"):
    hr = json.load(open(os.path.join(OUT, "human.json")))["rows"]
    gr = json.load(open(os.path.join(OUT, f"{name}.json")))["rows"]
    common = {r["song"] for r in hr} & {r["song"] for r in gr}   # the same songs on both sides
    h = aggregate([r for r in hr if r["song"] in common])
    g = aggregate([r for r in gr if r["song"] in common])
    cols = [("color_rate", "col/b", False), ("move_rate", "mov/b", False), ("lit", "lit%", True), ("white", "wht%", True),
            ("strobe", "strb%", True), ("on_note", "onN%", True), ("note_lit", "Nlit%", True),
            ("color_changes_per_bar", "chg/bar", False), ("moves_per_bar", "mv/bar", False), ("move_down", "mvDn%", True),
            ("move_len", "mvLen", False), ("turn_deg", "turn", False)]
    for env in sorted(set(h) | set(g)):
        if env_re and not re.search(env_re, env):
            continue
        he, ge = h.get(env, {}), g.get(env, {})
        print(f"\n== {env}  human maps {he.get('maps', 0)}, ours {ge.get('maps', 0)}  lights {he.get('lights')} / {ge.get('lights')}"
              f"  section hit {fmt(he.get('section_hit'))} / {fmt(ge.get('section_hit'))}"
              f"  drop hit {fmt(he.get('drop_hit'))} / {fmt(ge.get('drop_hit'))}  drop white {fmt(he.get('drop_white'))} / {fmt(ge.get('drop_white'))}")
        print("class    " + " ".join(f"{n:>11}" for _, n, _ in cols))
        for c in CLASSES:
            hc, gc = he.get(c), ge.get(c)
            if not hc and not gc:
                continue
            hc, gc = hc or {}, gc or {}
            cells = []
            for k, _, p in cols:
                a, b = hc.get(k), gc.get(k)
                if p:
                    cells.append(f"{'-' if a is None else f'{a * 100:.0f}':>5}/{'-' if b is None else f'{b * 100:.0f}':<5}")
                else:
                    cells.append(f"{'-' if a is None else f'{a:.2f}':>5}/{'-' if b is None else f'{b:.2f}':<5}")
            print(f"{c:<8} " + " ".join(cells))
        for key, names in (("phase", PHASES), ("gap", GAPS), ("kind", KINDS), ("move_phase", PHASES)):
            for c in CLASSES:
                hp, gp = (he.get(c) or {}).get(key), (ge.get(c) or {}).get(key)
                if hp or gp:
                    hp, gp = hp or {}, gp or {}
                    print(f"  {key:<10} {c:<6}" + " ".join(f"{q}:{fmt(hp.get(q)).strip()}/{fmt(gp.get(q)).strip()}" for q in names))


PRIOR = os.path.join(ROOT, "src", "Abeat.Core", "Generation", "light-music-prior.json")
MIN_MAPS = 3


def export():
    """Writes the generator's prior from human.json: per environment with >= MIN_MAPS maps (else the median of its
    lighting system's environments, "_classic" / "_groups") and section class the measures the lightshows follow."""
    rows = json.load(open(os.path.join(OUT, "human.json")))["rows"]
    envs = aggregate(rows)
    weave = ep.ENVIRONMENTS.index("WeaveEnvironment")

    def entry(e):
        out = {"maps": e["maps"], "dropWhite": e.get("drop_white", 0)}
        for c in CLASSES:
            x = e.get(c)
            if not x:
                continue
            k = x.get("kind", {})
            out[c] = {"colorRate": x.get("color_rate", 0), "lit": x.get("lit", 0), "white": x.get("white", 0),
                      "strobe": x.get("strobe", 0), "colorChanges": x.get("color_changes_per_bar", 0),
                      "moveRate": x.get("move_rate", 0), "rotationGap": x.get("rot_len"), "translationGap": x.get("tra_len"),
                      "noteLit": x.get("note_lit", 1), "rotationReach": x.get("rot_reach"), "translationReach": x.get("tra_reach"),
                      "off": k.get("off", 0), "on": k.get("on", 0), "flash": k.get("flash", 0), "fade": k.get("fade", 0),
                      "transition": k.get("trans", 0)}
        return out

    out = {}
    for env, e in envs.items():
        if e["maps"] >= MIN_MAPS:
            out[env] = entry(e)
    full = dict(out)
    for name, pick in (("_classic", lambda i: i < weave), ("_groups", lambda i: i >= weave)):
        members = [out[env] for env in out if not env.startswith("_") and pick(ep.ENVIRONMENTS.index(env))]
        fb = {"maps": sum(m["maps"] for m in members), "dropWhite": round(statistics.median(m["dropWhite"] for m in members), 3)}
        for c in CLASSES:
            per = [m[c] for m in members if c in m]
            fb[c] = {k: round(statistics.median(v for v in (p[k] for p in per) if v is not None), 3)
                     for k in per[0] if any(p[k] is not None for p in per)}
        out[name] = fb
    # environments with fewer analysed maps: their own maps weigh n / (n + MIN_MAPS) against the system median,
    # which is scaled by the environment's style measured context-free (every beat one class) on all its maps
    # the app and the BeatSaver survey cache hold, against the same measure of the system's environments
    flat = flat_survey()
    for name, pick in (("_classic", lambda i: i < weave), ("_groups", lambda i: i >= weave)):
        sysflat = {}
        for k in RATIO_KEYS:
            vals = [flat[env][k] for env in full if env in flat and k in flat[env] and pick(ep.ENVIRONMENTS.index(env))]
            if vals:
                sysflat[k] = statistics.median(vals)
        out[name]["flatMaps"] = len([env for env in full if env in flat and pick(ep.ENVIRONMENTS.index(env))])
        for env in ep.ENVIRONMENTS:
            if env in full or not pick(ep.ENVIRONMENTS.index(env)):
                continue
            own = envs.get(env)
            n = own["maps"] if own else 0
            fl = flat.get(env)
            if not n and not fl:
                continue
            w = n / (n + MIN_MAPS)
            mine = entry(own) if own else {}
            res = {"maps": n, "flatMaps": fl["maps"] if fl else 0,
                   "dropWhite": round(w * mine.get("dropWhite", 0) + (1 - w) * out[name]["dropWhite"], 3)}
            for c in CLASSES:
                base, m = out[name].get(c, {}), mine.get(c, {})
                cell = {}
                for k, v in base.items():
                    r = 1.0
                    if fl and k in RATIO_KEYS and fl.get(k) is not None and sysflat.get(k):
                        r = min(3.0, max(1 / 3, fl[k] / sysflat[k]))
                    elif fl and k in RATIO_KEYS and k in SHARE_KEYS and fl.get(k) is not None and not sysflat.get(k):
                        r = None
                    sv = fl[k] if r is None else v * r
                    if k in SHARE_KEYS:
                        sv = min(1.0, sv)
                    mv = m.get(k)
                    cell[k] = round(w * mv + (1 - w) * sv if mv is not None else sv, 3)
                res[c] = cell
            out[env] = res
    json.dump(out, open(PRIOR, "w"), indent=1, sort_keys=True)
    print(f"{len(out) - 2} environments + 2 fallbacks -> {PRIOR}", file=sys.stderr)


RATIO_KEYS = ("colorRate", "lit", "white", "strobe", "colorChanges", "moveRate", "rotationGap", "translationGap", "noteLit",
              "off", "on", "flash", "fade", "transition")
SHARE_KEYS = ("lit", "white", "strobe", "noteLit", "off", "on", "flash", "fade", "transition")


def flat_survey():
    """{environment: medians of the context-free measures} over every map the app and the survey cache hold."""
    per = collections.defaultdict(list)
    seen = set()
    sources = [(key, files) for _, key, files in ep.app_maps(DATA, ep.GAME_FOLDERS, "game") + ep.app_maps(DATA, ep.CURATED_FOLDERS, "curated")]
    if os.path.isdir(ep.CACHE):
        for key in sorted(os.listdir(ep.CACHE)):
            d = os.path.join(ep.CACHE, key)
            if os.path.isdir(d):
                sources.append((key, {n: open(os.path.join(d, n), "rb").read() for n in os.listdir(d) if n.lower().endswith(".dat")}))
    for key, files in sources:
        if key and key in seen:
            continue
        if key:
            seen.add(key)
        try:
            env = main_environment(files)
            if not env or env not in ep.ENVIRONMENTS:
                continue
            picked = pick_difficulty(files, env)
            if not picked:
                continue
            j, ls, _ = picked
            bpm = ep.bpm_of(files)
            classic = ep.ENVIRONMENTS.index(env) < ep.ENVIRONMENTS.index("WeaveEnvironment")
            m = measure(light_events(j, ls, classic), note_beats(j), bpm, 0.0, NullContext(bpm), classic)
        except Exception as ex:  # noqa: BLE001
            print(f"skip {key}: {ex}", file=sys.stderr)
            continue
        if m and "loud" in m:
            x = m["loud"]
            k = x.get("kind", {})
            per[env].append({"colorRate": x.get("color_rate"), "lit": x.get("lit"), "white": x.get("white"), "strobe": x.get("strobe"),
                             "colorChanges": x.get("color_changes_per_bar"), "moveRate": x.get("move_rate"),
                             "rotationGap": x.get("rot_len"), "translationGap": x.get("tra_len"), "noteLit": x.get("note_lit"),
                             "off": k.get("off"), "on": k.get("on"), "flash": k.get("flash"), "fade": k.get("fade"), "transition": k.get("trans")})
    out = {}
    for env, rows in per.items():
        e = {"maps": len(rows)}
        for k in RATIO_KEYS:
            vals = [r[k] for r in rows if r.get(k) is not None]
            if vals:
                e[k] = statistics.median(vals)
        out[env] = e
    return out


def main():
    p = argparse.ArgumentParser()
    p.add_argument("cmd", choices=["human", "gen", "survey-gen", "compare", "export"])
    p.add_argument("--jobs", type=int, default=4)
    p.add_argument("--env")
    p.add_argument("--limit", type=int)
    p.add_argument("--name", default="gen", help="generated maps folder and survey name under work/light-survey")
    a = p.parse_args()
    os.makedirs(OUT, exist_ok=True)
    if a.cmd == "compare":
        return compare(a.env, a.name)
    if a.cmd == "export":
        return export()
    gen_dir = os.path.join(OUT, a.name) if a.cmd in ("gen", "survey-gen") else None
    if a.cmd == "gen":
        generate(a.jobs, a.env, a.limit, gen_dir)
    rows = run_survey(gen_dir)
    name = f"{a.name}.json" if gen_dir else "human.json"
    json.dump({"rows": rows, "envs": aggregate(rows)}, open(os.path.join(OUT, name), "w"), indent=1)
    print(f"{len(rows)} maps -> {os.path.join(OUT, name)}", file=sys.stderr)


if __name__ == "__main__":
    main()
