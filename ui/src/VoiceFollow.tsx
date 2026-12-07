import { useEffect, useState } from 'react'
import { onMessage, send, type VoiceSettings, type VoiceState } from './bridge'

/**
 * Letras → "Passar pela voz": o VJesus ouve um microfone (ou a mesa de som), entende o que está sendo
 * cantado e passa os slides da música no telão sozinho, com a antecedência escolhida.
 */
export function VoiceFollow() {
  const [st, setSt] = useState<VoiceState | null>(null)
  const [level, setLevel] = useState(0)
  const [heard, setHeard] = useState('')
  useEffect(() => {
    const off = onMessage((m) => {
      if (m.type === 'voice') { setSt(m); if (!m.ok) { setLevel(0); setHeard('') } }
      else if (m.type === 'voiceLevel') { setLevel(m.level); setHeard(m.heard) }
    })
    send({ type: 'voiceGet' })
    return off
  }, [])
  if (!st) return null
  const s = st.settings
  const save = (patch: Partial<VoiceSettings>) => send({ type: 'voiceSet', settings: { ...s, ...patch } })
  const knownDevice = s.deviceId == null || st.devices.some((d) => d.id === s.deviceId)

  return (
    <details className="voice-follow" open={s.enabled || undefined}>
      <summary>
        🎤 Passar pela voz
        <span className={`hr-status ${st.ok ? 'ok' : s.enabled ? 'erro' : ''}`}>{st.status}</span>
      </summary>
      <p className="meta">Escolha o microfone de quem canta: o VJesus entende a letra cantada e passa os slides da música que está no telão, inclusive quando volta ao refrão. Você continua podendo passar na mão.</p>

      {st.model !== 'ok' && (
        <div className="voice-model">
          {st.model === 'baixando'
            ? <p>Instalando o modelo de voz… {st.progress ?? 0}%</p>
            : <>
                <p>Para entender o canto sem internet, o VJesus precisa baixar o modelo de voz em português (31 MB, uma vez só).</p>
                <div className="row">
                  <button className="small primary" onClick={() => send({ type: 'voiceModelDownload' })}>Baixar modelo de voz</button>
                  <button className="small" title="Sem internet neste PC: baixe vosk-model-small-pt-0.3.zip em outro computador e escolha o arquivo aqui"
                    onClick={() => send({ type: 'voiceModelImport' })}>Importar .zip</button>
                </div>
              </>}
        </div>
      )}

      <label className="check">
        <input type="checkbox" checked={s.enabled} onChange={(e) => save({ enabled: e.target.checked })} />
        Passar os slides pela voz
      </label>

      <label className="voice-field">Entrada de áudio
        <select value={s.deviceId ?? ''} onChange={(e) => save({ deviceId: e.target.value || null })}>
          <option value="">Padrão do Windows</option>
          {!knownDevice && <option value={s.deviceId!}>(desconectada)</option>}
          {st.devices.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}
        </select>
      </label>

      <label className="voice-field" title="Quanto tempo antes de acabar o slide o próximo já aparece no telão">
        Antecedência <b>{s.anticipation.toFixed(1)} s</b>
        <input type="range" min={0} max={4} step={0.1} value={s.anticipation}
          onChange={(e) => setSt({ ...st, settings: { ...s, anticipation: Number(e.target.value) } })}
          onPointerUp={(e) => save({ anticipation: Number((e.target as HTMLInputElement).value) })}
          onKeyUp={(e) => save({ anticipation: Number((e.target as HTMLInputElement).value) })} />
      </label>

      {st.ok && (
        <>
          <div className="voice-meter" title="Volume que chega da entrada"><span style={{ width: `${Math.round(level * 100)}%` }} /></div>
          <div className="voice-heard">{heard || '…'}</div>
        </>
      )}
      <details className="midi-help">
        <summary>Dicas</summary>
        <p>Use o microfone de quem puxa o louvor (uma saída auxiliar da mesa só com a voz funciona melhor que um microfone captando a banda).</p>
        <p>Só funciona com uma música da biblioteca no telão: comece clicando no primeiro slide; daí em diante a voz passa sozinha.</p>
        <p>Antecedência 0 troca na última palavra. Uns 1 a 1,5 s deixa a igreja ler a próxima frase a tempo.</p>
      </details>
    </details>
  )
}
