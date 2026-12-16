import { useEffect, useState } from 'react'
import { send, type LayerGroup, type StreamingInfo, type StreamSend } from './bridge'

const MAX_SENDS = 6

const SOURCES: [StreamSend['source'], string, string][] = [
  ['all', 'Tudo (igual ao telão)', 'A imagem final do telão, com efeitos do master, avisos e contagem'],
  ['lyrics', 'Só a letra', 'Só as layers que estão tocando letra; com fundo transparente o OBS põe a letra por cima da câmera'],
  ['layers', 'Layers escolhidas', 'Só as layers marcadas, como uma tela à parte (ex.: sem a letra, ou só fundo e câmera)'],
]

function newId() { return Math.random().toString(36).slice(2, 10) }

/** Próximo nome livre ("VJesus Letra", "VJesus Letra 2"…) para o protocolo. */
function freeName(sends: StreamSend[], protocol: StreamSend['protocol'], base: string) {
  const used = new Set(sends.filter((s) => s.protocol === protocol).map((s) => s.name.toLowerCase()))
  if (!used.has(base.toLowerCase())) return base
  for (let n = 2; ; n++) if (!used.has(`${base} ${n}`.toLowerCase())) return `${base} ${n}`
}

/** Endereço do envio por link, para colar no OBS (fonte Navegador), com botão de copiar. */
function LinkBox({ url, size }: { url: string | null | undefined; size: [number, number] | null | undefined }) {
  const [copied, setCopied] = useState(false)
  if (!url) return <p className="meta warn">O link precisa do servidor web do VJesus (porta 8080), que não ligou. Veja o aviso em Celular e rede.</p>
  const copy = () => navigator.clipboard?.writeText(url).then(() => { setCopied(true); setTimeout(() => setCopied(false), 1500) }).catch(() => {})
  return (
    <div className="stream-link">
      <div className="stream-row">
        <code className="stream-url" title="Endereço deste envio">{url}</code>
        <button className="small" onClick={copy}>{copied ? 'Copiado ✓' : 'Copiar link'}</button>
        <a className="small" href={url} target="_blank" rel="noreferrer" title="Abrir no navegador para conferir">Abrir</a>
      </div>
      <p className="meta">
        No OBS: <b>Fontes → + → Navegador</b>, cole o link{size ? <>, largura <b>{size[0]}</b> e altura <b>{size[1]}</b></> : null}.
        Funciona no mesmo PC e em outro computador da mesma rede. Só gasta processamento enquanto o OBS está com o link aberto.
      </p>
    </div>
  )
}

/**
 * Envios Spout (outros programas no mesmo PC, ex.: OBS com o plugin Spout2), NDI (pela rede) e link
 * (endereço que o OBS abre como fonte Navegador, sem plugin).
 * Cada envio escolhe o que manda: tudo, só a letra (com fundo transparente) ou as layers marcadas.
 */
export function StreamingPanel({ info, layerNames, groups }: { info: StreamingInfo; layerNames: string[]; groups: LayerGroup[] }) {
  // nomes em edição: só vão para o app ao sair do campo (cada troca de nome reabre o sender)
  const [names, setNames] = useState<Record<string, string>>({})
  useEffect(() => setNames({}), [info])
  const sends = info.sends

  const apply = (list: StreamSend[]) => send({ type: 'setStreaming', sends: list.map((s) => ({ ...s, active: undefined, url: undefined })) })
  const patch = (id: string, p: Partial<StreamSend>) => apply(sends.map((s) => (s.id === id ? { ...s, ...p } : s)))
  const add = (source: StreamSend['source']) => {
    const protocol: StreamSend['protocol'] = 'spout'
    const base = source === 'lyrics' ? 'VJesus Letra' : source === 'layers' ? 'VJesus Tela' : 'VJesus'
    apply([...sends, {
      id: newId(), enabled: true, protocol, name: freeName(sends, protocol, base), source,
      layers: source === 'layers' ? layerNames.map((_, i) => i) : [], transparent: source === 'lyrics',
    }])
  }
  const layerLabel = (i: number) => layerNames[i] || `Layer ${i + 1}`

  return (
    <section className="streaming">
      <h2>Envios para o OBS: Spout, NDI e link</h2>
      <p className="meta">
        Mande a imagem do VJesus para o OBS, vMix ou outro programa. Pode ter vários envios ao mesmo tempo,
        por exemplo um só com a letra (fundo transparente) e outro com a tela sem a letra.
      </p>

      {sends.length === 0 && <p className="meta">Nenhum envio. Escolha abaixo o que mandar.</p>}

      {sends.map((s) => {
        const ndiOff = s.protocol === 'ndi' && !info.ndiAvailable
        return (
          <div key={s.id} className={`stream-send ${s.enabled ? '' : 'off'}`}>
            <div className="stream-row">
              <label className="check" title={s.enabled ? 'Desligar este envio' : 'Ligar este envio'}>
                <input type="checkbox" checked={s.enabled} disabled={ndiOff && !s.enabled}
                  onChange={(e) => patch(s.id, { enabled: e.target.checked })} />
                {s.enabled ? (s.active ? 'No ar' : 'Ligando…') : 'Desligado'}
              </label>
              <select value={s.protocol} title="Spout: OBS no mesmo computador, sem atraso. NDI: outro computador pela rede, 30 fps. Link: o OBS abre um endereço como fonte Navegador, sem plugin (até 25 fps)."
                onChange={(e) => patch(s.id, { protocol: e.target.value as StreamSend['protocol'] })}>
                <option value="spout">Spout (mesmo PC)</option>
                <option value="ndi" disabled={!info.ndiAvailable}>NDI (rede)</option>
                <option value="link">Link (fonte Navegador)</option>
              </select>
              <input className="name" value={names[s.id] ?? s.name} title={s.protocol === 'link' ? 'Nome só para você reconhecer este envio' : 'Nome que aparece no OBS'}
                onChange={(e) => setNames({ ...names, [s.id]: e.target.value })}
                onBlur={() => names[s.id] !== undefined && names[s.id] !== s.name && patch(s.id, { name: names[s.id] })}
                onKeyDown={(e) => e.key === 'Enter' && (e.target as HTMLInputElement).blur()} />
              <button className="small danger-text" title="Remover este envio" onClick={() => apply(sends.filter((x) => x.id !== s.id))}>✕</button>
            </div>
            <div className="stream-row">
              <span className="meta">Manda</span>
              <select value={s.source} title={SOURCES.find((x) => x[0] === s.source)?.[2]}
                onChange={(e) => {
                  const source = e.target.value as StreamSend['source']
                  patch(s.id, {
                    source,
                    transparent: source === 'all' ? false : source === 'lyrics' ? true : s.transparent,
                    layers: source === 'layers' && s.layers.length === 0 ? layerNames.map((_, i) => i) : s.layers,
                  })
                }}>
                {SOURCES.map(([v, label, hint]) => <option key={v} value={v} title={hint}>{label}</option>)}
              </select>
              {s.source !== 'all' && (
                <label className="check" title="Fundo transparente (canal alfa) em vez de preto, para o OBS sobrepor na câmera">
                  <input type="checkbox" checked={s.transparent} onChange={(e) => patch(s.id, { transparent: e.target.checked })} />
                  Fundo transparente
                </label>
              )}
            </div>
            {s.protocol === 'link' && s.enabled && <LinkBox url={s.url} size={info.linkSize} />}
            {s.source === 'layers' && (
              <div className="stream-layers">
                {layerNames.map((_, i) => (
                  <label key={i} className="check">
                    <input type="checkbox" checked={s.layers.includes(i)}
                      onChange={(e) => patch(s.id, { layers: e.target.checked ? [...s.layers, i].sort((a, b) => a - b) : s.layers.filter((x) => x !== i) })} />
                    {layerLabel(i)}
                  </label>
                ))}
                {groups.length > 0 && (
                  <div className="stream-groups">
                    <span className="meta">Usar grupo:</span>
                    {groups.map((g) => (
                      <button key={g.id} className="small" title={g.layers.map(layerLabel).join(', ')}
                        onClick={() => patch(s.id, { layers: [...g.layers].sort((a, b) => a - b) })}>{g.name}</button>
                    ))}
                  </div>
                )}
                {s.layers.length === 0 && <p className="meta">Marque pelo menos uma layer.</p>}
              </div>
            )}
          </div>
        )
      })}

      {sends.length < MAX_SENDS && (
        <div className="stream-add">
          <span className="meta">Adicionar envio:</span>
          {SOURCES.map(([v, label, hint]) => <button key={v} className="small" title={hint} onClick={() => add(v)}>+ {label}</button>)}
        </div>
      )}

      <p className="meta">
        {info.ndiAvailable
          ? 'Spout: mesmo PC, sem atraso e quase sem custo (no OBS, plugin “Spout2 Capture”). NDI: pela rede, 30 fps (plugin DistroAV / obs-ndi). '
          : 'Para NDI, instale o NDI Tools ou NDI Runtime (gratuito, ndi.video/tools) e reabra o app. '}
        Link: sem instalar nada no OBS, mas com um pouco de atraso e até 25 fps (15 no modo computador fraco).
        Em computador fraco, prefira Spout: cada envio NDI ou link copia a imagem da placa de vídeo para o processador.
        “Só a letra” e “Layers escolhidas” montam uma imagem a mais só enquanto estão ligados.
      </p>
    </section>
  )
}
