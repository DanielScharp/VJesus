import { useSyncExternalStore, type ReactNode } from 'react'
import { onMessage, type LayerPlayback } from './bridge'

/**
 * Dados que chegam muitas vezes por segundo (imagem do telão ~15/s, posição dos vídeos 10/s, fps e uso do PC):
 * ficam fora do estado da tela principal. Só o pedacinho que mostra cada um se redesenha, e não a interface
 * inteira — em computador fraco isso era o maior gasto de processador da tela de controle.
 */
type Stats = { fps: number; cpu: number; ram: number; vram: number; vramInfo: string }
type Tempo = { bpm: number; beat: number }
type State = { preview: string | null; stagePreview: string | null; playback: LayerPlayback[]; tempo: Tempo; stats: Stats }
type Key = keyof State

const state: State = {
  preview: null,
  stagePreview: null,
  playback: [],
  tempo: { bpm: 120, beat: 0 },
  stats: { fps: 0, cpu: -1, ram: -1, vram: -1, vramInfo: '' },
}
const listeners: { [K in Key]: Set<() => void> } = {
  preview: new Set(), stagePreview: new Set(), playback: new Set(), tempo: new Set(), stats: new Set(),
}

function set<K extends Key>(key: K, value: State[K]) {
  state[key] = value
  listeners[key].forEach((fn) => fn())
}

// escuta desde o começo (o módulo é carregado junto com a tela), antes de qualquer componente aparecer
onMessage((msg) => {
  switch (msg.type) {
    case 'preview': set('preview', msg.data); break
    case 'stagePreview': set('stagePreview', msg.data); break
    case 'playback':
      set('playback', msg.layers)
      if (msg.bpm !== state.tempo.bpm || msg.beat !== state.tempo.beat) set('tempo', { bpm: msg.bpm, beat: msg.beat })
      break
    case 'stats':
      set('stats', { fps: msg.fps, cpu: msg.cpu ?? -1, ram: msg.ram ?? -1, vram: msg.vram ?? -1, vramInfo: msg.vramInfo ?? '' })
      break
  }
})

function subscribe(key: Key) {
  return (fn: () => void) => { listeners[key].add(fn); return () => { listeners[key].delete(fn) } }
}
const subs = {
  preview: subscribe('preview'), stagePreview: subscribe('stagePreview'), playback: subscribe('playback'),
  tempo: subscribe('tempo'), stats: subscribe('stats'),
}

/** Imagem do telão (data URL JPEG), ou null. */
export const usePreview = () => useSyncExternalStore(subs.preview, () => state.preview)
/** Imagem do telão para o retorno. */
export const useStagePreview = () => useSyncExternalStore(subs.stagePreview, () => state.stagePreview)
/** BPM e batida (chega junto com a posição dos vídeos). */
export const useTempo = () => useSyncExternalStore(subs.tempo, () => state.tempo)
/** FPS e uso de CPU/RAM/VRAM (uma vez por segundo). */
export const useStats = () => useSyncExternalStore(subs.stats, () => state.stats)
/** Posição do vídeo de uma layer: só quem mostra aquela layer se redesenha (e nada, enquanto ela está parada). */
export const usePlaybackLayer = (layer: number) => useSyncExternalStore(subs.playback, () => state.playback[layer] ?? null)
/** Leitura sem redesenhar (ex.: medir o tamanho da prévia num intervalo). */
export const getPreview = () => state.preview

/** A imagem do telão como &lt;img&gt;: só ela se redesenha a cada quadro. */
export function PreviewImg({ className, alt = '', fallback = null, stage = false }: { className?: string; alt?: string; fallback?: ReactNode; stage?: boolean }) {
  const src = useSyncExternalStore(stage ? subs.stagePreview : subs.preview, () => (stage ? state.stagePreview : state.preview))
  return src ? <img className={className} src={src} alt={alt} draggable={false} /> : <>{fallback}</>
}

/** A imagem do telão dentro de um SVG (editor de mapeamento), com um retângulo enquanto não há imagem. */
export function PreviewSvgImage({ width, height }: { width: number; height: number }) {
  const src = usePreview()
  return src ? <image href={src} width={width} height={height} preserveAspectRatio="none" /> : <rect width={width} height={height} className="bg" />
}
