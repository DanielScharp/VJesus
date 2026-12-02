import { HolyricsPanel } from './HolyricsPanel'
import { MediaLibrary } from './MediaLibrary'
import { Splitter } from './Splitter'
import { PreflightDialog } from './PreflightDialog'
import { PanicButton } from './PanicButton'
import { useEffect, useState, useRef } from 'react'
import {
  inApp, onMessage, send,
  type Composition, type Display, type EffectDef, type EffectInstance, type Layer, type MappingSetup, type ControlInfo, type StreamingInfo, type LiveSources, type Song, type LyricStyle, type LyricsState, type LyricScene, type StageState, type StageConfig, type AttackPreset, type OverlayState, type ServiceState, type UpdateState, type CarouselRun, type PresentationState,
} from './bridge'
import { ClipGrid } from './ClipGrid'
import { EffectsPanel } from './EffectsPanel'
import { ActiveEffectsBar, EffectChips } from './EffectChips'
import { LayerSettings, TempoBar } from './Tempo'
import { LyricsPage } from './LyricsPage'
import { ProjectMenu } from './ProjectMenu'
import { ShortcutsDialog } from './ShortcutsDialog'
import { isTyping, matches, setCustom } from './shortcuts'
import { injectFontFaces } from './fontFaces'
import { BiblePage } from './BiblePage'
import { CultoPage } from './CultoPage'
import { UpdateBadge } from './UpdateBadge'
import { PresentationBar } from './PresentationBar'
import { StagePage } from './StagePage'
import { MonitorsBar } from './MonitorsBar'
import { AttacksBar } from './AttacksBar'
import { MappingEditor } from './MappingEditor'
import { ControlPanel, MidiLearnLayer, StreamingPanel } from './ControlPanel'
import { OutPanel } from './OutActions'
import { createPortal } from 'react-dom'
import { getPreview, PreviewImg, useStats, useTempo } from './live'
import './App.css'

type Tab = 'clips' | 'mapping' | 'culto' | 'lyrics' | 'bible' | 'stage'

/** Troca (ou acrescenta) uma música mantendo a ordem por título, como o programa manda a biblioteca. */
const titleOrder = new Intl.Collator('pt-BR', { sensitivity: 'base' })
function upsertSong(list: Song[], song: Song): Song[] {
  const rest = list.filter((s) => s.id !== song.id)
  let at = rest.findIndex((s) => titleOrder.compare(s.title, song.title) > 0)
  if (at < 0) at = rest.length
  return [...rest.slice(0, at), song, ...rest.slice(at)]
}

function App() {
  const [tab, setTab] = useState<Tab>('clips')
  const [displays, setDisplays] = useState<Display[]>([])
  // monitores (telão e retorno) abertos ou fechados, pelo botão da barra de cima
  const [monitorsOpen, setMonitorsOpen] = useState(() => { try { return localStorage.getItem('monitors') !== 'closed' } catch { return true } })
  // na Bíblia os monitores começam escondidos (mais espaço); abrir lá vale só enquanto estiver nela,
  // e ao sair volta como estava antes
  const [bibleMonitors, setBibleMonitors] = useState(false)
  useEffect(() => { if (tab === 'bible') setBibleMonitors(false) }, [tab])
  const showMonitors = tab === 'bible' ? bibleMonitors : monitorsOpen
  const toggleMonitors = () => {
    if (tab === 'bible') { setBibleMonitors((o) => !o); return }
    setMonitorsOpen((o) => { try { localStorage.setItem('monitors', o ? 'closed' : 'open') } catch { /* sem armazenamento */ } return !o })
  }
  // uso geral do computador (todos os programas): processador, memória RAM e memória de vídeo
  const [comp, setComp] = useState<Composition | null>(null)
  const [thumbs, setThumbs] = useState<Record<string, string>>({})
  const [brightness, setBrightness] = useState(1)
  const [speed, setSpeed] = useState(1)
  const [testCard, setTestCard] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [library, setLibrary] = useState<EffectDef[]>([])
  const [target, setTarget] = useState(-1) // layer selecionada para efeitos (-1 = master)
  const [mapping, setMappingState] = useState<MappingSetup | null>(null)
  const [project, setProject] = useState<string | null>(null)
  const [presets, setPresets] = useState<string[]>([])
  const [notice, setNotice] = useState<string | null>(null)
  const [control, setControl] = useState<ControlInfo | null>(null)
  const [learn, setLearn] = useState(false)
  const [connOpen, setConnOpen] = useState(false)
  // ligar o MIDI learn fecha a janela de conexões, para clicar no controle da tela
  const startLearn = (on: boolean) => { setLearn(on); if (on) setConnOpen(false) }
  const [streaming, setStreaming] = useState<StreamingInfo | null>(null)
  const [live, setLive] = useState<LiveSources | null>(null)
  const [songs, setSongs] = useState<Song[]>([])
  const [lyricStyle, setLyricStyle] = useState<LyricStyle | null>(null)
  const [lyricsState, setLyricsState] = useState<LyricsState>({ songId: null, slide: -1, text: null, blank: false })
  const [fonts, setFonts] = useState<string[]>([])
  const [scenes, setScenes] = useState<LyricScene[]>([])
  const [stage, setStage] = useState<StageState | null>(null)
  const [attacks, setAttacks] = useState<AttackPreset[]>([])
  const [shortcutsOpen, setShortcutsOpen] = useState(false)
  const [checkOpen, setCheckOpen] = useState(false)
  const [overlay, setOverlay] = useState<OverlayState | null>(null)
  const [service, setService] = useState<ServiceState>({ planId: '', name: 'Culto', date: null, plans: [], items: [], current: null, verse: 0 })
  const [update, setUpdate] = useState<UpdateState | null>(null)
  const [carousels, setCarousels] = useState<CarouselRun[]>([])
  const [presentations, setPresentations] = useState<PresentationState[]>([])
  const [clickerGlobal, setClickerGlobal] = useState(false)
  // biblioteca de mídia ao lado do grid (aberta ou escondida fica lembrado)
  const [libSide, setLibSide] = useState(() => { try { return localStorage.getItem('biblioteca.lado') !== '0' } catch { return true } })
  // a biblioteca do lado tem a mesma altura do grid (sem sobrar espaço vazio embaixo dele)
  const centerRef = useRef<HTMLDivElement>(null)
  const clipsMainRef = useRef<HTMLDivElement>(null)
  const panelsRef = useRef<HTMLDivElement>(null)
  const [centerH, setCenterH] = useState(0)
  useEffect(() => {
    const el = centerRef.current
    if (!el) return
    const ro = new ResizeObserver(() => setCenterH(Math.round(el.getBoundingClientRect().height)))
    ro.observe(el)
    return () => ro.disconnect()
  }, [tab, libSide, comp === null])
  const setLibSidePersist = (v: boolean) => { setLibSide(v); try { localStorage.setItem('biblioteca.lado', v ? '1' : '0') } catch { /* sem armazenamento */ } }

  // atalhos que valem em qualquer aba: encerrar letra/versículo e parar ataques
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      // Esc (encerrar) vale até com o cursor numa caixa de texto; só não age com uma janela ou menu aberto (aí o Esc fecha a janela)
      const modalOpen = !!document.querySelector('.modal-back, .menu')
      if (matches(e, 'telao.encerrar') && !modalOpen && (!isTyping(e) || e.key === 'Escape')) { e.preventDefault(); send({ type: 'lyricsClear' }); return }
      if (isTyping(e)) return
      if (matches(e, 'ataques.parar')) { e.preventDefault(); send({ type: 'attackStopAll' }) }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])
  // Ctrl+Z na aba Clips: desfaz a última remoção da grade (nas caixas de texto o Ctrl+Z continua sendo do texto)
  useEffect(() => {
    if (tab !== 'clips') return
    const onKey = (e: KeyboardEvent) => {
      if (isTyping(e) || document.querySelector('.modal-back')) return
      if (matches(e, 'clips.desfazer')) { e.preventDefault(); send({ type: 'undo' }) }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [tab])
  const [masterVolume, setMasterVolume] = useState(1)
  const [audioInfo, setAudioInfo] = useState<{ device: string | null; error: string | null }>({ device: null, error: null })

  useEffect(() => {
    // impede o WebView de abrir um arquivo solto fora da grade
    const block = (e: DragEvent) => e.preventDefault()
    window.addEventListener('dragover', block)
    window.addEventListener('drop', block)

    const off = onMessage((msg) => {
      switch (msg.type) {
        case 'displays': setDisplays(msg.list); break
        case 'composition': setComp({ columns: msg.columns, columnNames: msg.columnNames, layers: msg.layers, masterEffects: msg.masterEffects, decks: msg.decks, currentDeck: msg.currentDeck }); break
        case 'effects': setLibrary(msg.list); break
        case 'thumb': setThumbs((t) => ({ ...t, [msg.path]: msg.data })); break
        case 'tempo': setMasterVolume(msg.masterVolume); setAudioInfo({ device: msg.audioDevice, error: msg.audioError }); break
        case 'mapping': setMappingState(msg.mapping); break
        case 'error': setError(msg.message); break
        case 'notice': setNotice(msg.message); setTimeout(() => setNotice(null), 2500); break
        case 'project': setProject(msg.name); break
        case 'presets': setPresets(msg.list); break
        case 'control': setControl(msg); break
        case 'streaming': setStreaming(msg); break
        case 'liveSources': setLive(msg); break
        case 'lyricsLibrary': setSongs(msg.songs); setLyricStyle(msg.style); setScenes(msg.scenes ?? []); break
        case 'lyricsSong': setSongs((list) => upsertSong(list, msg.song)); break
        case 'lyricsSongRemoved': setSongs((list) => list.filter((s) => s.id !== msg.id)); break
        case 'lyricsScenes': setLyricStyle(msg.style); setScenes(msg.scenes ?? []); break
        case 'appearance': document.documentElement.classList.toggle('contraste', msg.highContrast); break
        case 'lyricsState': setLyricsState(msg); break
        case 'fonts': setFonts(msg.list); injectFontFaces(msg.faces); break
        case 'stage': setStage(msg); break
        case 'attacks': setAttacks(msg.list); break
        case 'overlay': setOverlay(msg); break
        case 'service': setService(msg); break
        case 'update': setUpdate(msg); break
        case 'carousels': setCarousels(msg.running); break
        case 'presentations': setPresentations(msg.list); setClickerGlobal(!!msg.clickerGlobal); break
        case 'shortcuts': setCustom(msg.shortcuts); break
        case 'master': setBrightness(msg.brightness); setSpeed(msg.speed); setTestCard(msg.testCard); break
      }
    })
    send({ type: 'hello' })
    return () => {
      off()
      window.removeEventListener('dragover', block)
      window.removeEventListener('drop', block)
    }
  }, [])

  useEffect(() => send({ type: 'setMaster', brightness, speed, testCard }), [brightness, speed, testCard])

  // opacidade/blend: atualiza a tela na hora e avisa o motor
  const changeLayer = (layer: number, patch: Partial<Pick<Layer, 'opacity' | 'blend' | 'transition' | 'transitionSeconds' | 'transitionIn' | 'transitionBetween' | 'transitionOut' | 'volume' | 'muted' | 'sendToStage' | 'transform'>>) => {
    setComp((c) => c && { ...c, layers: c.layers.map((l, i) => (i === layer ? { ...l, ...patch } : l)) })
    send({ type: 'layerParams', layer, ...patch })
  }

  // efeitos: atualização otimista da cadeia do alvo selecionado
  const setChain = (chain: EffectInstance[]) =>
    setComp((c) => c && (target < 0
      ? { ...c, masterEffects: chain }
      : { ...c, layers: c.layers.map((l, i) => (i === target ? { ...l, effects: chain } : l)) }))

  // liga/desliga um efeito de qualquer layer (ou do master) direto da grade
  const toggleEffect = (t: number, index: number, enabled: boolean) => {
    setComp((c) => {
      if (!c) return c
      const flip = (chain: EffectInstance[]) => chain.map((e, i) => (i === index ? { ...e, enabled } : e))
      return t < 0 ? { ...c, masterEffects: flip(c.masterEffects) }
        : { ...c, layers: c.layers.map((l, i) => (i === t ? { ...l, effects: flip(l.effects) } : l)) }
    })
    send({ type: 'effectToggle', target: t, index, enabled })
  }

  // a prévia do telão é gerada no tamanho da maior imagem dela que está na tela (menor = mais leve)
  useEffect(() => {
    let last = 0
    const measure = () => {
      const src = getPreview()
      if (!src) return
      let w = 0
      document.querySelectorAll('img').forEach((img) => { if (img.src === src) w = Math.max(w, img.getBoundingClientRect().width) })
      const want = Math.min(960, Math.max(240, Math.ceil((w * window.devicePixelRatio) / 80) * 80))
      if (Math.abs(want - last) >= 80) { last = want; send({ type: 'previewSize', width: want }) }
    }
    const t = setInterval(measure, 1500)
    return () => clearInterval(t)
  }, [])
  // mapeamento: a UI é dona do estado enquanto edita e manda tudo para o motor a cada mudança
  const setMapping = (m: MappingSetup) => {
    setMappingState(m)
    send({ type: 'setMapping', mapping: m })
  }

  return (
    <div className="app">
      <header className="topbar">
        <h1>VJesus</h1>
        <ProjectMenu project={project} onShortcuts={() => setShortcutsOpen(true)} update={update} mappingOpen={tab === 'mapping'} onMapping={() => setTab('mapping')} onCheck={() => setCheckOpen(true)} onConnections={() => setConnOpen(true)} />
        <nav className="row tabs">
          <button className={tab === 'clips' ? 'active' : ''} onClick={() => setTab('clips')}>Clips e efeitos</button>
          <button className={tab === 'culto' ? 'active' : ''} onClick={() => setTab('culto')}>Culto</button>
          <button className={tab === 'lyrics' ? 'active' : ''} onClick={() => setTab('lyrics')}>Letras</button>
          <button className={tab === 'bible' ? 'active' : ''} onClick={() => setTab('bible')}>Bíblia</button>
          <button className={tab === 'stage' ? 'active' : ''} onClick={() => setTab('stage')}>Retorno</button>
        </nav>
        <div className="topbar-right">
          <button className={`monitors-btn ${showMonitors ? 'active-soft' : ''}`} onClick={toggleMonitors} title="Mostrar ou esconder os monitores (telão e retorno), que aparecem em todas as abas">🖥</button>
          <PanicButton />
          <UpdateBadge update={update} />
          <LiveTempoBar />
        </div>
        <span className="stats" title="Quadros por segundo da composição 1920×1080">
          {inApp ? <LiveStats /> : 'fora do app (só UI)'}
        </span>
      </header>

      {checkOpen && <PreflightDialog onClose={() => setCheckOpen(false)} />}
      <MidiLearnLayer info={control} learn={learn} onLearn={startLearn} />
      {connOpen && createPortal(
        <div className="modal-back" onMouseDown={() => setConnOpen(false)}>
          <div className="modal conn-dialog" onMouseDown={(e) => e.stopPropagation()}>
            <h3>Conexões: celular, MIDI, OSC, grandMA2, Holyrics, Spout e NDI</h3>
            <ControlPanel info={control} learn={learn} onLearn={startLearn} />
            <OutPanel />
            <HolyricsPanel />
            {streaming && <StreamingPanel info={streaming} />}
            <div className="modal-actions"><button onClick={() => setConnOpen(false)}>Fechar</button></div>
          </div>
        </div>,
        document.body,
      )}
      {shortcutsOpen && <ShortcutsDialog attacks={attacks} onClose={() => setShortcutsOpen(false)} />}
      {error && <div className="error" onClick={() => setError(null)}>{error}</div>}
      {notice && <div className="notice">{notice}</div>}

      {/* no mapeamento as setas e números ajustam pontos: os ataques ficam escondidos para não disparar sem querer */}
      {tab !== 'mapping' && <AttacksBar attacks={attacks} />}

      {(tab === 'clips' || tab === 'culto') && <PresentationBar list={presentations} keys={tab === 'clips'} clickerGlobal={clickerGlobal} />}

      <MonitorsBar stage={stage} lyrics={lyricsState} comp={comp} displays={displays} open={showMonitors} />

      {tab === 'stage' && stage && (
        <StagePage state={stage} displays={displays} onConfig={(config: StageConfig) => {
          setStage({ ...stage, config })
          send({ type: 'stageConfig', config })
        }} />
      )}

      {tab === 'culto' && (
        <div className="check-bar"><button onClick={() => setCheckOpen(true)}>✔ Checar antes do culto</button><span className="meta">Confere roteiro, arquivos, vídeos, telas, apresentações e som de uma vez.</span></div>
      )}
      {tab === 'culto' && (
        <CultoPage service={service} songs={songs} comp={comp} state={lyricsState} thumbs={thumbs} overlay={overlay} timer={stage?.timer ?? null} fonts={fonts} />
      )}

      {tab === 'lyrics' && (
        <LyricsPage songs={songs} style={lyricStyle} scenes={scenes} onStyleLocal={setLyricStyle} onScenesLocal={setScenes} state={lyricsState} fonts={fonts} comp={comp} />
      )}

      {tab === 'bible' && <BiblePage scenes={scenes} comp={comp} service={service} />}

      {tab === 'mapping' && (mapping
        ? <MappingEditor mapping={mapping} onChange={setMapping} displays={displays} comp={comp}
            testCard={testCard} onTestCard={setTestCard} presets={presets} />
        : <div className="meta">Conectando ao motor…</div>)}

      {tab === 'clips' && (
        <>
          <div className={`clips-main ${libSide ? '' : 'lib-hidden'}`} ref={clipsMainRef}>
            <div className="clips-center" ref={centerRef}>
          {comp && <ActiveEffectsBar comp={comp} library={library} onToggle={toggleEffect} onShow={setTarget} />}
          {comp ? (
            <ClipGrid comp={comp} thumbs={thumbs} onLayerChange={changeLayer}
              selected={target} onSelect={setTarget} live={live}
              library={library} onToggleEffect={toggleEffect} carousels={carousels} displays={displays} fonts={fonts} />
          ) : (
            <div className="meta">Conectando ao motor…</div>
          )}
          <p className="hint">
            Clique num clip para tocar · clique numa célula vazia ou arraste vídeos do Explorer para adicionar ·
            arraste clips entre células para mover · botão direito para trocar ou remover · número da coluna dispara a coluna inteira
          </p>
            </div>
            {libSide && <Splitter container={clipsMainRef} measure={() => clipsMainRef.current?.querySelector('.clips-lib') ?? null} cssVar="--lib-w" storageKey="tamanho.biblioteca"
              dir={-1} min={240} max={(w) => w - 520} title="Arraste para mudar a largura da biblioteca e do grid · duplo clique volta ao padrão" />}
            {libSide
              ? <aside className="clips-lib" style={{ height: Math.max(420, centerH) }}><MediaLibrary thumbs={thumbs} side onHide={() => setLibSidePersist(false)} /></aside>
              : <button className="clips-lib-tab" title="Mostrar a biblioteca de mídia ao lado do grid" onClick={() => setLibSidePersist(true)}>⟨ Biblioteca</button>}
          </div>


          <div className="panels" ref={panelsRef}>
            {comp && (
              <div className="layer-panel">
              {target >= 0 && (
                <section>
                  <h2>Layer: <span className="fx-target">{comp.layers[target].name}</span></h2>
                  <LayerSettings layer={comp.layers[target]} index={target} onChange={(p) => changeLayer(target, p)} />
                </section>
              )}
              <EffectsPanel library={library} target={target}
                targetName={target < 0 ? 'Master' : comp.layers[target].name}
                chain={target < 0 ? comp.masterEffects : comp.layers[target].effects}
                onChange={setChain} />
              </div>
            )}

            <Splitter container={panelsRef} measure={() => panelsRef.current?.querySelector(':scope > .side') ?? null} cssVar="--side-w" storageKey="tamanho.master"
              dir={-1} min={300} max={(w) => w - 380} />
            <div className="side">
              <section>
                <div className="effects-head">
                  <h2>Master</h2>
                  <button className={`small ${target < 0 ? 'active' : ''}`} onClick={() => setTarget(-1)}>Efeitos do master</button>
                </div>
                {comp && <EffectChips chain={comp.masterEffects} target={-1} library={library} onToggle={toggleEffect} />}
                <PreviewImg className="preview" alt="Preview da composição" />
                <label data-address="/composition/video/brightness">
                  Brilho <output>{brightness.toFixed(2)}</output>
                  <input type="range" min={0} max={1.5} step={0.01} value={brightness}
                    onChange={(e) => setBrightness(Number(e.target.value))} />
                </label>
                <label data-address="/composition/speed">
                  Velocidade <output>{speed.toFixed(2)}</output>
                  <input type="range" min={0} max={4} step={0.01} value={speed}
                    onChange={(e) => setSpeed(Number(e.target.value))} />
                </label>
                <label data-address="/composition/audio/volume">
                  Volume <output>{Math.round(masterVolume * 100)}%</output>
                  <input type="range" min={0} max={1.5} step={0.01} value={masterVolume}
                    onChange={(e) => { const v = Number(e.target.value); setMasterVolume(v); send({ type: 'setMasterVolume', volume: v }) }} />
                </label>
                {audioInfo.error ? <p className="meta warn">{audioInfo.error}</p>
                  : audioInfo.device && <p className="meta">Áudio dos clips sai em: {audioInfo.device}</p>}
                <label className="check" data-address="/composition/testcard">
                  <input type="checkbox" checked={testCard} onChange={(e) => setTestCard(e.target.checked)} />
                  Test card nas saídas (para alinhar projetores)
                </label>
                <p className="meta">Telas de saída, monitores e tela cheia ficam em Menu → Mapeamento.</p>
              </section>
            </div>
          </div>
        </>
      )}
    </div>
  )
}

export default App

/** Uso (CPU, RAM, VRAM) ao lado do FPS: amarelo a partir de 70%, vermelho a partir de 85%. */
/** BPM e luzes da batida: se redesenha sozinho com a batida, sem mexer no resto da tela. */
function LiveTempoBar() {
  const tempo = useTempo()
  return <TempoBar bpm={tempo.bpm} beat={tempo.beat} />
}

/** FPS e uso do computador (uma vez por segundo), sem redesenhar a tela inteira. */
function LiveStats() {
  const { fps, cpu, ram, vram, vramInfo } = useStats()
  return <><span className="stats-fps"><b>{fps.toFixed(2)}</b> fps · 1920×1080</span><span className="stats-usage"><UsageStat label="CPU" value={cpu} title="Processador: uso geral do computador (todos os programas)" /><UsageStat label="RAM" value={ram} title="Memória RAM: uso geral do computador" /><UsageStat label="VRAM" value={vram} title={vramInfo || 'Memória de vídeo: uso geral'} /></span></>
}

function UsageStat({ label, value, title }: { label: string; value: number; title: string }) {
  if (value < 0) return null
  const level = value >= 85 ? 'high' : value >= 70 ? 'mid' : ''
  return <span className={`usage ${level}`} title={title}>{label} <b>{Math.round(value)}%</b></span>
}
