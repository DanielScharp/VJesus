import { useEffect, useRef, useState } from 'react'
import { ClipViewer } from './ClipViewer'
import { BLEND_MODES, send, type BlendMode, type Clip, type ClipNext, type ClipProps, type Composition, type EffectDef, type EffectInstance, type LayerPlayback } from './bridge'
import { BLEND_LABELS } from './ClipGrid'
import { EffectsPanel } from './EffectsPanel'
import { CornerControls } from './ShapeControls'
import { OutActionsEditor } from './OutActions'

export const DEFAULT_PROPS: ClipProps = { speed: 1, fit: 'encaixar', zoom: 1, offsetX: 0, offsetY: 0, volume: 1, end: 'repetir', rotation: 0, width: 1, height: 1, radius: [0, 0, 0, 0], effects: [] }

/** Efeitos de clip usam este número de "alvo" nas mensagens de efeito (o motor sabe que é um clip). */
export const clipTarget = (layer: number, column: number) => 10000 + layer * 1000 + column

/**
 * Propriedades de um clip só: nome, velocidade, como ocupa a tela (encaixar/preencher/esticar, zoom e posição),
 * volume, o que fazer no fim e efeitos próprios. Muda na hora se o clip estiver tocando.
 */
/** 83,5 → "1:23.5" */
export function fmtTime(s: number) {
  if (!isFinite(s) || s < 0) s = 0
  const m = Math.floor(s / 60), r = s - m * 60
  return `${m}:${r.toFixed(1).padStart(4, '0')}`
}

/**
 * Linha do tempo do vídeo: posição (arrastável quando está no ar), play/pause/stop/do início, mudo da
 * layer e os pontos de corte (entrada e saída), marcados pelos controles ou "aqui" no ponto em que está tocando.
 */
function VideoTimeline({ layer, playing, pb, duration, inPoint, outPoint, muted, onMute, onRange }: {
  layer: number; playing: boolean; pb: LayerPlayback; duration: number; inPoint: number; outPoint: number
  muted: boolean; onMute: (m: boolean) => void; onRange: (inPoint: number, outPoint: number) => void
}) {
  const [drag, setDrag] = useState<number | null>(null)
  // arrastando: a barra mostra onde o mouse está; ao soltar (em qualquer lugar da janela) manda UM seek
  // e segura a barra no ponto escolhido até o vídeo chegar lá (no máximo 1 s), depois volta a acompanhar o vídeo
  const dragRef = useRef<number | null>(null)
  const holding = useRef(false)
  const endedAt = useRef(0)
  const [target, setTarget] = useState<{ at: number; until: number } | null>(null)
  const startDrag = (v: number) => { dragRef.current = v; setDrag(v) }
  const endDrag = () => {
    holding.current = false
    endedAt.current = performance.now()
    const v = dragRef.current
    dragRef.current = null
    setDrag(null)
    if (v === null) return
    send({ type: 'seek', layer, position: v })
    setTarget({ at: v, until: performance.now() + 1000 })
  }
  useEffect(() => {
    const end = () => { if (holding.current || dragRef.current !== null) endDrag() }
    window.addEventListener('pointerup', end, true)
    window.addEventListener('blur', end)
    return () => { window.removeEventListener('pointerup', end, true); window.removeEventListener('blur', end) }
  }, [layer])
  useEffect(() => {
    if (!target) return
    if (Math.abs((pb?.position ?? 0) - target.at) < 0.4 || performance.now() > target.until) { setTarget(null); return }
    const t = window.setTimeout(() => setTarget(null), Math.max(0, target.until - performance.now()))
    return () => window.clearTimeout(t)
  }, [target, pb?.position])
  const out = outPoint > 0 ? outPoint : duration
  const live = playing && pb && pb.duration > 0
  const pos = drag ?? target?.at ?? (live ? pb!.position : inPoint)
  const pct = (v: number) => (duration > 0 ? `${(v / duration) * 100}%` : '0%')
  return (
    <div className="video-timeline">
      <h3>Linha do tempo e corte</h3>
      {duration <= 0 ? (
        <p className="meta">Toque o clip uma vez para o VJesus saber a duração; depois dá para marcar a entrada e a saída mesmo sem ele tocar.</p>
      ) : (
        <>
          <div className="timeline-bar">
            <div className="timeline-range" style={{ left: pct(inPoint), width: `calc(${pct(out)} - ${pct(inPoint)})` }} />
            {live && <div className="timeline-head" style={{ left: pct(pos) }} />}
            <input type="range" min={0} max={duration} step={0.01} value={pos} disabled={!live}
              title={live ? 'Arraste para ir a outro ponto do vídeo' : 'Toque o clip para mudar a posição'}
              onPointerDown={() => { holding.current = true }}
              onChange={(e) => { if (holding.current) startDrag(Number(e.target.value)); else if (performance.now() - endedAt.current > 400) send({ type: 'seek', layer, position: Number(e.target.value) }) }}
              onPointerCancel={endDrag} />
          </div>
          <div className="row timeline-info">
            <span className="timeline-time">{fmtTime(pos)} / {fmtTime(duration)}</span>
            {live && (
              <>
                <button className="small" onClick={() => send({ type: 'transport', layer, action: 'toggle' })}>{pb!.playing ? '⏸ Pausar' : '▶ Tocar'}</button>
                <button className="small" title="Para e volta para a entrada" onClick={() => send({ type: 'transport', layer, action: 'stop' })}>⏹ Parar</button>
                <button className="small" title="Volta para a entrada e toca" onClick={() => send({ type: 'transport', layer, action: 'restart' })}>⏮ Do início</button>
              </>
            )}
            <button className={`small ${muted ? 'active' : ''}`} title="Desliga o som da layer (o volume continua guardado)" onClick={() => onMute(!muted)}>{muted ? '🔇 Mudo' : '🔊 Som'}</button>
          </div>
          <label>Entrada <output>{fmtTime(inPoint)}</output>
            <input type="range" min={0} max={duration} step={0.01} value={inPoint}
              onChange={(e) => { const v = Number(e.target.value); onRange(Math.min(v, out - 0.1), outPoint) }} />
          </label>
          <label>Saída <output>{fmtTime(out)}</output>
            <input type="range" min={0} max={duration} step={0.01} value={out}
              onChange={(e) => { const v = Number(e.target.value); onRange(inPoint, v >= duration - 0.01 ? 0 : Math.max(v, inPoint + 0.1)) }} />
          </label>
          <div className="row chips">
            {live && <button className="small" title="A entrada vira o ponto que está tocando agora" onClick={() => onRange(Math.min(pb!.position, out - 0.1), outPoint)}>Entrada aqui</button>}
            {live && <button className="small" title="A saída vira o ponto que está tocando agora" onClick={() => onRange(inPoint, Math.max(pb!.position, inPoint + 0.1))}>Saída aqui</button>}
            <button className="small" disabled={inPoint === 0 && outPoint === 0} onClick={() => onRange(0, 0)}>Sem corte</button>
          </div>
          {(inPoint > 0 || outPoint > 0) && <p className="meta">Toca só de {fmtTime(inPoint)} até {fmtTime(out)} ({fmtTime(out - inPoint)}); “No fim” abaixo decide se repete o trecho ou para.</p>}
        </>
      )}
    </div>
  )
}

/**
 * Próxima exibição: quando este vídeo acabar, entra outro clip (qualquer aba e layer), a próxima coluna
 * desta layer, ou a layer é limpa. A troca usa a transição da layer de destino.
 */
function NextPicker({ comp, layer, column, next, onChange }: {
  comp: Composition; layer: number; column: number; next: ClipNext; onChange: (n: ClipNext) => void
}) {
  const deck = comp.decks.find((d) => d.id === next.deckId) ?? comp.decks[comp.currentDeck]
  const row = deck?.clips?.[next.layer] ?? []
  const colName = (c: number) => deck?.columnNames?.[c] || `Coluna ${c + 1}`
  const options = row.map((c, i) => ({ c, i })).filter(({ c, i }) => c && !(deck?.id === comp.decks[comp.currentDeck]?.id && next.layer === layer && i === column))
  const chosen = row[next.column]
  return (
    <div className="next-picker">
      <div className="row chips">
        {([['clip', 'Tocar outro clip'], ['proxima', 'Próxima coluna desta layer'], ['limpar', 'Limpar a layer']] as const).map(([v, l]) => (
          <button key={v} className={`small ${next.action === v ? 'active' : ''}`} onClick={() => onChange({ ...next, action: v })}>{l}</button>
        ))}
      </div>
      {next.action === 'clip' && (
        <>
          <label>Aba <output />
            <select value={deck?.id ?? ''} onChange={(e) => onChange({ ...next, deckId: e.target.value, column: -1 })}>
              {comp.decks.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}
            </select>
          </label>
          <label>Layer <output />
            <select value={next.layer} onChange={(e) => onChange({ ...next, layer: Number(e.target.value), column: -1 })}>
              {comp.layers.map((_, i) => i).reverse().map((i) => <option key={i} value={i}>{comp.layers[i].name}{i === layer ? ' (esta)' : ''}</option>)}
            </select>
          </label>
          <label>Clip <output />
            <select value={next.column} onChange={(e) => onChange({ ...next, column: Number(e.target.value) })}>
              <option value={-1}>Escolha…</option>
              {options.map(({ c, i }) => <option key={i} value={i}>{c!.name} ({colName(i)})</option>)}
            </select>
          </label>
          {next.column < 0 && <p className="warn-text">Escolha o clip que entra quando este vídeo acabar.</p>}
          {next.column >= 0 && !chosen && <p className="warn-text">Essa célula ficou vazia; escolha outro clip.</p>}
          {chosen && next.layer !== layer && <p className="meta">Quando acabar, este vídeo sai e “{chosen.name}” entra na {comp.layers[next.layer]?.name}.</p>}
        </>
      )}
      {next.action === 'proxima' && <p className="meta">Toca o próximo clip à direita nesta layer; se não houver, limpa a layer.</p>}
      {next.action === 'limpar' && <p className="meta">O vídeo some com a transição da layer e fica o que estiver embaixo.</p>}
      <p className="meta">Enquanto o próximo não entra, o último quadro fica parado na tela, sem piscar.</p>
    </div>
  )
}

export function ClipPropsPanel({ clip, layer, column, playing, library, onClose, pb, muted, onMute, comp, sectionRef }: {
  clip: Clip; layer: number; column: number; playing: boolean; library: EffectDef[]; onClose: () => void; sectionRef?: React.Ref<HTMLElement>
  pb: LayerPlayback; muted: boolean; onMute: (m: boolean) => void; comp?: Composition
}) {
  const [p, setP] = useState<ClipProps>({ ...DEFAULT_PROPS, ...(clip.props ?? {}) })
  const [name, setName] = useState(clip.name)
  const [viewing, setViewing] = useState(false)
  const [chain, setChain] = useState<EffectInstance[]>(clip.props?.effects ?? [])
  useEffect(() => { setChain(clip.props?.effects ?? []) }, [clip.props?.effects])

  // imagem parada (png, jpg...) também é do tipo vídeo, mas não tem tempo: sem linha do tempo nem "no fim"
  const isVideo = clip.kind === 'video' && !/\.(png|jpe?g|bmp|webp|gif|tiff?)$/i.test(clip.path ?? '')
  // todo clip com imagem (inclusive Letras, apresentação e fundos) tem posição, escala, giro... próprios
  const hasPicture = clip.kind !== null
  const fitMatters = clip.kind !== 'lyrics' && clip.kind !== 'plasma' && clip.kind !== 'testCard'
  const update = (patch: Partial<ClipProps>, newName = name) => {
    const next = { ...p, ...patch }
    setP(next)
    send({ type: 'setClipProps', layer, column, props: { ...next, name: newName } })
  }

  return (
    <section ref={sectionRef} className="clip-props" onClick={(e) => e.stopPropagation()}>
      {viewing && <ClipViewer layer={layer} column={column} onClose={() => setViewing(false)} />}
      <div>
        <div className="bible-head">
          <h2>Propriedades do clip: <span className="fx-target">{name}</span> <span className="meta">· layer {layer + 1}, coluna {column + 1}{playing ? ' · no ar' : ' · não está tocando'}</span></h2>
          {(clip.kind === 'video' || clip.kind === 'presentation') && clip.path && <button className="small" onClick={() => setViewing(true)} title="Mostra o conteúdo só aqui no seu monitor, sem mandar para os telões">👁 Ver</button>}
          {!playing && <button className="small" onClick={() => send({ type: 'trigger', layer, column })} title="Toca este clip no telão">Tocar no telão</button>}
          <button className="small" onClick={() => { update({ ...DEFAULT_PROPS, effects: p.effects, actions: p.actions, crop: p.crop }) }} title="Volta velocidade, ajuste, posição, volume e fim ao padrão">Padrão</button>
          <button className="small" onClick={onClose}>Fechar</button>
        </div>
        <label className="clip-props-name">Nome
          <input className="name" value={name} onChange={(e) => setName(e.target.value)} onBlur={() => update({}, name)}
            onKeyDown={(e) => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur() }} />
        </label>
        {clip.path && <p className="meta clip-path" title={clip.path}>{clip.path}</p>}

        <div className="clip-props-body">
          <div>
            {isVideo && (
              <VideoTimeline layer={layer} playing={playing} pb={pb} duration={pb?.duration || clip.duration || 0}
                inPoint={p.inPoint ?? 0} outPoint={p.outPoint ?? 0} muted={muted} onMute={onMute}
                onRange={(inPoint, outPoint) => update({ inPoint, outPoint })} />
            )}
            {isVideo && (
              <>
                <PropGroup title="Reprodução">
                <PropRow label="Velocidade" unit="×" value={p.speed ?? 1} step={0.05} min={0.1} max={4} range={[0.1, 4]} onChange={(v) => update({ speed: Math.round(v * 100) / 100 })} />
                <PropRow label="Volume" unit="%" value={Math.round((p.volume ?? 1) * 100)} min={0} max={150} range={[0, 150]} onChange={(v) => update({ volume: v / 100 })} />
                <div className="row chips">
                  {[0.5, 0.75, 1, 1.5, 2].map((v) => (
                    <button key={v} className={`small ${p.speed === v ? 'active' : ''}`} onClick={() => update({ speed: v })}>{v}×</button>
                  ))}
                </div>
                {p.speed !== 1 && <p className="meta">Fora da velocidade normal o som deste clip fica mudo.</p>}
                <div className="row chips">
                  <span>No fim:</span>
                  <button className={`small ${p.end === 'repetir' ? 'active' : ''}`} onClick={() => update({ end: 'repetir' })}>Repetir</button>
                  <button className={`small ${p.end === 'parar' ? 'active' : ''}`} onClick={() => update({ end: 'parar' })}>Parar no último quadro</button>
                  <button className={`small ${p.end === 'seguir' ? 'active' : ''}`} title="Quando o vídeo acabar, entra sozinho o que você programar"
                    onClick={() => update({ end: 'seguir', next: p.next ?? { action: 'clip', deckId: comp?.decks[comp.currentDeck]?.id ?? null, layer, column: -1 } })}>Depois, ir para…</button>
                </div>
                {p.end === 'seguir' && comp && (
                  <NextPicker comp={comp} layer={layer} column={column} next={p.next ?? { action: 'clip', layer, column: -1 }} onChange={(next) => update({ next })} />
                )}
                </PropGroup>
              </>
            )}
            {hasPicture && (
              <>
                {clip.kind === 'lyrics' && <p className="meta prop-note">Vale só para este clip Letras: outro clip Letras no grid (em outra layer ou coluna) pode ter posição, escala e giro diferentes.</p>}
                {(clip.kind === 'screen' || clip.kind === 'window') && <CropSection crop={p.crop} onChange={(crop) => update({ crop })} />}
                <TransformSection p={p} clip={clip} update={update} showFit={fitMatters} />
                <PropGroup title="Cantos arredondados"><CornerControls radius={p.radius ?? [0, 0, 0, 0]} onChange={(r) => update({ radius: r })} /></PropGroup>
                <div className="row chips">
                  <button className="small" onClick={() => update({ zoom: 1, offsetX: 0, offsetY: 0, width: 1, height: 1, rotation: 0, radius: [0, 0, 0, 0], opacity: 1, blendMode: null, rotationX: 0, rotationY: 0, anchorX: 0, anchorY: 0 })}>Voltar ao normal</button>
                </div>
              </>
            )}
            {!hasPicture && <p className="meta">Este tipo de clip não tem velocidade nem ajuste de tela; use os efeitos ao lado.</p>}
            <PropGroup title={`Ao entrar no ar (luz e outros sistemas)${p.actions?.length ? ` · ${p.actions.length}` : ''}`}>
              <OutActionsEditor what="clip" actions={p.actions} onChange={(actions) => update({ actions })} />
            </PropGroup>
          </div>
          <div className="clip-fx">
            <EffectsPanel library={library} target={clipTarget(layer, column)} targetName={`clip ${name}`} chain={chain} onChange={setChain} />
          </div>
        </div>
      </div>
    </section>
  )
}

const COMP_W = 1920, COMP_H = 1080

/** Campo numérico com − e + (como no Resolume); Shift no botão anda 10 vezes mais. */
/**
 * Uma linha de propriedade como no Resolume: nome · valor (digitável) · unidade · − + · slider, tudo na mesma linha.
 * Shift no − / + anda 10 passos. Duplo clique no slider volta ao meio da faixa.
 */
function PropRow({ label, value, step = 1, min, max, unit, onChange, title, range }: {
  label: string; value: number; step?: number; min?: number; max?: number; unit?: string; onChange: (v: number) => void; title?: string
  /** limites do slider (o campo aceita além deles, dentro de min/max) */
  range: [number, number]
}) {
  const [text, setText] = useState<string | null>(null)
  const clampV = (v: number) => Math.min(max ?? Infinity, Math.max(min ?? -Infinity, v))
  const shown = Math.round(value * 100) / 100
  const commit = () => { if (text !== null) { const v = parseFloat(text.replace(',', '.')); if (isFinite(v)) onChange(clampV(v)); setText(null) } }
  const [lo, hi] = range
  return (
    <div className="prop-row" title={title}>
      <span className="prop-label">{label}</span>
      <input className="prop-value" inputMode="decimal" value={text ?? String(shown).replace('.', ',')} onFocus={(e) => { setText(String(shown)); e.target.select() }}
        onChange={(e) => setText(e.target.value)} onBlur={commit}
        onKeyDown={(e) => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur(); if (e.key === 'Escape') setText(null) }} />
      <em className="prop-unit">{unit ?? ''}</em>
      <button className="small prop-step" title={`− ${step} (Shift: − ${step * 10})`} onClick={(e) => onChange(clampV(value - step * (e.shiftKey ? 10 : 1)))}>−</button>
      <button className="small prop-step" title={`+ ${step} (Shift: + ${step * 10})`} onClick={(e) => onChange(clampV(value + step * (e.shiftKey ? 10 : 1)))}>+</button>
      <input className="prop-slider" type="range" min={lo} max={hi} step={(hi - lo) / 1000} value={Math.min(hi, Math.max(lo, value))}
        onChange={(e) => onChange(clampV(Math.round(Number(e.target.value) * 10) / 10))} onDoubleClick={() => onChange(clampV((lo + hi) / 2))} />
    </div>
  )
}

/** Recorte da tela espelhada ou da janela capturada (ex.: tirar as abas do navegador do Meet). Muda na hora, sem reabrir. */
function CropSection({ crop, onChange }: { crop?: number[] | null; onChange: (crop: number[] | null) => void }) {
  const c = crop && crop.length >= 4 ? crop : [0, 0, 0, 0]
  const pct = (i: number) => Math.round(c[i] * 1000) / 10
  const set = (i: number, v: number) => {
    const next = c.map((x, j) => (j === i ? Math.min(45, Math.max(0, v)) / 100 : x))
    onChange(next.every((x) => x === 0) ? null : next)
  }
  const sides = ['Esquerda', 'Topo', 'Direita', 'Base']
  return (
    <PropGroup title={`Recorte da captura${crop ? ' · ligado' : ''}`}>
      {sides.map((label, i) => (
        <PropRow key={label} label={label} unit="%" value={pct(i)} step={0.5} min={0} max={45} range={[0, 45]} onChange={(v) => set(i, v)}
          title="Quanto tirar deste lado da imagem capturada" />
      ))}
      <div className="row chips">
        <button className="small" title="Tira a barra de abas e de endereço do navegador (bom para o Meet em janela)" onClick={() => onChange([0, 0.11, 0, 0])}>Sem as abas do navegador</button>
        <button className="small" title="Tira a barra de tarefas do Windows (embaixo)" onClick={() => onChange([0, 0, 0, 0.045])}>Sem a barra de tarefas</button>
        <button className="small" onClick={() => onChange(null)}>Sem recorte</button>
      </div>
      <p className="meta">Para encher o telão depois de recortar, use “Preencher” no ajuste abaixo.</p>
    </PropGroup>
  )
}

/** Faixa de grupo (como "Transform" no Resolume), que abre e fecha. */
function PropGroup({ title, children, extra }: { title: string; children: React.ReactNode; extra?: React.ReactNode }) {
  const [open, setOpen] = useState(true)
  return (
    <div className="prop-group">
      <button className="prop-group-head" onClick={() => setOpen(!open)}><span className="caret">{open ? '▾' : '▸'}</span> {title} {extra}</button>
      {open && <div className="prop-group-body">{children}</div>}
    </div>
  )
}

/**
 * Transformação do clip no estilo do Resolume: opacidade, mistura, largura e altura em pixels, posição em pixels,
 * escala (geral, largura, altura), giro X/Y/Z e âncora. Uma linha por propriedade: valor, − +, slider.
 */
function TransformSection({ p, clip, update, showFit }: { p: ClipProps; clip: Clip; update: (patch: Partial<ClipProps>) => void; showFit: boolean }) {
  const zoom = p.zoom ?? 1, sw = p.width ?? 1, sh = p.height ?? 1
  // tamanho do clip na composição com 100%: depende do encaixe e do tamanho original
  const srcW = clip.sourceWidth ?? 0, srcH = clip.sourceHeight ?? 0
  const nat = srcW > 0 && srcH > 0
    ? p.fit === 'esticar' ? { w: COMP_W, h: COMP_H }
      : (() => { const s = p.fit === 'preencher' ? Math.max(COMP_W / srcW, COMP_H / srcH) : Math.min(COMP_W / srcW, COMP_H / srcH); return { w: srcW * s, h: srcH * s } })()
    : null
  const pct = (v: number) => Math.round(v * 1000) / 10
  return (
    <div className="xform">
      <PropGroup title="Clip">
        {showFit && (
          <div className="prop-row">
            <span className="prop-label">Encaixe</span>
            <div className="prop-chips">
              {([['encaixar', 'Encaixar (inteiro)'], ['preencher', 'Preencher (sem bordas)'], ['esticar', 'Esticar']] as const).map(([v, l]) => (
                <button key={v} className={`small ${p.fit === v ? 'active' : ''}`} onClick={() => update({ fit: v })}>{l}</button>
              ))}
            </div>
          </div>
        )}
        <PropRow label="Opacidade" unit="%" value={Math.round((p.opacity ?? 1) * 100)} min={0} max={100} range={[0, 100]} onChange={(v) => update({ opacity: v / 100 })} />
        {nat && <>
          <PropRow label="Largura" unit="px" value={nat.w * zoom * sw} min={1} range={[1, COMP_W * 2]} onChange={(v) => update({ width: v / (nat.w * zoom) })} title={`Tamanho original: ${srcW}×${srcH}`} />
          <PropRow label="Altura" unit="px" value={nat.h * zoom * sh} min={1} range={[1, COMP_H * 2]} onChange={(v) => update({ height: v / (nat.h * zoom) })} title={`Tamanho original: ${srcW}×${srcH}`} />
        </>}
        <div className="prop-row">
          <span className="prop-label">Mistura</span>
          <select className="prop-select" value={p.blendMode ?? ''} onChange={(e) => update({ blendMode: (e.target.value || null) as BlendMode | null })}>
            <option value="">Da layer</option>
            {BLEND_MODES.map((b) => <option key={b} value={b}>{BLEND_LABELS[b] ?? b}</option>)}
          </select>
        </div>
      </PropGroup>

      <PropGroup title="Transformar">
        <PropRow label="Posição X" unit="px" value={(p.offsetX ?? 0) * COMP_W / 2} range={[-COMP_W, COMP_W]} onChange={(v) => update({ offsetX: v / (COMP_W / 2) })} title="0 = centro; positivo = para a direita" />
        <PropRow label="Posição Y" unit="px" value={-(p.offsetY ?? 0) * COMP_H / 2} range={[-COMP_H, COMP_H]} onChange={(v) => update({ offsetY: -v / (COMP_H / 2) })} title="0 = centro; positivo = para baixo" />
        <PropRow label="Escala" unit="%" value={pct(zoom)} min={1} range={[1, 400]} onChange={(v) => update({ zoom: v / 100 })} />
        <PropRow label="Escala L" unit="%" value={pct(sw)} min={1} range={[1, 400]} onChange={(v) => update({ width: v / 100 })} title="Largura (só na horizontal)" />
        <PropRow label="Escala A" unit="%" value={pct(sh)} min={1} range={[1, 400]} onChange={(v) => update({ height: v / 100 })} title="Altura (só na vertical)" />
        <PropRow label="Rotação X" unit="°" value={p.rotationX ?? 0} min={-89} max={89} range={[-89, 89]} onChange={(v) => update({ rotationX: v })} title="Inclina para frente e para trás (com perspectiva)" />
        <PropRow label="Rotação Y" unit="°" value={p.rotationY ?? 0} min={-89} max={89} range={[-89, 89]} onChange={(v) => update({ rotationY: v })} title="Vira para os lados (com perspectiva)" />
        <PropRow label="Rotação Z" unit="°" value={p.rotation ?? 0} min={-360} max={360} range={[-180, 180]} onChange={(v) => update({ rotation: v })} title="Gira no plano da tela" />
        <PropRow label="Âncora X" unit="px" value={p.anchorX ?? 0} range={[-COMP_W / 2, COMP_W / 2]} onChange={(v) => update({ anchorX: v })} title="Ponto em volta do qual o clip gira e cresce (a partir do centro dele)" />
        <PropRow label="Âncora Y" unit="px" value={p.anchorY ?? 0} range={[-COMP_H / 2, COMP_H / 2]} onChange={(v) => update({ anchorY: v })} title="Ponto em volta do qual o clip gira e cresce (a partir do centro dele)" />
      </PropGroup>
    </div>
  )
}
