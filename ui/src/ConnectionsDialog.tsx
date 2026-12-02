import { useState } from 'react'
import { type ControlInfo, type StreamingInfo } from './bridge'
import { ControlPanel, StreamingPanel } from './ControlPanel'
import { HolyricsPanel } from './HolyricsPanel'
import { OutPanel } from './OutActions'

type Tab = 'remote' | 'osc' | 'midi' | 'holyrics' | 'ma2' | 'oscmidi' | 'stream'

/** Abas de Conexões, separadas pelo sentido: o que chega no VJesus (entrada) e o que ele manda (saída). */
const GROUPS: { title: string; hint: string; tabs: [Tab, string, string][] }[] = [
  {
    title: 'Entrada', hint: 'outros aparelhos controlando ou mandando conteúdo para o VJesus',
    tabs: [
      ['remote', 'Celular e rede', 'Controle pelo celular e páginas para outros computadores (telão, roteiro, letra para o OBS)'],
      ['osc', 'OSC / Companion', 'Stream Deck, Companion e TouchOSC mandando comandos para o VJesus'],
      ['midi', 'MIDI', 'Controlador, pad ou teclado MIDI (MIDI learn)'],
      ['holyrics', 'Holyrics', 'Mostrar no telão o que o Holyrics está projetando'],
    ],
  },
  {
    title: 'Saída', hint: 'o VJesus mandando comandos ou imagem para outros sistemas',
    tabs: [
      ['ma2', 'grandMA2', 'Slides e clips chamando executores da mesa de luz'],
      ['oscmidi', 'OSC e MIDI', 'Slides e clips mandando OSC ou MIDI'],
      ['stream', 'Spout e NDI', 'A imagem do VJesus para o OBS e outros programas'],
    ],
  },
]

const KEY = 'conexoes.aba'
const ALL = GROUPS.flatMap((g) => g.tabs.map((t) => t[0]))

export function ConnectionsDialog({ control, streaming, learn, onLearn, onClose }: {
  control: ControlInfo | null; streaming: StreamingInfo | null; learn: boolean; onLearn: (on: boolean) => void; onClose: () => void
}) {
  const [tab, setTab] = useState<Tab>(() => {
    try { const t = localStorage.getItem(KEY) as Tab | null; return t && ALL.includes(t) ? t : 'remote' } catch { return 'remote' }
  })
  const pick = (t: Tab) => { setTab(t); try { localStorage.setItem(KEY, t) } catch { /* sem armazenamento */ } }

  return (
    <div className="modal conn-dialog" onMouseDown={(e) => e.stopPropagation()}>
      <h3>Conexões</h3>
      <div className="conn-tabs">
        {GROUPS.map((g) => (
          <div key={g.title} className="conn-group" title={g.hint}>
            <span className="conn-group-title">{g.title}</span>
            <div className="row tabs">
              {g.tabs.map(([id, label, title]) => (
                <button key={id} className={`small ${tab === id ? 'active' : ''}`} title={title} onClick={() => pick(id)}>{label}</button>
              ))}
            </div>
          </div>
        ))}
      </div>
      <div className="conn-body">
        {(tab === 'remote' || tab === 'osc' || tab === 'midi') && <ControlPanel info={control} learn={learn} onLearn={onLearn} part={tab} />}
        {tab === 'holyrics' && <HolyricsPanel />}
        {(tab === 'ma2' || tab === 'oscmidi') && <OutPanel key={tab} part={tab} />}
        {tab === 'stream' && (streaming ? <StreamingPanel info={streaming} /> : <p className="meta">Carregando…</p>)}
      </div>
      <div className="modal-actions"><button onClick={onClose}>Fechar</button></div>
    </div>
  )
}
