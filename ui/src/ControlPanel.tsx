import { useEffect, useState } from 'react'
import { send, type ControlInfo, type StreamingInfo } from './bridge'
import { CompanionHelp } from './CompanionHelp'

type Props = {
  info: ControlInfo | null
  learn: boolean
  onLearn: (on: boolean) => void
}

/** Parte do controle de entrada mostrada em cada aba de Conexões. */
export type ControlPart = 'remote' | 'osc' | 'midi'

/**
 * Controle externo (entrada). Com "MIDI learn" ligado, clicar em qualquer controle marcado da tela
 * (clip, coluna, opacidade, slider de efeito, master) e depois mexer num knob/pad MIDI liga os dois.
 */
export function ControlPanel({ info, learn, onLearn, part }: Props & { part: ControlPart }) {

  if (!info) return null
  return (
    <section>
      {info.error && <div className="meta warn">{info.error}</div>}
      {part === 'remote' && <>
        <h2>Celular e outros computadores</h2>
        <div className="control-grid">
          <span>Celular</span>
          <span>{info.remoteUrl ? <a href={info.remoteUrl} target="_blank" rel="noreferrer">{info.remoteUrl}</a> : 'desligado'}</span>
          {info.remoteUrl && <>
            <span>Outros PCs</span>
            <span className="net-links">
              <a href={info.remoteUrl + 'telao'} target="_blank" rel="noreferrer" title="Imagem do telão ao vivo (monitor da mesa de som, outro telão, captura no OBS)">Telão ao vivo</a>
              <a href={info.remoteUrl + 'roteiro'} target="_blank" rel="noreferrer" title="Ordem do culto, o que está no ar e o próximo slide (som, transmissão, pastor)">Roteiro</a>
              <a href={info.remoteUrl + 'letra?ajuda'} target="_blank" rel="noreferrer" title="Letra com fundo transparente para a fonte Navegador do OBS (o link abre as instruções)">Letra para o OBS</a>
            </span>
            <span />
            <span className="meta">Abra no navegador de qualquer computador da mesma rede: {info.remoteUrl}telao · /roteiro · /letra</span>
          </>}
        </div>
        <p className="meta">No celular, abra o endereço acima no navegador (mesma rede Wi-Fi) para passar slides e disparar clips.</p>
      </>}
      {part === 'osc' && <>
        <h2>OSC de entrada (Stream Deck, Companion, TouchOSC)</h2>
        <div className="control-grid">
          <span>OSC</span>
          <span>{info.oscPort ? <>UDP porta <strong>{info.oscPort}</strong>, para outros programas controlarem o VJesus</> : 'desligado'}</span>
        </div>
        <CompanionHelp port={info.oscPort} host={info.oscHost ?? null} />
      </>}
      {part === 'midi' && <>
        <h2>MIDI de entrada (controlador, pad, teclado)</h2>
        <div className="control-grid">
          <span>MIDI</span>
          <span>{info.midiDevices.length ? info.midiDevices.join(', ') : 'nenhum dispositivo encontrado'}</span>
        </div>
        <div className="row">
          <button className={learn ? 'active' : ''} onClick={() => { if (learn) send({ type: 'learnCancel' }); onLearn(!learn) }}>
            {learn ? 'Concluir MIDI learn' : 'MIDI learn'}
          </button>
          <button className="small" disabled={!info.midiBindings.length} onClick={() => {
            if (window.confirm('Apagar todos os mapeamentos MIDI?')) send({ type: 'midiClear' })
          }}>Limpar MIDI ({info.midiBindings.length})</button>
        </div>
        <details className="midi-help" open>
          <summary>Como usar o MIDI (controlador, pad, teclado)</summary>
          <ol>
            <li>Ligue o controlador no USB <b>antes</b> de abrir o VJesus. Ele aparece acima, em "MIDI".</li>
            <li>Clique em <b>MIDI learn</b>. Esta janela fecha e aparece uma faixa azul embaixo da tela.</li>
            <li>Clique no que quer controlar na tela; ele fica piscando.</li>
            <li>Aperte ou mexa no botão, pad, tecla ou fader do controlador. Pronto: ficou ligado e aparece marcado na tela.</li>
            <li>Repita para os outros controles e clique em <b>Concluir</b> na faixa azul.</li>
          </ol>
          <p><b>Dá para ligar:</b> clips da grade, número da coluna (dispara a coluna inteira), ✕ da layer (para a layer),
            opacidade e volume das layers, brilho, velocidade e volume do master, test card, TAP e ressincronizar do BPM, e os ataques.</p>
          <p><b>Dica:</b> pads e teclas servem para disparar (clips, colunas, ataques, TAP); faders e knobs para valores (opacidade, volume, brilho).
            Para trocar um controle, faça o learn de novo nele. "Limpar MIDI" apaga todas as ligações. Elas ficam salvas neste computador.</p>
          <p>Para <b>mandar</b> MIDI para uma mesa de luz, use a aba <b>Saída: OSC e MIDI</b>.</p>
        </details>
        {learn && (
          <p className="meta">
            {info.learning
              ? <>Mexa no controle MIDI para ligar a <code>{info.learning}</code>…</>
              : 'Clique num clip, número de coluna, slider de opacidade, efeito ou master; depois mexa no controle MIDI.'}
          </p>
        )}
      </>}
    </section>
  )
}

/** Spout (outros programas no mesmo PC, ex.: OBS com plugin Spout) e NDI (pela rede). */
export function StreamingPanel({ info }: { info: StreamingInfo }) {
  const [spoutName, setSpoutName] = useState(info.spout ?? 'VJesus')
  const [ndiName, setNdiName] = useState(info.ndi ?? 'VJesus')
  const apply = (spout: string | null, ndi: string | null) => send({ type: 'setStreaming', spout, ndi })

  return (
    <section>
      <h2>Spout e NDI</h2>
      <div className="stream-row">
        <label className="check">
          <input type="checkbox" checked={!!info.spout} onChange={(e) => apply(e.target.checked ? spoutName : null, info.ndi)} />
          Spout
        </label>
        <input className="name" value={spoutName} onChange={(e) => setSpoutName(e.target.value)}
          onBlur={() => info.spout && spoutName !== info.spout && apply(spoutName, info.ndi)} />
      </div>
      <div className="stream-row">
        <label className="check">
          <input type="checkbox" checked={!!info.ndi} disabled={!info.ndiAvailable}
            onChange={(e) => apply(info.spout, e.target.checked ? ndiName : null)} />
          NDI
        </label>
        <input className="name" value={ndiName} onChange={(e) => setNdiName(e.target.value)}
          onBlur={() => info.ndi && ndiName !== info.ndi && apply(info.spout, ndiName)} />
      </div>
      <p className="meta">
        {info.ndiAvailable
          ? 'Envia a composição 1920×1080. Spout: mesmo PC, sem atraso. NDI: pela rede, 30 fps.'
          : 'Para NDI, instale o NDI Tools ou NDI Runtime (gratuito, ndi.video/tools) e reabra o app.'}
      </p>
    </section>
  )
}

/**
 * Modo MIDI learn: fica sempre montado (o painel de conexões fecha para você clicar no controle da tela).
 * Intercepta o clique nos elementos com data-address e mostra uma faixa enquanto está ligado.
 */
export function MidiLearnLayer({ info, learn, onLearn }: Props) {
  const bound = new Set(info?.midiBindings.map((b) => b.address) ?? [])

  // modo learn: intercepta o clique nos elementos com data-address antes da ação normal
  useEffect(() => {
    document.body.classList.toggle('learn', learn)
    if (!learn) return
    const pick = (e: Event) => {
      const el = (e.target as HTMLElement).closest<HTMLElement>('[data-address]')
      if (!el) return
      e.preventDefault()
      e.stopPropagation()
      if (e.type === 'pointerdown') send({ type: 'learnStart', address: el.dataset.address! })
    }
    document.addEventListener('pointerdown', pick, true)
    document.addEventListener('click', pick, true)
    document.addEventListener('contextmenu', pick, true)
    return () => {
      document.removeEventListener('pointerdown', pick, true)
      document.removeEventListener('click', pick, true)
      document.removeEventListener('contextmenu', pick, true)
    }
  }, [learn])

  // marca na tela o que já tem MIDI e o que está esperando um controle
  useEffect(() => {
    document.querySelectorAll<HTMLElement>('[data-address]').forEach((el) => {
      el.classList.toggle('midi-bound', bound.has(el.dataset.address!))
      el.classList.toggle('midi-learning', info?.learning === el.dataset.address)
    })
  })

  if (!learn) return null
  return (
    <div className="learn-banner">
      <b>MIDI learn</b>
      <span>{info?.learning ? <>Mexa no controle MIDI para ligar a <code>{info.learning}</code>…</> : 'Clique num clip, número de coluna, slider de opacidade, efeito ou master; depois mexa no controle MIDI.'}</span>
      <button className="small" onClick={() => { send({ type: 'learnCancel' }); onLearn(false) }}>Concluir</button>
    </div>
  )
}