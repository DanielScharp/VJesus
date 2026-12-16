import { useState } from 'react'
import { type ControlInfo, type LayerGroup, type StreamingInfo } from './bridge'
import { ControlPanel } from './ControlPanel'
import { HolyricsPanel } from './HolyricsPanel'
import { OutPanel } from './OutActions'
import { PhoneCameraPanel } from './PhoneCameraPanel'
import { StreamingPanel } from './StreamingPanel'

type Tab = 'remote' | 'phonecam' | 'osc' | 'midi' | 'holyrics' | 'ma2' | 'oscmidi' | 'stream'

/** Abas de Conexões, separadas pelo sentido: o que chega no VJesus (entrada) e o que ele manda (saída). */
const GROUPS: { title: string; hint: string; tabs: [Tab, string, string][] }[] = [
  {
    title: 'Entrada', hint: 'outros aparelhos controlando ou mandando conteúdo para o VJesus',
    tabs: [
      ['remote', 'Celular e rede', 'Controle pelo celular e páginas para outros computadores (telão, roteiro, letra para o OBS)'],
      ['phonecam', 'Câmera do celular', 'Usar a câmera de um celular no telão, pelo Wi-Fi ou pela internet (sem cabo)'],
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
      ['stream', 'OBS (Spout, NDI, link)', 'A imagem do VJesus para o OBS e outros programas, por Spout, NDI ou link: tudo, só a letra (fundo transparente) ou layers escolhidas'],
    ],
  },
]

const KEY = 'conexoes.aba'
const ALL = GROUPS.flatMap((g) => g.tabs.map((t) => t[0]))

export function ConnectionsDialog({ control, streaming, layerNames, groups, learn, onLearn, onClose }: {
  control: ControlInfo | null; streaming: StreamingInfo | null; layerNames: string[]; groups: LayerGroup[]
  learn: boolean; onLearn: (on: boolean) => void; onClose: () => void
}) {
  const [tab, setTab] = useState<Tab>(() => {
    try { const t = localStorage.getItem(KEY) as Tab | null; return t && ALL.includes(t) ? t : 'remote' } catch { return 'remote' }
  })
  const pick = (t: Tab) => { setTab(t); try { localStorage.setItem(KEY, t) } catch { /* sem armazenamento */ } }

  return (
    <div className="modal conn-dialog" onMouseDown={(e) => e.stopPropagation()}>
      <h3>Conexões</h3>
      <nav className="nav-tabs" role="tablist">
        {GROUPS.map((g) => (
          <div key={g.title} className="nav-group">
            <span className="nav-group-title" title={g.hint}>{g.title}</span>
            {g.tabs.map(([id, label, title]) => (
              <button key={id} role="tab" aria-selected={tab === id} className={`nav-tab ${tab === id ? 'active' : ''}`} title={title} onClick={() => pick(id)}>{label}</button>
            ))}
          </div>
        ))}
      </nav>
      <div className="conn-body">
        {(tab === 'remote' || tab === 'osc' || tab === 'midi') && <ControlPanel info={control} learn={learn} onLearn={onLearn} part={tab} />}
        {tab === 'holyrics' && <HolyricsPanel />}
        {tab === 'phonecam' && <PhoneCameraPanel />}
        {(tab === 'ma2' || tab === 'oscmidi') && <OutPanel key={tab} part={tab} />}
        {tab === 'stream' && (streaming ? <StreamingPanel info={streaming} layerNames={layerNames} groups={groups} /> : <p className="meta">Carregando…</p>)}
      </div>
      <div className="modal-actions"><button onClick={onClose}>Fechar</button></div>
    </div>
  )
}
