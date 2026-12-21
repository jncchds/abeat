import axios from 'axios'

export type SongStatus = 'Queued' | 'Analyzing' | 'Generating' | 'Ready' | 'Failed'

export interface AnalysisOptions {
  beatBackend: string
  stems: boolean
  bpmOverride?: number | null
  vocalOnsets?: string
  /** "auto" | "constant" | "variable" */
  tempo?: string
  /** Other/bass onsets: "flux" | "notes" (basic-pitch). */
  pitched?: string
  /** "demucs" | "roformer" (BS-RoFormer vocals). */
  separator?: string
}

export interface SongMeta {
  id: string
  fileName: string
  sourceUrl?: string | null
  createdUtc: string
  status: SongStatus
  /** An analysis is in place: the song stays usable while a re-analysis runs or after it failed. */
  hasAnalysis?: boolean
  /** Bumped by every successful analysis. */
  analysisRevision?: number
  error?: string | null
  title: string
  artist: string
  bpm?: number | null
  durationSec?: number | null
  analysis: AnalysisOptions
  referenceMapper?: string | null
  referenceUrl?: string | null
  /** When the newest saved version was generated (song list only). */
  lastGeneratedUtc?: string | null
  /** Song-list folder holding the song; none: the top level. */
  folderId?: string | null
}

/** A song-list folder; folders nest two levels at most (a sub-folder has a top-level parent). */
export interface Folder { id: string; name: string; parentId?: string | null; createdUtc: string }

/** `e`: end of a transcribed note; `src`: stem a melody note came from. */
export interface Onset { t: number; s: number; br: number; e?: number; src?: string }
/** Stretch where one stem carries the lead melody. */
export interface MelodySegment { start: number; end: number; src: string }
export interface Section { start: number; end: number; label: string; energy: number }

export interface Analysis {
  source: { path: string; url?: string | null; title: string; artist: string }
  audio: { file: string; durationSec: number; sampleRate: number; padSec: number }
  tempo: {
    bpm: number; firstBeatSec: number; residualMs: number; maxDevMs: number; stable: boolean; backend: string; beats: number[]; downbeats: number[]
    /** Tempo changes of a drifting song (first at beat 0); absent or one entry = constant `bpm`. */
    changes?: { beat: number; bpm: number }[]
  }
  energy: { hopSec: number; values: number[] }
  sections: Section[]
  layerSource: string
  vocalSource?: string | null
  layers: Record<string, Onset[]>
  lyrics?: { source: string; language?: string | null; words: { w: string; t: number; e: number }[] } | null
  /** Where the lead melody is and which stem carries it; its notes are the "melody" layer. */
  melody?: { segments: MelodySegment[] } | null
  /** The tap-along runs after alignment; their taps are the "taps" layer. Null without taps. */
  taps?: TapInfo | null
}

/** `a`: counter-clockwise cut angle offset in degrees. */
export interface Note { b: number; x: number; y: number; c: number; d: number; a?: number }
/** Arc from a head note to the same hand's tail note. */
export interface Arc { b: number; x: number; y: number; c: number; tb: number; tx: number; ty: number }
/** Chain: head note at (x, y), links along its cut up to the tail cell. */
export interface Chain { b: number; x: number; y: number; c: number; tb: number; tx: number; ty: number; sc: number }
export interface Bomb { b: number; x: number; y: number }
export interface Wall { b: number; d: number; x: number; y: number; w: number; h: number }
export interface Issue { b: number; hand: number; kind: string; cost: number }

export interface Report {
  notes: number
  nps: number
  peakNps: number
  resets: number
  bombResets: number
  visionBlocks: number
  crossovers: number
  handClashes: number
  wallClashes: number
  bombHits: number
  meanCost: number
  flowScore: number
  leftShare: number
  lights: number
  /** Saber movement between swings (MovementAnalyzer). */
  movement: Movement
  issues: Issue[]
}

export interface Movement {
  /** 90th percentile strain: effective swings per second per hand. */
  strain: number
  /** Difficulty the movement corresponds to on the 1/3/5/7/9 (Easy..Expert+) scale. */
  rank: number
  playsLike: string
  /** Moves above the difficulty's human strain ceiling. */
  spikes: number
  /** Mean turn away from a clean back-and-forth, degrees. */
  angle: number
  /** Mean saber-tip travel between swings, grid cells. */
  travel: number
  sharpTurns: number
}

export interface Difficulty {
  name: string
  njs: number
  offset: number
  jumpDistance: number
  notes: Note[]
  bombs: Bomb[]
  walls: Wall[]
  arcs?: Arc[]
  chains?: Chain[]
  report: Report
}

export interface MapData { difficulties: Difficulty[] }

/** A saved generation, or the imported human map (id "human"). */
export type Version =
  | { id: 'human'; kind: 'human'; label: string; difficulties: string[]; zip: boolean }
  | {
      id: string
      kind: 'abeat'
      createdUtc: string
      draft: boolean
      appVersion: string
      difficulties: string[]
      /** Note-timing F1 against the human map per difficulty (when there is one). */
      vsHuman: Record<string, number> | null
      /** Environment name the map was made for (older versions: null). */
      environment?: string | null
    }

/** Version A against version B (B is the reference for precision / recall). */
export interface Comparison {
  f1: number
  precision: number
  recall: number
  offsetMs: number
  directionDistance: number
  positionDistance: number
  aDoubles: number
  bDoubles: number
  aNps: number
  bNps: number
}

export interface GeneratorSettings {
  difficulties: string[]
  density: number
  seed: number
  beamWidth: number
  weights: Record<string, number>
  layerWeights: Record<string, number>
  /** How strongly tapped moments claim notes (1: before any untapped sound; 0: taps ignored). */
  tapPriority?: number
  /** Rests in calm parts: how clear a sound must be (vs the song's typical note) to get a note; 0 = keep the note rate. */
  calm?: number
  /** Extra rank for notes on the melody / vocal line. */
  melodyFocus?: number
  lights: boolean
  walls: boolean
  dodgeWalls: boolean
  crouchWalls: boolean
  rhythmWalls?: boolean
  bombs: boolean
  arcs: boolean
  chains: boolean
  angleOffsets: boolean
  dropPause: boolean
  /** Extra game modes: OneSaber, 90Degree, 360Degree. */
  modes?: string[]
  /** "Auto" (picked for the song) or an environment id such as "WeaveEnvironment". */
  environment?: string
  /** Saber, light and wall colours from the cover art. */
  coverColors?: boolean
  /** Hand-set colours by slot ("#rrggbb"), over the cover's or the game's. */
  colorOverrides?: Record<string, string>
  /** Per-difficulty speed/density limits; unset fields keep the built-in profile's value. */
  profileOverrides?: Record<string, ProfileOverride>
  [key: string]: unknown
}

/** Built-in per-difficulty limits (notes per second, minimum gaps in seconds). */
export interface DifficultyProfile { baseNps: number; maxNps: number; minGapSec: number; minSameHandGapSec: number; burstGapSec: number }
export type ProfileOverride = Partial<DifficultyProfile>

/** A Beat Saber environment: classic lighting events or v3 light groups. */
/** `suggested` false: too few reference maps; Auto never picks it and the picker lists it apart. */
export interface EnvironmentEntry { id: string; name: string; system: 'Classic' | 'Groups'; suggested: boolean }

export interface Defaults { settings: GeneratorSettings; profiles: Record<string, DifficultyProfile>; environments: EnvironmentEntry[] }

/** How the song scores on the environment axes, and the environments that suit it best. */
export interface EnvironmentSuggestions {
  character: { drive: number; intensity: number; darkness: number; bpm: number }
  auto: string
  ranked: { id: string; name: string; score: number }[]
}

const http = axios.create({ baseURL: '/api' })

/** Analysis runtime installed by the container on first start ("ready" outside Docker). */
export interface RuntimeState { status: 'installing' | 'ready' | 'failed'; accel?: string | null; extras?: string[] | null; message?: string | null }
export const getConfig = () => http.get<{ httpsPort: number | null; arcViewer: boolean; runtime?: RuntimeState; youtubeCookies?: boolean }>('/config')
export const getDefaults = () => http.get<Defaults>('/defaults')
export interface VocabularyDifficulty {
  maps: number
  stacked: number
  figures: number[][]
  figureUse: number[][]
  moves: number[][]
  moveUse: number[][]
  stacks: number[][]
  stackUse: number[][]
  doubleShapes: [number, number][]
  doubleUse: number[]
  /** Per streak length ("3", "4", "6"...), per hand: runs of one hand's figures joined by "." (first note first). */
  streaks?: Record<string, string[][]>
  /** Maps the streaks were learned from: the curated maps plus official ones. */
  streakMaps?: number
  streakUse?: Record<string, number[][]>
  /** Two-hand streaks: 4 note moments in a row, tokens joined by "." (first moment first): a left note is its
   *  figure, a right note 108 + figure, a double 216 + left figure * 108 + right figure. */
  pairStreaks?: string[]
  pairStreakUse?: number[]
  /** Share of human two-hand 4-windows that are known two-hand streaks (leave-one-out): what the planner matches. */
  pairStreakShare?: number
}
export const getVocabulary = () => http.get<{ difficulties: Record<string, VocabularyDifficulty> }>('/vocabulary')
export const getSongs = () => http.get<SongMeta[]>('/songs')
export const getFolders = () => http.get<Folder[]>('/folders')
export const createFolder = (name: string, parentId: string | null) => http.post<Folder>('/folders', { name, parentId })
export const renameFolder = (id: string, name: string) => http.patch<Folder>(`/folders/${id}`, { name })
export const moveFolder = (id: string, parentId: string | null) => http.patch<Folder>(`/folders/${id}`, { parentId })
export const deleteFolder = (id: string) => http.delete(`/folders/${id}`)
/** Queues the folders' songs (and their sub-folders') for re-analysis with stems and sung notes, so each gets
 * the lead melody line; only songs without one unless `all`. */
export const reanalyzeFolders = (folderIds: string[], all = false) =>
  http.post<{ queued: number; skipped: number }>('/folders/reanalyze', { folderIds, all })
export const setSongFolder = (id: string, folderId: string | null) => http.put<SongMeta>(`/songs/${id}/folder`, { folderId })
export const getSong = (id: string) => http.get<{ meta: SongMeta; log: string[]; customCover?: boolean }>(`/songs/${id}`)
export const deleteSong = (id: string) => http.delete(`/songs/${id}`)
export const getAnalysis = (id: string) => http.get<Analysis>(`/songs/${id}/analysis`)
/** Colour slots of the cover palette and of the game's default scheme ("#rrggbb" by slot). */
export interface SongColors { cover: Record<string, string> | null; game: Record<string, string> }
export const getColors = (id: string) => http.get<SongColors>(`/songs/${id}/colors`)
export const getEnvironments = (id: string, seed: number) => http.get<EnvironmentSuggestions>(`/songs/${id}/environments`, { params: { seed } })
export const getSettings = (id: string) => http.get<GeneratorSettings>(`/songs/${id}/settings`)
/** Speed and density limits that let Expert+ use every tap, the other difficulties scaled by the same ratios. */
export interface TapFit { taps: number; minGapSec: number; minHandGapSec: number; busiestBarNps: number; overrides: Record<string, ProfileOverride> }
export const fitTaps = (id: string, s: GeneratorSettings) => http.post<TapFit>(`/songs/${id}/fit-taps`, s)
export const generate = (id: string, s: GeneratorSettings, draft: boolean) =>
  http.post<{ version: Version; difficulties: Difficulty[] }>(`/songs/${id}/generate`, s, { params: { draft } })
export const getVersions = (id: string) => http.get<Version[]>(`/songs/${id}/versions`)
export const getVersion = (id: string, v: string) => http.get<MapData>(`/songs/${id}/versions/${v}`)
export const deleteVersion = (id: string, v: string) => http.delete(`/songs/${id}/versions/${v}`)
export const getVersionSettings = (id: string, v: string) => http.get<GeneratorSettings>(`/songs/${id}/versions/${v}/settings`)
export const compareVersions = (id: string, a: string, ad: string, b: string, bd: string) =>
  http.get<Comparison>(`/songs/${id}/compare`, { params: { a, ad, b, bd } })
export interface StemFile { name: string; file: string; bytes: number }
export const getStems = (id: string) => http.get<StemFile[]>(`/songs/${id}/stems`)
export const stemUrl = (id: string, file: string) => `/api/songs/${id}/stems/${encodeURIComponent(file)}`
export const getLyrics = (id: string) => http.get<{ text: string }>(`/songs/${id}/lyrics`)
export const putLyrics = (id: string, text: string) => http.put(`/songs/${id}/lyrics`, { text })
/** Tap runs aligned onto the song: latency removed per run, taps merged, how many sit on an onset, doubles. */
export interface TapInfo {
  offsetsSec: number[]; confident: boolean[]; count: number; snapped: number; doubles: number[]
  /** Latency removed from each appended batch, per run. */
  appendedOffsetsSec?: number[][]
}

/** One tap-along run: song.egg seconds of every tap, and that song.egg's padding (re-analysis may change it). */
/** exact: a map's note times (the human map's, via tapsFromHuman), kept as they are when aligned.
 *  appended: batches recorded later from the playhead; each is its own recording, aligned with its own latency. */
export interface TapRun { recordedUtc: string; taps: number[]; padSec?: number; exact?: boolean | null; appended?: TapBatch[] | null }
export interface TapBatch { recordedUtc: string; taps: number[] }
export const getTaps = (id: string) => http.get<{ runs: TapRun[] }>(`/songs/${id}/taps`)
/** Replaces the tap runs with the human map's notes of one difficulty (right hand, left hand). */
export const tapsFromHuman = (id: string, difficulty: string) => http.post<{ runs: TapRun[] }>(`/songs/${id}/taps/from-human/${difficulty}`)
export const putTaps = (id: string, runs: TapRun[]) => http.put(`/songs/${id}/taps`, { runs })
export const reanalyze = (id: string, o: AnalysisOptions) => http.post<SongMeta>(`/songs/${id}/reanalyze`, o)
export const cancelJob = (id: string) => http.post<SongMeta>(`/songs/${id}/cancel`)

export function uploadSong(file: File, beats: string, stems: boolean, vocals: string) {
  const fd = new FormData()
  fd.append('file', file)
  fd.append('beats', beats)
  fd.append('stems', String(stems))
  fd.append('vocals', vocals)
  return http.post<SongMeta>('/songs', fd)
}

export const addSongUrl = (url: string, beats: string, stems: boolean, vocals: string) =>
  http.post<SongMeta>('/songs/url', { url, beats, stems, vocals })

export interface PlaylistSummary { id: string; title: string; createdUtc: string; count: number }
export interface PlaylistEntry {
  index: number
  songId: string
  version: string
  addedUtc: string
  title: string
  artist: string
  number: number
  appVersion?: string | null
  createdUtc?: string | null
  difficulties: string[]
  missing: boolean
}
export interface PlaylistDetails { id: string; title: string; createdUtc: string; entries: PlaylistEntry[] }

export const getPlaylists = () => http.get<PlaylistSummary[]>('/playlists')
export const createPlaylist = (title: string) => http.post<PlaylistSummary>('/playlists', { title })
export const getPlaylist = (id: string) => http.get<PlaylistDetails>(`/playlists/${id}`)
export const renamePlaylist = (id: string, title: string) => http.patch<PlaylistSummary>(`/playlists/${id}`, { title })
export const deletePlaylist = (id: string) => http.delete(`/playlists/${id}`)
export const addToPlaylist = (id: string, songId: string, version: string) =>
  http.post<PlaylistSummary>(`/playlists/${id}/entries`, { songId, version })
export const removeFromPlaylist = (id: string, index: number) => http.delete<PlaylistSummary>(`/playlists/${id}/entries/${index}`)
export const playlistZipUrl = (id: string) => `/api/playlists/${id}/download.zip`
export const playlistBplistUrl = (id: string) => `/api/playlists/${id}/playlist.bplist`

export const audioUrl = (id: string) => `/api/songs/${id}/audio`
export const coverUrl = (id: string) => `/api/songs/${id}/cover`
/** Replaces the song's cover (JPEG or PNG); new versions and the cover colours use it. */
export const uploadCover = (id: string, file: File) => {
  const form = new FormData()
  form.append('file', file)
  return http.post(`/songs/${id}/cover`, form)
}
/** Goes back to the downloaded / extracted cover. */
export const resetCover = (id: string) => http.delete(`/songs/${id}/cover`)
export const zipUrl = (id: string, version?: string) => `/api/songs/${id}/map.zip${version ? `?version=${encodeURIComponent(version)}` : ''}`

export function errorText(e: unknown): string {
  if (axios.isAxiosError(e)) return typeof e.response?.data === 'string' ? e.response.data : e.message
  return e instanceof Error ? e.message : String(e)
}
