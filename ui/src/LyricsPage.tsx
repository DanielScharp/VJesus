import { ColorInput } from './ColorInput'
import { useEffect, useMemo, useRef, useState } from 'react'
import { onMessage, send, type Composition, type LyricScene, type LyricStyle, type LyricsState, type Song } from './bridge'
import { backgroundChoices, backgroundLabel, copyFormatting, isFileBackground, repeatGroups, sameFormatting, sameLyricSlides, maxLinesPerSlide, mergeSlideWithNext, normalize, rechunkLyrics, replaceSlide, splitSlideAt, SLIDE_TRANSITIONS, splitSlides, stripTags, withEndBlank, WORD_ANIMS, type Slide } from './lyrics'
import { OutActionsEditor } from './OutActions'
import { RichText } from './RichText'
import { matches } from './shortcuts'
import { FontsBox } from './FontsBox'
import { OnlineLyrics } from './OnlineLyrics'
import { SlidePreview } from './SlidePreview'
import { KineticEditor } from './KineticEditor'
import { Splitter } from './Splitter'
import { VoiceFollow } from './VoiceFollow'

type Props = {
  songs: Song[]
  style: LyricStyle | null
  scenes: LyricScene[]
  state: LyricsState
  fonts: string[]
  comp: Composition | null
  onStyleLocal: (s: LyricStyle) => void
  onScenesLocal: (s: LyricScene[]) => void
}

const newId = () => Math.random().toString(16).slice(2, 12)



/**
 * Aba Letras (no estilo do Holyrics): biblioteca, editor, slides clicáveis, cenas (estilos com nome)
 * para a música inteira, ajustes de um slide só e formatação de trechos. A letra vai para o telão
 * por um clip "Letras" na grade, misturada com os vídeos, efeitos e o mapeamento.
 */
export function LyricsPage({ songs, style, scenes, state, fonts, comp, onStyleLocal, onScenesLocal }: Props) {
  const rootRef = useRef<HTMLDivElement>(null)
  // slides em quadrados ou em linhas, e o tamanho (lembrados neste computador)
  const [view, setView] = useState<'grid' | 'list'>(() => { try { return localStorage.getItem('letras.slides.modo') === 'list' ? 'list' : 'grid' } catch { return 'grid' } })
  const [tile, setTile] = useState(() => { try { return Math.min(420, Math.max(160, Number(localStorage.getItem('letras.slides.tamanho')) || 220)) } catch { return 220 } })
  const changeView = (v: 'grid' | 'list') => { setView(v); try { localStorage.setItem('letras.slides.modo', v) } catch { /* sem armazenamento */ } }
  const changeTile = (v: number) => { setTile(v); try { localStorage.setItem('letras.slides.tamanho', String(v)) } catch { /* sem armazenamento */ } }
  const [query, setQuery] = useState('')
  const [selectedId, setSelectedId] = useState<string | null>(state.songId)
  const [editing, setEditing] = useState<Song | null>(null)
  const [editingSlide, setEditingSlide] = useState<number | null>(null)
  const [quickText, setQuickText] = useState('')
  const [webOpen, setWebOpen] = useState(false)
  const [kineticOpen, setKineticOpen] = useState(false)
  // desfazer a última reorganização de slides (por música)
  const [undo, setUndo] = useState<{ id: string; text: string } | null>(null)
  const [gridLayer, setGridLayer] = useState(3)
  const [gridColumn, setGridColumn] = useState(7)
  const [styleTarget, setStyleTarget] = useState<string>('') // '' = padrão, senão id da cena
  // "Prévia primeiro": clicar só escolhe o slide; ele vai ao ar com Enter ou com o botão
  const [previewFirst, setPreviewFirst] = useState(() => {
    try { return localStorage.getItem('lyrics-preview-first') === '1' } catch { return false }
  })
  const [armed, setArmed] = useState<number | null>(null)
  const togglePreviewFirst = (on: boolean) => {
    setPreviewFirst(on)
    setArmed(null)
    try { localStorage.setItem('lyrics-preview-first', on ? '1' : '0') } catch { /* sem armazenamento */ }
  }

  // favoritas sempre no topo (na ordem de título), depois as outras
  const filtered = useMemo(() => {
    const q = normalize(query.trim())
    const found = q ? songs.filter((s) => normalize(`${s.title} ${s.artist} ${stripTags(s.text)}`).includes(q)) : songs
    return [...found.filter((s) => s.favorite), ...found.filter((s) => !s.favorite)]
  }, [songs, query])
  const favCount = useMemo(() => songs.filter((s) => s.favorite).length, [songs])
  const [songMenu, setSongMenu] = useState<{ id: string; x: number; y: number } | null>(null)
  useEffect(() => {
    if (!songMenu) return
    const close = () => setSongMenu(null)
    window.addEventListener('click', close)
    window.addEventListener('blur', close)
    window.addEventListener('keydown', close)
    return () => { window.removeEventListener('click', close); window.removeEventListener('blur', close); window.removeEventListener('keydown', close) }
  }, [songMenu])

  const song = songs.find((s) => s.id === selectedId) ?? null
  const slides = useMemo(() => (song ? splitSlides(song.text) : []), [song])
  const repeats = useMemo(() => repeatGroups(slides), [slides])
  // o que dá para projetar: os slides da letra e o slide vazio do fim (tirar a letra sem F9/Esc)
  const total = useMemo(() => withEndBlank(slides).length, [slides])
  const liveHere = song != null && state.songId === song.id
  const songScene = scenes.find((s) => s.id === song?.sceneId)
  const bgChoices = useMemo(() => backgroundChoices(comp), [comp])
  const lyricsInGrid = comp?.layers.some((l) => l.clips.some((c) => c?.kind === 'lyrics')) ?? false
  const armedSlide = armed !== null && armed < total ? armed : null
  useEffect(() => setArmed(null), [selectedId])
  const sendArmed = () => {
    if (!song || armedSlide === null) return
    send({ type: 'lyricsShow', songId: song.id, slide: armedSlide })
    setArmed(armedSlide + 1 < total ? armedSlide + 1 : null) // já deixa o seguinte na prévia
  }

  // atalhos da aba (configuráveis em Menu → Atalhos de teclado): próximo, anterior, tela em branco
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const tag = (e.target as HTMLElement).tagName
      if (editing || editingSlide !== null || tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return
      if (previewFirst && song) {
        // com prévia: as setas só escolhem; o Enter manda ao ar
        const base = armed ?? (liveHere ? state.slide : -1)
        if (matches(e, 'letras.proximo')) { e.preventDefault(); setArmed(Math.min(base + 1, total - 1)); return }
        if (matches(e, 'letras.anterior')) { e.preventDefault(); setArmed(Math.max(base - 1, 0)); return }
        if (matches(e, 'letras.enviar') && armedSlide !== null) { e.preventDefault(); sendArmed(); return }
      }
      if (matches(e, 'letras.proximo')) {
        e.preventDefault()
        if (state.songId) send({ type: 'lyricsStep', direction: 1 })
        else if (song) send({ type: 'lyricsShow', songId: song.id, slide: 0 })
      } else if (matches(e, 'letras.anterior')) {
        e.preventDefault()
        send({ type: 'lyricsStep', direction: -1 })
      } else if (matches(e, 'letras.branco')) {
        send({ type: 'lyricsBlank' })
      }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [editing, editingSlide, state.songId, state.slide, song, previewFirst, armed, total, liveHere])

  // estilo que o painel "Aparência" está editando: o padrão ou o de uma cena
  const target = scenes.find((s) => s.id === styleTarget)
  const editedStyle = target?.style ?? style
  const setStyle = (patch: Partial<LyricStyle>) => {
    if (!editedStyle) return
    const next = { ...editedStyle, ...patch }
    if (target) onScenesLocal(scenes.map((s) => (s.id === target.id ? { ...s, style: next } : s)))
    else onStyleLocal(next)
    send({ type: 'lyricsStyle', style: next, sceneId: target?.id ?? null })
  }

  const saveSong = (s: Song) => send({ type: 'lyricsSave', song: s })
  const toggleFavorite = (s: Song) => saveSong({ ...s, favorite: !s.favorite })
  const menuSong = songMenu ? songs.find((s) => s.id === songMenu.id) : undefined

  return (
    <div className="lyrics" ref={rootRef}>
      {webOpen && <OnlineLyrics songs={songs} initialQuery={query} onImported={(id) => { setSelectedId(id); setQuery(''); setWebOpen(false) }} onClose={() => setWebOpen(false)} />}
      {/* ---------- biblioteca ---------- */}
      <section className="lyrics-library">
        <input className="name" placeholder="Buscar título, artista ou trecho…" value={query} onChange={(e) => setQuery(e.target.value)} />
        <div className="row">
          <button className="small" onClick={() => setEditing({ id: newId(), title: '', artist: '', text: '', sceneId: null })}>+ Nova música</button>
          <button className="small" onClick={() => send({ type: 'lyricsImport' })}>Importar .txt…</button>
          <button className="small primary" onClick={() => setWebOpen(true)}>Buscar na internet…</button>
        </div>
        <div className="song-list">
          {filtered.map((s, i) => (
            <div key={s.id} className={`song ${s.id === selectedId ? 'active' : ''} ${s.id === state.songId ? 'live' : ''} ${s.favorite ? 'favorite' : ''} ${!s.favorite && i > 0 && filtered[i - 1].favorite ? 'after-favorites' : ''}`}
              onClick={() => { setSelectedId(s.id); setEditing(null); setEditingSlide(null) }}
              onDoubleClick={() => send({ type: 'lyricsShow', songId: s.id, slide: 0 })}
              onContextMenu={(e) => { e.preventDefault(); setSongMenu({ id: s.id, x: e.clientX, y: e.clientY }) }}>
              <strong>
                <button className={`fav-star ${s.favorite ? 'on' : ''}`} title={s.favorite ? 'Remover dos favoritos' : 'Adicionar aos favoritos'}
                  onClick={(e) => { e.stopPropagation(); toggleFavorite(s) }} onDoubleClick={(e) => e.stopPropagation()}>{s.favorite ? '★' : '☆'}</button>
                {s.title}
              </strong>
              {s.artist && <span>{s.artist}</span>}
            </div>
          ))}
          {filtered.length === 0 && (
          <div className="meta">
            Nenhuma música encontrada.
            {query.trim().length >= 2 && <button className="small primary web-search-btn" onClick={() => setWebOpen(true)}>Buscar “{query.trim()}” na internet</button>}
          </div>
        )}
        </div>
        {songMenu && menuSong && (
          <div className="menu" style={{ left: Math.min(songMenu.x, window.innerWidth - 220), top: Math.min(songMenu.y, window.innerHeight - 120) }} onClick={(e) => e.stopPropagation()}>
            <button onClick={() => { toggleFavorite(menuSong); setSongMenu(null) }}>{menuSong.favorite ? '☆ Remover dos favoritos' : '★ Adicionar aos favoritos'}</button>
            <button onClick={() => { setSelectedId(menuSong.id); setEditing({ ...menuSong }); setEditingSlide(null); setSongMenu(null) }}>Editar letra</button>
            <button className="danger" onClick={() => {
              setSongMenu(null)
              if (window.confirm(`Excluir "${menuSong.title}"?`)) { send({ type: 'lyricsDelete', id: menuSong.id }); if (selectedId === menuSong.id) setSelectedId(null) }
            }}>Excluir</button>
          </div>
        )}
        <p className="meta">{songs.length} música(s){favCount > 0 && `, ${favCount} favorita(s) no topo`}. Duplo clique projeta o primeiro slide; botão direito ou ☆ favorita.</p>
      </section>

      <Splitter container={rootRef} measure={() => rootRef.current?.querySelector('.lyrics-library') ?? null} cssVar="--lyr-left" storageKey="tamanho.letras.esquerda" dir={1} min={200}
        max={(w) => Math.min(460, w - (rootRef.current?.querySelector('.lyrics-side')?.getBoundingClientRect().width ?? 0) - 380)} />
      {/* ---------- slides, editor da música ou editor de slide ---------- */}
      <section className="lyrics-main">
        {editing ? (
          <SongEditor song={editing} onCancel={() => setEditing(null)} onSave={(s) => {
            saveSong(s)
            setSelectedId(s.id)
            setEditing(null)
          }} />
        ) : song && editingSlide !== null && slides[editingSlide] ? (
          <SlideEditor index={editingSlide} slide={slides[editingSlide]} scenes={scenes} fonts={fonts}
            songSceneName={songScene?.name ?? 'Padrão'} songBackground={song.background ?? null} backgrounds={bgChoices}
            same={sameLyricSlides(slides, editingSlide)} twins={sameLyricSlides(slides, editingSlide, true)}
            onCancel={() => setEditingSlide(null)}
            onSave={(sl, project, copy) => {
              let text = replaceSlide(song.text, editingSlide, sl)
              // refrão que repete: a mesma formatação vai para os slides com a mesma letra
              if (copy && copy.targets.length > 0) { setUndo({ id: song.id, text: song.text }); text = copyFormatting(text, sl, copy.targets, copy.look) }
              saveSong({ ...song, text })
              if (project) send({ type: 'lyricsShow', songId: song.id, slide: editingSlide })
              else setEditingSlide(null)
            }} />
        ) : song ? (
          <>
            <div className="effects-head">
              <h2><span className="fx-target">{song.title}</span>{song.artist && <> · {song.artist}</>}</h2>
              <span className="row">
                <button className={`small ${song.favorite ? 'active' : ''}`} title={song.favorite ? 'Tirar do topo da lista' : 'Deixar no topo da lista'} onClick={() => toggleFavorite(song)}>
                  {song.favorite ? '★ Remover dos favoritos' : '☆ Adicionar aos favoritos'}
                </button>
                <button className="small" onClick={() => setEditing({ ...song })}>Editar letra</button>
                <button className="small danger-text" onClick={() => {
                  if (window.confirm(`Excluir "${song.title}"?`)) { send({ type: 'lyricsDelete', id: song.id }); setSelectedId(null) }
                }}>Excluir</button>
              </span>
            </div>
            <div className="song-scene">
              Cena da música:
              <select value={song.sceneId ?? ''} onChange={(e) => saveSong({ ...song, sceneId: e.target.value || null })}>
                <option value="">Padrão</option>
                {scenes.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
              <span className="meta">vale para todos os slides; cada slide pode ter a sua (✎)</span>
            </div>
            <div className="song-scene">
              Fundo da música:
              <BackgroundSelect value={song.background ?? null} choices={bgChoices} emptyLabel="O que estiver no grid"
                onChange={(background) => saveSong({ ...song, background })} />
              <span className="meta">um clip do grid ou uma imagem/vídeo do computador, entra quando a música vai ao ar; cada slide pode ter o seu (✎)</span>
            </div>
            <div className={`song-kinetic ${song.kinetic?.enabled ? 'on' : ''}`}>
              <span>✨ Animação de letra:</span>
              {song.kinetic ? (
                <label className="row" title="Ligada: cada slide entra animado (tipografia cinética) quando você passa para ele">
                  <input type="checkbox" checked={song.kinetic.enabled} onChange={(e) => saveSong({ ...song, kinetic: { ...song.kinetic!, enabled: e.target.checked } })} />
                  {song.kinetic.enabled ? 'ligada' : 'desligada'}
                </label>
              ) : <span className="meta">desligada</span>}
              <button className="small" onClick={() => setKineticOpen(true)}>{song.kinetic ? 'Editar animação…' : 'Criar animação…'}</button>
              <span className="meta">cada slide entra com efeito, fonte e cores próprios, no estilo clipe de letra</span>
            </div>
            {kineticOpen && <KineticEditor song={song} fonts={fonts} onClose={() => setKineticOpen(false)} onSave={(k) => saveSong({ ...song, kinetic: k })} />}
            <div className="slide-tools">
              <span>Organizar slides:</span>
              {[1, 2, 3, 4].map((n) => (
                <button key={n} className="small" title={`Cada slide com no máximo ${n} linha(s); as estrofes não se misturam`}
                  onClick={() => { setUndo({ id: song.id, text: song.text }); saveSong({ ...song, text: rechunkLyrics(song.text, n) }) }}>
                  {n} {n === 1 ? 'linha' : 'linhas'}
                </button>
              ))}
              {undo?.id === song.id && undo.text !== song.text && (
                <button className="small" onClick={() => { saveSong({ ...song, text: undo.text }); setUndo(null) }}>↶ Desfazer</button>
              )}
              <span className="meta">{slides.length} slides · até {maxLinesPerSlide(song.text)} linhas · nos slides: ✂ divide ao meio, ⤓ junta com o próximo{repeats.size > 0 && ', 🔁 mesma letra de outro slide, ⧉ copia a formatação para os iguais'}</span>
            </div>
            <div className="slide-view">
              <span className="seg">
                <button className={`small ${view === 'grid' ? 'active' : ''}`} onClick={() => changeView('grid')} title="Slides em quadrados, lado a lado">▦ Quadrados</button>
                <button className={`small ${view === 'list' ? 'active' : ''}`} onClick={() => changeView('list')} title="Um slide por linha, com a letra inteira">☰ Linhas</button>
              </span>
              <label title={view === 'grid' ? 'Largura de cada quadrado' : 'Tamanho do texto'}>
                Tamanho
                <button className="small" onClick={() => changeTile(Math.max(160, tile - 20))} disabled={tile <= 160}>−</button>
                <input type="range" min={160} max={420} step={10} value={tile} onChange={(e) => changeTile(Number(e.target.value))} />
                <button className="small" onClick={() => changeTile(Math.min(420, tile + 20))} disabled={tile >= 420}>+</button>
              </label>
            </div>
            <div className={`slides ${view === 'list' ? 'as-list' : ''}`} style={{ '--slide-w': `${tile}px`, '--slide-font': `${Math.round(12 + (tile - 160) / 26)}px` } as React.CSSProperties}>
              {slides.map((sl, i) => {
                const custom = Object.keys(sl.overrides).length > 0
                const group = repeats.get(i)
                const others = group?.filter((j) => j !== i) ?? []
                const differs = others.filter((j) => !sameFormatting(sl, slides[j], true))
                return (
                  <div key={i} className={`slide ${liveHere && state.slide === i ? (state.blank ? 'live blank' : 'live') : ''} ${armedSlide === i ? 'armed' : ''}`}
                    onClick={() => { if (previewFirst) setArmed(i); else send({ type: 'lyricsShow', songId: song.id, slide: i }) }}
                    onDoubleClick={() => { if (previewFirst) { send({ type: 'lyricsShow', songId: song.id, slide: i }); setArmed(i + 1 < total ? i + 1 : null) } }}>
                    <span className="slide-num">
                      {i + 1}{sl.label && ` · ${sl.label}`}
                      {sl.scene && <em className="badge">{sl.scene}</em>}
                      {custom && <em className="badge">ajustado</em>}
                      {sl.background && <em className="badge" title={`Fundo: ${sl.background}`}>{isFileBackground(sl.background) ? '📁' : '🖼'} {backgroundLabel(sl.background)}</em>}
                      {group && (
                        <em className="badge" title={`Mesma letra dos slides ${others.map((j) => j + 1).join(', ')}${differs.length ? `. ${differs.length} com formatação diferente.` : ', com a mesma formatação.'}`}>
                          🔁 {group.indexOf(i) + 1}/{group.length}
                        </em>
                      )}
                      {sl.own && sameLyricSlides(slides, i, true).length > 0 && (
                        <em className="badge" title="Formatação própria: não recebe nem passa a formatação dos slides com a mesma letra (mude no ✎)">🔒 própria</em>
                      )}
                      {differs.length > 0 && (
                        <button className="small edit" title={`Copiar a formatação deste slide (cores, efeitos, cena, fundo e ajustes) para os slides ${differs.map((j) => j + 1).join(', ')}, que têm a mesma letra. Slides com 🔒 formatação própria não mudam.`}
                          onClick={(e) => {
                            e.stopPropagation()
                            setUndo({ id: song.id, text: song.text })
                            saveSong({ ...song, text: copyFormatting(song.text, sl, differs, true) })
                          }}>⧉</button>
                      )}
                      {sl.actions.length > 0 && <em className="badge" title={sl.actions.join('\n')}>💡 {sl.actions.length}</em>}
                      <button className="small edit" title="Dividir este slide ao meio"
                        disabled={sl.text.split('\n').filter((l) => l.trim()).length < 2}
                        onClick={(e) => { e.stopPropagation(); setUndo({ id: song.id, text: song.text }); saveSong({ ...song, text: splitSlideAt(song.text, i) }) }}>✂</button>
                      <button className="small edit" title="Juntar com o próximo slide" disabled={i >= slides.length - 1}
                        onClick={(e) => { e.stopPropagation(); setUndo({ id: song.id, text: song.text }); saveSong({ ...song, text: mergeSlideWithNext(song.text, i) }) }}>⤓</button>
                      <button className="small edit" title="Editar só este slide"
                        onClick={(e) => { e.stopPropagation(); setEditingSlide(i) }}>✎</button>
                    </span>
                    <span className="slide-text"><RichText text={sl.text} animate /></span>
                  </div>
                )
              })}
              {total > slides.length && (
                <div className={`slide end-blank ${liveHere && state.slide === slides.length ? (state.blank ? 'live blank' : 'live') : ''} ${armedSlide === slides.length ? 'armed' : ''}`}
                  title="Slide vazio do fim da música: tira a letra do telão (o fundo continua). F9/Esc continuam funcionando."
                  onClick={() => { if (previewFirst) setArmed(slides.length); else send({ type: 'lyricsShow', songId: song.id, slide: slides.length }) }}
                  onDoubleClick={() => { if (previewFirst) { send({ type: 'lyricsShow', songId: song.id, slide: slides.length }); setArmed(null) } }}>
                  <span className="slide-num">{slides.length + 1} · Vazio</span>
                  <span className="slide-text meta">(sem letra no telão)</span>
                </div>
              )}
              {slides.length === 0 && <div className="meta">Esta música ainda não tem letra. Clique em Editar letra.</div>}
            </div>
            <p className="meta">Clique num slide para projetar · ✎ edita só aquele slide · → / espaço próximo · ← anterior · B tela em branco · Esc encerra (telão e retorno)</p>
          </>
        ) : (
          <div className="meta">Escolha uma música na lista, crie uma nova ou importe arquivos .txt.</div>
        )}
      </section>

      <Splitter container={rootRef} measure={() => rootRef.current?.querySelector('.lyrics-side') ?? null} cssVar="--lyr-right" storageKey="tamanho.letras.direita" dir={-1} min={300}
        max={(w) => Math.min(620, w - (rootRef.current?.querySelector('.lyrics-library')?.getBoundingClientRect().width ?? 0) - 380)} />
      {/* ---------- telão, cenas e aparência ---------- */}
      <section className="lyrics-side">
        <h2>No telão</h2>
        <label className="check preview-toggle" title="Clicar num slide só mostra a prévia; ele vai ao ar com Enter, duplo clique ou o botão">
          <input type="checkbox" checked={previewFirst} onChange={(e) => togglePreviewFirst(e.target.checked)} /> Prévia primeiro (não vai direto ao ar)
        </label>
        {previewFirst && (
          <>
            <SlidePreview label={song && armedSlide !== null ? `${song.title}, slide ${armedSlide + 1}` : 'Escolha um slide'}
              request={song && armedSlide !== null ? { kind: 'song', songId: song.id, slide: armedSlide } : null} empty="Clique num slide para ver aqui" />
            <button className="primary preview-send" disabled={armedSlide === null} onClick={sendArmed}>Enviar ao telão (Enter)</button>
          </>
        )}
        <div className="live-text">{state.blank ? '(tela em branco)' : state.text ? <RichText text={state.text} /> : '(nada projetado)'}</div>
        <div className="row">
          <button className={state.blank ? 'active' : ''} onClick={() => send({ type: 'lyricsBlank' })}>
            {state.blank ? 'Mostrar letra' : 'Tela em branco'}
          </button>
          <button onClick={() => send({ type: 'lyricsStep', direction: -1 })}>◀</button>
          <button onClick={() => send({ type: 'lyricsStep', direction: 1 })}>▶</button>
        </div>
        <button className="clear-lyrics" disabled={!state.text} title="Fim da música: tira a letra do telão e da tela de retorno (Shift+Esc ou Delete)"
          onClick={() => send({ type: 'lyricsClear' })}>Encerrar letra (telão e retorno)</button>
        <p className="meta">Esc: encerra a letra ou a Bíblia (telão e retorno), em qualquer aba. B: tela em branco só no telão (os músicos continuam vendo).</p>
        <VoiceFollow />

        {!lyricsInGrid && (
          <div className="grid-hint">
            <p>Para a letra aparecer, ela precisa estar na grade de clips (assim ela se mistura com os vídeos).</p>
            <div className="row">
              <select value={gridLayer} onChange={(e) => setGridLayer(Number(e.target.value))}>
                {comp?.layers.map((l, i) => <option key={i} value={i}>{l.name}</option>)}
              </select>
              <select value={gridColumn} onChange={(e) => setGridColumn(Number(e.target.value))}>
                {Array.from({ length: comp?.columns ?? 8 }, (_, c) => <option key={c} value={c}>Coluna {c + 1}</option>)}
              </select>
              <button className="small active" onClick={() => send({ type: 'lyricsToGrid', layer: gridLayer, column: gridColumn })}>
                Colocar na grade
              </button>
            </div>
          </div>
        )}

        <h3>Texto rápido</h3>
        <textarea rows={3} placeholder="Avisos, versículos, nomes…" value={quickText} onChange={(e) => setQuickText(e.target.value)} />
        <button className="small" disabled={!quickText.trim()} onClick={() => send({ type: 'lyricsText', text: quickText.trim() })}>Projetar texto</button>

        <h3>Cenas</h3>
        <div className="row scenes-row">
          <select value={styleTarget} onChange={(e) => setStyleTarget(e.target.value)} title="O que o painel Aparência está editando">
            <option value="">Editando: Padrão</option>
            {scenes.map((s) => <option key={s.id} value={s.id}>Editando: {s.name}</option>)}
          </select>
          <button className="small" title="Cria uma cena a partir do estilo que está aberto" onClick={() => {
            const name = window.prompt('Nome da cena (ex.: Refrão grande, Rodapé, Destaque):')
            if (!name?.trim() || !editedStyle) return
            const scene = { id: newId(), name: name.trim(), style: { ...editedStyle } }
            send({ type: 'lyricsSceneSave', scene })
            setStyleTarget(scene.id)
          }}>+ Nova cena</button>
          {target && (
            <>
              <button className="small" onClick={() => {
                const name = window.prompt('Novo nome da cena:', target.name)
                if (name?.trim()) send({ type: 'lyricsSceneSave', scene: { ...target, name: name.trim() } })
              }}>Renomear</button>
              <button className="small danger-text" onClick={() => {
                if (window.confirm(`Excluir a cena "${target.name}"? Músicas que usam ela voltam para o Padrão.`)) {
                  send({ type: 'lyricsSceneDelete', id: target.id })
                  setStyleTarget('')
                }
              }}>Excluir</button>
            </>
          )}
        </div>

        {editedStyle && <StylePanel style={editedStyle} fonts={fonts} onChange={setStyle} />}
      </section>
    </div>
  )
}

export function StylePanel({ style, fonts, onChange }: { style: LyricStyle; fonts: string[]; onChange: (p: Partial<LyricStyle>) => void }) {
  return (
    <>
      <label>Fonte <output />
        <select value={style.fontFamily} onChange={(e) => onChange({ fontFamily: e.target.value })}>
          {(fonts.includes(style.fontFamily) ? fonts : [style.fontFamily, ...fonts]).map((f) => <option key={f}>{f}</option>)}
        </select>
      </label>
      <FontsBox current={style.fontFamily} onUse={(f) => onChange({ fontFamily: f })} />
      <label>Tamanho <output>{Math.round(style.fontSize)}</output>
        <input type="range" min={24} max={200} step={1} value={style.fontSize} onChange={(e) => onChange({ fontSize: Number(e.target.value) })} />
      </label>
      <label>Posição <output />
        <select value={style.position} onChange={(e) => onChange({ position: e.target.value as LyricStyle['position'] })}>
          <option value="top">Em cima</option>
          <option value="center">No meio</option>
          <option value="bottom">Embaixo</option>
        </select>
      </label>
      <label>Alinhamento <output />
        <select value={style.align ?? 'center'} onChange={(e) => onChange({ align: e.target.value as LyricStyle['align'] })}>
          <option value="left">Esquerda</option>
          <option value="center">Centro</option>
          <option value="right">Direita</option>
        </select>
      </label>
      <label title="Curva a frase inteira como se ela contornasse uma bola. Aparece no telão; a lista de slides continua reta.">Contornar bola <output>{Math.round((style.sphere ?? 0) * 100)}%</output>
        <input type="range" min={0} max={1} step={0.05} value={style.sphere ?? 0} onChange={(e) => onChange({ sphere: Number(e.target.value) })} />
      </label>
      <label>Margem <output>{Math.round(style.margin)}</output>
        <input type="range" min={0} max={400} step={5} value={style.margin} onChange={(e) => onChange({ margin: Number(e.target.value) })} />
      </label>
      <div className="style-row">
        <label className="check"><input type="checkbox" checked={style.bold} onChange={(e) => onChange({ bold: e.target.checked })} /> Negrito</label>
        <label className="check"><input type="checkbox" checked={!!style.italic} onChange={(e) => onChange({ italic: e.target.checked })} /> Itálico</label>
        <label className="check"><input type="checkbox" checked={style.uppercase} onChange={(e) => onChange({ uppercase: e.target.checked })} /> MAIÚSCULAS</label>
        <label className="check"><input type="checkbox" checked={style.shadow} onChange={(e) => onChange({ shadow: e.target.checked })} /> Sombra</label>
      </div>
      <div className="style-row">
        <label className="color">Texto <ColorInput value={style.color} onChange={(e) => onChange({ color: e.target.value })} /></label>
        <label className="color">Contorno <ColorInput value={style.outlineColor} onChange={(e) => onChange({ outlineColor: e.target.value })} /></label>
      </div>
      <label>Contorno <output>{style.outlineWidth.toFixed(0)}</output>
        <input type="range" min={0} max={20} step={1} value={style.outlineWidth} onChange={(e) => onChange({ outlineWidth: Number(e.target.value) })} />
      </label>
      <div className="style-row">
        <label className="check"><input type="checkbox" checked={style.box} onChange={(e) => onChange({ box: e.target.checked })} /> Caixa atrás do texto</label>
        {style.box && <label className="color"><ColorInput value={style.boxColor} onChange={(e) => onChange({ boxColor: e.target.value })} /></label>}
      </div>
      {style.box && (
        <label>Opacidade da caixa <output>{Math.round(style.boxOpacity * 100)}%</output>
          <input type="range" min={0} max={1} step={0.01} value={style.boxOpacity} onChange={(e) => onChange({ boxOpacity: Number(e.target.value) })} />
        </label>
      )}
      <label>Transição do slide <output />
        <select value={style.transition ?? 'fade'} onChange={(e) => onChange({ transition: e.target.value })}>
          {SLIDE_TRANSITIONS.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
        </select>
      </label>
      <label>Duração <output>{style.fadeMs} ms</output>
        <input type="range" min={0} max={1500} step={50} value={style.fadeMs} onChange={(e) => onChange({ fadeMs: Number(e.target.value) })} />
      </label>
    </>
  )
}

function SongEditor({ song, onSave, onCancel }: { song: Song; onSave: (s: Song) => void; onCancel: () => void }) {
  const [draft, setDraft] = useState(song)
  const count = splitSlides(draft.text).length
  return (
    <div className="song-editor">
      <h2>{song.title ? 'Editar música' : 'Nova música'}</h2>
      <input className="name" placeholder="Título" value={draft.title} onChange={(e) => setDraft({ ...draft, title: e.target.value })} />
      <input className="name" placeholder="Artista / ministério (opcional)" value={draft.artist} onChange={(e) => setDraft({ ...draft, artist: e.target.value })} />
      <textarea rows={18} value={draft.text} onChange={(e) => setDraft({ ...draft, text: e.target.value })}
        placeholder={'[Verso 1]\nPrimeira linha do slide\nSegunda linha do slide\n\n[Refrão]\nUma linha em branco começa outro slide'} />
      <p className="meta">{count} slide(s). Linha em branco separa os slides; <code>[Refrão]</code> na primeira linha dá nome à seção (não aparece no telão). Para formatar um slide ou trecho, salve e use o ✎ do slide.</p>
      <div className="row">
        <button className="active" onClick={() => onSave(draft)}>Salvar</button>
        <button onClick={onCancel}>Cancelar</button>
      </div>
    </div>
  )
}

const SIZES = [['70%', 'Menor'], ['85%', 'Pouco menor'], ['115%', 'Pouco maior'], ['130%', 'Maior'], ['160%', 'Bem maior']]

/** Editor de um slide só: texto com barra de formatação, cena do slide e ajustes que valem só aqui. */
const PICK_FILE = '\u0000arquivo'

/** Escolha do fundo: um clip do grid pelo nome ou uma imagem/vídeo do computador. Nome que sumiu do grid continua aparecendo, marcado. */
function BackgroundSelect({ value, choices, emptyLabel, onChange }: {
  value: string | null; choices: ReturnType<typeof backgroundChoices>; emptyLabel: string; onChange: (v: string | null) => void
}) {
  const file = isFileBackground(value)
  const missing = value && !file && !choices.some((c) => normalize(c.name) === normalize(value))
  const dup = choices.find((c) => value && !file && normalize(c.name) === normalize(value) && c.count > 1)
  // imagem ou vídeo do computador: o VJesus abre a janela de escolher arquivo e devolve o caminho
  const waiting = useRef<(() => void) | null>(null)
  useEffect(() => () => waiting.current?.(), [])
  const pickFile = () => {
    waiting.current?.()
    const id = newId()
    const off = onMessage((m) => {
      if (m.type === 'lyricsBackgroundPicked' && m.requestId === id) { off(); waiting.current = null; onChange(m.path) }
    })
    waiting.current = off
    send({ type: 'lyricsPickBackground', requestId: id })
  }
  return (
    <>
      <select value={value ?? ''} onChange={(e) => { if (e.target.value === PICK_FILE) pickFile(); else onChange(e.target.value || null) }}>
        <option value="">{emptyLabel}</option>
        {file && <option value={value!}>📁 {backgroundLabel(value!)} (imagem/vídeo do computador)</option>}
        <option value={PICK_FILE}>📁 Escolher imagem ou vídeo do computador…</option>
        {choices.length > 0 && <option disabled>── clips do grid ──</option>}
        {choices.map((c) => <option key={c.name} value={c.name}>{c.name} ({c.where}){c.count > 1 ? ` · ${c.count} com esse nome` : ''}</option>)}
        {missing && <option value={value!}>{value} (não está no grid)</option>}
      </select>
      {file && <span className="meta" title={value!}>vai junto para a pasta de mídia do projeto ao salvar</span>}
      {missing && <span className="warn-text">não há clip "{value}" no grid</span>}
      {dup && <span className="warn-text">há {dup.count} clips com esse nome: entra o primeiro (renomeie para escolher)</span>}
    </>
  )
}

function SlideEditor({ index, slide, scenes, fonts, songSceneName, songBackground, backgrounds, same, twins, onSave, onCancel }: {
  index: number
  slide: Slide
  scenes: LyricScene[]
  fonts: string[]
  songSceneName: string
  songBackground: string | null
  backgrounds: ReturnType<typeof backgroundChoices>
  /** outros slides com a mesma letra (refrão que repete) */
  same: number[]
  /** todos os slides com a mesma letra, inclusive os de formatação própria */
  twins: number[]
  onSave: (s: Slide, project: boolean, copy: { targets: number[]; look: boolean } | null) => void
  onCancel: () => void
}) {
  const [draft, setDraft] = useState<Slide>(slide)
  // refrão que repete: aplicar a mesma formatação nos slides com a mesma letra (lembrado neste computador)
  const [copySame, setCopySame] = useState(() => { try { return localStorage.getItem('letras.iguais.texto') !== '0' } catch { return true } })
  const [copyLook, setCopyLook] = useState(() => { try { return localStorage.getItem('letras.iguais.tudo') === '1' } catch { return false } })
  const remember = (k: string, v: boolean) => { try { localStorage.setItem(k, v ? '1' : '0') } catch { /* sem armazenamento */ } }
  // quais dos iguais recebem (dá para desmarcar um, ex.: o último refrão diferente)
  const [skip, setSkip] = useState<Set<number>>(new Set())
  const targets = draft.own ? [] : same.filter((j) => !skip.has(j))
  const copy = targets.length > 0 && copySame ? { targets, look: copyLook } : null
  const sameList = targets.map((j) => j + 1).join(', ')
  const ownTwins = twins.filter((j) => !same.includes(j))
  const [color, setColor] = useState('#FFCC00')
  const [animType, setAnimType] = useState('balancar')
  const [animIntensity, setAnimIntensity] = useState(1)
  const [animSpeed, setAnimSpeed] = useState(0.6)
  const [wordFont, setWordFont] = useState('')
  const area = useRef<HTMLTextAreaElement>(null)
  const o = draft.overrides
  const setOverride = (k: string, v: string) => {
    const next = { ...o }
    if (v === '') delete next[k]; else next[k] = v
    setDraft({ ...draft, overrides: next })
  }

  // envolve o trecho selecionado com a marcação
  const wrap = (open: string, close: string) => {
    const el = area.current
    if (!el) return
    const { selectionStart: a, selectionEnd: b, value } = el
    if (a === b) { window.alert('Selecione o trecho do texto que você quer formatar.'); return }
    const text = value.slice(0, a) + open + value.slice(a, b) + close + value.slice(b)
    setDraft({ ...draft, text })
    requestAnimationFrame(() => { el.focus(); el.setSelectionRange(a + open.length, b + open.length) })
  }

  return (
    <div className="slide-editor">
      <h2>Slide {index + 1}{draft.label && ` · ${draft.label}`}</h2>

      <div className="format-bar">
        <button className="small" title="Negrito" onClick={() => wrap('<b>', '</b>')}><b>N</b></button>
        <button className="small" title="Itálico" onClick={() => wrap('<i>', '</i>')}><i>I</i></button>
        <button className="small" title="Sublinhado" onClick={() => wrap('<u>', '</u>')}><u>S</u></button>
        <span className="sep" />
        <ColorInput value={color} onChange={(e) => setColor(e.target.value)} title="Cor do trecho" />
        <button className="small" onClick={() => wrap(`<cor ${color.toUpperCase()}>`, '</cor>')}>Aplicar cor</button>
        <span className="sep" />
        <select value="" onChange={(e) => { if (e.target.value) wrap(`<tam ${e.target.value}>`, '</tam>') }}>
          <option value="">Tamanho do trecho…</option>
          {SIZES.map(([v, l]) => <option key={v} value={v}>{l} ({v})</option>)}
        </select>
        <span className="sep" />
        <select value={animType} onChange={(e) => setAnimType(e.target.value)} title="Animação do trecho">
          {WORD_ANIMS.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
        </select>
        <label className="mini">força <input type="range" min={0.2} max={3} step={0.1} value={animIntensity} onChange={(e) => setAnimIntensity(Number(e.target.value))} /></label>
        <label className="mini">velocidade <input type="range" min={0.2} max={3} step={0.1} value={animSpeed} onChange={(e) => setAnimSpeed(Number(e.target.value))} /></label>
        <button className="small" onClick={() => wrap(`<anim ${animType} ${animIntensity} ${animSpeed}>`, '</anim>')}>Animar trecho</button>
        <span className="sep" />
        <select value={wordFont} onChange={(e) => setWordFont(e.target.value)} title="Fonte do trecho" style={{ maxWidth: 170, fontFamily: wordFont ? `"${wordFont}"` : undefined }}>
          <option value="">Fonte do trecho…</option>
          {fonts.map((f) => <option key={f} value={f} style={{ fontFamily: `"${f}"` }}>{f}</option>)}
        </select>
        <button className="small" disabled={!wordFont} onClick={() => wrap(`<fonte ${wordFont}>`, '</fonte>')}>Aplicar fonte</button>
        <span className="sep" />
        <button className="small" title="Tira a formatação do trecho selecionado (ou do slide todo)" onClick={() => {
          const el = area.current
          if (!el) return
          const { selectionStart: a, selectionEnd: b, value } = el
          const text = a === b ? stripTags(value) : value.slice(0, a) + stripTags(value.slice(a, b)) + value.slice(b)
          setDraft({ ...draft, text })
        }}>Limpar formatação</button>
      </div>

      <textarea ref={area} rows={6} value={draft.text} onChange={(e) => setDraft({ ...draft, text: e.target.value })} />

      <div className="slide-preview"><RichText text={draft.text} animate /></div>

      <div className="slide-options">
        <label>Seção <output />
          <input className="name" value={draft.label ?? ''} placeholder="ex.: Refrão" onChange={(e) => setDraft({ ...draft, label: e.target.value || null })} />
        </label>
        <label>Cena deste slide <output />
          <select value={draft.scene ?? ''} onChange={(e) => setDraft({ ...draft, scene: e.target.value || null })}>
            <option value="">Igual à música ({songSceneName})</option>
            {scenes.map((s) => <option key={s.id} value={s.name}>{s.name}</option>)}
          </select>
        </label>
        <label>Fundo deste slide <output />
          <span className="row inline">
            <BackgroundSelect value={draft.background} choices={backgrounds} emptyLabel={`Igual à música (${songBackground ?? 'o do grid'})`}
              onChange={(background) => setDraft({ ...draft, background })} />
          </span>
        </label>
        <h3>Ajustes só deste slide (vazio = igual à cena)</h3>
        <label>Transição <output />
          <select value={o.transicao ?? ''} onChange={(e) => setOverride('transicao', e.target.value)}>
            <option value="">herdar</option>
            {SLIDE_TRANSITIONS.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
          </select>
        </label>
        <label>Duração (ms) <output />
          <input className="name" type="number" min={0} max={5000} step={50} placeholder="herdar" value={o.duracao ?? ''} onChange={(e) => setOverride('duracao', e.target.value)} />
        </label>
        <label>Tamanho <output />
          <input className="name" type="number" min={12} max={300} placeholder="herdar" value={o.tamanho ?? ''} onChange={(e) => setOverride('tamanho', e.target.value)} />
        </label>
        <label>Cor do texto <output />
          <span className="row inline">
            <input type="checkbox" checked={!!o.cor} onChange={(e) => setOverride('cor', e.target.checked ? '#FFFFFF' : '')} />
            {o.cor && <ColorInput value={o.cor} onChange={(e) => setOverride('cor', e.target.value.toUpperCase())} />}
          </span>
        </label>
        <label>Posição <output />
          <select value={o.posicao ?? ''} onChange={(e) => setOverride('posicao', e.target.value)}>
            <option value="">herdar</option>
            <option value="cima">Em cima</option>
            <option value="meio">No meio</option>
            <option value="baixo">Embaixo</option>
          </select>
        </label>
        <label>Alinhamento <output />
          <select value={o.alinhamento ?? ''} onChange={(e) => setOverride('alinhamento', e.target.value)}>
            <option value="">herdar</option>
            <option value="esquerda">Esquerda</option>
            <option value="centro">Centro</option>
            <option value="direita">Direita</option>
          </select>
        </label>
        <label>Caixa atrás <output />
          <select value={o.caixa ?? ''} onChange={(e) => setOverride('caixa', e.target.value)}>
            <option value="">herdar</option>
            <option value="sim">Com caixa</option>
            <option value="nao">Sem caixa</option>
          </select>
        </label>
        {twins.length > 0 && (
          <div className="same-lyrics">
            <h3>🔁 Mesma letra {twins.length === 1 ? `do slide ${twins[0] + 1}` : `dos slides ${twins.map((j) => j + 1).join(', ')}`}</h3>
            <label className="check" title="Para um slide que repete mas deve ficar diferente (ex.: o último refrão)">
              <input type="checkbox" checked={!!draft.own} onChange={(e) => setDraft({ ...draft, own: e.target.checked || undefined })} />
              🔒 Formatação própria: este slide não recebe nem passa a formatação dos iguais
            </label>
            {!draft.own && same.length > 0 && (
              <>
                <label className="check">
                  <input type="checkbox" checked={copySame} onChange={(e) => { setCopySame(e.target.checked); remember('letras.iguais.texto', e.target.checked) }} />
                  Aplicar a formatação deste texto (cores, efeitos, tamanhos e fontes dos trechos) também nos slides:
                </label>
                {copySame && (
                  <span className="row inline same-targets">
                    {same.map((j) => (
                      <label key={j} className="check">
                        <input type="checkbox" checked={!skip.has(j)} onChange={(e) => {
                          const next = new Set(skip)
                          if (e.target.checked) next.delete(j); else next.add(j)
                          setSkip(next)
                        }} /> {j + 1}
                      </label>
                    ))}
                  </span>
                )}
                <label className="check">
                  <input type="checkbox" checked={copySame && copyLook} disabled={!copySame} onChange={(e) => { setCopyLook(e.target.checked); remember('letras.iguais.tudo', e.target.checked) }} />
                  Copiar também a cena, o fundo e os ajustes deste slide
                </label>
              </>
            )}
            <p className="meta">
              {ownTwins.length > 0 && `${ownTwins.length === 1 ? 'O slide' : 'Os slides'} ${ownTwins.map((j) => j + 1).join(', ')} ${ownTwins.length === 1 ? 'tem' : 'têm'} formatação própria e não muda${ownTwins.length === 1 ? '' : 'm'}. `}
              O nome da seção e os comandos de luz de cada slide não mudam. Se você mudar as palavras aqui, elas mudam nos marcados também.
            </p>
          </div>
        )}
        <h3>Ao entrar no ar (luz e outros sistemas)</h3>
        <OutActionsEditor what="slide" actions={draft.actions} onChange={(actions) => setDraft({ ...draft, actions })} />
      </div>

      <div className="row">
        <button className="active" onClick={() => onSave(draft, false, copy)}>{copy ? `Salvar (e nos slides ${sameList})` : 'Salvar'}</button>
        <button onClick={() => onSave(draft, true, copy)}>Salvar e projetar</button>
        <button onClick={onCancel}>Voltar</button>
      </div>
    </div>
  )
}
