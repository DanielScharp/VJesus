import { useEffect, useState } from 'react'
import { send, type CarouselRun, type CarouselSequence, type CarouselSettings, type Composition } from './bridge'

const DEFAULT: CarouselSettings = { seconds: 8, allLayers: true, layers: [], skipEmpty: true, sequences: [], sequence: null }

/** Escolhendo clips no grid para a sequência aberta: fixos (ficam parados) ou fila (se revezam). */
export type CarouselPick = 'item' | 'fixed' | null

/** Onde está cada clip da aba aberta, pelo Id (as sequências guardam o Id, então o clip pode mudar de célula). */
function clipsById(comp: Composition) {
  const map = new Map<string, { name: string; layer: number; column: number }>()
  comp.layers.forEach((l, layer) => l.clips.forEach((c, column) => { if (c?.id) map.set(c.id, { name: c.name, layer, column }) }))
  return map
}

/**
 * Carrossel da aba aberta: passa de coluna em coluna sozinho, no tempo escolhido, em todas as layers
 * da aba ou só nas marcadas. Ou roda uma sequência salva: clips fixos (ex.: a arte da categoria no painel
 * central) e clips escolhidos à mão que se revezam (ex.: os candidatos nos laterais), tudo do mesmo grid.
 * Cada aba tem o seu (e pode estar rodando enquanto outra aba está aberta).
 */
export function CarouselPanel({ comp, running, view, onView, pick, onPick }: {
  comp: Composition
  running: CarouselRun[]
  /** Sequência aberta no painel ('' = clássico, de coluna em coluna). */
  view: string
  onView: (id: string) => void
  pick: CarouselPick
  onPick: (p: CarouselPick) => void
}) {
  const deck = comp.decks[comp.currentDeck]
  const s = { ...DEFAULT, ...(deck?.carousel ?? {}) }
  const sequences = s.sequences ?? []
  const run = running.find((r) => r.deckId === deck?.id)
  const [, tick] = useState(0)
  const [secondsText, setSecondsText] = useState<string | null>(null)
  useEffect(() => {
    if (!run) return
    const t = setInterval(() => tick((n) => n + 1), 250)
    return () => clearInterval(t)
  }, [run])
  if (!deck) return null

  const save = (patch: Partial<CarouselSettings>) => send({ type: 'carouselSet', deckId: deck.id, settings: { ...s, ...patch } })
  const toggleLayer = (i: number) => {
    const set = new Set(s.allLayers ? comp.layers.map((_, k) => k) : s.layers)
    if (set.has(i)) set.delete(i); else set.add(i)
    save({ allLayers: false, layers: [...set].sort((a, b) => a - b) })
  }
  const included = (i: number) => s.allLayers || s.layers.includes(i)
  const left = run ? Math.max(0, Math.ceil((run.nextAt - Date.now()) / 1000)) : 0
  const colName = (c: number) => comp.columnNames?.[c] || `Coluna ${c + 1}`
  const others = running.filter((r) => r.deckId !== deck.id).map((r) => comp.decks.find((d) => d.id === r.deckId)?.name).filter(Boolean)
  const byId = clipsById(comp)

  const active = sequences.find((q) => q.id === s.sequence) ?? null // a que roda ao iniciar (e a que está no ar)
  const seq = sequences.find((q) => q.id === view) ?? null // a aberta no painel
  const onAir = (id: string) => !!run && (run.sequence ?? '') === id
  const goLive = (id: string) => send({ type: 'carouselRun', deckId: deck.id, on: true, sequence: id })
  const saveSeq = (q: CarouselSequence, patch: Partial<CarouselSequence>) =>
    save({ sequences: sequences.map((x) => (x.id === q.id ? { ...x, ...patch } : x)) })

  const addSequence = () => {
    const name = window.prompt('Nome da sequência (ex.: Geral, Melhor orador):', `Sequência ${sequences.length + 1}`)
    if (!name?.trim()) return
    const id = Math.random().toString(36).slice(2, 10)
    save({ sequences: [...sequences, { id, name: name.trim(), items: [], fixed: [] }] })
    onView(id)
    onPick('item')
  }
  const removeSequence = (q: CarouselSequence) => {
    if (!window.confirm(`Apagar a sequência "${q.name}"? (as imagens continuam no grid)`)) return
    save({ sequences: sequences.filter((x) => x.id !== q.id), sequence: s.sequence === q.id ? null : s.sequence })
    onView('')
    onPick(null)
  }
  const moveItem = (q: CarouselSequence, i: number) => {
    const items = [...q.items];
    [items[i - 1], items[i]] = [items[i], items[i - 1]]
    saveSeq(q, { items })
  }

  // o que está no ar agora
  let nowName = '...'
  if (run && run.column >= 0) {
    const q = sequences.find((x) => x.id === run.sequence)
    nowName = q ? `${q.name} · ${byId.get(q.items[run.column])?.name ?? '...'}` : colName(run.column)
  }

  // fixo e fila na mesma layer: a fila cobre o fixo (aviso para a pessoa pôr a arte em outra layer)
  const seqItems = seq ? seq.items.filter((id) => byId.has(id)) : []
  const seqFixed = seq ? seq.fixed.filter((id) => byId.has(id)) : []
  const itemLayers = new Set(seqItems.map((id) => byId.get(id)!.layer))
  const clash = seqFixed.some((id) => itemLayers.has(byId.get(id)!.layer))
  const missing = seq ? seq.items.length + seq.fixed.length - seqItems.length - seqFixed.length : 0

  return (
    <section className="carousel-panel" onClick={(e) => e.stopPropagation()}>
      <div className="effects-head">
        <h2>Carrossel da aba <span className="fx-target">{deck.name}</span></h2>
        <span className="row">
          {run && <button className="small" onClick={() => send({ type: 'carouselStep', deckId: deck.id, direction: -1 })} title="Anterior">◀</button>}
          {run && <button className="small" onClick={() => send({ type: 'carouselStep', deckId: deck.id, direction: 1 })} title="Próximo agora">▶</button>}
          <button className={run ? 'onair-btn' : 'primary'} disabled={!active && !s.allLayers && s.layers.length === 0}
            title={run ? undefined : `Inicia: ${active ? active.name : 'colunas (clássico)'}`}
            onClick={() => send({ type: 'carouselRun', deckId: deck.id, on: !run })}>
            {run ? '■ Parar carrossel' : '▶ Iniciar carrossel'}
          </button>
        </span>
      </div>
      {run && <p className="carousel-status">No ar: <b>{nowName}</b> · próxima em {left} s</p>}
      <label>Tempo em cada imagem <output>{s.seconds} s</output>
        <input type="range" min={1} max={120} step={1} value={Math.min(120, s.seconds)} onChange={(e) => save({ seconds: Number(e.target.value) })} />
      </label>
      <div className="row carousel-seconds">
        {[3, 5, 8, 10, 15, 30, 60].map((v) => <button key={v} className={`small ${s.seconds === v ? 'active' : ''}`} onClick={() => save({ seconds: v })}>{v} s</button>)}
        <input className="timer-min" value={secondsText ?? String(s.seconds)} title="Segundos (pode digitar, ex.: 2.5 ou 300)"
          onChange={(e) => setSecondsText(e.target.value)}
          onBlur={() => { const v = Number((secondsText ?? '').replace(',', '.')); if (secondsText && v >= 0.5) save({ seconds: v }); setSecondsText(null) }}
          onKeyDown={(e) => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur() }} />
      </div>

      {/* sequências: clique no nome para abrir/editar; ▶ põe no ar na hora (com o carrossel rodando, troca sem parar) */}
      <div className="carousel-seqs">
        {[{ id: '', name: 'Colunas (clássico)' }, ...sequences].map((q) => {
          const isActive = (s.sequence ?? '') === q.id || (q.id === '' && !active)
          return (
            <span key={q.id} className={`seq-chip ${view === q.id ? 'open' : ''} ${isActive ? 'active' : ''} ${onAir(q.id) ? 'onair' : ''}`}>
              <button className="small seq-name" title="Abrir para ver e editar (não muda o que está no ar)"
                onClick={() => { onView(q.id); if (q.id === '') onPick(null) }}>{q.id === '' ? '⟳ ' : ''}{q.name}</button>
              <button className="small seq-go" title={run ? 'Pôr no ar agora (troca sem parar o carrossel)' : 'Iniciar o carrossel com esta'}
                disabled={onAir(q.id)} onClick={() => goLive(q.id)}>{onAir(q.id) ? '●' : '▶'}</button>
            </span>
          )
        })}
        <button className="small" onClick={addSequence} title="Escolha quais imagens do grid entram (sem duplicar nada em outra aba)">+ Nova sequência</button>
      </div>

      {seq ? (
        <div className="seq-edit">
          <div className="row">
            <input key={seq.id} className="seq-rename" defaultValue={seq.name} title="Nome da sequência"
              onBlur={(e) => { const v = e.target.value.trim(); if (v && v !== seq.name) saveSeq(seq, { name: v }) }}
              onKeyDown={(e) => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur() }} />
            <button className="small danger" onClick={() => removeSequence(seq)}>Apagar sequência</button>
          </div>
          <div className="row seq-pick">
            <span>Clique nas imagens do grid para marcar:</span>
            <button className={`small ${pick === 'fixed' ? 'active' : ''}`} onClick={() => onPick(pick === 'fixed' ? null : 'fixed')}
              title="Entra junto com a sequência e fica parada (ex.: a arte da categoria ou o logo no painel central)">★ Fixa</button>
            <button className={`small ${pick === 'item' ? 'active' : ''}`} onClick={() => onPick(pick === 'item' ? null : 'item')}
              title="Se revezam no tempo escolhido, na ordem em que você clicou (ex.: os candidatos nos laterais)">① Se revezam</button>
            {pick && <button className="small primary" onClick={() => onPick(null)}>Pronto</button>}
          </div>
          {pick && <p className="meta">Clique numa imagem do grid para pôr ou tirar ({pick === 'fixed' ? 'fixa' : 'na fila, nesta ordem'}). Enquanto estiver marcando, o clique não toca o clip.</p>}
          <div className="seq-list">
            <b>★ Fixas:</b>
            {seqFixed.length === 0 && <span className="meta"> nenhuma</span>}
            {seqFixed.map((id) => (
              <span key={id} className="seq-item">{byId.get(id)!.name} <em>({comp.layers[byId.get(id)!.layer]?.name})</em>
                <button className="small" title="Tirar" onClick={() => saveSeq(seq, { fixed: seq.fixed.filter((x) => x !== id) })}>✕</button></span>
            ))}
          </div>
          <div className="seq-list">
            <b>① Se revezam ({seqItems.length}):</b>
            {seqItems.length === 0 && <span className="meta"> nenhuma</span>}
            {seq.items.map((id, i) => byId.has(id) && (
              <span key={id} className="seq-item">{i > 0 && <button className="small" title="Passar antes" onClick={() => moveItem(seq, i)}>◂</button>}
                {i + 1}. {byId.get(id)!.name}
                <button className="small" title="Tirar" onClick={() => saveSeq(seq, { items: seq.items.filter((x) => x !== id) })}>✕</button></span>
            ))}
          </div>
          {clash && <p className="meta warn">Uma imagem fixa está na mesma layer das que se revezam: ela fica coberta. Ponha a fixa em outra layer (ex.: a do painel central).</p>}
          {missing > 0 && <p className="meta">{missing} imagem(ns) desta sequência saíram do grid e são puladas.</p>}
          <p className="meta">Cada imagem toca na layer onde está no grid. Ao trocar de sequência, as layers que a nova não usa são limpas.</p>
        </div>
      ) : (
        <div className="carousel-layers">
          <label className="check"><input type="checkbox" checked={s.allLayers} onChange={(e) => save({ allLayers: e.target.checked, layers: e.target.checked ? [] : comp.layers.map((_, i) => i) })} /> Todas as layers da aba</label>
          <div className="row">
            {comp.layers.map((_, i) => i).reverse().map((i) => (
              <label key={i} className={`check layer-chip ${included(i) ? 'on' : ''}`}>
                <input type="checkbox" checked={included(i)} onChange={() => toggleLayer(i)} /> {comp.layers[i].name}
              </label>
            ))}
          </div>
          <label className="check"><input type="checkbox" checked={s.skipEmpty} onChange={(e) => save({ skipEmpty: e.target.checked })} /> Pular colunas sem clip nessas layers</label>
          <p className="meta">Passa da coluna 1 até a última e recomeça. Nas layers escolhidas, uma coluna sem clip apaga aquela layer.</p>
        </div>
      )}
      {others.length > 0 && <p className="meta">Também rodando: {others.join(', ')}.</p>}
    </section>
  )
}
