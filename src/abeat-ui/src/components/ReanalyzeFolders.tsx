import { useState } from 'react'
import { errorText, reanalyzeFolders, type Folder, type SongMeta } from '../api'

const KEY = 'abeat.reanalyzeFolders'

function loadPicked(): string[] {
  try { return JSON.parse(localStorage.getItem(KEY) ?? '[]') as string[] } catch { return [] }
}

function savePicked(ids: string[]) {
  try { localStorage.setItem(KEY, JSON.stringify(ids)) } catch { /* private window: just not remembered */ }
}

interface Props {
  folders: Folder[]
  songs: SongMeta[]
  /** The open folder, ticked when nothing was picked before. */
  current: string | null
  onDone: () => void
  onClose: () => void
}

/** Queues the songs of the ticked folders (and their sub-folders) for re-analysis with stems, sung notes and the
 * lead melody line, e.g. the songs the vocabulary is learned from, overnight. The ticks are remembered. */
export default function ReanalyzeFolders({ folders, songs, current, onDone, onClose }: Props) {
  const [picked, setPicked] = useState<string[]>(() => {
    const saved = loadPicked().filter(id => folders.some(f => f.id === id))
    return saved.length ? saved : current ? [current] : []
  })
  const [all, setAll] = useState(false)
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<string | null>(null)

  const toggle = (id: string) => setPicked(p => {
    const next = p.includes(id) ? p.filter(x => x !== id) : [...p, id]
    savePicked(next)
    return next
  })
  // a ticked top-level folder covers its sub-folders
  const covered = new Set([...picked, ...folders.filter(f => f.parentId && picked.includes(f.parentId)).map(f => f.id)])
  const count = songs.filter(s => s.folderId && covered.has(s.folderId)).length
  const tops = folders.filter(f => !f.parentId)

  const run = async () => {
    setBusy(true)
    setResult(null)
    try {
      const { data: r } = await reanalyzeFolders(picked, all)
      setResult(`${r.queued} song${r.queued === 1 ? '' : 's'} queued` + (r.skipped ? `, ${r.skipped} skipped (${all ? 'busy' : 'melody line already there, or busy'})` : '') + '.')
      onDone()
    } catch (e) { setResult(errorText(e)) } finally { setBusy(false) }
  }

  const box = (f: Folder) => (
    <label key={f.id} className="inline-check">
      <input type="checkbox" checked={covered.has(f.id)} disabled={!!f.parentId && picked.includes(f.parentId)} onChange={() => toggle(f.id)} />
      {f.name}
    </label>
  )

  return (
    <div className="card analysis-card">
      <div className="settings-head">
        <h3>Re-analyze folders</h3>
        <button className="icon-btn" title="Close" onClick={onClose}>✕</button>
      </div>
      <p className="hint">Songs of the ticked folders get stems, sung notes and the lead melody line, one after another in the background
        (a few minutes per song). Generated versions stay. The ticks are remembered.</p>
      <div className="reanalyze-folders">
        {tops.map(t => (
          <div key={t.id}>
            {box(t)}
            <div className="reanalyze-sub">{folders.filter(f => f.parentId === t.id).map(box)}</div>
          </div>
        ))}
      </div>
      <div className="analysis-foot">
        <button onClick={run} disabled={busy || picked.length === 0}>Queue {count} song{count === 1 ? '' : 's'}</button>
        <label className="inline-check" title="Also songs that already have a melody line">
          <input type="checkbox" checked={all} onChange={e => setAll(e.target.checked)} /> also songs with a melody line
        </label>
        {result && <span className="hint">{result}</span>}
      </div>
    </div>
  )
}
