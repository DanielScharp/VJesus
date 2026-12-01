import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { onMessage, send, type TrashItem } from './bridge'

const KIND: Record<TrashItem['kind'], string> = { song: 'Música', plan: 'Culto', deck: 'Aba' }

function when(iso: string) {
  const d = new Date(iso)
  return d.toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit' }) + ' ' + d.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' })
}

/** Menu → Lixeira: músicas, cultos, itens de culto e abas apagados nos últimos 30 dias, com "Recuperar". */
export function TrashDialog({ onClose }: { onClose: () => void }) {
  const [items, setItems] = useState<TrashItem[] | null>(null)
  const [days, setDays] = useState(30)
  useEffect(() => {
    const off = onMessage((m) => { if (m.type === 'trash') { setItems(m.items); setDays(m.days) } })
    send({ type: 'trashGet' })
    return off
  }, [])

  return createPortal(
    <div className="modal-back" onMouseDown={onClose}>
      <div className="modal perf-dialog" role="dialog" aria-modal="true" aria-labelledby="trash-title" onMouseDown={(e) => e.stopPropagation()}>
        <h3 id="trash-title">Lixeira</h3>
        <p className="meta">O que foi apagado fica aqui por {days} dias. “Recuperar” põe de volta: a música na biblioteca, o culto na lista de cultos e a aba no fim da grade.</p>
        {items === null && <p className="meta">Carregando…</p>}
        {items?.length === 0 && <p className="meta">A lixeira está vazia.</p>}
        {items && items.length > 0 && (
          <div className="perf-layers" role="list">
            {items.map((i) => (
              <div key={i.id} className="perf-layer" role="listitem">
                <span>{i.label}</span>
                <span className="meta">{KIND[i.kind] ?? i.kind} · apagado em {when(i.deletedAt)}</span>
                <button className="small" onClick={() => send({ type: 'trashRestore', id: i.id })}>Recuperar</button>
              </div>
            ))}
          </div>
        )}
        <div className="modal-actions">
          {items && items.length > 0 && (
            <button className="danger-text" onClick={() => { if (window.confirm('Esvaziar a lixeira? O que está nela não poderá mais ser recuperado.')) send({ type: 'trashEmpty' }) }}>Esvaziar</button>
          )}
          <button onClick={onClose}>Fechar</button>
        </div>
      </div>
    </div>,
    document.body,
  )
}
