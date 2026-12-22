# Release notes

## v0.4.0 — 2026-12-22

- **Lighting survey times the game levels right**: the official levels pin their beats to the audio in BPMInfo.dat, and the survey read only their BPM, so their lights were placed up to 300 ms off (e.g. Dancing's Not A Crime, Enemy); maps with BPM changes were skipped. Both now go by the map's own tempo, the survey covers 337 maps (was 304), and the lighting prior was learned again from it.
- `scripts/timing_check.py`: checks the analysis (beat grid, downbeats, sections) against the 337 human reference maps. First run: the beat grid agrees with the mappers' (80 % of beats within 20 ms; in the 10 songs where the grids differ by a constant offset, the mapper's grid is the one that is off). Downbeats agree with the mapper's bars in 173 of 192 maps. Sections are the weak link: the human lightshow changes scene right on an analysis section start only 21 % of the time (other downbeats: 8 %).

- **Lights follow the music like human lightshows**: a new survey lines up the lightshows of 304 game levels and curated maps with their songs and measures, per environment, what the lights do in quiet, mid and loud parts, over build-ups and on drops. abeat's lights now follow those numbers. Classic stages: hits fade out instead of staying lit (lit 39-67 % of the time, human 43-55 %, before 72-100 %), the rings keep turning through the whole song, short strobes go to drum rolls and fills, colours swap about as rarely as human maps swap them, and drops flash in the section colours (classic maps never use white). Group stages: white is a colour of its own where the environment's maps use it (about a fifth of the lights), colours swap 2-4x less often, moving lights land on the beat at the human cadence and swing about as far in quiet parts as in loud ones (human maps don't fold lights together over build-ups), and drops flash white only where the environment's maps do. Environments with few or no analysed maps learn from the maps there are.
- **Calm parts rest**: abeat no longer keeps the note rate through calm stretches. A note needs a sound about as clear as the song's typical note, and the beat fill that padded quiet bars only runs in loud ones, so pads, held vocals and breakdowns get few or no notes, as in human maps. On 32 songs (taps off) about 8 % of bars are now nearly empty (human maps 7 %, before 4 %); timing match with human maps 0.647 -> 0.644 together with melody focus. New setting **calm** (default 0.5, 0 = the old behaviour).
- **The main part is never calm**: notes on the melody line or the vocals are exempt from the calm rule, so a quiet solo violin or a soft vocal keeps its notes and only filler rests. On the 174 vocabulary songs, nearly empty bars 5.2 -> 3.9 % (human maps 5.0 %); Lindsey Stirling's Untamed and Monday Not Sick Anymore 13-15 -> 9 % (human 6 %).
- **Quick passages alternate**: main-part notes under 0.2 s apart are no longer pinned to the melody hand, so the planner splits them note by note as human maps do (87 % of such notes alternate in human maps; abeat 74 -> 75 % on the 174 songs, Lindsey Stirling's four maps 49 -> 65 %).
- **Melody focus**: notes on the melody or vocal line rank above drum hits of the same strength, so the map follows the tune where there is one. New setting **melody focus** (default 0.5, 0 = off).
- Hand roles even out when one hand would lead most of a song (a long loud part next to sparse calm ones): the other hand also takes the half-bar beats there.
- **Re-analyze folders** (Songs page, *Re-analyze…*): tick folders and queue their songs for a re-analysis with stems, sung notes and the lead melody line, skipping songs that already have it; the ticks are remembered, so a batch is one click to start overnight. The 89 curated BeatSaver maps are now in their own **Curated** folder.
- `abeat bench` shows how density follows the song (empty / sparse bars, quiet-to-loud density, notes on the melody) and writes every bar with `--bars`.
- `abeat bench --hands f`: does one hand follow the main part (melody + vocals)? Same-hand and alternating shares of consecutive main-part notes by gap, per-phrase role split against a shuffled baseline, which hand moves, and whether rows follow the pitch.
- Dragons 2 lighting review: how far a light group moves is now the typical map's range, not the range of all keyframes pooled, so one map that parks Dragons 2's underground at 69 (35x its limits) in more keyframes than all other maps together no longer sets its travel (0-69 -> 0-2). The environment survey was rerun on today's BeatSaver ratings, which also refreshes the other environments' layouts.
- `abeat bench --layers f`: per onset layer (melody, vocals, other, drums, bass...), how many of its onsets have a map note and how many notes sit on one of its onsets, for the human and the generated map.
- **Song audio is stored once**: saved versions no longer keep their own copy of the song and a zip with another copy. Zips (download, ArcViewer, playlists) are put together when asked for, and a version made before a re-analysis moved the beat grid keeps the one earlier song file it needs. On first start the old copies are removed (about 4.2 GB of the 15 GB of song data here). A re-analysis moves the cached stems and download instead of copying them. `scripts/style_prior.py --corpus` learns from the app's Curated folder, so the separate map downloads are no longer needed.
- **Lighting learns from the game's own levels**: the environment survey now reads every official level in the app's *Game levels* folders (165 levels, all packs and OSTs) on top of 14 BeatSaver maps per environment, e.g. Linkin Park 2 33 maps (19 game levels), Dragons 2 27, Coldplay 26. The game's v4 files leave out default fields; the reader no longer skips them.
- Docker: the container no longer restarts in a loop on hosts with GPU device nodes (`setpriv: failed to execute 0,18`); the server and the analysis worker it starts keep the GPU nodes' groups (never root's).
- **Lighting learns from the app's curated maps**: the survey reads the *Curated* and *Curated by environment* folders (173 maps) next to the game levels; BeatSaver search only fills environments these leave under 14 maps (e.g. Default 40 maps, Linkin Park 2 20, Weave 6 game levels + 8 curated).
- **Auto skips environments with few reference maps**: 15 environments with fewer than 6 reference maps (Curated, game levels and the top 10 per environment of the top 500 curated BeatSaver maps, 84 of which are now in the new **Curated by environment** folder) are never picked by *Auto* or suggested, and the environment picker lists them in their own group, *Few reference maps*.

## v0.3.4 — 2026-10-22

- **Tap latency up to +300 ms** (was +160): taps recorded through Bluetooth headphones come ~220 ms late, past the next sixteenth, so the aligner took the wrong grid line and every tap landed one sixteenth late on a drum hit. On Deep Down (vocal taps) the run aligned at -5 ms; it now aligns at +220 ms, matching where the vocal stem's syllables start. Heavy Weight (+60 before) is +220 too; the wired runs of Lighter, Everlasting and Bangaranga keep their latencies. Regenerate tapped songs to pick it up.
- **Held arcs**: a long melody or vocal note that the hand has no next note for gets an arc that follows the sound to its end and stops there without a note, ending in a dot next to the head or one cell towards that hand's next note. Curated maps end about 8 % of their arcs this way; generated maps now have 1-4 per difficulty, the longest held notes first. Part of the **Arcs** switch.
- **Melody hand**: in sections with a melody or vocal line to follow, one hand plays the melody and the other the beat, and they swap where the leading hand swaps (drops vs the rest). On 5 songs (taps off), the beat hand now plays 87-97 % of the beat notes (was 20-35 %) and the melody hand 78-95 % of the melody notes (was 66-85 %), with equal or slightly better flow and no resets. New flow weight **melody hand** (default 1.5, 0 = off); the CLI shows how well it was kept.
- **Sung notes is the default** for vocal onsets (new songs, CLI and worker); it falls back to spectral flux when the worker has no pitch model. Existing songs keep what they were analyzed with.

## v0.3.3 — 2026-10-21

- **Human map → taps**: a song with a human map has **Use as taps** in the Tap panel. Pick a difficulty and its right-hand and left-hand notes become the two tap runs, with the mapper's exact timing (no latency removed, no snapping onto onsets); notes of both hands at once become doubles. Generate then remakes the map on that rhythm, or builds easier difficulties from it.
- **Append from playhead** keeps each appended batch as its own recording with its own latency, instead of merging it into the run. Before, taps appended to a human-map run stayed late by the browser's latency (the run as a whole looked latency-free); now a batch of 8+ taps finds its own latency from the song, and a shorter one takes the run's, the song's other recordings' or a typical 65 ms. An appended tap on a human-map note leaves the note's timing. The Tap panel shows each batch's latency.
- The Tap panel has a **Clear taps** button (was a small "clear" link).

## v0.3.2 — 2026-10-21

- **Two-hand streaks**: the vocabulary now also knows 4 notes in a row across both hands (left-right-left-right, right-right-left-right, with doubles too), 950-3600 of them per difficulty, learned from the same curated and official maps. The generator plays known ones about as often as human maps do instead of almost never: on 16 songs with taps off, two-hand streaks went from 0-3 % to 14-17 % of two-hand stretches on Easy to Expert (human maps 17-19 %) and 4 % on Expert+ (6 %), with no loss of flow or timing. They are matched, not maximised. New flow weight **pair streak** (default 3, 0 = off); the Vocabulary page has a **Two hands** tab with both hands' notes numbered in one grid and an "alternating only" filter; `abeat bench` shows the share as "pair4".

## v0.3.1 — 2026-10-21

- **Fit to taps**: a new button in the Speed and density settings sets the limits so Expert+ has room for every tap you recorded: max notes/s for the busiest tapped bar, the min gap for the two closest taps, the hand gap for every other tap (the burst gap follows). Easy to Expert move by the same ratios to their built-in values, so they stay as far below Expert+ as before. Only loosens, only when pressed, and does nothing without taps; each difficulty's "reset" undoes it. On a test song with a bar of sixteenth taps, Expert+ went from missing some taps to a note on all of them.
- **Streaks**: the vocabulary now knows runs of 4, 6, 8, 12 and 16 notes of one hand (and 3), not just pairs. Each hand continues known streaks about as often as human maps do (Expert+ 26 % of notes, Normal 58 %), and overlapping ones chain into long runs made entirely of human pieces: on a test song, notes inside 8+ note runs went from 0 % to 37 % on Normal, with no loss of flow. A plain bonus overshot (three quarters of all notes on Easy-Hard, humans a fifth), so it is matched instead. Exact runs past 8 notes rarely repeat between maps, so 12- and 16-note streaks are few. The Vocabulary page has a **Streaks** tab per length; `abeat bench` shows the streak share ("strk4") and the share in long runs ("long") next to the human map's.
- The vocabulary also learns from 85 official maps (OST 4-8, Coldplay, Imagine Dragons, Billie Eilish, Lady Gaga, Electronic Mixtape, Shock Drops, The Weeknd), whose difficulty levels are strict, and from the curated maps saved in the new format, which were skipped before. Easier levels keep lower: Easy uses 23 figures with 2 on the top row (was 30 and 7).

## v0.3.0 — 2026-10-21

- Lead melody: with stems, the analysis finds one melody line through the song, whoever carries it: a singer, a violin, a synth. Stems can't tell (Demucs often puts violin and synth leads in the vocal stem), so CREPE pitch on the vocal and other stems decides which one leads, moment by moment, or that nothing does (drum breaks, pads), and basic-pitch gives that stem's notes. It is the new `melody` layer (weight 0.8): its notes carry the melody's pitch and held length, so arcs, angle leans and the melody lights follow one line instead of whichever stem was loudest. The timeline shows it tinted by the stem carrying it (pink vocals, teal other). Adds ~2 min per song on a 4-core CPU, cached with the stems; the app and CLI always run it (the worker alone skips it with `--melody off`).
- Official (v4) maps line up again: their beat timing in BPMInfo.dat is now read, so the Human version of OST songs (Lindsey Stirling, Queen, Linkin Park, Coldplay and more) no longer drifts off the timeline and the comparison scores mean something (Heavy Weight F1 0.15-0.21 -> 0.59-0.76). v4 maps show their mappers instead of "ABeat by CHDS".
- Lead melody, checked against tapped melody: where the voice and the violin play equally loud, neither used to count as the lead and those stretches came out melody-free. A stem as loud as the other now counts fully: Heavy Weight's tapped melody is caught 58 % of the time (was 55 %; 62 % on the violin), and the melody finds more of the notes in human maps (recall 0.37 -> 0.40).
- Settings saved before a new onset layer existed get its default weight instead of switching it off.

- Light colours: the scene no longer wears the note colours all song. Cover palettes give the left/right lights their own hues (each saber hue turned 45° away from the other saber, or a third cover hue), and the boost colours are now the saber colours, used as an accent: boost is on for two bars on drops and at the start of the loudest sections instead of for whole sections.
- The lights no longer cut to black two beats after the last note: the stage holds in the last section's colour through the outro, dims with the music's loudness and fades out as the music stops (classic lights, group lights and the environments' basic lights); laser speeds settle low.
- Runway and floor lights stay lit like in curated maps: the environment survey now learns how much of the playing time maps keep each light group lit (`lit`, from the cached maps), and groups kept lit at least half the time glow in the section colour between flashes, over about that share of the song, loudest sections first. Runways were lit 25-55 % of the playing time in most environments (curated 70-94 %), now 71-97 %; runways mappers only flash (Rock Mixtape, Panic 2.0, The Second) keep flashing.
- No more long walls framing an empty intro or outro: the 6-beat side walls of calm sections now start 4 beats after the first note and end 4 beats before the last, and only frame stretches that have notes. A third of all long walls in generated maps sat before the first note or after the last (2.6 per difficulty; curated maps 0.13).
- Taps drive the map: your tap-along runs now tell the generator where you want notes. They are lined up with the song first: each run's latency is found (Heavy Weight +60 ms, Lighter +70 ms) and taps move onto the nearby onset of the song; the two runs only mark moments, not hands, and a moment both runs tapped becomes a double. A new **tap priority** slider (default 1) sets how strongly taps claim notes: at 1 every tap goes before any untapped sound of its bar, and bars with more taps get extra notes up to the difficulty's limit; 0 ignores them. On four tapped songs Expert+ now has a note on 94-99 % of the taps (was 42-64 %). The Tap panel shows the latency found, and the timeline the aligned taps. Without taps nothing changes. CLI: `--taps taps.json`, `--tap-priority`.
- The manual and README match the code again: difficulty profiles (NJS, jump distance, densities, gaps, dot cost), flow weights (no `pitch` weight; `figure`, `move`, `stackAccent`, `burst` and the new hand roles), default settings (all difficulties, environment Auto, crouch walls off, rhythm walls, cover colours), Auto-regenerate being off by default, environments beyond Default/Pyro, wall colours on the timeline, and that note rows never follow the pitch.
- Every generator setting explains itself on hover: what it does, what its value means and its default (sliders, switches, difficulties, modes, speed limits, flow weights, onset layers), plus the Auto/Defaults buttons and the player's speed and follow controls.

## v0.2.27 — 2026-10-18

- YouTube's "Sign in to confirm you're not a bot": downloads use a `cookies.txt` from the data folder (or `ABEAT_COOKIES`, `ABEAT_COOKIES_FROM_BROWSER`) and the error now says how to add one (manual: "YouTube asks to sign in"). Worker output is read as UTF-8 on Windows (no more "youΓÇÖre").
- Desktop app: YouTube sign-in inside the app. A failed download shows **Sign in to YouTube** and **Retry download**; the sign-in window is a separate in-app browser whose youtube.com cookies go to `data/cookies.txt` when it closes (yt-dlp keeps them current, the next sign-in resumes from them). Help → YouTube Sign-in opens the manual's section, which has the live sign-in status and sign-in/sign-out buttons.
- Manual in the app (left panel, Help → Manual / F1 in the desktop app): `docs/MANUAL.md` rendered with its anchors. It now starts with what ABeat consists of (app, server, analysis runtime, ArcViewer, the data folders), a desktop quick start and a tour of the left panel.
- Release page and manual: run the desktop app from an empty folder; to upgrade, replace the executable with the new one.
- Manual credits list every part ABeat uses (app, server, desktop shell, analysis runtime, ArcViewer) with its purpose, licence and whether it is bundled, downloaded or build-only; the desktop app ships the .NET and uv licence texts in `resources/licenses`.

## v0.2.26 — 2026-10-18

- Desktop app (`desktop/`): an Electron window around the same server, built for Windows x64 (portable .exe), Linux x86_64 (AppImage) and macOS arm64 (.dmg) and published as GitHub Releases by `.github/workflows/desktop-release.yml`. It keeps `data/`, `models/` and `runtime/` next to itself and installs the analysis runtime on first start with the container's `provision.py`, which now also runs on Windows and macOS. ArcViewer works inside the app without HTTPS. Docker is unchanged.

## v0.2.25 — 2026-10-17

- Rock Mixtape review: a light group's rotation axes come from real turns only (mapping tools write hold-only keyframes on every axis, which listed axes the game doesn't have: Rock Mixtape, EDM, Pyro, Dragons 2, Panic 2, Queen and others stop turning lights on axes the game ignores; Lizzo's rainbow ends gain their real y turns); rails move as often as curated maps move them instead of every bar, and groups beyond the roles join the downbeat chases at their own learned rate, taking turns, instead of all flashing every bar (Rock Mixtape's eyes and equalizer 0.28 -> 0.08 switch-ons per beat, curated 0.06).

## v0.2.24 — 2026-10-17

- The Weeknd review: rails that curated maps start away from home (The Weeknd's buildings and lamp rings sit sunk below the stage until the song opens up) start in that intro pose and rise home on the first loud section or drop; translation axes mappers only ever set to one value are dropped (they did nothing in game); the survey can pin style-reference maps (The Weeknd: map 37114), which makes its rarely lit arrows and ring lasers set pieces as in curated maps.

## v0.2.23 — 2026-10-17

- Lizzo review: basic types 8-12 count as lights where their values say so (Lizzo's peaches 7/8 now fire together as curated maps do instead of 7 copying the floor, plus type 8 in Britney, Monstercat 2, Metallica and Coldplay); light groups turn as often as curated maps turn them (Lizzo's rainbow and end lasers turned 4-8x too often) and the melody tracer is the group mappers turn most.

## v0.2.22 — 2026-10-17

- The Second review: its ring spacing (basic type 9, a step value, not a light) pulses between the low and high spacing curated maps use, ramps down over build-ups and jumps open on drops; group roles go by how often mappers switch each group on (the busiest roles to the busiest groups), so the per-group rhythm matches curated maps far better in every group environment (rank correlation with curated rates 0.37 -> 0.76 on The Second, 0.19 -> 0.70 on Weave, -0.10 -> 0.67 on Lattice).

## v0.2.21 — 2026-10-17

- Song folders: the Songs page lists folders first, then the songs in no folder; folders nest up to two levels, songs sit in at most one. Create, rename, move and delete folders from the page (deleting moves the contents up a level); drag songs or folders onto a folder or breadcrumb, or pick a song's folder on its page. The filter searches every folder and lists matching folders as well as matching songs, each with the folder it is in.
- EDM review: a light group's home is the angle curated maps leave it at longest, not the one keyframed most (mappers flick EDM's circles out and straight back, so the close ring was turned sideways most of the song); groups that rest at home most of the time come back home between downbeat swings.

## v0.2.20 — 2026-10-17

- Pyro review: group environments light their own basic switches (runway, projectors, logo...) the way curated maps do (types, rates, colour/white/transition shares and mirrored pairs learned per environment), instead of no basic events at all; groups mappers switch on far less often than the rest (Pyro's fire jets) are set pieces that go off on drops and loud downbeats at the curated rate (16 bursts in Pretender instead of 147 on melody notes).

## v0.2.19 — 2026-10-17

- Weave review: light groups also turn about their second axis where curated mappers do (all of Weave's groups turn on y in most maps), each axis between its own learned poses; the environment survey ignores keyframes that only hold the previous value (they made 0° look like home) and takes light counts that at least three maps agree on, shared by mirror partners.

## v0.2.18 — 2026-10-17

- Light rails move on every axis mappers use, not only the main one (Lattice's cube clusters now sit out, down and forward from the start like in curated maps), and swings and pumps take as long as the eased moves curated maps make in each environment (Lattice 0.75 beats instead of 2-4).

## v0.2.17 — 2026-10-17

- Songs imported from a Beat Saver map (zip or BeatSaver link) use the map's own cover instead of the one generated from the audio; it drives the map colours and goes into generated versions, and an uploaded cover still overrides it.
- Light group motion follows how curated mappers place each group: the environment survey now learns every group's mirror partner (Lattice pairs group n with n+7, which the game mirrors itself) and the angles and distances mappers move it to. Lights start at their home pose, swing between learned poses (no more sign-flipped partners or pushes in the wrong direction, e.g. Lattice rails moved up and forward where mappers move them down), gather home over build-ups, burst to their widest pose on drops and settle home at the end.

## v0.2.16 — 2026-10-08

- Move vocabulary: hands cross to the other side only where a move curated mappers use leads there (the fixed "each hand owns its side" rule is gone); stacks (one swing through 2-3 lined-up notes) from the curated stack shapes, mostly on strong beats. New **Vocabulary** page draws every move, stack, double shape and figure per difficulty.

## v0.2.15 — 2026-10-08

- Machine-local UI extensions: a git-ignored `src/abeat-ui/src/local/<name>/index.ts` can add links next to each map version (see `src/abeat-ui/src/extensions.ts`).
- Arcs over 0.3-2 s same-hand gaps (not 1-4 beats, which half-time tempos made too long for loud parts) and on doubles, so both hands can arc together; doubles spread over the sections instead of piling into the loudest; rhythm walls ~0.15 s and full height where free, so a saber in the outer lane buzzes on the beat (after Bytrius' The Emptiness Machine).

## v0.2.14 — 2026-10-07

- Click the cover on a song page to upload a new one (JPEG or PNG, up to 10 MB); new versions use it, the cover colours follow it, and it survives re-analysis. The small × on the cover goes back to the original.

## v0.2.13 — 2026-10-07

- **Cover colours**: maps take their saber, light, boost-light and wall colours from the cover art (the cover's two strongest hues for the sabers, the warmer one on the left; a third hue for boost lights). Written for vanilla (Info colour scheme) and SongCore. Covers with almost no colour keep the game's colours.
- Every colour can be set by hand next to the Environment picker; **Detect** fills them all from the cover so you can tweak from there, **Clear** drops the hand-set ones.

## v0.2.12 — 2026-10-07

- **Every environment**: the Environment picker lists all 46 environments of moddable Beat Saber (classic and group lights), and **Auto** (the new default) picks one that suits the song: how often a kick lands on the beat (dance floor vs. band), how dark it sounds, its intensity and tempo; the picker shows what Auto chose and the best matches for the song, and each version is labelled with its environment.
- The layouts come from a survey of 14 well-rated maps per environment (`scripts/environment_prior.py`): which light groups mappers light, turn and move, on which axes and how far, and which special events they use.
- Group environments (Weave to The Prodigy) get a lightshow on their own light groups, and the lights move with the song: slow drifts in quiet parts, swings on the bars in loud ones, a fold-together over each build-up that bursts open in white on the drop, and one group tilting with the melody. Special set-piece events go off on drops.
- Classic environments: build-ups spin the rings faster and faster with rising laser speeds, drops flash white with a ring zoom and boost colours; extra lasers (Gaga, Billie, Skrillex, Interscope) play hats and melody, and set pieces (Gaga's towers, Interscope's cars) rise for loud parts and drops.

## v0.2.11 — 2026-10-07

- Song page: the re-analysis options moved into a **Re-analyze…** panel with plain labels and hints; every row of the **Versions** list ends in **Zip** and **ArcViewer** (after settings and delete, so they line up), also the human map, which now downloads with its own cover and the original audio.
- Timeline: **A / B** stacks all of A's lanes above B's, next to **A + B** (shared lanes).
- Tap along: **Append from playhead** adds taps to a run instead of replacing it (taps already there are kept; a new tap within 40 ms of one counts once).
- Debug panel: tick stems to hear any mix of them (e.g. all but the vocals); ten taps on the song title toggle the panel on phones.
- All difficulties are selected by default. `ABEAT_MARK_AI=true` adds " (AI)" to the level author of generated maps.
- Fixed: phones scrolled the whole page a little (a hidden toggle checkbox stretched it); the **Auto** toggle now lines up with the buttons beside it.
- Docker image `jncchds/abeat` (amd64 and arm64) is published to Docker Hub on every push to main, with the README as its description.

## v0.2.10 — 2026-10-07

- Bursts: one hand can now flick back and forth faster than its usual limit, down to a **burst gap** per difficulty (Easy 0.3, Normal 0.18, Hard 0.14, Expert 0.12, Expert+ 0.1 s; up to 4 notes in a row, 6 on Expert+), but only as clean reversals without moving across the grid. Curated maps do this in about 70 % of maps (5-19 % of a hand's gaps); generated maps now do it for 5-8 % (Expert less, since its notes rarely come that close), with the same flow and no resets. Set the burst gap to the hand gap under **Speed and density** to turn bursts off.

## v0.2.9 — 2026-10-07

- Note speed and jump distance match curated maps: NJS 12 / 13 / 14 / 16 / 17.5 and jump distance 23 / 21 / 20 / 19.5 / 18 m from Easy to Expert+ (the medians of the ~100 curated maps in the app). Notes used to appear farther away the harder the level (18 -> 26 m), while mappers bring them closer so fast streams don't fill the screen; Easy to Hard were also 1-2 NJS slower.
- More arcs, like curated maps: the melody notes held longest over the gap to the same hand's next note (1-4 beats later) get an arc to it, on 5-13 % of those gaps depending on difficulty. Maps went from almost no arcs to 4-13 a minute (curated median 1-11).
- Fewer chains: at most one every 120 / 50 / 30 s on Hard / Expert / Expert+ (was every 8-16 beats, ~3.4 a minute; curated maps average 0.5-1.6 and most use none).
- Fewer dot notes on Easy and Normal: 3-5 % instead of 8-9 % (curated 2-3 %).
- **Rhythm walls**: short walls in the upper half of the outer lanes on the strongest kicks and snares of the louder sections (at most one every 1.2 s), as 80-93 % of curated maps draw the beat along the edges. They never share a cell with a note or bomb. Toggle in the generator settings.
- Crouch walls are off by default (only 2-10 % of curated maps use full-width overhead walls). Songs that had saved the old default were switched off when their v0.2.9 version was generated; turn **Crouch walls** back on in a song's settings to keep them.
- `abeat bench data/songs` benchmarks against every song in the web app's store that has a human map (`--limit`, `--csv`).

## v0.2.8 — 2026-10-07

- Add an existing map as a song: drop a Beat Saver map zip on **Add a song**, or paste a BeatSaver link, `!bsr` request or map key into the link box. The map's audio is analysed like an upload and the map is kept as the **Human** version, so generations show their timing F1 against it and it can be compared lane by lane.
- Hands split like your tap runs: one hand leads the drops and the other the rest of the song, so the hands swap places where the song changes character, and the other hand takes the bar downbeats. The same hand can now play several notes in a row (no more push towards strict alternation; hand-role weight 0.8 -> 1.5). Against your Bangaranga and Everlasting taps, the generated notes are on the same hand as your taps 53-77 % of the time instead of 40-59 %. Songs that already have saved settings keep their hand-role weight until you change it or press **Defaults**.
- Faster same-hand notes: Hard 0.36 -> 0.3 s, Expert 0.25 -> 0.2 s (eighths at 140 BPM fit on one hand), Expert+ 0.21 -> 0.15 s.
- **Speed and density** in the generator settings: notes per second, max notes per second, minimum gap and same-hand gap per difficulty, starting at the built-in limits, with a reset per difficulty. Human Expert+ maps can go much faster (Teuflum's Falling: one-hand sixteenths at 0.12 s, ~11 notes/s in the drops).
- Note heights follow human maps, not the song: notes no longer move up and down with the pitch or loudness of the sound. Each difficulty only uses the note figures (hand, position and cut direction) and double shapes that curated mappers commonly use at that level, learned from the curators' playlist "Curators' Favorites of 2025" plus map 37114. Easier levels keep notes lower: about 18 % of notes on the top row on Easy, 24 % on Hard, 26-30 % on Expert+.
- Faster defaults from the curated playlist: more notes per second from Normal up (Normal 2.1 -> 2.4, Hard 2.7 -> 3.1, Expert 3.3 -> 3.7, Expert+ 4.2 -> 4.5) and shorter minimum gaps (Easy 0.45 -> 0.35 s, Normal 0.3 -> 0.2, Hard 0.22 -> 0.15, Expert 0.16 -> 0.12, Expert+ 0.12 -> 0.1; same hand: Normal 0.36 -> 0.3, Hard 0.3 -> 0.24, Expert 0.2 -> 0.18, Expert+ 0.15 -> 0.13). Speed limits you set yourself on a song stay as they are.
- Quiet passages keep a pulse: where the song has too few clear sounds for the difficulty's note rate (pads, breakdowns), the gaps are filled on the beats and off-beat eighths, like tapping along does. On Everlasting this catches 57-67 % of the tap-along notes in its quiet sections instead of 29-43 %.
- A newly analysed song shows its page again: the player, timeline and **Generate new version** were hidden until the song had a version, and with auto generation off it never got one.
- A and B never open on the same version: a song with a single version (for example only the Human map) shows just A, with **+ Compare with B** to add another.
- **Songs** page with a button at the top of the sidebar: all songs, newest generated version first, with a filter. The sidebar shows the 10 most recently generated songs and links to the rest.
- A dropped map zip named like a BeatSaver download (`1a2b3 (Song - Mapper).zip` or `1a2b3.zip`) links its Human version to that BeatSaver page.
- `abeat fetch-maps --playlist <id|link>` and `--map <key|link>` download a BeatSaver playlist or a single map for the style prior.
- Auto generation is off by default: the **Auto** regenerate toggle starts off, and uploads are only analysed (set `ABEAT_AUTO_GENERATE=true` to also generate a map right after each analysis).

## v0.2.7 — 2026-10-05

- Tempo no longer bends through drum rolls and fills: where the drum stem has no clear beat (Bangaranga's intro, a fast roll, came out at 172 BPM in a 136 BPM song), the beat tracker's bars on the whole mix take over unless the bent tempo fits the drums at least twice as well as steady bars. Real slow-downs (2x-3x better on the drums) are kept. Against your tap runs, Bangaranga's first 18 s go from 0.29-0.42 to 0.49-0.58 F1 (Hard to Expert+), the 1:57-2:07 bridge from 0.22-0.45 to 0.37-0.48 (with v0.2.6's exact note times), the rest unchanged.

## v0.2.6 — 2026-10-05

- Notes land on the detected sounds instead of the beat grid: the grid still picks which hits get notes, but each note is written at the time of its strongest onset (maps now carry fractional beats). Vocal, bass and other onsets are shifted by how much later than the drums their stem reports hits (Everlasting vocals ~16 ms). Strong drum hits are now 0-5 ms from their notes instead of 3-9 ms; against your tap runs nothing changes beyond tapping jitter (~22 ms), and maps stay as playable (no clashes, bomb hits or resets).

## v0.2.5 — 2026-10-05

- Tap runs keep the song.egg padding they were recorded on, so they stay aligned after a re-analysis moves the beat grid.

## v0.2.4 — 2026-10-05

- Tempo from the drum stem: with stems, the beat grid is fitted to the separated drums (kick and snare) instead of the beat tracker, and tempo changes are followed bar by bar on the drums. Steady songs no longer get spurious tempo changes (Everlasting had 38; your taps now sit 27 ms from the grid instead of 43), and songs that slow down and speed back up follow it (Bangaranga: 87 % of strong drum hits on a 16th slot instead of 29 %).

## v0.2.3 — 2026-10-04

- Tap along: **Tap beats** in the player records one run per hand (right first) of you tapping any key on the notes you expect. The runs show as rows in the timeline; each hand is scored against that hand's notes of A and B (offset, F1, precision, recall), and both hands together against all notes and doubles. Saved per song in `taps.json`.
- Docker: `ABEAT_HTTPS_PUBLIC_PORT` sets the host port of the HTTPS listener (compose publishes it), so ArcViewer and map links work when 8443 is published as another port.

## v0.2.2 — 2026-10-04

- No more hands clashing: a note in the cell the other hand cut less than 0.3 s before costs the generator (the checker reports it as a clash below 0.2 s), and doubles may not start or end their swings together (e.g. L↖ next to R↗ in the middle). On 18 curated songs generated maps had 7x the human rate of these; now none, with timing, flow and strain unchanged. New `handClash` weight.

## v0.2.1 — 2026-10-04

- Docker: `ABEAT_HTTPS_HOSTS` names this machine and its LAN addresses for the HTTPS certificate (the container can't see them), so an existing certificate keeps being used and devices that trusted it don't get a new warning.

## v0.2.0 — 2026-10-04

- Drum parts: hits on the drum stem are labelled kick, snare or hat; hats count less when choosing notes (as in human maps), and the drummer plays the lights (kicks on the back lasers, snares on the centre, hats on the rings).
- Pattern memory: when a part of the song comes back, the map plays it the way its first occurrence was played (about 20 % of repeated moments exact copies, human maps ≈10 %; no cost in flow). `repetition` weight.
- Repeated lyrics: with lyrics, a chorus that returns with a different arrangement still gets its section's label.
- Other/bass notes from basic-pitch (option *other/bass: notes*): real pitch for rows and angles, real note lengths for arcs.
- BS-RoFormer vocals (option *vocals: RoFormer*, extra `roformer`): cleaner vocal stem; slow without a GPU.
- Lights and modes: optional Pyro environment with a v3 group lightshow; One Saber, 90° and 360° modes next to Standard.
- Variable tempo follows the audio, not just the beat tracker: the map stays on one BPM and bends only where the music really changes tempo (slow parts speeding up, a drifting live band). Dara's Bangaranga: 77 % of notes within 30 ms of a sound instead of 71 %; a live recording: timing F1 0.70 instead of 0.50; steady songs keep one BPM.
- Re-analysis no longer blocks a song: it runs in a side folder and replaces the analysis only when it succeeds, the song and all versions stay usable meanwhile, failures keep everything, and a Cancel button stops it.
- Docker: one slim image (~420 MB instead of 3.2 GB) for CPU, NVIDIA (CUDA 13 / 12.6), AMD ROCm and Intel XPU. Python, PyTorch for the detected hardware, models and ArcViewer install on first start into bind-mounted `models/` and `runtime/` folders next to `data/`; the web UI shows the progress. The worker runs its models on the GPU when there is one.
- Docs: a full [manual](docs/MANUAL.md). Tests split by area (C#) and a pytest suite for the worker.

## v0.1.9 — 2026-10-04

- Variable tempo: songs whose tempo drifts (live recordings, unquantized bands) get a tempo map instead of one BPM, written as BPM events, so notes stay on the beat throughout (on a drifting test track 100 % of notes within 30 ms of the true grid, against 51 % with one BPM). Automatic only when one BPM can't follow the song; `--tempo constant|variable` forces it. The song page shows the BPM range; timeline, player view and version comparison follow the changes. Human maps with BPM events can now be compared too.
- Chains: a note followed by a drum roll, flam or stutter too fast for single notes gets a chain that continues its cut (Hard and up, sparingly like human maps). Toggle in the settings; drawn on the timeline and the player view.

## v0.1.8 — 2026-10-04

- Expression from the analysis: arcs over held melody notes (from stem onsets, or sung word lengths with lyrics), cut angles that lean with rising/falling melody lines, swing size that follows how hard each moment hits (new `dynamics` weight), and a short pause plus a double before each drop. Toggles in the settings; the timeline and front view draw arcs and angles.
- Hand movement analysis: `abeat movement` measures, for each pair of consecutive swings of one saber, the turn away from a clean back-and-forth and the saber-tip travel, and rates them as strain (effective swings per second). A map's strain p90 tells which difficulty its movement plays like (calibrated on curated maps; orders 99 % of a song's difficulties correctly). Shown in `abeat check`, the generation log and the report cards ("plays like …", strain spikes on the timeline).
- The generator matches the human mix of turns, travel and strain per difficulty (new `movementStyle`, `effort`, `strain` weights): 45° turns are nearly free and 90° turns costly as in human timing, travel within 1.25 cells is free, one saber may take quick runs (same-hand gaps lowered to human values, softer alternation). Generated Expert movement now rates 5.0 on the 1–9 difficulty scale instead of 1.3 (strain p90 4.0 vs 2.7 before; human 5.1), Expert+ 7.8 instead of 4.8; flow score rescaled so curated maps stay ~85.
- Flow check: a dot followed by another dot just reverses the swing (only a dot right before a directional note leads into it), so back-and-forth dot chains no longer count as resets.

## v0.1.7 — 2026-10-03

- ArcViewer bundled: `scripts/fetch-arcviewer.sh` fetches its web build (pinned v0.8.1, GPL-3.0, credited in the sidebar) and the server serves it at /arcviewer/, and from other devices it opens over the https listener (ArcViewer refuses plain-http downloads except from localhost; accept the self-signed certificate once); Docker images include it.
- Playlists: add generated versions from the song page, manage them on a playlist page, download one zip (all maps + .bplist) for BSManager's map import, or the .bplist alone; in game each map's subtitle shows its version.

## v0.1.6 — 2026-10-03

- Songs added by link are downloaded once: re-analysis reuses the audio, title, artist and cover in the work dir instead of calling yt-dlp again (also for songs downloaded before this change).

## v0.1.5 — 2026-10-03

- Lyrics box opens from a "Lyrics" button next to Re-analyze (and when lyric syllables are picked), right under the song header; it was buried below the report cards, out of sight on phones.
- index.html is served with `Cache-Control: no-cache` (hashed assets cached for good), so phones pick up new builds.

## v0.1.4 — 2026-10-03

- Vocal onsets selectable per song (add-song form, or next to Re-analyze): spectral flux, sung notes (flux onsets kept only where CREPE hears a pitched voice; the melody steers the note row; 83 % of vocal onsets on human notes vs 72 % on Cake By The Ocean) or lyric syllables (MMS forced alignment of pasted lyrics, or a Whisper transcription, split at vowels and snapped to vocal attacks).
- Lyrics box on the song page (can start from the transcription to correct it); words shown on the timeline.
- Re-analysis reuses the separated stems, so switching the vocal method skips Demucs. Optional worker extra `lyrics` (faster-whisper) and Docker build arg `LYRICS=1`.

## v0.1.3 — 2026-10-03

- Phone-friendly song page: header, player and A/B pickers stack and wrap, difficulty buttons fit (or scroll), two compact report-card columns, side-by-side player views, no horizontal page scroll; timeline pinch-to-zoom and −/+ zoom buttons.

## v0.1.2 — 2026-10-03

- Versions in the web app: every generation is kept (auto-regenerate updates a single draft), versions can be deleted or pruned to the two being compared, and their settings loaded back; maps record the app version and stay aligned after re-analysis.
- Comparison: pick any version + difficulty as A and as B (the human map is a version too); split lanes (A top, B bottom), notes only one side has are ringed and marked on an "only" strip, A-vs-B F1 / offset / distribution distances, both player views.

## v0.1.1 — 2026-10-03

- Steadier note timing: vocal/bass/other onsets from spectral flux (was ~8/s of grid-random consonant and breath hits), triplets only for songs with a triplet feel, "e" sixteenths discounted. Cake By The Ocean Expert F1 vs the human map 0.76 → 0.81, band-analysis bench Expert+ 0.70 → 0.74.
- Hand roles: one saber follows the melody, the other the rhythm, swapping at section changes (`HandRole` weight; CLI reports how many notes kept their role).

## v0.1.0 — 2026-10-03

- Analysis worker: beat_this/librosa beat tracking, robust grid fit, attack-envelope phase refinement, sections, per-layer onsets, Demucs stems, generated covers.
- Generator: rhythm selection, beam-search flow planner, phrase-keyed patterns, walls (dodge/crouch/side), bombs (reset/accent), lights; Info v2.1 + beatmap v3.3 output.
- Flow analyzer for generated and human-made maps (`abeat check`).
- CLI, ASP.NET Core web app and Docker image bundling the Python worker.
- YouTube / YouTube Music links as song input (yt-dlp).
- React + TypeScript UI aligned with ABook (sidebar, theme toggle) with a Beat Saber colour scheme.
- BeatSaver comparison harness (`abeat fetch-maps`, `compare`, `bench`); parity model calibrated on curated maps (horizontal cuts free the wrist, sliders and dots handled).
- Style prior learned from curated maps (distribution matching for directions and cells), human-level density/doubles per difficulty, travel slack; flow score calibrated so curated maps average ~85.
- Human reference maps in the web app: local import (`POST /api/admin/import`, localhost only), ABeat / Human / Overlay views and per-difficulty comparison.
- Doubles where a saber swings into the other hand's note are forbidden (analyzer reports hand clashes).
- Vocals first: Demucs stems on by default, vocals weighted highest, layers compared by rank, strongest layer leads each slot.
- fetch-maps: max 2 maps per mapper, rating + recently curated.
- Optional HTTPS listener with a self-signed LAN certificate (ABEAT_HTTPS_PORT).
- Hidden debug panel (Ctrl+Shift+D or ?debug=1): download or play separated stems, download analysis.json; stems are kept as FLAC.
- Demucs loads its model offline when cached (no Hugging Face Hub warning or network call per analysis).
