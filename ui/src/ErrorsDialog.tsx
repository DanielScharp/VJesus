import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { onMessage, send, type ErrorGroup, type ErrorsState } from './bridge'

const LEVEL: Record<ErrorGroup['level'], string> = { fatal: 'Queda', error: 'Erro', warning: 'Travou' }

function when(iso: string | null) {
  if (!iso) return ''
  const d = new Date(iso)
  return d.toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit' }) + ' ' + d.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' })
}
const clock = (iso: string) => new Date(iso).toLocaleTimeString('pt-BR')

/** O que é mandado ao desenvolvedor, para a pessoa decidir sabendo. */
export const REMOTE_WHAT = 'Vai só o erro (o motivo e onde no programa), as últimas ações na tela de controle, o que estava no ar (nomes dos clips e da música), a versão e dados do computador (Windows, memória, placa de vídeo). O nome do usuário do Windows e do computador são tirados, e nenhum arquivo, letra ou vídeo é enviado.'

/** Menu → Erros e travamentos: os problemas deste computador, agrupados, com o que estava sendo feito antes de cada um. */
export function ErrorsDialog({ onClose }: { onClose: () => void }) {
  const [st, setSt] = useState<ErrorsState | null>(null)
  const [open, setOpen] = useState<string | null>(null)
  const [copied, setCopied] = useState(false)
  useEffect(() => {
    const off = onMessage((m) => {
      if (m.type === 'errors') setSt(m)
      if (m.type === 'errorsReport') navigator.clipboard?.writeText(m.text).then(() => { setCopied(true); setTimeout(() => setCopied(false), 2500) }, () => {})
    })
    send({ type: 'errorsGet' })
    send({ type: 'errorsSeen' })
    return off
  }, [])

  const groups = st?.groups ?? []
  const seen = st ? new Date(st.seenUntil).getTime() : 0
  const r = st?.remote

  return createPortal(
    <div className="modal-back" onMouseDown={onClose}>
      <div className="modal perf-dialog errors-dialog" role="dialog" aria-modal="true" aria-labelledby="errors-title" onMouseDown={(e) => e.stopPropagation()}>
        <h3 id="errors-title">Erros e travamentos</h3>
        <p className="meta">Tudo o que deu errado neste computador fica anotado aqui, com o motivo, o que estava sendo feito e o que estava no telão. Para pedir ajuda, use “Salvar relatório” e mande o arquivo para quem cuida do VJesus.</p>
        {st === null && <p className="meta">Carregando…</p>}
        {st && groups.length === 0 && <p className="meta">Nenhum erro anotado. 🙌</p>}
        {groups.length > 0 && (
          <p className="meta">{st!.total} ocorrência{st!.total === 1 ? '' : 's'} de {groups.length} problema{groups.length === 1 ? '' : 's'} diferente{groups.length === 1 ? '' : 's'}. Os que se repetem aparecem uma vez só, com a contagem.</p>
        )}
        <div className="errors-list" role="list">
          {groups.map((g) => {
            const isOpen = open === g.fingerprint
            const isNew = new Date(g.last).getTime() > seen
            return (
              <div key={g.fingerprint} className={`errors-item lvl-${g.level}`} role="listitem">
                <button className="errors-head" onClick={() => setOpen(isOpen ? null : g.fingerprint)} aria-expanded={isOpen}>
                  <span className={`perf-tag errors-level lvl-${g.level}`}>{LEVEL[g.level] ?? g.level}</span>
                  <span className="errors-title">{g.title}</span>
                  {isNew && <span className="perf-tag gpu">novo</span>}
                  <span className="meta">{g.count > 1 ? `${g.count}× · ` : ''}{when(g.last)}</span>
                </button>
                {isOpen && (
                  <div className="errors-body">
                    <p className="meta">
                      Parte do programa: <b>{g.where}</b> · versão {g.latest.version}{g.versions.length > 1 ? ` (também em ${g.versions.filter((v) => v !== g.latest.version).join(', ')})` : ''}
                      {g.count > 1 && ` · primeira vez em ${when(g.first)}`}
                    </p>
                    {g.latest.live && <p className="meta">No ar: {g.latest.live}</p>}
                    {g.latest.actions.length > 0 && (
                      <>
                        <h4>O que estava sendo feito (a última ação por último)</h4>
                        <ol className="errors-actions">
                          {g.latest.actions.map((a, i) => <li key={i}><span className="meta">{clock(a.time)}</span> {a.text}{a.count > 1 ? ` (×${a.count})` : ''}</li>)}
                        </ol>
                      </>
                    )}
                    {g.latest.details && <><h4>Detalhes técnicos</h4><pre className="errors-details">{g.latest.details}</pre></>}
                    {g.latest.system && <p className="meta">Computador: {g.latest.system}</p>}
                  </div>
                )}
              </div>
            )
          })}
        </div>

        {r?.configured && (
          <div className="errors-remote">
            <label className={`perf-low ${r.on ? 'on' : ''}`}>
              <input type="checkbox" checked={r.on === true} onChange={(e) => send({ type: 'errorsRemote', on: e.target.checked })} />
              <span>
                <b>Mandar os erros automaticamente para o desenvolvedor</b>
                <small>{REMOTE_WHAT} Sem internet, guarda e manda depois.</small>
              </span>
            </label>
            <p className="meta">
              Código deste computador: {r.id}
              {r.on && r.lastSent && ` · último envio ${when(r.lastSent)}`}
              {r.on && r.pending > 0 && ` · ${r.pending} esperando para ir`}
            </p>
            {r.on && r.lastError && <p className="warn-text">{r.lastError}</p>}
          </div>
        )}

        <div className="modal-actions errors-actions-row">
          {groups.length > 0 && <button className="danger-text" onClick={() => { if (window.confirm('Apagar a lista de erros deste computador?')) send({ type: 'errorsClear' }) }}>Limpar</button>}
          <button onClick={() => send({ type: 'errorsTest' })} title="Anota um erro de mentira para conferir esta lista e, com o envio ligado, se ele chega ao desenvolvedor">Gerar erro de teste</button>
          <button onClick={() => send({ type: 'errorsFolder' })} title={st?.folder}>Abrir pasta</button>
          {groups.length > 0 && <button onClick={() => send({ type: 'errorsReport' })}>{copied ? 'Copiado ✔' : 'Copiar relatório'}</button>}
          {r?.on && r.pending > 0 && <button onClick={() => send({ type: 'errorsSendNow' })}>Enviar agora</button>}
          <button onClick={() => send({ type: 'errorsExport' })} title="Salva um .zip na Área de Trabalho para mandar por WhatsApp ou e-mail">Salvar relatório</button>
          <button onClick={onClose}>Fechar</button>
        </div>
      </div>
    </div>,
    document.body,
  )
}

/**
 * Pergunta uma vez se pode mandar os erros ao desenvolvedor. Fica num canto, não atrapalha o culto e some
 * com qualquer resposta (dá para mudar depois em Menu → Erros e travamentos).
 */
export function ErrorsConsent() {
  const [ask, setAsk] = useState(false)
  const [more, setMore] = useState(false)
  useEffect(() => onMessage((m) => { if (m.type === 'errorsBadge') setAsk(m.ask) }), [])
  if (!ask) return null
  const answer = (on: boolean) => { send({ type: 'errorsRemote', on }); setAsk(false) }
  return (
    <div className="errors-consent" role="dialog" aria-label="Enviar erros ao desenvolvedor">
      <b>Ajude a deixar o VJesus sem erros</b>
      <span>Quando der algum erro, o VJesus pode avisar o desenvolvedor sozinho, para ele corrigir sem você precisar explicar.</span>
      {more && <small>{REMOTE_WHAT}</small>}
      <div className="row">
        <button onClick={() => answer(true)}>Pode mandar</button>
        <button onClick={() => answer(false)}>Não mandar</button>
        {!more && <button className="small" onClick={() => setMore(true)}>O que é mandado?</button>}
      </div>
    </div>
  )
}
