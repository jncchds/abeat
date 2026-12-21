import { useState } from 'react'
import type { DifficultyProfile, EnvironmentEntry, EnvironmentSuggestions, GeneratorSettings, ProfileOverride, SongColors, TapFit } from '../api'
import { errorText } from '../api'
import { DIFFICULTIES, diffLabel, fmtNum } from '../utils/format'
import ToggleField from './ToggleField'
import { FLOW_HINTS, FLOW_INTRO, GENERAL_HINTS, hintText, LAYER_HINTS, LAYER_INTRO, TOGGLE_HINTS } from '../utils/settingHints'

interface Props {
  settings: GeneratorSettings
  defaults?: GeneratorSettings
  /** Built-in limits per difficulty, shown where the song doesn't override them. */
  profiles?: Record<string, DifficultyProfile>
  environments?: EnvironmentEntry[]
  /** What "Auto" picks for this song and the best-suited environments. */
  envSuggestions?: EnvironmentSuggestions
  songColors?: SongColors
  layers: string[]
  layerSource: string
  /** Tapped moments of the song after alignment (0 or undefined: none recorded). */
  tapCount?: number
  /** Sets every difficulty's speed and density limits so Expert+ can use every tap (only with taps). */
  onFitTaps?: () => Promise<TapFit>
  onChange: (s: GeneratorSettings) => void
}

const MODES: [string, string][] = [['OneSaber', 'One Saber'], ['90Degree', '90°'], ['360Degree', '360°']]

const LIMITS: [keyof DifficultyProfile, string, string, number, number, number][] = [
  ['baseNps', 'notes/s', 'Notes per second at mid energy, scaled up in loud sections and down in calm ones (e.g. 3 = about three notes a second in an average part)', 0.5, 12, 0.1],
  ['maxNps', 'max notes/s', 'Cap on notes per second in the loudest parts (and for bars with many taps); the busiest bar never goes above it', 1, 24, 0.1],
  ['minGapSec', 'min gap s', 'Shortest time in seconds between two notes of any hand (0.1 s = at most ten notes a second)', 0.04, 0.6, 0.01],
  ['minSameHandGapSec', 'hand gap s', 'Shortest time in seconds between two notes of the same hand; the other hand may play in between', 0.04, 0.6, 0.01],
  ['burstGapSec', 'burst gap s', 'Quick back-and-forth flicks of one hand (up to 4 notes, 6 on Expert+) may be this close; set it to the hand gap for no bursts', 0.04, 0.6, 0.01],
]

const WEIGHT_MAX: Record<string, number> = { reset: 100, slowReset: 10, tooFast: 60, crossover: 10, visionBlock: 8 }

/** Generator settings; every committed change produces a new settings object for the parent. */
export default function SettingsPanel({ settings: s, defaults, profiles, environments = [], envSuggestions, songColors, layers, layerSource, tapCount, onFitTaps, onChange }: Props) {
  const [fitNote, setFitNote] = useState<string | null>(null)
  const set = (patch: Partial<GeneratorSettings>) => onChange({ ...s, ...patch })
  const setLimits = (d: string, o: ProfileOverride | undefined) => {
    const next = { ...(s.profileOverrides ?? {}) }
    if (o) next[d] = o
    else delete next[d]
    set({ profileOverrides: next })
  }

  return (
    <div className="settings-form">
      <fieldset>
        <legend>Difficulties</legend>
        <div className="diff-checks">
          {DIFFICULTIES.map(d => (
            <label key={d} className="inline-check" title={`Write a ${diffLabel(d)} difficulty (each one has its own speed and density limits below)`}>
              <input
                type="checkbox"
                checked={s.difficulties.includes(d)}
                onChange={e => set({ difficulties: DIFFICULTIES.filter(x => (x === d ? e.target.checked : s.difficulties.includes(x))) })}
              />
              {diffLabel(d)}
            </label>
          ))}
        </div>
      </fieldset>

      <fieldset>
        <legend>Extra modes</legend>
        <div className="diff-checks">
          {MODES.map(([m, label]) => (
            <label key={m} className="inline-check" title={m === 'OneSaber' ? 'One Saber: a version for the right saber alone, sparser, with no doubles. Written next to Standard for the same difficulties (in the zip and ArcViewer)'
              : `${label}: the Standard notes with lane rotations that turn you ${m === '90Degree' ? 'within a quarter circle' : 'all the way around'}. Written next to Standard for the same difficulties (in the zip and ArcViewer)`}>
              <input
                type="checkbox"
                checked={(s.modes ?? []).includes(m)}
                onChange={e => set({ modes: MODES.map(([x]) => x).filter(x => (x === m ? e.target.checked : (s.modes ?? []).includes(x))) })}
              />
              {label}
            </label>
          ))}
        </div>
        <EnvironmentPicker value={s.environment} environments={environments} suggestions={envSuggestions} onChange={v => set({ environment: v })} />
        <ColorPicker settings={s} colors={songColors} onChange={set} />
      </fieldset>

      <fieldset>
        <legend>General</legend>
        <Slider name="density" value={s.density} min={0.3} max={2} step={0.05} onCommit={v => set({ density: v })}
          hint={hintText(GENERAL_HINTS.density, defaults?.density)} />
        <Slider name="calm" value={s.calm ?? 0.5} min={0} max={1} step={0.05} onCommit={v => set({ calm: v })}
          hint={hintText(GENERAL_HINTS.calm, defaults?.calm ?? 0.5)} />
        <Slider name="melody focus" value={s.melodyFocus ?? 0.5} min={0} max={1.5} step={0.05} onCommit={v => set({ melodyFocus: v })}
          hint={hintText(GENERAL_HINTS.melodyFocus, defaults?.melodyFocus ?? 0.5)} />
        <Slider name="seed" value={s.seed} min={1} max={100} step={1} onCommit={v => set({ seed: v })}
          hint={hintText(GENERAL_HINTS.seed, defaults?.seed)} />
        <Slider name="beam width" value={s.beamWidth} min={8} max={256} step={8} onCommit={v => set({ beamWidth: v })}
          hint={hintText(GENERAL_HINTS.beamWidth, defaults?.beamWidth)} />
        <Slider name={tapCount ? `tap priority (${tapCount} taps)` : 'tap priority (no taps)'} value={s.tapPriority ?? 1} min={0} max={3} step={0.05}
          onCommit={v => set({ tapPriority: v })}
          hint={hintText(GENERAL_HINTS.tapPriority + (tapCount ? '' : '\nNo taps recorded for this song yet (Tap beats in the player bar).'), defaults?.tapPriority ?? 1)} />
        <div className="toggle-grid">
          <ToggleField title={hintText(TOGGLE_HINTS.lights, defaults?.lights)} label="Lights" checked={s.lights} onChange={v => set({ lights: v })} />
          <ToggleField title={hintText(TOGGLE_HINTS.bombs, defaults?.bombs)} label="Bombs" checked={s.bombs} onChange={v => set({ bombs: v })} />
          <ToggleField title={hintText(TOGGLE_HINTS.walls, defaults?.walls)} label="Walls" checked={s.walls} onChange={v => set({ walls: v })} />
          <ToggleField title={hintText(TOGGLE_HINTS.dodgeWalls, defaults?.dodgeWalls)} label="Dodge walls" checked={s.dodgeWalls} onChange={v => set({ dodgeWalls: v })} disabled={!s.walls} />
          <ToggleField title={hintText(TOGGLE_HINTS.crouchWalls, defaults?.crouchWalls)} label="Crouch walls" checked={s.crouchWalls} onChange={v => set({ crouchWalls: v })} disabled={!s.walls} />
          <ToggleField title={hintText(TOGGLE_HINTS.rhythmWalls, defaults?.rhythmWalls)} label="Rhythm walls" checked={s.rhythmWalls ?? true} onChange={v => set({ rhythmWalls: v })} disabled={!s.walls} />
          <ToggleField title={hintText(TOGGLE_HINTS.arcs, defaults?.arcs)} label="Arcs on held notes" checked={s.arcs ?? true} onChange={v => set({ arcs: v })} />
          <ToggleField title={hintText(TOGGLE_HINTS.chains, defaults?.chains)} label="Chains on rolls" checked={s.chains ?? true} onChange={v => set({ chains: v })} />
          <ToggleField title={hintText(TOGGLE_HINTS.angleOffsets, defaults?.angleOffsets)} label="Angles follow melody" checked={s.angleOffsets ?? true} onChange={v => set({ angleOffsets: v })} />
          <ToggleField title={hintText(TOGGLE_HINTS.dropPause, defaults?.dropPause)} label="Pause before drops" checked={s.dropPause ?? true} onChange={v => set({ dropPause: v })} />
        </div>
      </fieldset>

      {profiles && s.difficulties.length > 0 && (
        <fieldset>
          <legend>Speed and density</legend>
          {onFitTaps && (
            <div className="fit-taps">
              <button className="btn-secondary" disabled={!tapCount}
                title={tapCount
                  ? 'Loosen the limits so Expert+ has room for every tap: max notes/s for the busiest tapped bar, the min gap for the closest two taps, the hand gap for every other tap. The other difficulties move by the same ratios. Only loosens; "reset" per difficulty undoes it.'
                  : 'No taps recorded for this song yet (Tap beats in the player bar)'}
                onClick={() => onFitTaps()
                  .then(r => setFitNote(`${r.taps} taps: busiest bar ${fmtNum(r.busiestBarNps)} notes/s, closest ${fmtNum(r.minGapSec)} s, every other ${fmtNum(r.minHandGapSec)} s`))
                  .catch(e => setFitNote(errorText(e)))}>
                Fit to taps
              </button>
              {fitNote && <span className="muted">{fitNote}</span>}
            </div>
          )}
          {s.difficulties.filter(d => profiles[d]).map(d => {
            const o = s.profileOverrides?.[d] ?? {}
            return (
              <div key={d} className="limit-group">
                <div className="limit-head">
                  {diffLabel(d)}
                  {Object.keys(o).length > 0 && <button className="link-btn" onClick={() => setLimits(d, undefined)}>reset</button>}
                </div>
                {LIMITS.map(([k, name, title, min, max, step]) => (
                  <div key={k} title={`${title}.\nBuilt-in for ${diffLabel(d)}: ${fmtNum(profiles[d][k])}; "reset" goes back to it.`}>
                    <Slider name={name} value={o[k] ?? profiles[d][k]} min={min} max={max} step={step}
                      onCommit={v => setLimits(d, { ...o, [k]: v })} />
                  </div>
                ))}
              </div>
            )
          })}
        </fieldset>
      )}

      <fieldset>
        <legend>Flow weights</legend>
        {Object.entries(s.weights).map(([k, v]) => {
          const max = WEIGHT_MAX[k] ?? Math.max(3, Math.ceil((defaults?.weights[k] ?? v) * 3))
          return <Slider key={k} name={k} value={v} min={0} max={max} step={max > 20 ? 1 : 0.05}
            onCommit={x => set({ weights: { ...s.weights, [k]: x } })} hint={hintText(FLOW_HINTS[k], defaults?.weights[k], FLOW_INTRO)} />
        })}
      </fieldset>

      <fieldset>
        <legend>Onset layers ({layerSource})</legend>
        {layers.filter(k => k !== 'taps').map(k => (
          <Slider key={k} name={k} value={s.layerWeights[k] ?? 0} min={0} max={2} step={0.05}
            onCommit={x => set({ layerWeights: { ...s.layerWeights, [k]: x } })} hint={hintText(LAYER_HINTS[k], defaults?.layerWeights[k], LAYER_INTRO)} />
        ))}
      </fieldset>
    </div>
  )
}

interface SliderProps { name: string; value: number; min: number; max: number; step: number; onCommit: (v: number) => void; hint?: string }

/** Range input that shows the live value while dragging but only commits on release. */
function Slider({ name, value, min, max, step, onCommit, hint }: SliderProps) {
  const [draft, setDraft] = useState<number | null>(null)
  const shown = draft ?? value
  const commit = () => {
    if (draft !== null && draft !== value) onCommit(draft)
    setDraft(null)
  }
  return (
    <div className="slider-row" title={hint ? `${name}: ${hint}` : name}>
      <span className="slider-name">{name}</span>
      <input type="range" min={min} max={max} step={step} value={shown}
        onChange={e => setDraft(+e.target.value)} onPointerUp={commit} onKeyUp={commit} onBlur={commit} />
      <output>{fmtNum(shown)}</output>
    </div>
  )
}

/** Environment select: Auto (naming what it picks for this song), the song's best matches, then every
 * environment by lighting system, and last the ones with too few reference maps for Auto. Older settings saved
 * short names ("Default", "Pyro"). */
function EnvironmentPicker({ value, environments, suggestions, onChange }: {
  value?: string
  environments: EnvironmentEntry[]
  suggestions?: EnvironmentSuggestions
  onChange: (v: string) => void
}) {
  const byId = new Map(environments.map(e => [e.id.toLowerCase(), e]))
  const raw = value ?? 'Auto'
  const current = raw.toLowerCase() === 'auto' ? 'Auto'
    : (byId.get(raw.toLowerCase()) ?? byId.get(`${raw.toLowerCase()}environment`) ?? environments.find(e => e.name === raw))?.id ?? raw
  const autoName = suggestions ? byId.get(suggestions.auto.toLowerCase())?.name ?? suggestions.auto : null
  const c = suggestions?.character
  const title = 'Beat Saber environment the lights are made for. Group environments (Weave and later) get a v3 lightshow on their own light groups, '
    + 'with turning and moving lights; classic ones get classic events.'
    + (c ? `\nThis song: drive ${c.drive.toFixed(2)} (four-on-the-floor), intensity ${c.intensity.toFixed(2)}, darkness ${c.darkness.toFixed(2)}, ${Math.round(c.bpm)} BPM` : '')
  const option = (e: EnvironmentEntry) => <option key={e.id} value={e.id}>{e.name}</option>
  return (
    <label className="inline-check" title={title}>
      Environment
      <select value={current} onChange={e => onChange(e.target.value)}>
        <option value="Auto">{autoName ? `Auto (${autoName})` : 'Auto (suits the song)'}</option>
        {suggestions && (
          <optgroup label="Suits this song">
            {suggestions.ranked.slice(0, 5).map(r => byId.get(r.id.toLowerCase())).filter((e): e is EnvironmentEntry => !!e)
              .map(e => <option key={`s-${e.id}`} value={e.id}>{e.name}</option>)}
          </optgroup>
        )}
        <optgroup label="Group lights">{environments.filter(e => e.system === 'Groups' && e.suggested !== false).map(option)}</optgroup>
        <optgroup label="Classic lights">{environments.filter(e => e.system === 'Classic' && e.suggested !== false).map(option)}</optgroup>
        {environments.some(e => e.suggested === false) && (
          <optgroup label="Few reference maps (never picked by Auto)">{environments.filter(e => e.suggested === false).map(option)}</optgroup>
        )}
        {current !== 'Auto' && !byId.has(current.toLowerCase()) && <option value={current}>{current}</option>}
      </select>
    </label>
  )
}

const COLOR_SLOTS: [string, string][] = [
  ['saberLeft', 'Left saber'], ['saberRight', 'Right saber'], ['envLeft', 'Left lights'], ['envRight', 'Right lights'],
  ['envLeftBoost', 'Left boost lights'], ['envRightBoost', 'Right boost lights'], ['obstacles', 'Walls'], ['envWhite', 'White lights'],
]

/** Map colours: the cover's (toggle) or the game's, with any slot set by hand; a dot marks hand-set slots,
 * clicking it goes back to the base colour. */
function ColorPicker({ settings: s, colors, onChange }: {
  settings: GeneratorSettings
  colors?: SongColors
  onChange: (patch: Partial<GeneratorSettings>) => void
}) {
  const cover = s.coverColors ?? true
  const overrides = s.colorOverrides ?? {}
  const base = (cover ? colors?.cover : null) ?? colors?.game
  const setSlot = (slot: string, hex: string | null) => {
    const next = { ...overrides }
    if (hex) next[slot] = hex
    else delete next[slot]
    onChange({ colorOverrides: next })
  }
  const custom = cover || Object.keys(overrides).length > 0
  return (
    <div className="color-picker">
      <label className="inline-check" title="Saber, light and wall colours taken from the cover art (written for vanilla and SongCore)">
        <input type="checkbox" checked={cover} onChange={e => onChange({ coverColors: e.target.checked })} />
        Cover colours{cover && colors && !colors.cover ? ' (cover has too little colour)' : ''}
      </label>
      <button type="button" className="btn-secondary btn-small" disabled={!colors?.cover}
        title={colors && !colors.cover ? 'The cover has too little colour' : 'Set every colour from the cover art (then tweak any of them)'}
        onClick={() => colors?.cover && onChange({ colorOverrides: { ...colors.cover } })}>Detect</button>
      <button type="button" className="btn-secondary btn-small" disabled={Object.keys(overrides).length === 0}
        title="Drop the hand-set colours" onClick={() => onChange({ colorOverrides: {} })}>Clear</button>
      <div className={`color-swatches${custom ? '' : ' dim'}`}>
        {COLOR_SLOTS.map(([slot, label]) => {
          const value = overrides[slot] ?? base?.[slot] ?? '#808080'
          return (
            <span key={slot} className="color-swatch" title={`${label}${overrides[slot] ? ' (set by hand)' : ''}`}>
              <input type="color" aria-label={label} value={value} onChange={e => setSlot(slot, e.target.value)} />
              {overrides[slot] && <button type="button" className="color-reset" aria-label={`Reset ${label}`} title="Back to the base colour" onClick={() => setSlot(slot, null)}>×</button>}
            </span>
          )
        })}
      </div>
    </div>
  )
}
