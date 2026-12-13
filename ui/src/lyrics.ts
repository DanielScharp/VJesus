// Formato das letras — mesma regra de Lyrics.Slides (C#):
// linha em branco separa slides; no começo de cada slide podem vir
//   [Refrão]                                   rótulo da seção (não vai para o telão)
//   {cena: Destaque}                           cena só deste slide
//   {estilo: tamanho=110; cor=#FFCC00; ...}    ajustes só deste slide
//   {fundo: Céu azul}                          fundo só deste slide (nome de um clip do grid)
//   {fundo: C:\Fundos\ceu.mp4}                 ...ou uma imagem/vídeo do computador (LyricsMedia no C#)
//   {iguais: não}                              formatação própria: não recebe nem passa a dos slides com a mesma letra
//   {ma2: Go Executor 1.1} {osc: /x 1} {midi: nota 60}   comandos para outros sistemas ao entrar no ar
// e dentro do texto: <b> <i> <u> <cor #RRGGBB> <tam 130%> formatam trechos.

export type SlideOverrides = Record<string, string>
/** actions: "ma2: Go Executor 1.1", "osc: /cue 1", "midi: nota 60" (mandados quando o slide entra no ar) */
export type Slide = { label: string | null; scene: string | null; overrides: SlideOverrides; text: string; actions: string[]
  /** fundo só deste slide (nome de um clip do grid ou caminho de imagem/vídeo); null = o da música */
  background: string | null
  /** formatação própria: fica fora do grupo de slides com a mesma letra (não recebe a formatação deles) */
  own?: boolean
  /** slide vazio automático do fim da música (não existe no texto; veja withEndBlank) */
  endBlank?: boolean }

/** Tipos de comando para outros sistemas (mesma regra de OutActions.NormalizeKind no C#). */
export function actionKind(raw: string): 'ma2' | 'osc' | 'midi' | null {
  const k = normalize(raw.trim()).replace(/\s+/g, '')
  if (['ma2', 'ma', 'grandma2', 'grandma', 'gma2'].includes(k)) return 'ma2'
  if (k === 'osc' || k === 'midi') return k
  return null
}

/** "ma2: Go Executor 1.1" → ['ma2', 'Go Executor 1.1'] */
export function splitAction(action: string): ['ma2' | 'osc' | 'midi', string] | null {
  const i = action.indexOf(':')
  if (i <= 0) return null
  const kind = actionKind(action.slice(0, i))
  const cmd = action.slice(i + 1).trim()
  return kind && cmd ? [kind, cmd] : null
}

const LABEL = /^\s*\[(.+?)\]\s*$/
const DIRECTIVE = /^\s*\{\s*([^:}]+?)\s*:\s*([^}]*)\}\s*$/

export function normalize(s: string) {
  return s.normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase()
}

/** Blocos brutos separados por linha em branco (inclusive os sem texto). */
function splitBlocks(text: string): string[] {
  return text.replace(/\r\n/g, '\n').split(/\n\s*\n/)
}

export function parseBlock(block: string): Slide | null {
  const lines = block.split('\n').map((l) => l.trimEnd()).filter((l) => l.length > 0)
  let label: string | null = null
  let scene: string | null = null
  const overrides: SlideOverrides = {}
  const actions: string[] = []
  let background: string | null = null
  let own = false
  while (lines.length > 0) {
    let m: RegExpExecArray | null
    if ((m = LABEL.exec(lines[0]))) label = m[1]
    else if ((m = DIRECTIVE.exec(lines[0]))) {
      const key = normalize(m[1].trim())
      if (key === 'cena') scene = m[2].trim()
      else if (key === 'fundo') background = m[2].trim() || null
      else if (key === 'iguais') own = ['nao', 'n', 'false', '0', 'off', 'propria'].includes(normalize(m[2].trim()))
      else if (actionKind(key)) { if (m[2].trim()) actions.push(`${actionKind(key)}: ${m[2].trim()}`) }
      else if (key === 'estilo')
        for (const part of m[2].split(';')) {
          const [k, ...v] = part.split('=')
          if (k.trim() && v.length) overrides[k.trim()] = v.join('=').trim()
        }
    } else break
    lines.shift()
  }
  if (lines.length === 0) return null
  return { label, scene, overrides, text: lines.join('\n'), actions, background, ...(own ? { own } : {}) }
}

export function splitSlides(text: string): Slide[] {
  return splitBlocks(text).map(parseBlock).filter((s): s is Slide => s !== null)
}

/** Slide sem nada para ler (só espaço, pontuação ou marcação): já serve de tela vazia. */
export function isBlankSlideText(text: string): boolean {
  return !/[\p{L}\p{N}]/u.test(stripTags(text))
}

/**
 * Toda música termina num slide vazio: muita gente tira a letra do telão indo para um slide em branco
 * (em vez de F9/Esc). Ele não está no texto da música; aparece só na lista e no telão (mesma regra de
 * LyricsLibrary.Slides no C#). Se o último slide já é vazio, não põe outro.
 */
export function withEndBlank(slides: Slide[]): Slide[] {
  if (slides.length === 0 || isBlankSlideText(slides[slides.length - 1].text)) return slides
  return [...slides, { label: null, scene: null, overrides: {}, text: '', actions: [], background: null, endBlank: true }]
}

export function serializeSlide(s: Slide): string {
  const lines: string[] = []
  if (s.label) lines.push(`[${s.label}]`)
  if (s.scene) lines.push(`{cena: ${s.scene}}`)
  if (s.own) lines.push('{iguais: não}')
  if (s.background) lines.push(`{fundo: ${s.background.replace(/[{}\n]/g, ' ').trim()}}`)
  const o = Object.entries(s.overrides).filter(([, v]) => v !== '')
  if (o.length) lines.push(`{estilo: ${o.map(([k, v]) => `${k}=${v}`).join('; ')}}`)
  for (const a of s.actions ?? []) {
    const sp = splitAction(a)
    if (sp) lines.push(`{${sp[0]}: ${sp[1].replace(/[{}\n]/g, ' ').trim()}}`)
  }
  lines.push(s.text.trim())
  return lines.join('\n')
}

/** Troca o slide de número <index> na letra, mantendo o resto do texto como está. */
export function replaceSlide(text: string, index: number, slide: Slide): string {
  const blocks = splitBlocks(text)
  let n = -1
  for (let i = 0; i < blocks.length; i++) {
    if (parseBlock(blocks[i]) === null) continue
    if (++n === index) { blocks[i] = serializeSlide(slide); break }
  }
  return blocks.map((b) => b.trim()).filter(Boolean).join('\n\n')
}

/** Texto sem marcações (para busca e prévias simples). */
export function stripTags(text: string) {
  return text.replace(/<\/?(b|i|u|cor|tam|anim|fonte)(\s+[^>]*)?>/gi, '')
}

/** Transições de slide (mesmos nomes do motor). */
export const SLIDE_TRANSITIONS: [string, string][] = [
  ['fade', 'Fade (suave)'], ['corte', 'Corte seco'], ['subir', 'Subir'], ['descer', 'Descer'],
  ['esquerda', 'Entrar pela direita'], ['direita', 'Entrar pela esquerda'], ['zoom', 'Zoom (crescer)'],
  ['aproximar', 'Aproximar (diminuir)'], ['palavra', 'Palavra por palavra'], ['linha', 'Linha por linha'],
  ['maquina', 'Máquina de escrever'],
]

/** Animações de trecho (<anim tipo intensidade velocidade>). */
export const WORD_ANIMS: [string, string][] = [
  ['balancar', 'Balançar'], ['flutuar', 'Flutuar'], ['pulsar', 'Pulsar'], ['onda', 'Onda'],
  ['brilhar', 'Brilhar'], ['tremer', 'Tremer'], ['piscar', 'Piscar'], ['girar', 'Girar'],
  ['ondular', 'Ondular letras'], ['oculos3d', 'Óculos 3D (tremendo)'],
]

export type RichAnim = { type: string; intensity: number; speed: number }
export type RichRun = { text: string; bold: boolean; italic: boolean; underline: boolean; color: string | null; scale: number; anim: RichAnim | null; font: string | null }

/** Lê as marcações de trecho em pedaços com formatação (para a prévia dos slides na UI). */
export function parseRich(text: string): RichRun[] {
  const runs: RichRun[] = []
  let bold = false, italic = false, underline = false
  let color: string | null = null, scale = 1
  let anim: RichAnim | null = null
  let font: string | null = null
  const fonts: (string | null)[] = []
  const colors: (string | null)[] = [], scales: number[] = [], anims: (RichAnim | null)[] = []
  const re = /<(\/?)(b|i|u|cor|tam|anim|fonte)(?:\s+([^>]*))?>/gi
  let pos = 0
  let m: RegExpExecArray | null
  const emit = (s: string) => { if (s) runs.push({ text: s, bold, italic, underline, color, scale, anim, font }) }
  while ((m = re.exec(text))) {
    emit(text.slice(pos, m.index))
    pos = m.index + m[0].length
    const close = m[1] === '/'
    const arg = (m[3] ?? '').trim()
    switch (m[2].toLowerCase()) {
      case 'b': bold = !close; break
      case 'i': italic = !close; break
      case 'u': underline = !close; break
      case 'cor': if (close) color = colors.pop() ?? null; else { colors.push(color); color = arg } break
      case 'tam':
        if (close) scale = scales.pop() ?? 1
        else { scales.push(scale); const v = parseFloat(arg); if (!isNaN(v)) scale = arg.endsWith('%') ? v / 100 : v }
        break
      case 'fonte': if (close) font = fonts.pop() ?? null; else { fonts.push(font); font = arg.replace(/"/g, '') || null } break
      case 'anim':
        if (close) anim = anims.pop() ?? null
        else {
          anims.push(anim)
          const [t, i, s] = arg.split(/\s+/)
          anim = { type: normalize(t || 'balancar'), intensity: parseFloat(i) || 1, speed: parseFloat(s) || 1 }
        }
        break
    }
  }
  emit(text.slice(pos))
  return runs
}

// ---------- organizar slides ----------

/** Linhas de texto de um slide, sem as vazias. */
function slideLines(s: Slide) { return s.text.split('\n').map((l) => l.trimEnd()).filter((l) => l.trim().length > 0) }

/** Pedaços de n linhas; o primeiro mantém o rótulo e os comandos (luz etc.); todos mantêm a cena, o fundo e os ajustes do slide. */
function chunk(s: Slide, n: number): Slide[] {
  const lines = slideLines(s)
  if (n <= 0 || lines.length <= n) return [s]
  const out: Slide[] = []
  for (let i = 0; i < lines.length; i += n)
    out.push({ label: i === 0 ? s.label : null, scene: s.scene, overrides: { ...s.overrides }, text: lines.slice(i, i + n).join('\n'), actions: i === 0 ? [...s.actions] : [], background: s.background, own: s.own })
  return out
}

/** A letra inteira com no máximo n linhas por slide (as estrofes são respeitadas: nunca junta duas). */
export function rechunkLyrics(text: string, n: number): string {
  return splitSlides(text).flatMap((s) => chunk(s, n)).map(serializeSlide).join('\n\n')
}

/** Divide um slide ao meio (ou em pedaços de n linhas, se n for dado). */
export function splitSlideAt(text: string, index: number, n?: number): string {
  const slides = splitSlides(text)
  const s = slides[index]
  if (!s) return text
  const size = n ?? Math.ceil(slideLines(s).length / 2)
  slides.splice(index, 1, ...chunk(s, Math.max(1, size)))
  return slides.map(serializeSlide).join('\n\n')
}

/** Junta um slide com o seguinte (o rótulo e os ajustes do primeiro ficam). */
export function mergeSlideWithNext(text: string, index: number): string {
  const slides = splitSlides(text)
  const a = slides[index], b = slides[index + 1]
  if (!a || !b) return text
  slides.splice(index, 2, { ...a, text: `${a.text}\n${b.text}` })
  return slides.map(serializeSlide).join('\n\n')
}

/** Quantas linhas tem o maior slide. */
export function maxLinesPerSlide(text: string) {
  return Math.max(0, ...splitSlides(text).map((s) => slideLines(s).length))
}

/** Clips do grid que podem ser fundo da letra (todas as abas; o clip Letras não conta), sem nomes repetidos. */
export function backgroundChoices(comp: { layers: { clips: ({ kind: string; name: string } | null)[] }[]; decks: { name: string; clips?: ({ kind: string; name: string } | null)[][] }[]; currentDeck: number } | null) {
  const out: { name: string; where: string; count: number }[] = []
  const add = (c: { kind: string; name: string } | null | undefined, where: string) => {
    if (!c || c.kind === 'lyrics' || !c.name.trim()) return
    const same = out.find((o) => normalize(o.name.trim()) === normalize(c.name.trim()))
    if (same) same.count++; else out.push({ name: c.name.trim(), where, count: 1 })
  }
  if (!comp) return out
  comp.layers.forEach((l, li) => l.clips.forEach((c) => add(c, comp.decks[comp.currentDeck]?.name ?? `layer ${li + 1}`)))
  comp.decks.forEach((d, di) => { if (di !== comp.currentDeck) d.clips?.forEach((row) => row.forEach((c) => add(c, d.name))) })
  return out
}

// ---------- fundo que é um arquivo ----------

const MEDIA_EXT = ['.mp4', '.mov', '.m4v', '.mkv', '.avi', '.wmv', '.webm', '.mpg', '.mpeg', '.mxf', '.ts',
  '.png', '.jpg', '.jpeg', '.bmp', '.webp', '.gif', '.tif', '.tiff']

/** O fundo é uma imagem/vídeo do computador (tem pasta e extensão de mídia)? Senão é o nome de um clip do grid. Mesma regra de LyricsMedia.IsFile. */
export function isFileBackground(bg: string | null | undefined): boolean {
  const b = (bg ?? '').trim()
  if (!b || !/[\\/]/.test(b)) return false
  const dot = b.lastIndexOf('.')
  return dot > 0 && MEDIA_EXT.includes(b.slice(dot).toLowerCase())
}

/** Nome curto para mostrar: o do arquivo (sem pasta) ou o do clip. */
export function backgroundLabel(bg: string): string {
  return isFileBackground(bg) ? bg.trim().split(/[\\/]/).pop() ?? bg : bg
}

// ---------- slides com a mesma letra (refrão que repete) ----------

/** A letra do slide sem formatação, sem maiúsculas e sem pontuação: dois slides com a mesma chave são "a mesma letra". */
export function lyricKey(text: string): string {
  return stripTags(text).toLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim()
}

/**
 * Os outros slides com a mesma letra deste (índices). Os de formatação própria ({iguais: não}) ficam de fora,
 * a não ser com all = true (para o editor mostrar que eles existem).
 */
export function sameLyricSlides(slides: Slide[], index: number, all = false): number[] {
  const me = slides[index]
  const key = me ? lyricKey(me.text) : ''
  if (!key || (!all && me.own)) return []
  return slides.flatMap((s, i) => (i !== index && (all || !s.own) && lyricKey(s.text) === key ? [i] : []))
}

/** Grupos de slides com a mesma letra: índice → todos os índices do grupo (só para os que repetem). */
export function repeatGroups(slides: Slide[]): Map<number, number[]> {
  const byKey = new Map<string, number[]>()
  slides.forEach((s, i) => {
    if (s.own) return // formatação própria: fora do grupo
    const k = lyricKey(s.text)
    if (k) byKey.set(k, [...(byKey.get(k) ?? []), i])
  })
  const out = new Map<number, number[]>()
  for (const group of byKey.values()) if (group.length > 1) for (const i of group) out.set(i, group)
  return out
}

/** O slide b já tem a mesma formatação (e, se look, a mesma cena, fundo e ajustes) que a?  */
export function sameFormatting(a: Slide, b: Slide, look: boolean): boolean {
  if (a.text.trim() !== b.text.trim()) return false
  if (!look) return true
  return (a.scene ?? '') === (b.scene ?? '') && (a.background ?? '') === (b.background ?? '')
    && JSON.stringify(Object.entries(a.overrides).sort()) === JSON.stringify(Object.entries(b.overrides).sort())
}

/**
 * Copia a formatação de <source> para os slides <targets>: o texto formatado (cores, efeitos e tamanhos de trecho) e,
 * com look, também a cena, o fundo e os ajustes do slide. Rótulo e comandos de luz de cada slide ficam como estão.
 * O resto da letra não é mexido.
 */
export function copyFormatting(text: string, source: Slide, targets: number[], look: boolean): string {
  const want = new Set(targets)
  const blocks = splitBlocks(text)
  let n = -1
  for (let i = 0; i < blocks.length; i++) {
    const s = parseBlock(blocks[i])
    if (s === null) continue
    if (!want.has(++n) || s.own) continue // formatação própria nunca é trocada
    blocks[i] = serializeSlide({ ...s, text: source.text,
      ...(look ? { scene: source.scene, background: source.background, overrides: { ...source.overrides } } : {}) })
  }
  return blocks.map((b) => b.trim()).filter(Boolean).join('\n\n')
}
