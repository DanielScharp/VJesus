import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { onMessage, send } from './bridge'

const SIZES = [
  { value: 100, label: '100%', hint: 'Padrão' },
  { value: 125, label: '125%', hint: 'Notebook 1366×768 ou cabine longe da tela' },
  { value: 150, label: '150%', hint: 'Letras bem maiores; a grade mostra menos colunas de uma vez' },
]

/** Menu → Tamanho e contraste da tela: zoom da tela de controle e tema de alto contraste (salvos neste PC). */
export function AppearanceDialog({ onClose }: { onClose: () => void }) {
  const [scale, setScale] = useState(100)
  const [contrast, setContrast] = useState(() => document.documentElement.classList.contains('contraste'))
  useEffect(() => onMessage((m) => {
    if (m.type === 'appearance') { setScale(m.scale); setContrast(m.highContrast) }
  }), [])
  // pede o estado atual (o programa responde com 'appearance')
  useEffect(() => { send({ type: 'appearanceSet' }) }, [])

  return createPortal(
    <div className="modal-back" onMouseDown={onClose}>
      <div className="modal perf-dialog" role="dialog" aria-modal="true" aria-labelledby="look-title" onMouseDown={(e) => e.stopPropagation()}>
        <h3 id="look-title">Tamanho e contraste da tela</h3>
        <p className="meta">Só muda a tela de controle deste computador. O telão e o retorno ficam como estão.</p>

        <h4 className="perf-sub">Tamanho</h4>
        <div className="perf-modes" role="radiogroup" aria-label="Tamanho da tela de controle">
          {SIZES.map((s) => (
            <label key={s.value} className={`perf-mode ${scale === s.value ? 'on' : ''}`}>
              <input type="radio" name="scale" checked={scale === s.value} onChange={() => send({ type: 'appearanceSet', scale: s.value })} />
              <span><b>{s.label}</b><small>{s.hint}</small></span>
            </label>
          ))}
        </div>

        <h4 className="perf-sub">Contraste</h4>
        <label className={`perf-low ${contrast ? 'on' : ''}`}>
          <input type="checkbox" checked={contrast} onChange={(e) => send({ type: 'appearanceSet', highContrast: e.target.checked })} />
          <span>
            <b>Alto contraste</b>
            <small>Fundo preto, texto branco, bordas mais fortes e o item em foco bem marcado. Ajuda em cabine escura e para quem enxerga pouco.</small>
          </span>
        </label>

        <div className="modal-actions"><button onClick={onClose}>Fechar</button></div>
      </div>
    </div>,
    document.body,
  )
}
