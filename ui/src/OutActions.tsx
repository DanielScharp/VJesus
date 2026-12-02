import { useEffect, useState } from 'react'
import { onMessage, send, type OutInfo, type OutSettings } from './bridge'
import { splitAction } from './lyrics'

type Kind = 'ma2' | 'osc' | 'midi'
type Row = { kind: Kind; cmd: string }

const KIND_LABEL: Record<Kind, string> = { ma2: 'grandMA2', osc: 'OSC', midi: 'MIDI' }
const PLACEHOLDER: Record<Kind, string> = { ma2: 'Go Executor 1.1', osc: '/cue/go 1', midi: 'nota 60 canal 1' }

const toRows = (actions: string[] | null | undefined): Row[] =>
  (actions ?? []).map(splitAction).filter((a): a is [Kind, string] => a !== null).map(([kind, cmd]) => ({ kind, cmd }))
const toActions = (rows: Row[]) => rows.filter((r) => r.cmd.trim()).map((r) => `${r.kind}: ${r.cmd.trim()}`)

/**
 * Comandos que um slide de letra ou um clip do grid manda quando entra no ar: grandMA2 (linha de comando),
 * OSC ou MIDI. Atalhos montam os comandos mais comuns da MA2 (chamar o executor, passar a sequência...).
 */
export function OutActionsEditor({ actions, onChange, what }: { actions: string[] | null | undefined; onChange: (a: string[]) => void; what: 'slide' | 'clip' }) {
  const [rows, setRows] = useState<Row[]>(() => toRows(actions))
  const [exec, setExec] = useState('1.1')
  const [cue, setCue] = useState('1')
  // a lista mudou por fora (outro slide ou clip aberto, ou desfazer): recomeça dela
  const key = JSON.stringify(actions ?? [])
  const [seen, setSeen] = useState(key)
  if (seen !== key) { setSeen(key); setRows(toRows(actions)) }

  const commit = (next: Row[]) => { setRows(next); const a = toActions(next); if (JSON.stringify(a) !== key) onChange(a) }
  const add = (kind: Kind, cmd: string) => commit([...rows, { kind, cmd }])
  const ex = exec.trim() || '1.1'

  return (
    <div className="out-actions">
      <p className="meta">Quando {what === 'slide' ? 'este slide' : 'este clip'} entra no ar, o VJesus manda estes comandos (a mesa e as portas ficam em Conexões).</p>
      {rows.map((r, i) => (
        <div key={i} className="row out-action-row">
          <select value={r.kind} onChange={(e) => commit(rows.map((x, j) => (j === i ? { ...x, kind: e.target.value as Kind } : x)))}>
            {(Object.keys(KIND_LABEL) as Kind[]).map((k) => <option key={k} value={k}>{KIND_LABEL[k]}</option>)}
          </select>
          <input className="name" value={r.cmd} placeholder={PLACEHOLDER[r.kind]}
            onChange={(e) => setRows(rows.map((x, j) => (j === i ? { ...x, cmd: e.target.value } : x)))}
            onBlur={() => commit(rows)} onKeyDown={(e) => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur() }} />
          <button className="small" disabled={!r.cmd.trim()} title="Manda agora, para conferir na mesa" onClick={() => send({ type: 'outTest', action: `${r.kind}: ${r.cmd.trim()}` })}>Testar</button>
          <button className="small" title="Tirar este comando" onClick={() => commit(rows.filter((_, j) => j !== i))}>✕</button>
        </div>
      ))}
      <div className="row chips out-presets">
        <label className="mini">Executor <input className="name" style={{ width: 56 }} value={exec} onChange={(e) => setExec(e.target.value)} title="Página.executor na grandMA2 (ex.: 1.1 = página 1, executor 1)" /></label>
        <label className="mini">Cue <input className="name" style={{ width: 44 }} value={cue} onChange={(e) => setCue(e.target.value)} /></label>
        <button className="small" title="Liga o executor já na cue escolhida" onClick={() => add('ma2', `Goto Executor ${ex} Cue ${cue.trim() || '1'}`)}>+ Chamar executor</button>
        <button className="small" title="Próxima cue da sequência" onClick={() => add('ma2', `Go Executor ${ex}`)}>+ Passar (Go)</button>
        <button className="small" title="Cue anterior" onClick={() => add('ma2', `GoBack Executor ${ex}`)}>+ Voltar</button>
        <button className="small" title="Desliga o executor" onClick={() => add('ma2', `Off Executor ${ex}`)}>+ Desligar</button>
        <button className="small" onClick={() => add('osc', '')}>+ OSC</button>
        <button className="small" onClick={() => add('midi', '')}>+ MIDI</button>
      </div>
    </div>
  )
}

/** Conexões → Saída: para onde vão os comandos dos slides e clips. Aba "grandMA2" ou aba "OSC e MIDI". */
export function OutPanel({ part }: { part: 'ma2' | 'oscmidi' }) {
  const [info, setInfo] = useState<OutInfo | null>(null)
  const [draft, setDraft] = useState<OutSettings | null>(null)
  const [test, setTest] = useState(part === 'ma2' ? 'Go Executor 1.1' : 'osc: /cue/go 1')
  useEffect(() => {
    const off = onMessage((m) => { if (m.type === 'outInfo') { setInfo(m); setDraft((d) => d ?? m.settings) } })
    send({ type: 'outGet' })
    return off
  }, [])
  if (!info || !draft) return null
  const changed = JSON.stringify(draft) !== JSON.stringify(info.settings)
  const save = (s = draft) => send({ type: 'outSettings', settings: s })
  const st = info.ma2Status
  const ok = st === 'conectado'
  const log = info.log.filter((l) => (part === 'ma2' ? /ma2|grandma/i.test(l.text) : !/ma2|grandma/i.test(l.text)))

  return (
    <section className="holyrics out-panel">
      {part === 'ma2'
        ? <h2>grandMA2 (saída por Telnet) <span className={`hr-status ${ok ? 'ok' : draft.ma2Host ? 'erro' : ''}`}>{st}</span></h2>
        : <h2>OSC e MIDI de saída</h2>}
      <p className="meta">Um slide de letra ou um clip do grid pode {part === 'ma2' ? 'chamar um executor da grandMA2' : 'mandar OSC ou MIDI'} quando entra no ar. Os comandos ficam em cada slide (✎) e nas propriedades do clip, em "Ao entrar no ar".</p>
      <label className="check">
        <input type="checkbox" checked={draft.paused} onChange={(e) => { const s = { ...draft, paused: e.target.checked }; setDraft(s); save(s) }} />
        Pausar todos os envios (ensaio sem mexer na luz)
      </label>
      {part === 'ma2' && (
        <div className="hr-fields">
          <label>IP da mesa <output /><input value={draft.ma2Host ?? ''} placeholder="ex.: 192.168.0.50 (vazio = desligado)" onChange={(e) => setDraft({ ...draft, ma2Host: e.target.value })} /></label>
          <label>Porta <output /><input value={draft.ma2Port} inputMode="numeric" onChange={(e) => setDraft({ ...draft, ma2Port: Number(e.target.value.replace(/\D/g, '')) || 0 })} /></label>
          <label>Usuário <output /><input value={draft.ma2User} onChange={(e) => setDraft({ ...draft, ma2User: e.target.value })} /></label>
          <label>Senha <output /><input type="password" value={draft.ma2Password} onChange={(e) => setDraft({ ...draft, ma2Password: e.target.value })} /></label>
        </div>
      )}
      {part === 'oscmidi' && <>
        <h3>OSC</h3>
        <div className="hr-fields">
          <label>IP de destino <output /><input value={draft.oscHost ?? ''} placeholder="vazio = desligado" onChange={(e) => setDraft({ ...draft, oscHost: e.target.value })} /></label>
          <label>Porta <output /><input value={draft.oscPort} inputMode="numeric" onChange={(e) => setDraft({ ...draft, oscPort: Number(e.target.value.replace(/\D/g, '')) || 0 })} /></label>
        </div>
        <h3>MIDI</h3>
        <div className="hr-fields">
          <label>Saída MIDI <output />
            <select value={draft.midiDevice ?? ''} onChange={(e) => setDraft({ ...draft, midiDevice: e.target.value || null })}>
              <option value="">desligado</option>
              {[...new Set([...info.midiOutputs, ...(draft.midiDevice ? [draft.midiDevice] : [])])].map((d) => <option key={d} value={d}>{d}{info.midiOutputs.includes(d) ? '' : ' (não encontrado)'}</option>)}
            </select>
          </label>
        </div>
      </>}
      <div className="row">
        <button className="small" disabled={!changed} onClick={() => save()}>{part === 'ma2' ? 'Salvar e conectar' : 'Salvar'}</button>
        <input className="name" value={test} onChange={(e) => setTest(e.target.value)} title={part === 'ma2' ? 'Comando da grandMA2 para testar' : 'Ex.: osc: /cue/go 1 ou midi: nota 60'} />
        <button className="small" disabled={!test.trim()} onClick={() => send({ type: 'outTest', action: part === 'ma2' ? `ma2: ${test.trim()}` : test.trim() })}>{part === 'ma2' ? 'Testar na MA2' : 'Testar'}</button>
      </div>
      {log.length > 0 && (
        <div className="out-log">
          {log.slice(-12).map((l, i) => <div key={i} className={l.error ? 'warn-text' : 'meta'}>{l.time} · {l.text}</div>)}
          <button className="small" onClick={() => send({ type: 'outLogClear' })}>Limpar log</button>
        </div>
      )}
      {part === 'ma2' ? (
        <details className="midi-help" open={!draft.ma2Host}>
          <summary>Como ligar na grandMA2</summary>
          <ol>
            <li>Na grandMA2 (mesa ou onPC), abra <b>Setup → Console → Global Settings</b> e ligue <b>Telnet</b> em <b>Login Enabled</b>.</li>
            <li>Deixe a mesa e este computador na mesma rede. O IP da mesa aparece em <b>Setup → Network</b>. Se o onPC estiver neste mesmo computador, use 127.0.0.1.</li>
            <li>Use um usuário da mesa com direito de playback (<b>Setup → Console → User</b>). O padrão é <b>administrator</b>, senha <b>admin</b>.</li>
            <li>Coloque IP, usuário e senha aqui e clique em <b>Salvar e conectar</b>. Quando aparecer <b>conectado</b>, use <b>Testar na MA2</b>: o executor deve andar na mesa.</li>
            <li>No slide da letra (✎ → Ao entrar no ar) ou nas propriedades do clip, use <b>+ Chamar executor</b> no primeiro slide/item e <b>+ Passar (Go)</b> nos que devem avançar a sequência.</li>
          </ol>
          <p><b>Comandos úteis:</b> <code>Goto Executor 1.1 Cue 3</code> (vai direto para a cue 3), <code>Go Executor 1.1</code> (próxima cue), <code>GoBack Executor 1.1</code>, <code>Off Executor 1.1</code>, <code>Macro 5</code>. Executor 1.1 = página 1, executor 1. Qualquer comando da linha de comando da MA2 funciona.</p>
          <p>Se a mesa cair da rede, o VJesus tenta reconectar sozinho; um comando que espera mais de 3 segundos é descartado para a luz não andar fora de hora.</p>
        </details>
      ) : (
        <details className="midi-help" open={!draft.oscHost && !draft.midiDevice}>
          <summary>Como escrever os comandos</summary>
          <p><b>OSC:</b> <code>/endereco 1 0.5 "texto"</code> (inteiro, decimal, texto). Vai por UDP para o IP e a porta acima.</p>
          <p><b>MIDI:</b> <code>nota 60</code>, <code>nota 60 100 canal 2</code>, <code>cc 7 127</code>, <code>programa 5</code>. A nota é solta logo depois, como um toque no botão.</p>
          <p>Para MIDI no mesmo PC (ex.: grandMA2 onPC com MIDI Remote), crie uma porta no loopMIDI e escolha ela como saída. O VJesus não escuta a própria saída.</p>
          <p>Para <b>receber</b> OSC ou MIDI (Stream Deck, controlador), use as abas de <b>Entrada</b>.</p>
        </details>
      )}
    </section>
  )
}
