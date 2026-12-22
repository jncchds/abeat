# ABeat design

Authoritative design notes. Keep in sync with the code after architectural changes.

## Pipeline

1. **Input**: uploaded audio file or a link (YouTube / YouTube Music via yt-dlp). Links store the
   page URL; metadata comes from YouTube Music fields or an "Artist - Title [junk]" title parse.
2. **Analysis** (`analysis/`, Python, run as a subprocess by `AnalysisRunner`):
   - beat tracking: beat_this (neural) or librosa; constant-BPM grid fitted over the whole song
     (mean inlier interval, outlier-robust least squares), rounded to 0.5 BPM when equivalent
   - with stems, tempo comes from the drum stem (`tempo.drum_tempo`; stems are separated on the unpadded
     audio before the tempo step, cached padded stems are trimmed by their extra leading samples):
     the constant grid is the BPM/phase that puts the most kick-weighted attack energy on beats and
     off-beats (`fit_drum_grid`, round BPM kept within 0.2 %); `track_bars` follows tempo changes by DP
     over (bar boundary, bar length) scoring the drum energy at each bar's 16ths (beats 1, 8ths .5,
     16ths .2) with a cost on bar-length *changes* (lam 100), so a sudden slow-down that ramps back up is
     cheap while off-beat or doubled bars are not; knots merge into segments within 5 ms. Rolls, fills
     and drumless stretches give the DP nothing to lock to, and it bent the tempo through them
     (Bangaranga's intro at 172 BPM): `settle_unsupported` keeps a stretch of bars > 3 % off the song's
     tempo only when it puts >= 2x the drum energy per bar on its 16ths that steady bars would (real
     slow-downs ~3x, the intro 1.4x); otherwise every 4th beat-tracker beat (on the whole mix) replaces
     it when those join the neighbouring knots within 60 ms in whole bars without skipped or doubled
     beats, a lead-in without them gets steady bars back from where the tempo settles, and anything else
     stays as tracked (a steady fill between the same knots fitted the taps worse). Auto takes the
     map only when it puts >= 15 % more drum energy on the beats than one BPM (steady songs <= 3 %, Dara -
     Bangaranga 38 %, Coldplay - Paradise live 45 %), and falls back to the tracker path below when
     drums are in < 30 % of bars. Checked against two tap-along runs per song and strong drum onsets:
     Everlasting (steady 140, the tracker path had made 38 tempo changes) taps 43 -> 27 ms from the grid,
     strong drum hits on a 16th slot (+-15 ms) 41 -> 100 %; Bangaranga taps 48 -> 32 ms, hits 29 -> 87 %;
     Paradise hits 64 -> 95 % (human notes 17 -> 18 ms)
   - variable tempo without stems (`--tempo auto|constant|variable`, `tempo.fit_tempo_map`): tracked beats are numbered
     (`index_beats`: the period follows the kept beats, clipped to -20/+25 % of the song's median, so
     stretches tracked at double tempo or on off-beats don't add beats), a piecewise-linear time-vs-beat
     curve with a knot per bar is fitted (IRLS, mis-tracked beats fade out; second-difference penalty on
     tempo changes), every knot is then locked to the audio (`_lock_knots`: +-40 ms coordinate ascent on
     the kick-weighted attack envelope at the bar's beats, small bend penalty; beat_this's 20 ms frames
     bias per-bar tempos), and the result is the constant grid except in bars where the curve scores
     >= 110 % of it on that envelope (`_keep_grid`, median over 3 bars): beat_this wanders 100-200 ms off
     the beat in some steady songs, so only stretches that really leave one BPM bend the grid. Bars are
     merged into constant-tempo segments while within 10 ms. Auto mode needs the constant grid to miss the
     tracked beats (p98 > 40 ms) and the map's beats to collect >= 1.1x the attack energy of the grid's
     (`on_beat_energy`; a hats-only intro tracked on off-beats no longer bends a steady song).
     `tempo.changes` = [{beat, bpm}], beat 0 first; C# reads it into `TempoMap`, which every
     beat/second conversion goes through (implicit from a plain BPM), and the writer emits v3
     `bpmEvents`; the rhythm selector sizes the minimum gap per bar from the local tempo. Results:
     drifting synth (`synth --drift 0.04`) mean 8 ms from the true grid (one BPM: 51 % of notes within
     30 ms); Coldplay - Paradise (live band) timing F1 vs the human map 0.70 vs 0.50 with one BPM; Dara -
     Bangaranga (slow parts speeding up): 77 % of generated notes within 30 ms of an onset vs 71 %, better
     in every part of the song; steady bench songs keep one BPM or score the same
   - phase refinement against a kick-weighted *attack envelope* (log-energy rise on short
     centred windows) because spectral-flux envelopes lag ~50 ms
   - downbeats on the fixed grid (tracker vote or low-band strength)
   - audio padded so grid beat 0 is t = 0 plus a >= 2 s lead-in, written as `song.egg`
   - onsets per layer: frequency bands (`full/low/mid/high`) or Demucs stems
     (`drums/bass/vocals/other`), each with strength and brightness. Drums use the attack
     envelope; pitched stems use mel spectral flux (`tonal_onsets`), because energy rises in them
     fire on consonants, breaths and vibrato at grid-random times. Bass/other flux peaks are moved
     to the attack peak in the preceding 70 ms; vocals stay unrefined (soft attacks)
   - drum hits labelled (`drum_onsets`, onset field `k`): kick "k", snare "s", hat/cymbal "h" by the
     log-frequency centroid of the power the hit adds (40 ms after vs before; < 400 Hz kick, > 3.6 kHz
     hat), a second letter when >= 35 % of that power lies in another range (snares are often "sh").
     Linear power, not dB rises: a hat lifts the snare band by as many dB as a snare. Synthetic kits
     (tests/test_features.py): every detected kick, snare and hat labelled right. Used by `DrumWeights` in rhythm
     selection (hats count less: humans map kick and snare), `RhythmEvent.Drum` and the lights. Hats at 0.6: Normal F1 0.62 -> 0.65, the rest unchanged (0.4 no better)
   - other/bass onsets selectable (`--pitched flux|notes`, `pitched.py`): `notes` transcribes the stems
     with basic-pitch (its bundled ONNX model on onnxruntime; TensorFlow is overridden away in
     pyproject because it has no Python 3.12 build), one onset per group of notes starting within 40 ms,
     refined to the attack, pitch of the top (other) / bottom (bass) note scaled to the stem's range as
     brightness, note end as `e` (sustain for arcs). Bench (18 curated maps): timing F1 0.68 vs 0.69 with flux,
     position distance 0.21 vs 0.22, so flux stays the default and notes are an option
   - vocal stem separator (`--stems demucs|roformer`): `roformer` replaces the Demucs vocals with
     BS-RoFormer (python-audio-separator, extra `roformer`, model cached in ~/.cache/abeat/separator,
     temp files in the work dir); `work/stems/vocals.roformer` marks cached RoFormer vocals.
     Works end to end; on a 4-core CPU one 8 s chunk takes ~136 s at the model's overlap 4 (~70x real time),
     so the CPU uses overlap 2 (~35x) and logs an estimate: practical only with a GPU.
   - vocal onsets selectable per song (`--vocals`, `AnalysisOptions.VocalOnsets`, `vocals.py`):
     `flux`; `notes` (default since v0.3.4; falls back to flux without the `ml` extra): flux onsets kept only where CREPE-tiny hears a pitched voice in the
     next 80 ms (drops breaths/consonants/bleed; Cake By The Ocean: 83 % on human notes vs 72 %),
     pitch drives brightness (lights, angle offsets); `lyrics`: MMS forced alignment (torchaudio) of user lyrics
     (`--lyrics-file`, song's `lyrics.txt`) or a faster-whisper transcription (extra `lyrics`),
     one onset per vowel group, shifted ~70 ms earlier (CTC peaks lag) and snapped to the nearest
     vocal attack; words are stored in `analysis.json` `lyrics` and drawn on the timeline.
     Pitch-only note segmentation was tried and timed onsets worse than flux (CREPE window blur).
   - lead melody (`--melody auto|off`, default on with stems and the `ml` extra, `melody.py`): one line
     through the song whichever voice or instrument carries it. Stems don't tell: violin and synth
     leads land in "other" or in "vocals" (Everlasting's trance lead sits in the vocal stem at -1 dB,
     Artemis' violin in "other"), and singers stop for instrumental breaks. CREPE-tiny on both pitched
     stems gives pitch + periodicity; lead score = periodicity x min(1, stem's share of the pitched
     loudness / 0.5) x sqrt(level) (a stem as loud as the other counts fully: with the plain share, voice
     and violin playing together halved each other below the "none" level); a Viterbi path over {none, vocals, other} (start/stop cost 0.3, stem switch 1.0,
     stem blips < 150 ms smoothed) picks the leading stem; "none" where no stem is clearly pitched
     (drum breaks, pads, silence). Notes: basic-pitch notes of the leading stem on CREPE's pitch
     (an octave off only as fallback), refined to the attack, plus repeated notes (bow changes) from
     the stem's flux onsets where the pitch holds. Written as layer `melody` (`src` = stem, `e` = end,
     `br` = pitch in the song's melody range) and `analysis.json` `melody.segments`. CREPE and basic-pitch
     results are cached in `work/stems/melody.npz` (keyed by the stems), ~2 min per song on a 4-core CPU.
     Bench (36 songs with stems, 99 difficulties): melody onsets match the hardest human difficulty with
     P 0.56 / R 0.37 (vocals flux 0.64 / 0.31, other flux 0.60 / 0.28; 77 % of human notes fall inside
     melody stretches, R 0.42 there). As a note source it is neutral: F1 0.639 without, 0.641 at weight
     0.8, 0.637 at 1.2, 0.590 at 1.5 with vocals 1.0 (instrument-led songs 0.598 / 0.599 / 0.591).
     Mappers skip many melody notes, so its worth is in expression (one pitch line, held lengths) and
     lights. Snapping notes to the stem's flux onsets did not tighten timing (vocal flux lags ~20 ms).
     Tap check (Heavy Weight, one right-hand run of melody + vocals, 698 taps, ~40 ms late against the
     official map, 64 % of taps on a map note): the melody catches 58 % of taps (violin-led stretches
     62 %, sung stretches 33 %, where taps follow the beat rather than the vocal line's note changes);
     the full-share rule took it from 55 % and bench melody recall from 0.37 to 0.40 (P 0.56 -> 0.55).
     A higher "none" level (0.3 / 0.35) lost on both.
   - links are downloaded once: `work/download/fetched.json` (+ `cover.bin`) records the file and
     metadata, so re-analysis never calls yt-dlp again (older downloads are found by video id)
   - stems kept in `work/stems` are reused by a re-analysis of the same audio (length check), so
     switching vocal methods skips Demucs
   - energy curve, novelty-based sections snapped to downbeats, clustered labels (A, B, ...); with
     lyrics, sections sharing >= 60 % of their word bigrams (>= 6 words) get one label
     (`merge_lyric_repeats`: a chorus that returns with a different arrangement still repeats its
     words; links only merge labels, verses with the same music and new words stay merged)
   - cover: embedded art, thumbnail, or generated from the spectrum
3. **Rhythm selection** (`RhythmSelector`): onsets grouped into 1/12-beat grid slots (sixteenths, plus
   triplets only when the song has a triplet feel: `HasTripletFeel`, >= 12 % of the percussive layer's
   onset strength on eighth-triplets and 1.5x more than on sixteenth off-beats), scored by layer
   weight x strength x metric position x energy, with the "e" sixteenth (x0.6), "a" (x0.8) and
   triplets (x0.85) discounted as human maps rarely use them; bars filled to a
   notes-per-second target that follows section and local energy; strong isolated hits become doubles,
   strongest first within each section, a section's share x(0.75 + 0.35 x relative energy) (curated maps:
   median 14 % doubles in calm sections, 19 % in the loudest).
   Pulse fill: a bar whose scored slots can't reach its target (pads, breakdowns: the lead only in the
   weak full mix) is topped up on beats, then off-beat eighths, at the slot's onset time or the grid
   time (layer "pulse"), unless the bar is quieter than 0.35 energy. Tap-along runs follow an eighth
   pulse there (half-beat gaps most common, 75-100 % of taps within 40 ms of a sixteenth). Everlasting's
   quiet sections: tap recall 29-43 % -> 57-67 %, Expert F1 0.66 -> 0.68; bench unchanged (F1 0.69).
   Tried and dropped (no gain on taps): filling from locally clear onsets of any layer, halving steady
   four-on-the-floor kicks, a flatter energy->density curve, basic-pitch notes for Everlasting's other
   stem. A best-layer-per-section oracle reaches only tap F1 0.76 / 0.63 (generated 0.73 / 0.68), so
   per-section lead-layer switching has little headroom; the rest is the tapper's choice and timing.
   Calm parts rest (`GeneratorSettings.Calm`, default 0.5): a candidate needs a score >= Calm x the song's
   typical note (the slot ranked at the expected note count, BaseNps x Density x 0.8 x span / (1 +
   DoubleRate)), whatever its bar's target; pulse fill needs local energy >= 0.35 + 0.6 x Calm; a bar that
   is short because of the gate donates no carry. `DensityAnalyzer` (bench "empty / sparse / quiet g/h",
   `--bars` per-bar CSV): human density follows loudness only loosely (corr 0.38 vs ours 0.78 over 1160
   difficulties, quiet-quarter / loud-quarter ratio 0.73 vs 0.59) and humans leave bars near-empty (< 0.3 of
   the map's median bar) mostly at mid energy: 13 % of bars at energy 0.3-0.7 vs ours 4 %; such bars have
   fewer clear drum / vocal / bass onsets, i.e. they are calm because little happens, not because they are
   quiet. 32 stem songs (taps off), Calm 0 / 0.3 / 0.5 / 0.7: near-empty bars 4.1 / 5.1 / 7.8 / 10.8 %
   (human 7.1), at mid energy 3.9 / 6.1 / 12.6 / 20.7 % (13.3), F1 0.647 / 0.648 / 0.647 / 0.644; human
   near-empty bars that are near-empty in ours 16 -> 36 % at 0.5 (precision 0.32 -> 0.34). With rests the
   quietest quarter of bars gets 0.49 of the loudest's density (0.55 before, human 0.65); a flatter target
   (0.6 + 0.6 x energy instead of 0.35 + energy) lost F1 (Expert 0.683 -> 0.674, recall down), so it stays.
   Vocabulary corpus re-analyzed with stems + melody (174 songs, 692 difficulties, taps off), Calm/Focus 0 -> 0.5:
   near-empty bars 3.1 -> 5.2 % (human 5.0), at mid energy 3.4 -> 8.0 % (9.1), F1 0.647 -> 0.643 (Normal -0.014),
   notes on the melody line 42 -> 46 % (human 41). `bench --layers`: human notes on a layer's onset (40 ms) vs
   chance at that layer's onset rate: drums 0.80-0.87 (chance 0.52), melody 0.38-0.42 (0.27), other 0.31-0.34
   (0.17), bass 0.23-0.26 (0.15), vocals 0.15-0.18 (0.09; vocal onsets only 1.2/s with sung notes).
   The main part (melody layer + vocals, `RhythmSelector.OnLine`) is exempt from the calm gate: 174 songs,
   near-empty bars 5.2 -> 3.9 % (human 5.0), at mid energy 8.0 -> 5.4 % (9.1), F1 0.643 both.
   Human maps are timed to the drums (Heavy Weight Expert+: 563 of 1059 notes within 5 ms of a drum hit); melody
   onsets scatter +-30-40 ms around human notes, which hides part of the melody's share at a 40 ms tolerance.
   `MelodyHandAnalyzer` (bench --hands), 174 songs: humans alternate 87 % of main-part notes < 0.2 s apart and show
   no per-phrase role split (0.26 vs 0.26 with shuffled hands); ours 0.36 (melody hand rule). Heavy Weight by eye:
   humans share the tune between both hands and keep one hand on it only for repeated-note runs; the melody hand
   rule left the support hand on bar downbeats only in calm sung parts.
   Melody focus (`MelodyFocus`, default 0.5): slots on the melody line (melody layer, else a pitched top
   layer) score x(1 + focus). Notes within 40 ms of a melody (else vocal) onset ("melody g/h"): already
   above human without it (Expert 33 vs 29 %); 0.3 / 0.6 / 1.0 add 1.5 / 3 / 3.5 points at F1 0.646 / 0.643 /
   0.639 (0.647 at 0); 0.5 because the user wants the tune to lead.
   Slots only choose notes: each event's `Time`/`Beat` is the time of the slot's strongest onset (minus
   its layer's lag behind the drum stem, `LayerLag`: median offset of strong onsets from the sixteenth
   grid relative to the drums, e.g. flux vocals ~+16 ms), so maps carry fractional beats. `GridBeat`
   keeps the slot position for structure (`BeatInSection`, phrase steps, section repeats, drops). The
   min gap is checked in seconds on those times; an onset off its slot by more than ~0.3 of a grid step
   still contributes nothing, which keeps lower difficulties to their subdivision.
   Taps (`TapAligner`, Core/Analysis): the song's tap-along runs (`taps.json`) are aligned when the web store
   loads the analysis (CLI: `--taps`) and become layer `taps` plus `SongAnalysis.Taps` (latency per run,
   snapped share, doubles); not part of analysis.json. Per run: moved onto the current song.egg padding, then
   the latency in -60..+300 ms that puts the most taps within 20 ms of a strong onset (top half by strength per
   layer; 5 ms steps, 3-step smoothing; unshifted when the peak lift is < 1.15 or the run has < 16 taps). The
   hit rate repeats every sixteenth (Heavy Weight's peaks at -120 / +55 / +220 ms), so only latencies a tapper
   can have are searched: wired audio 0..+70 ms, Bluetooth headphones ~+220 ms. The range was -60..+160 until
   Deep Down (vocal taps): its +220 ms run then aligned at -5 ms, every tap a sixteenth late on a drum hit; the
   vocal stem's flux peaks 210 ms before the taps, and Heavy Weight's run (+60 then) shows the same. One shift
   per run (the lag drifts ±10 ms per 30 s). Found: Deep Down / Heavy Weight +220 ms (Bluetooth), Bangaranga
   +20 / 0, Everlasting +35 / +70, Lighter +70; weighting every layer alike instead of pooling the onsets
   gives Deep Down a clearer peak but sends an Everlasting run to +265. Each tap snaps to the
   nearest strong onset within 35 ms (any onset within 20 ms), else keeps its time (80-88 % snap); the runs
   merge, taps of both within 50 ms are one double. The runs are only moments, not hands.
   A run's `appended` batches (Append from playhead) are separate recordings, so each gets its own latency
   (>= 8 taps, against the strong onsets plus an exact run's notes; a shorter or unclear batch borrows its
   run's latency, else the median of the song's confident recordings, else `TypicalLagSec` 65 ms):
   `TapInfo.AppendedOffsetsSec`. Exact runs (`exact`: a human map's notes, `POST
   /api/songs/{id}/taps/from-human/{difficulty}`) keep their times: no latency, no snapping (an onset within
   20 ms only lends its brightness), and when an appended tap duplicates a note (same run, < 40 ms) the note's
   time wins. With exact taps the generator remakes the human map's rhythm, or builds easier levels on it.
   In `RhythmSelector` the taps layer is no sound of the song: `AddTaps` marks each tap's slot with
   `TapPriority` (default 1) x (1 - 1.6 x grid error), sets the note time to the tap and gives sound-less tap
   slots the median slot score. Bars rank candidates by score + tap x max score (at 1 every tap goes before
   any untapped sound), a bar with more tapped slots than its target gets that many notes up to MaxNps,
   drop pauses keep tapped notes, and both-run taps become doubles where both hands have their recovery
   time. Without taps nothing changes, whatever the priority. Four tapped songs, taps with a note at
   priority 0 -> 1: Expert+ 42-64 % -> 94-99 %, Expert 37-60 % -> 94-95 %, Easy 15-30 % -> 43-51 % (coarse
   grid, min gaps); notes +2-30 % (Bangaranga's taps are denser than its Expert target), clashes 0.
   Fit to taps (`TapFit`, `POST /api/songs/{id}/fit-taps`, button in the Speed and density settings; only on
   request, never automatic): Expert+ limits loosened until every tap fits: MaxNps >= busiest tapped bar x
   (1 + DoubleRate) (the selector's tapped-bar ceiling), MinGapSec <= closest two taps, MinSameHandGapSec <=
   every other tap (hands alternate through a run), BurstGapSec <= hand gap; never tightened, floor 0.04 s.
   Every difficulty gets the same ratio to its built-in value as Expert+ (BaseNps unchanged) as profile overrides.
   The `melody` layer (weight 0.8) marks its slots' events `Melody`: they take the melody note's pitch as
   brightness and its end as `NoteEnd`, and pitch slopes run along that one line (`RhythmEvent.Line`);
   without a melody layer (or at weight 0) the pitched layers (`vocals/other/mid`) count as melody as
   before. Saved settings without the new layer key get its default weight on load.
   Each event also carries expression data: `Sustain` (melody layers only: time to the layer's next
   onset, cut at the end of a sung word with lyrics or where energy falls below 60 %), `PitchSlope`
   (brightness change from the previous note of the same melody layer) and `Intensity` (rank of
   0.6 strength + 0.4 energy, so 0.5 is the median). Drops (downbeats where mean energy over 2 s jumps
   >= 0.3 into >= 0.6, one per 16 beats) get a note-free pause of ~0.9 s (1-2 beats, at least the
   same-hand gap) and a forced double on the drop (`DropPause`).
4. **Flow planning** (`FlowPlanner`): beam search over both hands' states (position, swing vector,
   parity, previous cell). Costs from `SwingCostModel`:
   - physical: resets (same parity within 1 s), angle vs clean reversal, saber travel, too-fast
     same-hand hits, arms crossing (reaching past where the other hand just cut; which side of the grid a
     hand plays on is up to the figure and move vocabularies, no lane ownership), vision blocks,
     over-extension; a cut into the cell the other saber left < 0.2 s ago is never a candidate
   - musical: accents prefer vertical swings; dynamics (`FlowWeights.Dynamics`): swing size
     (distance from the centre columns + move from the hand's last cell) follows `Intensity`, zero-mean
     so the cell mix still matches the style prior. Note height never follows the audio (brightness or
     loudness): rows come only from the style prior, figure vocabulary, phrase targets and flow
   - figure vocabulary (`FlowWeights.Figure`, 25): a figure (hand, cell, direction; One Saber: either
     hand's) or double shape (left figure, right figure) outside the difficulty's vocabulary in
     `style-prior.json` pays this, so it only appears when nothing else fits (0 % on generated maps).
     Vocabulary = used >= 2 times by >= 10 % of the difficulty's maps (doubles: 5 %), hands
     pooled with their mirror image. Corpus (`scripts/style_prior.py`, v2/v3 and v4 maps): curated playlist
     1116456 + map 37114 (89 BeatSaver maps, their v4 ones included since v0.3.1) + 85 official maps imported
     into the app (`--app-data`/`--folders`: OST Vol. 4-8, Coldplay, Imagine Dragons, Billie Eilish, Lady Gaga,
     Electronic Mixtape, Shock Drops, The Weeknd), whose difficulty labels are strict where BeatSaver's are not
     (`--streaks-only` would limit them to streaks). Maps per difficulty 115 / 124 / 135 / 148 / 170: Easy 23
     figures per hand (2 top-row), Normal 34 (5), Hard 44 (7), Expert 58 (13), Expert+ 93 (29), covering
     95.6-99.5 % of human notes (official easy levels stay low: before them Easy had 30 figures, 7 top-row)
   - move vocabulary (`FlowWeights.Move`, 6): a hand's previous figure -> this figure outside the
     difficulty's moves (used >= 2 times by >= 5 % of maps, mirror-pooled: 145 / 195 / 289 / 429 / 711 per
     hand, covering 89 / 90 / 91 / 89 / 81 % of human moves) pays this. Crossings come only from these
     moves (curated: 8 / 17 / 23 / 28 / 35 % of notes on the other hand's half; generated ~15-25 %)
   - streak vocabulary (`FlowWeights.Streak`, 1): runs of 3 / 4 / 6 / 8 / 12 / 16 consecutive figures of one
     hand (a stack counts by its first note, a pause over 1.5 s ends a run), mirror-pooled, used >= 2 times in
     >= 2 maps (an absolute count: exact runs past 6-8 notes rarely recur between maps). 4-note streaks per
     hand 392 / 1056 / 2146 / 3188 / 3474, 8-note 53 / 115 / 206 / 203 / 65, 16-note 0-2. `StylePrior` keeps them
     as order-dependent hashes per hand and length; every streak's tails are streaks too, so lookups stop at
     the first unknown length. Beam nodes carry each hand's last 15 figures since its pause (`HistL`/`HistR`)
     and how many cuts completed a known 4-note streak. Cost: Streak x MatchCost(share of cuts completing a
     known 4-note streak vs `streakShare`, the human share counted leave-one-out: 47 / 58 / 57 / 49 / 26 %),
     minus Streak x 0.5 (log2 L - 2) for a cut completing a known L >= 6 streak. Overlapping 4-note streaks
     chain into long runs made of human pieces. A flat bonus (Streak x (log2 L - 1)) overshot human maps:
     bench refs, 4-note streak share Easy 76 % vs 17 %, Hard 74 % vs 27 %; matched on the synthetic song Normal
     15 -> 42 % (target 49 %), notes in 8+ runs 0 -> 37 %. `StreakAnalyzer` (bench "strk4 g/h", "long g/h";
     `Comparison.GeneratedStreaks`) measures the known 4-streak share and the share of notes in 8+ note runs
     built from known 4-streaks
   - two-hand streak vocabulary (`FlowWeights.PairStreak`, 3): 4 note moments in a row across both hands
     (`pairStreaks`), each a token: left note = figure, right note = 108 + figure, double = 216 + left figure x
     108 + right figure (a hand's lowest note by x then y); a pause over 1.5 s between moments ends a run, and
     only windows with both hands in them count (one hand alone is a per-hand streak). Mirror = hands swapped +
     figures mirrored, pooled into one list; used >= 2 times in >= 2 maps: 957 / 1799 / 2877 / 3586 / 2604,
     covering 25 / 25 / 26 / 24 / 10 % of human two-hand windows (8+ moment runs almost never recur, so only 4).
     Beam nodes carry the path's last 3 tokens (`HistJ`, `MomentT`) and how many two-hand windows were known.
     Cost: PairStreak x MatchCost(share of known two-hand windows vs `pairStreakShare`, leave-one-out:
     18 / 19 / 19 / 17 / 6 %), added per candidate for single notes and per paired double in `ExpandDouble`.
     Bench (16 refs, taps off) "pair4 g/h": without it 0-3 %; weight 1: 9 / 12 / 13 / 12 / 3 %; weight 3:
     14 / 16 / 17 / 15 / 4 % (the human column, 10-26 %, is in-sample: those maps are in the corpus), with flow,
     resets, F1 and per-hand streaks unchanged. `StreakReport.Pair4`/`PairWindows` measure it
   - stacks: a cut may be a stack, one swing through 2-3 notes lined up along its direction (head
     first, the hand leaves from the last), when (hand, head figure, length) is in the stack vocabulary
     (>= 10 % of maps; 0 / 6 / 7 / 17 / 32 shapes). Cost 1.5 x MatchCost(stacked share of notes vs
     curated 1.0 / 3.5 / 4.9 / 7.2 / 10.3 %) + `StackAccent` (3) x max(0, 0.6 - strength): curated stacks
     sit on the beat 74 % of the time (singles 45 %). `FlowAnalyzer` scores a lined-up stack by its head and
     continues from its last note
   - pattern memory (`FlowWeights.Repetition`): when a section label repeats, the song is planned a second
     time and every event pays -Repetition for the exact cut (hand, cell, direction) the same position of
     the label's first occurrence got in the first plan (first occurrences are pulled to their own cuts,
     so the copy source stays put). `RepetitionAnalyzer` measures it (share of note moments in repeats
     that match the first occurrence; `abeat bench` "repeat g/h"): weight 0.5 makes 21 % of repeated moments exact copies (human maps 10 %, no repetition pass 5 %; 1.5 gave 50 %) at no cost in flow or timing
   - variety: stagnation, per-phrase target cells keyed by section label (`PhraseTargets`, drawn with
     the difficulty's human cell shares), so repeated sections reuse similar movement; seeded hash noise
   - style: distribution matching against `style-prior.json` (cut directions, cells per hand, learned
     from curated maps by `scripts/style_prior.py`, which reads map folders or zips); each beam path tracks running counts and pays
     log(running share / human share), so the mix matches humans instead of collapsing to the mode
   - hand roles (`FlowWeights.HandRole`, `HandRoles`): lead/support split as players tap along. Runs of
     one section label whose mean event energy is >= 80 % of the loudest run (the drops) are led by the
     drop hand (odd seeds: left; one hand for all difficulties), all other runs by the other hand, so
     the hands swap places where the song changes character; the support hand takes bar downbeats.
     Soft (1.5 per single note on the wrong hand), so flow still wins; the CLI reports the share of
     notes that kept their role. Tuned against tap-along runs (Bangaranga, Everlasting): per-note hand
     agreement with the taps 40-59 % -> 53-77 %, lead-hand share per section 52-63 % -> 61-79 % (taps 65-80 %).
     Stem-based roles (melody vs rhythm hand) did not match taps (taps don't split by stem), but are
     wanted as a style: melody hand (`FlowWeights.MelodyHand`, 1.5, 0 = off; `FlowPlanner.Roles`): a run
     whose share of `Melody` events is 0.2-0.8 gives its melody events to the lead hand and the rest to
     the other hand (no downbeat rule there), so one hand at a time follows the melody / vocals. 5 songs,
     taps off, Hard-Expert+: rhythm notes on the rhythm hand 20-35 % -> 87-97 %, melody notes on the
     melody hand 66-85 % -> 78-95 %, flow equal or up to +1.6, no resets (CLI: "melody/rhythm hands").
     32 stem songs, Normal / Expert: 84 / 86 % of a section's melody notes land on one hand.
     Balance: when one hand's roles exceed 60 % of all events (a long loud part next to calm parts that
     rest), the other hand also takes the half-bar beats of that hand's downbeat-split runs. Calm rests had
     tipped the synthetic song's Easy to 69 % left; real songs barely moved (Easy mean 54.5 -> 55.5 % left).
     Quick passages (an event < 0.2 s from a neighbour, `QuickSec`) get no role, so flow alternates them.
   - bursts (`DifficultyProfile.BurstGapSec`, Easy..Expert+ 0.3 / 0.18 / 0.14 / 0.12 / 0.1 s): curated maps
     put 5-19 % of a hand's gaps under our regular same-hand gap (in ~70 % of maps), ~70 % of them clean
     back-and-forth flips, runs of 2 (p90 4-7), one grid step finer than the level's usual (eighths on
     Hard/Expert, sixteenths on Expert+). A same-hand gap under `MinSameHandGapSec` skips the TooFast cost
     when it is >= the burst gap, turns <= 45° from a clean reversal, travels within the free slack, isn't a
     reset and keeps the run (`HandState.BurstRun`, part of the beam merge key) at <= `BurstNotes` (4, Expert+
     6); it pays `FlowWeights.Burst` (0: the effort/strain priors, learned from curated maps with their bursts,
     set the rate). 4 bench songs: 5-8 % of same-hand gaps on Easy/Normal/Hard/Expert+ (Expert 1.6 %: its
     events rarely fall between 0.12 and 0.18 s), 90-100 % flips, flow unchanged, no resets; a -1 bonus gave
     8-13 % with twice the strain spikes. Burst gap = same-hand gap turns bursts off (UI "burst gap")
   - note jump speed and jump distance (`DifficultyProfile`) are the curated medians, Easy..Expert+:
     NJS 12 / 13 / 14 / 16 / 17.5, jump distance 23 / 21 / 20 / 19.5 / 18 m. Humans shorten the jump
     as levels get faster (less on screen in dense streams); the old defaults grew it 18 -> 26 m and were
     1-2 NJS slower below Expert. Dots cost 1.6 on Easy/Normal too (were 0.5/0.8: 8-9 % dots vs curated 2-3 %)
   - speed defaults follow the curated playlist (median moments/s per map, 5th percentile of gaps;
     Easy/Normal/Hard/Expert/Expert+): base density 1.5/2.4/3.1/3.7/4.5 notes/s, any-hand gap
     0.35/0.2/0.15/0.12/0.1 s, same-hand gap 0.45/0.3/0.24/0.18/0.13 s (curated same-hand p5
     0.47/0.33/0.23/0.21/0.18, p1 0.43/0.24/0.23/0.18/0.13). Bench (20 older maps): 3.6 vs 3.5 human
     notes/s, F1 0.68 -> 0.69 (recall 0.67 -> 0.73), flow 91.0 -> 89.5 (human 85.1). Taps sit at 0.20-0.25 s per hand (eighths at 136-140 BPM). Human maps
     go further: Teuflum's Falling (126 BPM) Expert+ has one-hand sixteenth bursts (0.119 s, direction
     flips, runs up to 8) in 27 % of its same-hand gaps (Expert 8 %, Hard none) and ~11 notes/s in drops
     (ours ~4.3). Per song, `GeneratorSettings.ProfileOverrides` (UI "Speed and density") replaces any of
     BaseNps / MaxNps / MinGapSec / MinSameHandGapSec per difficulty; unset fields keep the defaults
     (Expert+ 0.11 / 0.1 gaps generated Falling with bursts and no resets)
   - movement (`movement-prior.json`, learned by `abeat movement --write-prior`): each move from a
     hand's last swing (gap <= 1.5 s) falls into a turn-angle x tip-travel bucket and a strain bucket;
     both are distribution-matched like the style prior (`MovementStyle`, `Effort`), and moves above
     the difficulty's human strain p98 pay `Strain`. Effort matching is what makes one saber take
     quick runs instead of strict hand alternation (there is no alternation bonus)
   - parity: vertical/diagonal swings fix forehand/backhand; horizontal cuts free it; a swing within
     60° of the previous one is a reset; travel within 1.25 cells is free; turns cost
     `TurnCost` (cheap up to 45°, steep beyond, as humans time them)
   - hand clashes: a cut in the cell the other hand cut < 0.3 s before pays `HandClash` (full below
     0.2 s; curated maps 0.6 per 1000 notes there); doubles must not swing into each other's note
     (`DoubleClash`) nor start or end their swings within half a cell of each other (L↖ x1 + R↗ x2)
   - expression (`Expression`, after planning, never changes hands/cells/directions): single
     melody notes that continue a pitch line (two steps the same way, >= 0.06) get a 15° angle offset
     (30° for leaps on Expert+): rising leans vertical cuts "/" and lifts horizontal cut ends
     (`AngleOffsets`, Normal+); arcs (v3 sliders, `Arcs`, added after walls and bombs): of all same-hand
     gaps of 0.3-2 s (seconds, so half-time tempo detection doesn't hide them), melody notes (doubles
     included, so both hands can arc together) whose sustain covers >= 30 % of the gap are ranked by that
     cover and the best `ArcShare` of the gaps (Easy 6 %, Normal/Hard 7.5 %, Expert/Expert+ 9 %: medians
     of curated maps that use arcs; 93 % of curated arcs join a note to the same hand's next one, median
     0.43 s, a third start on a double) get an arc to the next note, unless that swing is a reset or a
     gameplay wall passes in between. Held arcs (`Expression.HeldArc`): a melody note (not in a stack)
     sounding >= 0.4 s and >= 0.75 beat whose hand cuts again only >= 0.5 beat (and 0.25 s) after the sound
     ends gets an arc to the sound's end (quarter-beat rounded, <= 4 beats) with no note there, ending in a
     dot one cell towards the hand's next note (else in the head's cell; the cell must be free until 0.5
     beat after the tail). Curated maps end 863 of 11,352 arcs without a note (8 % of the connected ones,
     in about half of the maps; median 1.5 beats; 55 % dot tails; a third back in the head's cell), so the
     longest ones get 8 % of the connected-arc quota (at least 1 once that quota is >= 4) and never share a
     head with a connected arc: 1-4 per map. Generated maps went from ~0 to 4-13 arcs/min (curated median
     1 / 6 / 8 / 10 / 11 per minute Easy..Expert+); chains (v3 burst sliders,
     `Chains`, Hard+) on notes followed by a fast run in their layer or the drums (`RhythmEvent.BurstCount`:
     onsets each < min(100 ms, 0.85 sixteenth) apart, so steady sixteenth hats never count): links continue
     the head's cut for 2 cells (1 if only that fits), last 1/16-1/4 beat, need a same-hand gap >= 1 beat
     and free cells; at most one per 120 / 50 / 30 s on Hard / Expert / Expert+ (curated maps average 0.5 /
     1.0 / 1.6 a minute, four in five none; one per 8-16 beats had made ~3.4/min), doubles get two chains or none
5. **Walls** (`WallGenerator`): crouch walls before energy jumps (Hard+, `CrouchWalls`, off by default:
   2-10 % of curated maps have any full-width overhead wall), dodge walls in note-free gaps (Normal+),
   side walls in calm sections (6 beats, lanes 0/3, from 4 beats after the first note to 4 before the last and only
   over stretches with notes: empty calm intros/outros had made a third of all long walls, 2.6 per difficulty
   against curated 0.13), and rhythm walls (`RhythmWalls`): ~0.15 s walls (rounded to 1/8 beat) at lane
   0/3, full height where the lane is free so a saber resting there vibrates on each hit (Bytrius' style),
   else y 2 / height 3 (clear of lower notes), alternating sides, on the strongest
   kick/snare hits (drum strength above the song's median; `low` band onsets without stems), strongest
   first, >= 1.2 s apart in sections >= 80 % of the loudest section's energy and 2.4 s from 55 % (Easy
   twice that): ~30-40 a minute in loud songs.
   Curated maps: side-lane walls in 80-93 % of maps, median 22-51 a minute, mostly 1/8 beat (0.08 s), 38 %
   full height, half on a note moment and half between. All walls are rejected if a note is inside them
   (±0.25 beat), and bombs are never placed inside a wall.
6. **Bombs** (`BombGenerator`): reset bombs where the natural reversal would cut, accent bombs on
   strong single-hand hits (Hard+); checked against `SaberPath` so no bomb is in a swing path.
7. **Lights** (`LightingGenerator`): section palettes (repeated labels share colours), downbeat
   pulses, per-note laser flashes, ring spins/zooms, a two-bar colour boost (`BoostBeats`) at the starts of the loudest
   sections and on drops. With
   labelled drum hits the drummer plays the lights instead of the downbeat pulses: kicks (s >= 0.3)
   pulse the back lasers, snares flash the centre, hats flicker the rings in loud sections (each
   light at most every quarter beat). Build-ups (`SongShape.BuildUps`: from the start of the section
   a drop ends, at most 16 beats, to the drop; drops are `SongShape.Drops`, shared with the drop pause)
   pulse the back lasers through their second half (every beat, then half beat) with laser speeds rising 2 -> 8;
   drops flash every light (white only where the environment's lightshows flash white on drops, `DropWhite` >= 0.5;
   classic maps never do: the section colours), zoom the rings and switch the boost on for two bars.
   **Music profile** (`LightMusicProfile`, `env.Lighting`, embedded `light-music-prior.json` from
   `scripts/light_music_survey.py`): every light event of the game levels and curated maps the app holds (337 maps with an
   analysed song, hardest Standard difficulty; beats timed by the map's own tempo map, `environment_prior.TempoMap`:
   BPMInfo.dat regions, BPM events, else the info BPM: the official v4 levels pin beats to samples in BPMInfo.dat, and
   their info BPM alone put lights up to ~300 ms off, so until 2026-12-22 the survey mis-timed many game levels and
   skipped the 33 maps with BPM changes) is put in its song's context: section
   class (`LightClass`: energy relative to the loudest section, quiet < 0.6, mid, loud >= 0.85; build-up = the 16 beats
   before a drop, drop = its first bar; drops as `SongShape.Drops`) and place in the beat. Per environment and class
   (medians over maps): colour events per beat, lit share, white share of lights switched on, strobe share (beats with a
   light switched >= 4 times), colour swaps per light and bar, basic moves per beat, a moving group's keyframe gap and
   reach (mean distance from its median keyframe / 90th-percentile distance), notes that get a light, and how lights
   are switched (off / on / flash / fade / transition). Environments with < 3 analysed maps blend them
   (weight n / (n + 3)) with their system's median (`_classic` / `_groups`), scaled by the environment's style measured
   with every beat in one class on all its maps in the app and the BeatSaver survey cache (`work/env-survey`), against
   the same measure of the system's environments; only GlassDesert (no Standard maps) falls back fully. What the survey
   found and the lightshows now follow: classic maps keep lights lit ~45 % of the time, hitting with fades (31-36 % of
   events), on (24-29 %) and off (21-27 %), almost never flash (stays lit), so hits fade (`HitsFade`); they use no white;
   they spin / zoom the rings steadily (~every 2-4 beats in every class: `RingMoves`, a power of two near 1 / `MoveRate`,
   every fourth a zoom, twice as often in a build-up's second half); they strobe 10-18 % of beats (`Strobes`: the
   class's share of beats, busiest first by rhythm events and drum hits, centre light on / off every eighth beat);
   they keep a light's colour for bars (kicks swap colour every bar, accents and build pulses keep the section's).
   Group maps switch about a fifth of their lights on in white in every class (chases alternate section colour /
   white, hats and high melody notes white where `UsesWhite`), swap the two colours 0.1-0.4 times per light and bar,
   key moves that arrive on beats (61 % on a beat or downbeat), and swing about as far in quiet parts as in loud ones
   (reach 0.40-0.45 in every class: no folding together over build-ups). Generated maps measured the same way
   (`light_music_survey.py gen` / `compare`, all 338 reference songs, medians over environments, human / ours):
   classic lit 0.40-0.52 / 0.38-0.66, strobe 0.12-0.18 / 0.12-0.18, white on drops 0 / 0 (before: lit 0.72-1.0,
   strobe ~0, white on every drop); group white 0.21-0.28 / 0.12-0.26 (before 0.03-0.04), colour swaps 0.12-0.29 /
   0.23-0.38 (before 0.55-1.27), moves per bar 9-21 / 13-22 outside drops. Still apart: group colour events per beat
   ~1.5x human, and each moving group keys every ~8 beats, mostly on downbeats, where human maps move fewer groups
   at a time every 1-2 beats.
   **Timing check** (`scripts/timing_check.py`, `work/timing-check/{songs.csv,summary.txt}`, `--song RE` lists one
   song's boundaries): the analysis' beat grid, downbeats and sections against the 337 human reference maps, whose
   grid (offset tuned by ear) and lightshow (parts lit by hand) are a reference independent of the generator.
   Grid: each analysis beat against the nearest human grid line; a referee scores both grids by kicks (drum layer)
   and mix onset strength within 35 ms. Bar phase: analysis downbeats in human beats mod 4, against the phase the
   human lightshow changes scenes on. Sections: the human lightshow's own novelty (checkerboard over per-beat events
   per light, colour mix, boost; no smoothing) peaks near each analysis section start, against other downbeats as
   the base rate. First run (2026-12-22): grids agree (median +7 ms analysis later, 80 % of beats within 20 ms; the
   10 constant offsets of 80-300 ms are mapper grids a fraction of a beat off, the analysis grid sits on the kicks in
   all 10, and the human notes still land on analysis onsets within 4 ms); downbeats agree with the human bar in
   173 of 192 maps whose scenes sit on their beat 0 (shifted by whole beats in ~12 at the same tempo, e.g. Houdini,
   The Greatest Show, Burn Like Fire, RATATATA); sections are the weak link: the strongest human lightshow change
   within 8 beats is on an analysis section start 21 % of the time (other downbeats 8 %), a bar off 33 %, beats off
   46 %.
   **Outro** (`SongShape.Outro`, all lightshows): from two beats after the last note the stage holds in the last
   section's colour (classic back lasers / rings at full level, the rest at 0.6; the group ambient wash full, other
   lit units half; basic light types full) at 0.8 x the music's energy (checked every two beats, >= 0.15 at the
   start), held until a beat before the energy falls under 0.12 for good (or the audio ends), then a transition
   to dark: no hard cut while music plays, and at least a two-beat fade.
   **Environments** (`EnvironmentCatalog`, `GeneratorSettings.Environment`): all 46 environments of
   moddable Beat Saber (up to 1.40; GlassDesert stays the 90/360 one), each with a display name, a
   lighting system and a character (drive: band backbeat .. four-on-the-floor, intensity, darkness,
   typical BPM), plus the light layout learned by `scripts/environment_prior.py` into the embedded
   `environment-prior.json`: every official game level and curated map played in the environment that the app
   holds (`--app-data`: the `Game levels/*` folders except Debug, the developers' own v4 lightshows; the
   `Curated` and `Curated by environment` folders), and where those leave it under 14 maps, filled up from 14 well-rated (curated first; maps picked as style references, `PINNED`, before them, e.g. The Weeknd: 37114) maps per environment, read through
   HTTP range requests (only the .dat files; cached in `work/env-survey`), the basic event types used
   by >= 15 % of maps with value ranges of the special ones, and per light group the share of maps
   lighting / rotating / translating it, the axes, 90th-percentile magnitudes (angles normalized to
   ±180°; a rotation axis counts when it carries 15 % of the real turns (from >= 2 maps), or 5 % of them from a third of the
   maps turning the group, e.g. Weave's y; keyframes that only hold a value don't count, and axes the group lacks, which
   only one map or a few stray turns use, drop out: Rock Mixtape's screens about x / z, Hip Hop's hoops about z) and a light count from filters (the largest one >= 3 maps imply, shared by mirror
   partners); the poses mappers move each group to (keyframes that only hold the previous value skipped;
   rotation: angles per axis in 15° steps used by >= 4 % of keyframes, home first (the angle it rests at
   longest, per-map share of held time, e.g. EDM's circle rotations rest at 0° while mappers flick them to
   ±90°; `homeShare` = that share), then most used, `rotationPoses`
   for the main axis and `axisPoses` for the others; translation: 10th /
   50th / 90th percentile per axis; axes mappers only ever set to one value dropped; `translationIntro`: where >= 40 % of
the maps start the rail in the first two bars beyond that 10th-90th band, the median start, e.g. The Weeknd's ring sets and
buildings start lowered) and its mirror partner (the group that gets identical events at the
   same beat >= 70 % of the time, mutual; the game mirrors the other side, so partners are sent the same
   values: Lattice n <-> n+7, Weave 2k <-> 2k+1), plus per environment the median length of eased
   turns / moves (`RotationEase` / `TranslationEase`, e.g. Lattice 0.75 / 0.75 beats, Weave 0.5, Coldplay 3.75), each
   group's `Rate` (median share of song beats it is switched on), `RotationRate` (median share of song beats a map
   turning it turns it to a pose: Lizzo's rainbow 0.05, its top lasers 0.2), `TranslationRate` (the same for moves: Rock
   Mixtape's back lasers 0.05, its eyes 0.35), `Lit` (median share of the playing time, first to last note, a map keeps it
   lit, maps leaving it dark counting 0; `--lit-only` recomputes just this from the cache: Collider's runway 0.91, Monstercat 2's
   runway rings 0.84, Rock Mixtape's runway lasers 0.14) and, for group environments, `BasicLights`: the
   basic light types 0-7, plus 8-12 where they switch lights (values within 0-12, >= 3 kinds, >= 80 % off / on /
   transition; ring and laser-speed steps spread over every value: Lizzo's peaches 7 <-> 8, Britney / Metallica /
   Coldplay / Monstercat 2's 8), lit by >= 30 % of maps (events per beat, on / transition / white shares, the type
   getting identical events in >= 60 % of the maps firing both, mutual; Pyro: 4 runway 0.39/beat, 2 <-> 3
   projectors 0.2, 0 <-> 1 logo, 6), and `Steps`: basic types whose value is a position step (`STEP_TYPES` in the script,
   from the game: The Second's ring spacing 9, 0..9) with their rate and the low / high step mappers pulse between
   (median of each map's most common pair; The Second 1 / 8 at 0.31 per beat). Classic environments use `LightingGenerator`
   plus their extra channels: 6/7 flicker with the hats, 10/11 hold the melody, set pieces 16-19 go up
   on loud sections and drops and down in quiet ones (value ranges <= 3 are selectors, e.g.
   Interscope's cars: odd type on loud, even on quiet). Group environments (Weave and later) use
   `GroupLightshow`: groups lit by >= 30 % of maps, mirror partners (else consecutive ids used alike)
   paired as left/right units; the most prominent units take the roles (kicks, ambient section wash that breathes in quiet
   parts, note flashes per hand, white snares, melody holds, downbeat chases, hat flickers; fallbacks share units when an
   environment has few; extra units join the downbeat chases every power of two of bars near the median lit group's
   rate / theirs, taking turns, e.g. Rock Mixtape's eyes every fourth bar; likewise in build-up chase steps), the busier roles (notes, kicks, melody, snares, chases, hats, then
   the ambient wash) going to the groups curated maps switch on more often (The Second: notes on the runway 2/3). Groups switched on under a quarter as often as the median lit group
   (Pyro's fire 12/13: 0.034 vs 0.23) take no role and burst instead (below). Groups mappers keep lit >= half the playing time (`Lit` >= `GlowLit`
   0.5; runways, floors) glow in the section colour between their flashes (`Glow`): in the loudest sections covering about `Lit`
   of the song their flashes fade down to 0.25 + 0.35 x energy instead of dark, fading in over a beat at those sections' starts
   (runways lit 25-55 % of the playing time before, 71-97 % after; curated 70-94 %). The set pieces burst (on, off a beat later) as often as curated maps fire
   them, on drops first, then loud section starts and the loudest sections' downbeats, a bar apart. The basic light
   types get `DifficultyMap.EnvironmentLights` (replacing the classic events outside 90/360): one event per power-of-two
   step near 1 / rate (doubled in quiet sections), "on" in the section colour at its start, then on / transition values
   to the other colour or white in the learned shares, mirrored types identical, white on drops, off at the end.
   Step types rest low in quiet sections, alternate high / low from the downbeats about as often as the maps change them
   (twice as often in the loudest sections), step down from high to low over a build-up and jump high on the drop.
   Groups rotated / translated by >= 30 % of maps
   move along their main axis between their learned poses (further rotation axes join every other swing
   between their own poses, and follow the builds and drops), mirror partners together (identical events)
   and neighbouring units in opposite phase: each starts at its home pose (most used angle / median
   distance), then swings from each section's first downbeat every power of two of beats near the human keyframe gap
   for the class (`RotationGap`; quiet at least two beats; fallback: a power of two of bars near 1 / (`RotationRate` x bar),
   doubled below 0.8 energy), no more often than all moving groups' keyframe channels / the class's `MoveRate` allow,
   each turn easing in over min(`RotationEase`, step) to arrive on its beat (a section's first starts on it), between the
   pose at the learned reach (`RotationReach`, doubled for groups resting at home; fallback 0.3 + 0.7 x energy) of the
   way to the furthest one (within 135° of home) and the pose mirroring it about home (or home; groups resting at home
   >= half the time go home between swings); rails
   move on every axis mappers use (Lattice's cube clusters sit out, down and forward: home on all axes),
   pumping the same way (`TranslationGap`, `TranslationReach` x 1.4 / 0.6 alternately, other axes at half size; fallback
   the old bar pumps, quiet sections home) towards the far percentile over `TranslationEase`; over a build-up the
   chases speed up (2, then 1 beat) and the ambient rises to white, strobing over its last quarter, and on the drop
   everything flashes (white where `DropWhite`) and the main axis bursts out to the widest pose by the next beat;
   after the last note every moving group settles home. Rails with a learned intro pose start there and hold it until the
   song first opens up (its first section at >= 0.45 of the peak energy, or the first drop), then rise home over two beats. With two or more rotating
   groups the most often turned one traces the melody, no more often than half a beat / `RotationRate` (onset brightness within the song's 10th-90th percentile -> turn from home towards the
   furthest pose on that side). Special events 40-43 fire on
   drops with their most common value. Standard/One Saber difficulties of group environments replace the
   classic events with the environment's own basic lights (those types mean other things there); 90/360 keep them for GlassDesert. Rotation /
   translation boxes hold the previous value at the box beat and ease in-out to the target, so a move
   starts on its beat. `"Auto"` (default) picks by `SongShape.Character` (drive from the share of loud
   grid beats with a kick, darkness from mean onset brightness 0.8 -> 0.64, intensity from BPM, loud
   share and drum rate) against each environment's character, tempo compared up to doubling, +0.25 for
   group environments and a small seed jitter so other seeds can land on another fitting one. Not
   verified in game. Environments with fewer than 6 reference maps (`EnvironmentCatalog.FewMaps`, 15 of 46:
   counted over the app's Curated maps, the game levels and the top 10 per environment of the top 500 curated
   BeatSaver maps by rating, imported into the **Curated by environment** folder where that reached 6) are
   never picked by Auto nor listed as suggestions (`Suggested` false); the picker lists them apart.
   **Colours** (`CoverPalette`, `CoverColors` on by default, `ColorOverrides`): the cover (decoded with
   StbImageSharp, sampled to ~96 px) is binned into 24 hues weighted by saturation x value (pixels under
   0.25 of either ignored; under 4 % colourful coverage keeps the game colours); the top hue and the top
   one >= 70° away with >= 12 % of its weight (else +150°) are the sabers, the one nearer 15° (red-orange)
   on the left; the scene lights get their own hues so the stage doesn't wear the note colours all song: each
   saber hue turned 45° away from the other saber, a third cover hue (>= 40° from both sabers) replacing the turned
   hue it is nearer when it stays >= 50° from the other one; the boost lights are the saber hues (the accent:
   boost is on for two bars on drops and loudest section starts), walls the top hue, white a 15 % tint of it. Hand-set slots
   ("#rrggbb") apply over the cover's colours or, with those off, over the game defaults; the UI's Detect
   copies the cover palette into the overrides. Written as an Info v2.1 `_colorSchemes` entry (plus
   `_environmentNames` [environment, GlassDesert] so 90/360 keep theirs) and SongCore `_colorLeft` ...
   `_obstacleColor` per difficulty. An uploaded cover (`POST /api/songs/{id}/cover`, JPEG/PNG by magic
   bytes, <= 10 MB) is stored as `songs/{id}/cover.jpg|png` beside `work/` so re-analysis keeps it;
   `SongStore.Analysis` points `Cover` at it (`../cover.png`, so writers use only the file name);
   `DELETE` restores the original.
8. **Modes** (`GeneratorSettings.Modes`, written next to Standard for the same difficulties):
   `OneSaber` is planned anew with one (right) saber covering the whole grid (no doubles, rhythm gap =
   same-hand gap, 80 % density, no crossover/hand-role costs, cell prior = mean of both hands, phrase
   targets from both halves); `90Degree` / `360Degree` reuse the Standard objects plus v3
   `rotationEvents` (`RotationGenerator`): early 15° turns (30° in loud sections) on a note after >= 0.5 s
   of rest, every 2 bars (4 on Easy/Normal) and at section changes; 90° keeps the heading within ±45°,
   360° keeps turning and may reverse at a section. The web app shows Standard only; the other modes are
   in the zip / ArcViewer.
9. **Output**: Info.dat v2.1.0 (one difficulty set per mode) + difficulty v3.3.0 (`bpmEvents` for tempo changes, `rotationEvents`, group lights, notes with angle offsets, arcs as `sliders`, chains as `burstSliders`), `song.egg`, `cover.jpg`, zip.

## Container

One slim image (`Dockerfile`: aspnet + app + UI + worker source + uv, ~420 MB) for every accelerator;
nothing heavy is baked in. `docker/entrypoint.sh` (root only to chown the bind mounts to
`ABEAT_UID:ABEAT_GID`, then `setpriv` to that user, keeping the GPU device groups) starts
`docker/provision.py` in the background and the server in the foreground. provision.py detects the
accelerator (`ABEAT_ACCEL=auto`: NVIDIA device -> `cuda`, /dev/kfd -> `rocm`, Intel render node ->
`xpu`, else `cpu`; `cuda12` and `none` by hand), installs uv-managed Python and
`uv sync --frozen --extra ml --extra <accel> [--extra lyrics|roformer]` into
`/runtime/envs/<accel>-<hash of uv.lock+accel+extras>` (uv cache in /runtime, hardlinked), prefetches the
beat_this/Demucs models into /models, fetches ArcViewer into /runtime/arcviewer, deletes older envs and
writes `status.json`. The torch flavors are exclusive extras in analysis/pyproject.toml (`[tool.uv]
conflicts`) with per-extra indexes: cpu, cu130, cu126, rocm7.2, xpu (+ their triton packages); the GPU
wheels carry their own CUDA/ROCm/oneAPI libraries, so one image serves all, the host only provides the
driver (compose override files per vendor). The worker picks its torch device in `accel.device()`
(`ABEAT_DEVICE` overrides). deno for yt-dlp is a wheel in the env. Volumes: /data, /models, /runtime.

## Desktop app

`desktop/` is an Electron shell around the same server (no second implementation). `scripts/build.mjs`
builds the UI, `dotnet publish -r <rid> --self-contained` the server (wwwroot inside; a machine-local
`public/bsviewer` is stripped), copies the worker source (pyproject, uv.lock, src), `docker/provision.py`
+ `fetch-arcviewer.sh` and a pinned uv binary into `desktop/stage/`, which electron-builder ships as
extra resources: Windows portable .exe (x64), Linux AppImage (x64), macOS dmg (arm64, ad-hoc signed;
PyTorch has no Intel-Mac wheels). `main.js` resolves the home folder (next to the exe / AppImage / .app;
the user data folder when that is read-only, under /Applications or translocated; `ABEAT_HOME`), copies
the worker source to `runtime/analysis` (uv installs it editable; the bundle is read-only) when the app
version changes, runs `uv run --python 3.12 provision.py` with the container's variables pointed at
`data/`, `models/`, `runtime/` (provision.py handles `Scripts\*.exe` on Windows and takes `cpu` on macOS),
then starts the server on a free port as `http://localhost:<port>` (localhost, so ArcViewer may fetch
zips over plain http) and loads it in the window. Child processes run in their own process group
(taskkill /T on Windows) and stop with the app; `ABEAT_PARENT_PID` also makes the server exit when the
app dies. Output goes to `runtime/logs/`. `preload.js` exposes `window.abeatDesktop` (only to the app's
own origin) for the YouTube sign-in in `youtube.js`: a `persist:youtube` session with a plain Chrome user
agent (Google refuses Electron's); closing its window writes the session's youtube.com cookies to
`data/cookies.txt` (Netscape format, marked as ABeat's), which the worker passes to yt-dlp (fetch.py
`_cookies`: `ABEAT_COOKIES`, `$ABEAT_DATA/cookies.txt`, `ABEAT_COOKIES_FROM_BROWSER`); the next sign-in loads
that file back first, since yt-dlp rewrites it as YouTube rotates cookies. The UI (`desktop.ts`) shows the
sign-in on a failed bot-check download and in the manual page (`/manual`, docs/MANUAL.md bundled via the
`@manual?raw` alias, `<div data-youtube-signin>` is the slot). `.github/workflows/desktop-release.yml` builds the three on
their own runners and publishes them as the GitHub Release `v{VERSION}` when a new VERSION reaches main.

## Evaluation

`FlowAnalyzer` scores any map (v2/v3/v4) with the physical part of the cost model plus wall-clash
and bomb-hit checks; hand clashes are clashing doubles and same-cell cuts by the other hand < 0.2 s apart. Flow score = 100 * exp(-mean cost / 7), calibrated so curated human maps average ~85.
Sliders/windows (same hand < 90 ms apart) count as one swing; dots take the direction leading into
the next note. Use it to compare generated maps with
human ones (`abeat check`).

`MovementAnalyzer` (part of every `FlowReport`) measures each pair of consecutive swings of one hand
(same swing model: 0.6-cell overshoot, stacks/sliders = one swing, dots resolved, angle offsets
applied; gaps > 1.5 s are rests and skipped):
- turn: angle between the new swing and a clean reversal of the last (0 = down→up, 90 = down→left)
- travel: saber-tip distance from the last swing's exit to the new swing's entry, grid cells
- strain = (1 + 0.7 per 45° of turn beyond 45° + 0.5 per cell of travel beyond 1) / gap: effective
  swings per second. Shape fitted on curated maps: humans give 0° and 45° moves the same minimum gap
  and any travel up to ~2.5 cells, but 90° turns ~1.7x the time
- the map's strain p90 maps to a continuous difficulty rank (1 Easy ... 9 Expert+) by interpolating
  the human medians per difficulty (`movement-prior.json`): orders 98.9 % of within-song difficulty
  pairs correctly (78 % for swing rate alone), and lands within one level for 95 % of difficulties
- moves above the difficulty's human p98 are `Strain` issues (shown on the timeline)

`abeat movement [dir]` prints per-map reports and, for a folder of maps, per-difficulty tables (mean
over maps, and the share of moves per turn x travel cell with their median gap); `--csv` dumps every
move, `--write-prior` rewrites the prior.

## Web app

- `SongStore`: `data/songs/{id}/` with `source/`, `meta.json`, `work/` (analysis), `settings.json`
  (current settings), `reference/` (human map: its .dat files and cover; `map.zip?version=human` zips them
  with the `source/` audio) and `generations/{yyyyMMdd-HHmmss-fff}/`
  (`Generations`: `generation.json` with app version, draft flag and the BPM/padding it was written
  on, its `settings.json`, `map/` with the .dat files and cover). File based; survives restarts via the Docker volume.
  A pre-history `map/` folder is moved into `generations/` on first access.
- Storage: each song's audio is stored once. Versions keep no audio and no zip: `map.zip` and playlist zips
  are built per download (`Generations.Files`/`Zip`, `MapPackager.Zip`; audio and images stored, .dat
  deflated) with `work/song.egg`. When a re-analysis changes the padding, `CommitNextWorkDir` moves the old
  song.egg to `audio/pad-{padSec}.egg` for the versions written on it (`Generations.AudioPath`), and
  `PruneAudio` drops it once no version needs it (version deleted, or the padding is current again); the
  same padding always decodes to the same audio. At startup `Generations.Compact` removes what v0.3.5 and
  older stored twice (each version's `map/song.egg` + `map.zip`, `reference.zip`).
- Small read-only endpoints: `GET /healthz` ("ok", container health check), `GET /api/defaults` (default
  `GeneratorSettings`, built-in difficulty profiles, the environment list), `GET /api/songs/{id}/environments?seed=`
  (song character and the 8 best-suited environments, `auto` = what Auto picks), `GET /api/songs/{id}/colors`
  (cover colour scheme, null for a near-grey cover, and the game's defaults), `GET /api/songs/{id}/analysis.json`
  (the worker's file as a download, without the taps layer that `/analysis` adds).
- `ABEAT_MARK_AI=true`: `Generations.Save` appends " (AI)" to the level author (map files have no AI flag).
- `AnalysisQueue`: one analysis at a time; with `ABEAT_AUTO_GENERATE=true` (default off) it then generates
  with the song's saved settings (also for `/admin/import`), otherwise maps are made from the song page. Every analysis writes `work.next/` (the cached
  `stems/` and `download/` are moved into it, not copied, and moved back if it fails or is cancelled) and `SongStore.CommitNextWorkDir` swaps it in only on success, so the
  current analysis and all versions stay usable during a re-analysis and after it fails or is cancelled
  (`POST /songs/{id}/cancel` kills the worker). `SongMeta.HasAnalysis` = usable (the UI gates on it, not
  on `Status`, which is the job state); `AnalysisRevision` tells clients to reload. Jobs wait for
  `WorkerRuntime` (container: /runtime/status.json written by provision.py) and run its worker.
- API: `/api/songs` (list, upload), `/api/songs/url`, `/api/songs/{id}` (+ `/analysis`, `/audio`,
  `/cover`, `/settings`, `/map.zip[?version=]` with CORS for ArcViewer (newest generation by default),
  `POST /generate[?draft=true]`, `POST /reanalyze`); `POST /api/folders/reanalyze {folderIds, all}` queues the
  folders' songs (and sub-folders') with stems on and sung notes (lyrics kept), so each gets the lead melody
  line; songs already having one (`SongStore.HasMelody`) are skipped unless `all`, busy songs always.
  Songs page "Re-analyze…" (`ReanalyzeFolders`, ticks kept in localStorage): e.g. the vocabulary corpus
  (Curated folder = the 89 BeatSaver curated maps, imported from `abeat fetch-maps` zips, OST 4-8 and the music packs) overnight.
- Versions: every generate appends a generation; `draft=true` (UI auto-regenerate) replaces the newest
  generation if it is a draft, so tweaking settings does not flood the history.
  `GET /versions` lists generations (newest first, with note-timing F1 vs the human map per
  difficulty) plus `human`; `GET|DELETE /versions/{v}`, `GET /versions/{v}/settings`;
  `GET /compare?a=&ad=&b=&bd=` runs `MapComparer` on any two (version, difficulty) pairs (B = reference).
  All versions are re-timed onto the current analysis grid (`Generations.OnGrid`, through both tempo maps), so they stay
  aligned after a re-analysis. A map's tempo comes from v3 `bpmEvents` / v2 type-100 events or, for v4 maps
  (official ones), the BPMInfo.dat `bpmData` regions (beat span over sample span each); v2 `_customData._BPMChanges`
  are editor-only (notes stay in Info-BPM beats). Without the regions, official maps drifted off the timeline
  (Heavy Weight's notes are half-beats of the stated 89 BPM: F1 0.15-0.21 -> 0.59-0.76).
- Playlists (`PlaylistStore`, `data/playlists/{id}.json`): entries are (song, generation). `/api/playlists`
  CRUD, `POST /{id}/entries`, `GET /{id}/download.zip` (one folder per entry with Info.dat `_songSubName`
  set to "ABeat #n", plus a `.bplist` referencing each map by level hash = SHA-1 of Info.dat + difficulty
  files in Info.dat order) and `/{id}/playlist.bplist`. Human reference maps can't be added. BSManager's
  one-click links (`beatsaver://`, `bsplaylist://`) resolve maps through api.beatsaver.com only, so
  generated maps are installed with BSManager's zip import instead.
- Song-list folders (`FolderStore`, `data/folders.json`): at most two levels (a sub-folder's parent is a
  top-level folder; a folder with sub-folders cannot move under another). A song is in 0-1 folder
  (`SongMeta.FolderId`, null = top level). `/api/folders` CRUD (`PATCH` renames with `name`, moves with
  `parentId`), `PUT /api/songs/{id}/folder`. Deleting a folder moves its songs and sub-folders up a level.
- ArcViewer (GPL-3.0, AllPoland) is fetched by `scripts/fetch-arcviewer.sh` (pinned v0.8.1 deploy commit)
  into the git-ignored `src/Abeat.Web/arcviewer` (Docker: `/opt/abeat/app/arcviewer`, or
  `ABEAT_ARCVIEWER_DIR`) and served same-origin at `/arcviewer/`; `/api/config` reports `arcViewer`
  and the UI falls back to the public site without it. ArcViewer (Unity) refuses plain-http downloads
  except from localhost, so other devices open it and the zip through the https listener
  (`ABEAT_HTTPS_PORT`, self-signed LAN certificate; `/api/config` reports `ABEAT_HTTPS_PUBLIC_PORT` when the
  container publishes it under another host port). Routing runs after the static files so the SPA
  fallback doesn't swallow `/arcviewer/`.
- Machine-local UI extensions: `src/abeat-ui/src/extensions.ts` eagerly globs the git-ignored
  `src/local/*/index.ts`; an extension's `versionLinks(song, version, zipUrl)` adds buttons next to Zip/ArcViewer.
  Nothing under `src/local/` (or files it relies on that a local tool installs) belongs in the repo.
- Lyrics: `GET|PUT /api/songs/{id}/lyrics` (`lyrics.txt`), passed to the worker on re-analysis.
- Tap along: `GET|PUT /api/songs/{id}/taps` (`taps.json`: run 0 right hand, run 1 left, song.egg seconds;
  per run `exact` and `appended` batches); `POST /api/songs/{id}/taps/from-human/{difficulty}` replaces them
  with the human map's notes (right/left hand runs, exact). The UI scores them in `utils/taps.ts` (appended
  batches moved onto their run's latency by `viewRuns`, per-hand median offset removed, ±70 ms matching). `SongStore.Analysis`
  applies `TapAligner` (layer `taps`, `analysis.taps`), PUT invalidates the cached analysis and the UI reloads it;
  the settings' `tapPriority` slider sets how strongly taps claim notes; `POST /api/songs/{id}/fit-taps`
  (body: settings) returns `TapFit` limits for every difficulty (404 without taps), which the UI puts into
  `profileOverrides`.
- Reference maps: `POST /api/admin/import {path}` (loopback only) imports an analysis work dir or a
  human map folder with its `abeat-work` analysis; the human map is kept in `reference/` and served as
  version `human`. From the UI: `POST /api/songs` with a `.zip` and `POST /api/songs/url` with a BeatSaver
  link / `!bsr` / bare key (`BeatSaverClient.ParseKey`, `ByKeyAsync` on `maps/id/{key}`, then the
  version's zip) both go through `SongStore.ImportMapZip`: unzip under `data/incoming/` (<= 1 GB
  unpacked, entries outside refused), the shortest-path `Info.dat` is the map, the song file must sit
  inside it, then `Import` with the add form's analysis options; the song is queued for analysis.
- Song page comparison: A (gold) and B (violet) each pick a version + difficulty; with both shown every
  timeline lane splits into an A row (top) and a B row (bottom), notes without a counterpart in the
  other version (±50 ms) are ringed in their version's colour and marked on an "only" strip, and the
  player view shows both grids.
- UI: React SPA with ABook's layout (collapsible sidebar, theme toggle) and a Beat Saber palette. The
  sidebar lists the 10 songs with the most recent generated version (`lastGeneratedUtc` on `GET
  /api/songs`, computed from the newest saved version, else the add time); the **Songs** page (`/songs`)
  lists and filters all of them; the **Vocabulary** page (`/vocabulary`, `GET /api/vocabulary` = the
  embedded style-prior.json) draws every streak (per length: notes numbered, earlier ones faded), two-hand
  streak (both hands' notes numbered in one grid, a double under one number; "alternating only" filter), move,
  stack, double shape and figure per difficulty on a 4x3 grid, sorted by how many maps use it (`streakUse`, `pairStreakUse`,
  `figureUse`, `moveUse`, `stackUse`, `doubleUse`)
  (blue saber = accent, red saber = secondary). Canvases redraw per animation frame from the
  `<audio>` element's current time.
