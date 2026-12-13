import { MEDIA_MIME } from './MediaLibrary'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { KineticVideoEditor } from './KineticVideoEditor'
import { ClipViewer } from './ClipViewer'
import { QrDialog } from './QrDialog'
import type { QrSettings } from './qr'
import type { KProject } from './kinetic'
import { EffectChips, type ToggleEffect } from './EffectChips'
import { DEFAULT_GEN, GeneratorPanel, genThumbStyle } from './GeneratorPanel'
import { ClipPropsPanel, fmtTime } from './ClipProps'
import { usePlaybackLayer } from './live'
import { CarouselPanel, type CarouselPick } from './CarouselPanel'
import { comboLabel, isTyping, keysOf, matches } from './shortcuts'
import { TRANSITIONS, onMessage, send, sendFiles, type Transition, type CarouselRun, type EffectDef, type BlendMode, type Clip, type Composition, type GeneratorSettings, type LiveSources, type Display } from './bridge'

/** Nomes curtos das transições (cabem no cabeçalho da layer). */
const TRANSITION_SHORT: Record<Transition, string> = {
  cut: 'Corte', crossfade: 'Crossfade', dip: 'Pelo preto', wipe: 'Cortina', push: 'Deslizar', zoom: 'Zoom', blur: 'Desfocar',
}

type Props = {
  carousels: CarouselRun[]
  displays: Display[]
  comp: Composition
  thumbs: Record<string, string>
  onLayerChange: (layer: number, patch: { opacity?: number; blend?: BlendMode; muted?: boolean; volume?: number; transition?: Transition; transitionSeconds?: number }) => void
  selected: number
  onSelect: (layer: number) => void
  live: LiveSources | null
  library: EffectDef[]
  onToggleEffect: ToggleEffect
  fonts: string[]
}

type Menu = { layer: number; column: number; x: number; y: number; filled: boolean; viewable?: boolean }

const CLIP_MIME = 'application/x-vj-clip'

/**
 * Posição do menu de botão direito: na metade de baixo da tela ele abre para cima, perto da borda direita
 * abre para a esquerda; a altura máxima é o espaço que sobra (e rola se precisar).
 */
function menuPos(x: number, y: number): React.CSSProperties {
  const up = y > window.innerHeight / 2
  const left = x > window.innerWidth - 280
  return {
    ...(up ? { bottom: window.innerHeight - y, maxHeight: y - 8 } : { top: y, maxHeight: window.innerHeight - y - 8 }),
    ...(left ? { right: window.innerWidth - x } : { left: x }),
  }
}

/** Menus de botão direito: se ainda assim não couber na tela, puxa para dentro. */
function fitMenu(el: HTMLDivElement | null) {
  if (!el) return
  requestAnimationFrame(() => {
    const r = el.getBoundingClientRect()
    if (r.bottom > window.innerHeight - 8) { el.style.top = `${Math.max(8, window.innerHeight - 8 - r.height)}px`; el.style.bottom = 'auto' }
    if (r.right > window.innerWidth - 8) { el.style.left = `${Math.max(8, window.innerWidth - 8 - r.width)}px`; el.style.right = 'auto' }
  })
}

// resolução e fps pedidos à câmera/placa de captura (se o aparelho não aceitar, abre no padrão dele)
const CAPTURE_SIZES: [string, string][] = [['', 'Resolução padrão'], ['1280x720', '1280×720 (HD)'], ['1920x1080', '1920×1080 (Full HD)'], ['2560x1440', '2560×1440'], ['3840x2160', '3840×2160 (4K)'], ['720x480', '720×480 (SD)']]
/** Câmera Virtual do OBS (mesma regra de CaptureOptions.IsObsVirtualCamera no C#). */
const isObsVirtualCamera = (device: string) => /\bobs\b/i.test(device) && /virtual|cam/i.test(device)
/** Celular (página /camera) ou câmera IP/app por endereço: a resolução vem de lá, não dá para pedir. */
const isNetCamera = (path?: string | null) => !!path && (/^celular:/i.test(path) || /^[a-z]+:\/\//i.test(path))
const CAPTURE_FPS: [number, string][] = [[0, 'FPS padrão'], [25, '25 fps'], [30, '30 fps'], [50, '50 fps'], [60, '60 fps']]

export const BLEND_LABELS: Record<string, string> = {
  normal: 'Normal', add: 'Somar (Add)', multiply: 'Multiplicar', screen: 'Clarear (Screen)',
  overlay: 'Sobrepor (Overlay)', difference: 'Diferença', lighten: 'Mais claro', darken: 'Mais escuro',
  subtract: 'Subtrair', exclusion: 'Exclusão', hardLight: 'Luz forte', softLight: 'Luz suave',
  colorDodge: 'Subexpor cor', colorBurn: 'Superexpor cor', linearLight: 'Luz linear', divide: 'Dividir',
  hue: 'Matiz', saturation: 'Saturação', color: 'Cor', luminosity: 'Luminosidade',
}

function ClipThumb({ clip, thumb }: { clip: Clip; thumb?: string }) {
  if (clip.kind === 'video')
    return thumb ? <img src={thumb} alt="" draggable={false} /> : <div className="thumb-placeholder" />
  if (clip.kind === 'presentation')
    return <>{thumb ? <img src={thumb} alt="" draggable={false} /> : <div className="thumb-placeholder" />}<span className="thumb-badge">SLIDES</span></>
  if (clip.kind === 'lyrics')
    return <div className="thumb-lyrics"><span>Aa</span><small>LETRAS</small></div>
  if (clip.kind === 'web') return <div className="thumb-live thumb-web"><span>🌐 PÁGINA</span></div>
  if (clip.kind === 'screen') return <div className="thumb-live thumb-screen"><span>🖥 ESPELHO</span></div>
  if (clip.kind === 'window') return <div className="thumb-live thumb-screen"><span>🪟 JANELA</span></div>
  if (clip.kind === 'camera' || clip.kind === 'spout' || clip.kind === 'ndi')
    return <div className="thumb-live"><span>{clip.kind === 'camera' ? ['AO VIVO', clip.captureSize, clip.captureFps ? `${clip.captureFps} fps` : null].filter(Boolean).join(' · ') : clip.kind === 'ndi' ? 'NDI AO VIVO' : 'SPOUT AO VIVO'}</span></div>
  return <div className={clip.kind === 'plasma' ? 'thumb-plasma' : 'thumb-testcard'} style={clip.kind === 'plasma' ? genThumbStyle(clip.gen) : undefined} />
}

export function ClipGrid({ comp, thumbs, onLayerChange, selected, onSelect, live, library, onToggleEffect, carousels, displays, fonts }: Props) {
  const [kinetic, setKinetic] = useState<{ layer: number; column: number; project: KProject | null } | null>(null)
  // "Editar animação": o projeto salvo ao lado do vídeo chega daqui
  useEffect(() => onMessage((m) => { if (m.type === 'kineticProject') setKinetic({ layer: m.layer, column: m.column, project: m.project as KProject }) }), [])
  const [carouselOpen, setCarouselOpen] = useState(false)
  // sequência do carrossel aberta no painel (null = a que roda) e se o clique no grid está marcando imagens nela
  const [seqView, setSeqView] = useState<string | null>(null)
  const [seqPick, setSeqPick] = useState<CarouselPick>(null)
  const deckId = comp.decks[comp.currentDeck]?.id
  // trocou de aba: o painel volta para a sequência que roda nela e para de marcar
  const [seqDeck, setSeqDeck] = useState(deckId)
  if (seqDeck !== deckId) { setSeqDeck(deckId); setSeqView(null); setSeqPick(null) }
  const deckCarousel = comp.decks[comp.currentDeck]?.carousel
  const viewId = seqView ?? deckCarousel?.sequence ?? ''
  const viewSeq = carouselOpen ? deckCarousel?.sequences?.find((q) => q.id === viewId) ?? null : null
  const picking = viewSeq && seqPick ? seqPick : null
  // marcas nas células: ★ fixa, número = posição na fila
  const seqMark = new Map<string, string>()
  viewSeq?.fixed.forEach((id) => seqMark.set(id, '★'))
  viewSeq?.items.forEach((id, i) => seqMark.set(id, String(i + 1)))
  const [menu, setMenu] = useState<Menu | null>(null)
  const [dropTarget, setDropTarget] = useState<string | null>(null)
  const [colMenu, setColMenu] = useState<{ column: number; x: number; y: number } | null>(null)
  const [layerMenu, setLayerMenu] = useState<{ layer: number; x: number; y: number } | null>(null)
  const [genEdit, setGenEdit] = useState<{ layer: number; column: number; gen: GeneratorSettings | null } | null>(null)
  const [propsEdit, setPropsEdit] = useState<{ layer: number; column: number } | null>(null)
  const [viewing, setViewing] = useState<{ layer: number; column: number } | null>(null)
  const [qrEdit, setQrEdit] = useState<{ layer: number; column: number; qr: QrSettings | null } | null>(null)
  // um painel de propriedades só: se sobrar alguma cópia antiga na tela (o React perdeu a referência), tira
  const propsRef = useRef<HTMLElement>(null)
  useLayoutEffect(() => {
    document.querySelectorAll('section.clip-props').forEach((el) => { if (el !== propsRef.current) el.remove() })
  })
  const [deckMenu, setDeckMenu] = useState<{ index: number; x: number; y: number } | null>(null)
  // área de transferência de clips (o motor guarda a cópia; aqui só o nome, para o menu "Colar")
  const [clipboard, setClipboard] = useState<{ name: string; kind: string } | null>(null)
  useEffect(() => {
    const off = onMessage((m) => { if (m.type === 'clipClipboard') setClipboard(m.name != null ? { name: m.name, kind: m.kind ?? '' } : null) })
    send({ type: 'clipClipboardGet' })
    return off
  }, [])
  // célula embaixo do mouse: Ctrl+C copia dela e Ctrl+V cola nela
  const hover = useRef<{ layer: number; column: number } | null>(null)
  const propsCell = useRef(propsEdit)
  useEffect(() => { propsCell.current = propsEdit }, [propsEdit])
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (isTyping(e) || document.querySelector('.modal-back')) return
      const copy = matches(e, 'clips.copiar'), paste = !copy && matches(e, 'clips.colar')
      if (!copy && !paste) return
      // texto selecionado na tela: o Ctrl+C continua copiando o texto
      if (copy && window.getSelection()?.toString()) return
      // copiar: a célula do mouse ou a do painel de propriedades aberto; colar: só onde o mouse está (para não trocar nada sem querer)
      const cell = copy ? hover.current ?? propsCell.current : hover.current
      if (!cell) return
      e.preventDefault()
      send({ type: copy ? 'clipCopy' : 'clipPaste', ...cell })
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])
  const [renaming, setRenaming] = useState<{ kind: 'deck' | 'layer' | 'column'; index: number } | null>(null)

  // ---- seleção de vários clips (Ctrl+clique liga/desliga, Shift+clique pega o retângulo) ----
  const [sel, setSel] = useState<Set<string>>(new Set())
  const [selAnchor, setSelAnchor] = useState<{ layer: number; column: number } | null>(null)
  const [selDeck, setSelDeck] = useState(deckId)
  if (selDeck !== deckId) { setSelDeck(deckId); setSel(new Set()) }
  // só valem as células que ainda têm clip (a grade pode ter mudado)
  const selCells = [...sel].map((k) => k.split(':').map(Number)).filter(([l, c]) => comp.layers[l]?.clips[c])
    .map(([layer, column]) => ({ layer, column }))
  const selRef = useRef(selCells)
  useEffect(() => { selRef.current = selCells })
  const [moveTo, setMoveTo] = useState<{ deck: string; layer: string; column: string }>({ deck: '', layer: '', column: '' })
  const clearSel = () => { setSel(new Set()); setSelAnchor(null) }
  const toggleSel = (layer: number, column: number) => {
    const k = `${layer}:${column}`
    setSel((s) => { const n = new Set(s); if (n.has(k)) n.delete(k); else n.add(k); return n })
    setSelAnchor({ layer, column })
  }
  const rangeSel = (layer: number, column: number, add: boolean) => {
    // âncora: o último Ctrl+clique (se ainda tiver clip nesta aba), senão a própria célula
    const a = selAnchor && comp.layers[selAnchor.layer]?.clips[selAnchor.column] ? selAnchor : { layer, column }
    const n = new Set(add ? sel : [])
    for (let l = Math.min(a.layer, layer); l <= Math.max(a.layer, layer); l++)
      for (let c = Math.min(a.column, column); c <= Math.max(a.column, column); c++)
        if (comp.layers[l]?.clips[c]) n.add(`${l}:${c}`)
    setSel(n)
  }
  const removeSel = () => { if (selCells.length) send({ type: 'clipsRemove', cells: selCells }); clearSel() }
  const moveSel = () => {
    if (!selCells.length) return
    const deck = moveTo.deck === '' ? undefined : Number(moveTo.deck)
    const layer = moveTo.layer === '' ? undefined : Number(moveTo.layer)
    const column = moveTo.column === '' ? undefined : Number(moveTo.column)
    if (deck === undefined && layer === undefined && column === undefined) return
    send({ type: 'clipsMove', cells: selCells, deck, layer, column })
    clearSel()
  }
  // Delete apaga os selecionados; Esc limpa a seleção
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (isTyping(e) || document.querySelector('.modal-back') || selRef.current.length === 0) return
      if (e.key === 'Escape') { setSel(new Set()); setSelAnchor(null) }
      else if (e.key === 'Delete') { e.preventDefault(); send({ type: 'clipsRemove', cells: selRef.current }); setSel(new Set()); setSelAnchor(null) }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])

  const finishRename = (value: string) => {
    const name = value.trim()
    if (renaming?.kind === 'column') { send({ type: 'columnRename', column: renaming.index, name }); setRenaming(null); return }
    if (renaming && name) {
      if (renaming.kind === 'deck') send({ type: 'deckRename', index: renaming.index, name })
      else send({ type: 'layerParams', layer: renaming.index, name })
    }
    setRenaming(null)
  }
  const renameKeys = (e: React.KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Enter') finishRename(e.currentTarget.value)
    if (e.key === 'Escape') setRenaming(null)
  }

  // layer de cima aparece primeiro, como no Resolume
  const order = comp.layers.map((_, i) => i).reverse()
  const columns = Array.from({ length: comp.columns }, (_, i) => i)

  const onDrop = (e: React.DragEvent, layer: number, column: number) => {
    e.preventDefault()
    setDropTarget(null)
    const media = e.dataTransfer.getData(MEDIA_MIME)
    if (media) { send({ type: 'libraryPlace', layer, column, paths: JSON.parse(media) }); return }
    const internal = e.dataTransfer.getData(CLIP_MIME)
    if (internal) {
      const [fromLayer, fromColumn] = internal.split(':').map(Number)
      // arrastou um dos selecionados (com mais de um): o grupo inteiro anda junto, mantendo o desenho
      if (!e.ctrlKey && selCells.length > 1 && sel.has(internal)) {
        if (fromLayer !== layer || fromColumn !== column) send({ type: 'clipsMove', cells: selCells, dLayer: layer - fromLayer, dColumn: column - fromColumn })
        clearSel()
        return
      }
      // Ctrl+arrastar: duplica (o original fica onde estava); arrastar sem Ctrl: troca de lugar
      send({ type: e.ctrlKey ? 'clipDuplicate' : 'moveClip', fromLayer, fromColumn, layer, column })
    } else if (e.dataTransfer.files.length > 0) {
      sendFiles({ type: 'dropFiles', layer, column }, e.dataTransfer.files)
    }
  }

  return (
    <div className="grid-wrap" onClick={() => { setMenu(null); setColMenu(null); setDeckMenu(null); setLayerMenu(null) }}>
      {/* ---------- abas de clips ---------- */}
      <div className="deck-tabs">
        {comp.decks.map((d, i) => (
          renaming?.kind === 'deck' && renaming.index === i ? (
            <input key={d.id} className="rename" autoFocus defaultValue={d.name}
              onBlur={(e) => finishRename(e.target.value)} onKeyDown={renameKeys} />
          ) : (
            <button key={d.id} className={`deck-tab ${i === comp.currentDeck ? 'active' : ''} ${dropTarget === 'deck:' + i ? 'drop' : ''}`}
              title="Clique para abrir · duplo clique para renomear · botão direito para mais opções"
              onClick={() => i !== comp.currentDeck && send({ type: 'deckSelect', index: i })}
              onDoubleClick={() => setRenaming({ kind: 'deck', index: i })}
              onContextMenu={(e) => { e.preventDefault(); e.stopPropagation(); setDeckMenu({ index: i, x: e.clientX, y: e.clientY }) }}
              onDragOver={(e) => { if (i !== comp.currentDeck && e.dataTransfer.types.includes(CLIP_MIME)) { e.preventDefault(); e.dataTransfer.dropEffect = 'move'; setDropTarget('deck:' + i) } }}
              onDragLeave={() => setDropTarget((t) => (t === 'deck:' + i ? null : t))}
              onDrop={(e) => {
                // clip (ou os selecionados) solto numa aba: vai para ela, no mesmo lugar (se ocupado, na próxima coluna livre)
                const internal = e.dataTransfer.getData(CLIP_MIME)
                setDropTarget(null)
                if (!internal || i === comp.currentDeck) return
                e.preventDefault()
                const [layer, column] = internal.split(':').map(Number)
                send({ type: 'clipsMove', cells: sel.has(internal) && selCells.length > 0 ? selCells : [{ layer, column }], deck: i })
                clearSel()
              }}>
              {d.name}
              {i !== comp.currentDeck && comp.layers.some((l) => l.playingDeck === d.id) && <span className="deck-live" title="Há clips desta aba tocando">●</span>}
              {carousels.some((r) => r.deckId === d.id) && <span className="deck-carousel" title="Carrossel rodando nesta aba">⟳</span>}
            </button>
          )
        ))}
        <button className="small" title="Nova aba de clips" onClick={() => send({ type: 'deckAdd' })}>+ Aba</button>
        <button className={`small carousel-btn ${carouselOpen ? 'active' : ''}`} title="Passa de coluna em coluna sozinho, no tempo escolhido"
          onClick={(e) => { e.stopPropagation(); setCarouselOpen(!carouselOpen); setSeqPick(null) }}>
          ⟳ Carrossel{carousels.some((r) => r.deckId === comp.decks[comp.currentDeck]?.id) ? ' ●' : ''}
        </button>
      </div>
      {carouselOpen && <CarouselPanel comp={comp} running={carousels} view={viewId} onView={setSeqView} pick={seqPick} onPick={setSeqPick} />}
      {selCells.length > 0 && (() => {
        const deckIdx = moveTo.deck === '' ? comp.currentDeck : Number(moveTo.deck)
        const cols = deckIdx === comp.currentDeck ? comp.columns : comp.decks[deckIdx]?.columns ?? comp.columns
        return (
          <div className="sel-bar" onClick={(e) => e.stopPropagation()}>
            <strong>{selCells.length} {selCells.length === 1 ? 'clip selecionado' : 'clips selecionados'}</strong>
            <button className="small danger" title="Remove os clips selecionados (tecla Delete). Ctrl+Z volta" onClick={removeSel}>🗑 Excluir</button>
            <span className="sel-move">Mover para:
              <select value={moveTo.deck} title="Aba de destino" onChange={(e) => setMoveTo({ ...moveTo, deck: e.target.value })}>
                <option value="">esta aba</option>
                {comp.decks.map((d, i) => i !== comp.currentDeck && <option key={d.id} value={i}>aba {d.name}</option>)}
              </select>
              <select value={moveTo.layer} title="Layer de destino" onChange={(e) => setMoveTo({ ...moveTo, layer: e.target.value })}>
                <option value="">mesma layer</option>
                {order.map((li) => <option key={li} value={li}>{comp.layers[li].name}</option>)}
              </select>
              <select value={moveTo.column} title="Coluna de destino" onChange={(e) => setMoveTo({ ...moveTo, column: e.target.value })}>
                <option value="">mesma coluna</option>
                {Array.from({ length: cols + 1 }, (_, c) => <option key={c} value={c}>coluna {c + 1}{c === cols ? ' (nova)' : ''}</option>)}
              </select>
              <button className="small" disabled={moveTo.deck === '' && moveTo.layer === '' && moveTo.column === ''}
                title="Se o lugar já tiver outro clip, ele não é apagado: o clip vai para a próxima coluna livre à direita" onClick={moveSel}>Mover</button>
            </span>
            <button className="small" title="Limpar a seleção (Esc)" onClick={clearSel}>✕</button>
            <span className="meta">Ctrl+clique marca/desmarca · Shift+clique pega um bloco · arraste um selecionado para mover o grupo ou solte numa aba</span>
          </div>
        )
      })()}

    <div className={`grid ${picking ? 'seq-picking' : ''}`} onMouseLeave={() => { hover.current = null }}>
      <div className="grid-row grid-head">
        <div className="layer-head">
          <button className="small" onClick={() => send({ type: 'clearAll' })}>Limpar tudo</button>
        </div>
        {columns.map((c) => (
          renaming?.kind === 'column' && renaming.index === c ? (
            <input key={c} className="rename column-rename" autoFocus defaultValue={comp.columnNames?.[c] ?? ''} placeholder={`Coluna ${c + 1}`}
              onBlur={(e) => finishRename(e.target.value || ' ')} onKeyDown={renameKeys} />
          ) : (
            <button key={c} className="column-head" title={`Disparar a coluna inteira · botão direito: renomear, inserir ou remover`} data-address={`/composition/columns/${c + 1}/connect`}
              onClick={() => send({ type: 'triggerColumn', column: c })}
              onContextMenu={(e) => { e.preventDefault(); e.stopPropagation(); setColMenu({ column: c, x: e.clientX, y: e.clientY }) }}>
              <span className="col-num">{c + 1}</span>
              {comp.columnNames?.[c] && <span className="col-name">{comp.columnNames[c]}</span>}
            </button>
          )
        ))}
        <button className="column-head column-add" title="Adicionar coluna" onClick={() => send({ type: 'columnAdd' })}>+</button>
      </div>

      {order.map((li) => {
        const layer = comp.layers[li]
        return (
          <div key={li} className="grid-row">
            <div className={`layer-head ${layer.playing ? 'live' : ''} ${selected === li ? 'selected' : ''}`}
              title="Clique para editar os efeitos desta layer · botão direito: inserir, duplicar, mover ou remover"
              onClick={() => onSelect(li)}
              onContextMenu={(e) => { e.preventDefault(); e.stopPropagation(); setLayerMenu({ layer: li, x: e.clientX, y: e.clientY }) }}>
              <div className="layer-title">
                {renaming?.kind === 'layer' && renaming.index === li
                  ? <input className="rename" autoFocus defaultValue={layer.name} onClick={(e) => e.stopPropagation()}
                      onBlur={(e) => finishRename(e.target.value)} onKeyDown={renameKeys} />
                  : <span title="Duplo clique para renomear" onDoubleClick={(e) => { e.stopPropagation(); setRenaming({ kind: 'layer', index: li }) }}>{layer.name}{layer.hasAudio && layer.playing && <span title="Este clip tem áudio"> 🔊</span>}{layer.sendToStage && <em className="ret-badge" title="Aparece na tela de retorno quando tocar">RET</em>}</span>}
                <button className="small" title="Parar a layer" data-address={`/composition/layers/${li + 1}/clear`} onClick={() => send({ type: 'clearLayer', layer: li })}>✕</button>
              </div>
              {/* opacidade (imagem) e volume (som) da layer: cada um com ícone, cor e valor próprios */}
              <div className="layer-fader opacity" onClick={(e) => e.stopPropagation()} title="Opacidade da layer (imagem)">
                <span className="fader-tag v" title="Opacidade (imagem)"><span>◐</span></span>
                <input type="range" min={0} max={1} step={0.01} value={layer.opacity}
                  data-address={`/composition/layers/${li + 1}/video/opacity`}
                  onChange={(e) => onLayerChange(li, { opacity: Number(e.target.value) })} />
                <span className="fader-val">{Math.round(layer.opacity * 100)}%</span>
              </div>
              <div className={`layer-fader volume ${layer.muted ? 'muted' : ''}`} onClick={(e) => e.stopPropagation()} title="Volume da layer (som): vale para o que já está tocando e para o próximo vídeo chamado nela">
                <button className={`fader-tag a ${layer.muted ? 'off' : ''}`} title={layer.muted ? 'Som MUDO: clique para ligar' : 'Volume (som) · clique para deixar mudo (o volume fica guardado)'}
                  onClick={() => onLayerChange(li, { muted: !layer.muted })}><span>{layer.muted ? '🔇' : '🔊'}</span></button>
                <input type="range" min={0} max={1.5} step={0.01} value={layer.volume ?? 1}
                  data-address={`/composition/layers/${li + 1}/audio/volume`}
                  onChange={(e) => onLayerChange(li, { volume: Number(e.target.value), muted: false })} />
                <span className="fader-val">{layer.muted ? 'mudo' : `${Math.round((layer.volume ?? 1) * 100)}%`}</span>
              </div>
              <div className={`layer-fader transition ${layer.transition === 'cut' ? 'cut' : ''}`} onClick={(e) => e.stopPropagation()} title="Transição ao trocar o clip desta layer (tipo e tempo)">
                <span className="fader-tag t"><span>⇄</span></span>
                <select value={layer.transition} onChange={(e) => onLayerChange(li, { transition: e.target.value as Transition })}>
                  {TRANSITIONS.map((t) => <option key={t} value={t}>{TRANSITION_SHORT[t]}</option>)}
                </select>
                <input type="range" min={0.1} max={5} step={0.1} value={layer.transitionSeconds} disabled={layer.transition === 'cut'}
                  data-address={`/composition/layers/${li + 1}/transition/duration`}
                  onChange={(e) => onLayerChange(li, { transitionSeconds: Number(e.target.value) })} />
                <span className="fader-val">{layer.transition === 'cut' ? '—' : `${layer.transitionSeconds.toFixed(1).replace('.', ',')}s`}</span>
              </div>
              <EffectChips chain={layer.effects} target={li} library={library} onToggle={onToggleEffect} />
              <LayerTransport layer={li} />
            </div>

            {columns.map((c) => {
              const clip = layer.clips[c]
              const key = `${li}:${c}`
              const active = layer.active === c
              const mark = clip?.id ? seqMark.get(clip.id) : undefined
              return (
                <div key={c} data-address={clip ? `/composition/layers/${li + 1}/clips/${c + 1}/connect` : undefined}
                  className={`cell ${clip ? 'filled' : 'empty'} ${active ? 'active' : ''} ${dropTarget === key ? 'drop' : ''} ${propsEdit?.layer === li && propsEdit?.column === c ? 'editing' : ''} ${mark ? 'seq-in' : ''} ${clip && sel.has(key) ? 'selected' : ''}`}
                  draggable={!!clip}
                  onMouseEnter={() => { hover.current = { layer: li, column: c } }}
                  onDragStart={(e) => { e.dataTransfer.setData(CLIP_MIME, key); e.dataTransfer.effectAllowed = 'copyMove' }}
                  onDragOver={(e) => {
                    e.preventDefault()
                    // cursor com "+" quando o Ctrl está apertado (vai duplicar)
                    if (e.dataTransfer.types.includes(CLIP_MIME)) e.dataTransfer.dropEffect = e.ctrlKey ? 'copy' : 'move'
                    setDropTarget(key)
                  }}
                  onDragLeave={() => setDropTarget((t) => (t === key ? null : t))}
                  onDrop={(e) => onDrop(e, li, c)}
                  onClick={(e) => {
                    e.stopPropagation()
                    // marcando imagens para a sequência do carrossel: o clique põe/tira, não toca
                    if (picking && viewSeq && deckId) { if (clip) send({ type: 'carouselPick', deckId, sequence: viewSeq.id, layer: li, column: c, role: picking }); return }
                    // Ctrl+clique / Shift+clique: seleciona (não toca)
                    if (e.shiftKey && clip) { rangeSel(li, c, e.ctrlKey); return }
                    if (e.ctrlKey || e.metaKey) { if (clip) toggleSel(li, c); return }
                    if (clip) send({ type: 'trigger', layer: li, column: c })
                    else { send({ type: 'listLiveSources' }); setMenu({ layer: li, column: c, x: e.clientX, y: e.clientY, filled: false }) }
                  }}
                  onContextMenu={(e) => {
                    e.preventDefault()
                    e.stopPropagation()
                    send({ type: 'listLiveSources' })
                    setMenu({ layer: li, column: c, x: e.clientX, y: e.clientY, filled: !!clip, viewable: !!clip?.path && (clip.kind === 'video' || clip.kind === 'presentation') })
                  }}>
                  {clip ? (
                    <>
                      <ClipThumb clip={clip} thumb={clip.path ? thumbs[clip.path] : undefined} />
                      <span className={`clip-name ${propsEdit?.layer === li && propsEdit?.column === c ? 'editing' : ''}`} title="Clique no nome para ver e mudar as propriedades (sem tocar o clip)"
                        onClick={(e) => { e.stopPropagation(); setMenu(null); setPropsEdit(propsEdit?.layer === li && propsEdit?.column === c ? null : { layer: li, column: c }) }}>{clip.name}</span>
                      {active && <ClipProgress layer={li} />}
                      {mark && <span className={`seq-badge ${mark === '★' ? 'fixed' : ''}`} title={mark === '★' ? 'Fixa na sequência' : `Posição ${mark} na sequência`}>{mark}</span>}
                    </>
                  ) : (
                    <span className="plus">+</span>
                  )}
                </div>
              )
            })}
          </div>
        )
      })}

      <div className="grid-row layer-add-row">
        <button className="small" title="Nova layer no topo (fica por cima das outras)" onClick={() => send({ type: 'layerAdd' })}>+ Layer</button>
        <span className="meta">{comp.layers.length} layers · botão direito no nome de uma layer para inserir, duplicar, mover ou remover</span>
      </div>

      {menu && (
        <div className="menu" ref={fitMenu} style={menuPos(menu.x, menu.y)} onClick={(e) => e.stopPropagation()}>
          {(() => {
            const cell = { layer: menu.layer, column: menu.column }
            const pick = (fn: () => void) => () => { fn(); setMenu(null) }
            const current = comp.layers[menu.layer]?.clips[menu.column] ?? null
            return (
              <>
                {menu.filled && <button className="danger" onClick={pick(() => send({ type: 'removeClip', ...cell }))}>Remover este clip</button>}
                {menu.filled && <button onClick={pick(() => toggleSel(cell.layer, cell.column))} title="Marque vários clips para excluir ou mover todos de uma vez (atalho: Ctrl+clique; Shift+clique pega um bloco)">{sel.has(`${cell.layer}:${cell.column}`) ? '☐ Tirar da seleção' : '☑ Selecionar (para mover ou excluir vários)'}</button>}
                {menu.filled && <button onClick={pick(() => send({ type: 'clipCopy', ...cell }))} title="Copia o clip com tudo: cores, propriedades e efeitos. Depois cole em outra célula (de qualquer layer, coluna ou aba)">📋 Copiar <kbd>{keysOf('clips.copiar').map(comboLabel).join(' · ')}</kbd></button>}
                {clipboard && <button onClick={pick(() => send({ type: 'clipPaste', ...cell }))} title={menu.filled ? 'Troca este clip pela cópia (Ctrl+Z volta o que estava aqui)' : 'Põe aqui uma cópia do clip copiado, com as mesmas cores, propriedades e efeitos'}>📌 Colar “{clipboard.name}”{menu.filled ? ' aqui (substitui)' : ''} <kbd>{keysOf('clips.colar').map(comboLabel).join(' · ')}</kbd></button>}
                {menu.filled && <button onClick={pick(() => send({ type: 'clipDuplicate', ...cell }))} title="Cria uma cópia na próxima célula vazia à direita, nesta layer. Dica: segure Ctrl e arraste um clip para duplicar onde quiser">⧉ Duplicar ao lado</button>}
                {menu.viewable && <button onClick={pick(() => setViewing(cell))} title="Mostra o conteúdo só aqui no seu monitor, sem mandar para os telões">👁 Ver (só aqui, sem ir para o telão)</button>}
                {current?.qr && <button onClick={pick(() => setQrEdit({ ...cell, qr: current.qr ?? null }))} title="Muda o conteúdo, as cores ou a legenda; o tamanho e a posição no telão continuam">✏️ Editar QR code…</button>}
                {menu.filled && <button onClick={pick(() => setPropsEdit(cell))}>Propriedades do clip… (velocidade, tamanho, efeitos)</button>}
                {current?.kind === 'plasma' && <button onClick={pick(() => setGenEdit({ ...cell, gen: current.gen ?? null }))}>Ajustar fundo animado…</button>}
                {menu.filled && <div className="menu-label">Trocar por</div>}
                <button onClick={pick(() => send({ type: 'browseClip', ...cell }))}>Vídeo ou imagem…</button>
                <button onClick={pick(() => send({ type: 'presentationBrowse', ...cell }))}>Apresentação (PowerPoint ou PDF)…</button>
                <button onClick={pick(() => { send({ type: 'setGenerator', kind: 'plasma', ...cell, gen: DEFAULT_GEN }); setGenEdit({ ...cell, gen: DEFAULT_GEN }) })}>Fundo animado (ajustável)…</button>
                <button onClick={pick(() => send({ type: 'setGenerator', kind: 'testCard', ...cell }))}>Gerador: Test card</button>
                <button onClick={pick(() => send({ type: 'setGenerator', kind: 'lyrics', ...cell }))}>Letras (aba Letras)</button>
                <button onClick={pick(() => setKinetic({ ...cell, project: null }))} title="Frases animadas no estilo clipe de letra (tipografia cinética), geradas como vídeo">✨ Animação de letra (tipografia cinética)…</button>
                {current?.path && /[\\/]animacoes[\\/]/i.test(current.path) && (
                  <button onClick={pick(() => send({ type: 'kineticOpen', ...cell }))}>✏️ Editar esta animação de letra…</button>
                )}
                <button onClick={pick(() => setQrEdit({ ...cell, qr: null }))} title="Pix para a oferta, link do site ou formulário, Wi-Fi dos visitantes, WhatsApp ou texto">▦ QR code (Pix, link, Wi-Fi…)…</button>
                <button onClick={pick(() => {
                  const url = window.prompt('Endereço da página (ex.: youtube.com/..., placar, site da igreja):', current?.kind === 'web' ? current.path ?? '' : 'https://')
                  if (url && url.trim() && url.trim() !== 'https://') send({ type: 'setWeb', ...cell, url: url.trim() })
                })}>Página da internet (link)…</button>
                {current?.kind === 'web' && (
                  <button onClick={pick(() => send({ type: 'webShow', ...cell }))} title="Abre a página numa janela para fazer login, rolar ou clicar; o telão continua mostrando">Mostrar a página para mexer (login, rolar, clicar)</button>
                )}
                <div className="menu-label">Espelhar uma tela do computador</div>
                {displays.map((d) => (
                  <button key={'d' + d.index} onClick={pick(() => send({ type: 'setScreen', ...cell, display: d.index }))}>
                    Tela {d.index + 1} · {d.width}×{d.height}{d.primary ? ' (principal)' : ''}
                  </button>
                ))}
                <div className="menu-label">Capturar uma janela (Meet, navegador, programa)</div>
                {!live && <div className="menu-empty">procurando…</div>}
                {live && !live.windows?.length && <div className="menu-empty">nenhuma janela aberta</div>}
                {!!live?.windows?.length && (
                  <div className="menu-windows">
                    {live.windows.map((w) => (
                      <button key={'w' + w.id} title={`${w.title} (${w.app}). A janela pode ficar atrás de outras, mas não minimizada.`}
                        onClick={pick(() => send({ type: 'setWindow', ...cell, id: w.id, title: w.title }))}>
                        🪟 {w.title} <span className="meta">{w.app}</span>
                      </button>
                    ))}
                  </div>
                )}
                {(current?.kind === 'screen' || current?.kind === 'window') && (
                  <button onClick={pick(() => setPropsEdit(cell))} title="Tira as abas do navegador, a barra de tarefas ou o que sobrar em volta">✂ Recortar a imagem… (nas propriedades do clip)</button>
                )}
                {current?.kind === 'camera' && (
                  <>
                    <div className="menu-label">Captura: {current.name}</div>
                    {isNetCamera(current.path) ? (
                      <div className="menu-empty">Resolução e fps vêm do celular ou da câmera da rede</div>
                    ) : isObsVirtualCamera(current.path ?? current.name) ? (
                      // a câmera virtual abre sempre em NV12 na resolução do próprio OBS (outra resolução deixava a imagem verde)
                      <div className="menu-empty">Resolução e fps vêm do OBS (Configurações → Vídeo)</div>
                    ) : (
                    <div className="menu-inline">
                      <select value={current.captureSize ?? ''} onChange={(e) => send({ type: 'setCapture', ...cell, size: e.target.value || null, fps: current.captureFps ?? null })}>
                        {CAPTURE_SIZES.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
                      </select>
                      <select value={current.captureFps ?? 0} onChange={(e) => send({ type: 'setCapture', ...cell, size: current.captureSize ?? null, fps: Number(e.target.value) || null })}>
                        {CAPTURE_FPS.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
                      </select>
                    </div>
                    )}
                  </>
                )}
                <div className="menu-label">Câmeras e placas de captura</div>
                {!live && <div className="menu-empty">procurando…</div>}
                {live?.cameras.map((name) => (
                  <button key={'c' + name} onClick={pick(() => send({ type: 'setLiveClip', kind: 'camera', name, ...cell }))}>{name}</button>
                ))}
                {live && live.cameras.length === 0 && <div className="menu-empty">nenhuma câmera ou placa de captura conectada</div>}
                <div className="menu-label">Celulares conectados (pela rede)</div>
                {live?.phones?.map((name) => (
                  <button key={'p' + name} onClick={pick(() => send({ type: 'setLiveClip', kind: 'phone', name, ...cell }))}>📱 {name}</button>
                ))}
                {live && !live.phones?.length && <div className="menu-empty">nenhum: veja Conexões → Câmera do celular</div>}
                <button onClick={pick(() => {
                  const url = window.prompt('Endereço da câmera IP ou do app (RTSP, SRT, RTMP ou HTTP).\nEx.: rtsp://192.168.0.20:8554/live · http://192.168.0.20:4747/video', current?.kind === 'camera' && isNetCamera(current.path) && !current.path?.startsWith('celular:') ? current.path ?? '' : 'rtsp://')
                  if (url && url.trim() && url.trim() !== 'rtsp://') send({ type: 'setNetCamera', ...cell, url: url.trim() })
                })}>Câmera da rede por endereço (RTSP, SRT, HTTP)…</button>
                <div className="menu-label">NDI (pela rede)</div>
                {live && live.ndiAvailable === false && <div className="menu-empty">instale o NDI Tools (ndi.video/tools) e reabra o VJesus</div>}
                {live?.ndiAvailable && !live.ndi?.length && <div className="menu-empty">procurando fontes NDI na rede…</div>}
                {live?.ndi?.map((name) => (
                  <button key={'n' + name} onClick={pick(() => send({ type: 'setLiveClip', kind: 'ndi', name, ...cell }))}>{name}</button>
                ))}
                <div className="menu-label">Spout (outros programas neste PC)</div>
                {live?.spout.map((name) => (
                  <button key={'s' + name} onClick={pick(() => send({ type: 'setLiveClip', kind: 'spout', name, ...cell }))}>{name}</button>
                ))}
                {live && live.spout.length === 0 && <div className="menu-empty">nenhum programa enviando por Spout</div>}
              </>
            )
          })()}
        </div>
      )}
    </div>

      {propsEdit && comp.layers[propsEdit.layer]?.clips[propsEdit.column] && (
        <ClipPropsLive key={propsEdit.layer + ':' + propsEdit.column} clip={comp.layers[propsEdit.layer].clips[propsEdit.column]!}
          layer={propsEdit.layer} column={propsEdit.column} playing={comp.layers[propsEdit.layer].active === propsEdit.column}
          library={library} onClose={() => setPropsEdit(null)}
          muted={!!comp.layers[propsEdit.layer].muted} onMute={(m) => onLayerChange(propsEdit.layer, { muted: m })} comp={comp} sectionRef={propsRef} />
      )}

      {qrEdit && <QrDialog key={qrEdit.layer + ':' + qrEdit.column} layer={qrEdit.layer} column={qrEdit.column} initial={qrEdit.qr} onClose={() => setQrEdit(null)} />}
      {viewing && <ClipViewer layer={viewing.layer} column={viewing.column} onClose={() => setViewing(null)} />}
      {kinetic && (
        <KineticVideoEditor key={kinetic.layer + ':' + kinetic.column} layer={kinetic.layer} column={kinetic.column} initial={kinetic.project} fonts={fonts} onClose={() => setKinetic(null)} />
      )}
      {genEdit && (
        <GeneratorPanel key={genEdit.layer + ':' + genEdit.column} layer={genEdit.layer} column={genEdit.column} initial={genEdit.gen}
          playing={comp.layers[genEdit.layer]?.active === genEdit.column} onClose={() => setGenEdit(null)} />
      )}

      {layerMenu && (() => {
        const l = layerMenu.layer
        const close = () => setLayerMenu(null)
        return (
          <div className="menu" ref={fitMenu} style={menuPos(layerMenu.x, layerMenu.y)} onClick={(e) => e.stopPropagation()}>
            <div className="menu-label">{comp.layers[l]?.name}</div>
            <button onClick={() => { setRenaming({ kind: 'layer', index: l }); close() }}>Renomear</button>
            <button onClick={() => { send({ type: 'layerAdd', layer: l }); close() }}>Inserir layer acima</button>
            <button onClick={() => { send({ type: 'layerAdd', layer: l - 1 }); close() }}>Inserir layer abaixo</button>
            <button onClick={() => { send({ type: 'layerDuplicate', layer: l }); close() }}>Duplicar (com os clips e efeitos)</button>
            <button disabled={l >= comp.layers.length - 1} onClick={() => { send({ type: 'layerMove', layer: l, direction: 1 }); close() }}>Mover para cima</button>
            <button disabled={l <= 0} onClick={() => { send({ type: 'layerMove', layer: l, direction: -1 }); close() }}>Mover para baixo</button>
            <button className="danger" disabled={comp.layers.length <= 1} onClick={() => {
              const has = comp.layers[l].clips.some(Boolean) || comp.layers[l].playing
              if (!has || window.confirm(`Remover a layer "${comp.layers[l].name}" e os clips dela (em todas as abas)?`)) send({ type: 'layerRemove', layer: l })
              close()
            }}>Remover layer</button>
          </div>
        )
      })()}

      {colMenu && (
        <div className="menu" ref={fitMenu} style={menuPos(colMenu.x, colMenu.y)} onClick={(e) => e.stopPropagation()}>
          <div className="menu-label">Coluna {colMenu.column + 1}{comp.columnNames?.[colMenu.column] ? ` · ${comp.columnNames[colMenu.column]}` : ''}</div>
          <button onClick={() => { setRenaming({ kind: 'column', index: colMenu.column }); setColMenu(null) }}>Renomear coluna</button>
          <button onClick={() => { send({ type: 'columnAdd', after: colMenu.column - 1 }); setColMenu(null) }}>Inserir coluna antes</button>
          <button onClick={() => { send({ type: 'columnAdd', after: colMenu.column }); setColMenu(null) }}>Inserir coluna depois</button>
          <button className="danger" disabled={comp.columns <= 1} onClick={() => {
            const filled = comp.layers.some((l) => l.clips[colMenu.column])
            if (!filled || window.confirm(`Remover a coluna ${colMenu.column + 1} e os clips dela?`)) send({ type: 'columnRemove', column: colMenu.column })
            setColMenu(null)
          }}>Remover coluna</button>
        </div>
      )}

      {deckMenu && (
        <div className="menu" ref={fitMenu} style={menuPos(deckMenu.x, deckMenu.y)} onClick={(e) => e.stopPropagation()}>
          <div className="menu-label">{comp.decks[deckMenu.index]?.name}</div>
          <button onClick={() => { setRenaming({ kind: 'deck', index: deckMenu.index }); setDeckMenu(null) }}>Renomear</button>
          <button disabled={deckMenu.index === 0} onClick={() => { send({ type: 'deckMove', index: deckMenu.index, direction: -1 }); setDeckMenu(null) }}>Mover para a esquerda</button>
          <button disabled={deckMenu.index === comp.decks.length - 1} onClick={() => { send({ type: 'deckMove', index: deckMenu.index, direction: 1 }); setDeckMenu(null) }}>Mover para a direita</button>
          <button className="danger" disabled={comp.decks.length <= 1} onClick={() => {
            if (window.confirm(`Apagar a aba "${comp.decks[deckMenu.index].name}" e os clips dela?`)) send({ type: 'deckRemove', index: deckMenu.index })
            setDeckMenu(null)
          }}>Apagar aba</button>
        </div>
      )}
    </div>
  )
}

// ---------------- posição dos vídeos (10 vezes por segundo) ----------------
// Cada pedacinho abaixo assina só a sua layer: a grade inteira (com as miniaturas) não se redesenha a cada 100 ms.

/** Tocar/pausar, parar, voltar ao início e o tempo, no cabeçalho da layer (só com vídeo tocando). */
function LayerTransport({ layer }: { layer: number }) {
  const pb = usePlaybackLayer(layer)
  if (!pb || pb.duration <= 0) return null
  return (
    <div className="layer-transport" onClick={(e) => e.stopPropagation()}>
      <button className="small" title={pb.playing ? 'Pausar' : 'Tocar'} onClick={() => send({ type: 'transport', layer, action: 'toggle' })}>{pb.playing ? '⏸' : '▶'}</button>
      <button className="small" title="Parar e voltar para a entrada" onClick={() => send({ type: 'transport', layer, action: 'stop' })}>⏹</button>
      <button className="small" title="Do início (entrada)" onClick={() => send({ type: 'transport', layer, action: 'restart' })}>⏮</button>
      <span className="layer-time">{fmtTime(pb.position)}</span>
    </div>
  )
}

/** Barra de progresso da célula que está tocando: clique para ir a outro ponto; a faixa clara é o trecho entre a entrada e a saída. */
function ClipProgress({ layer }: { layer: number }) {
  const pb = usePlaybackLayer(layer)
  if (!pb || pb.duration <= 0) return null
  return (
    <div className="progress seekable" title="Clique para ir a este ponto do vídeo"
      onClick={(e) => {
        e.stopPropagation()
        const r = e.currentTarget.getBoundingClientRect()
        send({ type: 'seek', layer, position: ((e.clientX - r.left) / r.width) * pb.duration })
      }}>
      {(pb.inPoint ?? 0) > 0 || (pb.outPoint ?? pb.duration) < pb.duration - 0.05 ? (
        <span className="progress-range" style={{ left: `${((pb.inPoint ?? 0) / pb.duration) * 100}%`, width: `${(((pb.outPoint ?? pb.duration) - (pb.inPoint ?? 0)) / pb.duration) * 100}%` }} />
      ) : null}
      <div style={{ width: `${(pb.position / pb.duration) * 100}%` }} />
    </div>
  )
}

/** Painel de propriedades do clip com a posição do vídeo ao vivo (só quando o clip aberto é o que está tocando). */
function ClipPropsLive(props: Omit<Parameters<typeof ClipPropsPanel>[0], 'pb'>) {
  const pb = usePlaybackLayer(props.layer)
  return <ClipPropsPanel {...props} pb={props.playing ? pb : null} />
}
