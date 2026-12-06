import { useEffect, useMemo, useState } from 'react'
import qrcode from 'qrcode-generator'
import { onMessage, send, type PhoneCamInfo } from './bridge'

function Qr({ text }: { text: string }) {
  const src = useMemo(() => {
    const qr = qrcode(0, 'M')
    qr.addData(text)
    qr.make()
    return qr.createDataURL(4, 4)
  }, [text])
  return <img className="phone-qr" src={src} alt="QR code do link" />
}

function LinkBox({ url }: { url: string }) {
  const [copied, setCopied] = useState(false)
  return (
    <div className="phone-link">
      <Qr text={url} />
      <div>
        <code>{url}</code>
        <button className="small" onClick={() => {
          navigator.clipboard?.writeText(url).then(() => { setCopied(true); setTimeout(() => setCopied(false), 1500) }).catch(() => {})
        }}>{copied ? 'Copiado' : 'Copiar link'}</button>
      </div>
    </div>
  )
}

const TUNNEL_LABEL: Record<PhoneCamInfo['tunnel'], string> = {
  off: 'desligado',
  downloading: 'baixando o cloudflared…',
  starting: 'abrindo o link…',
  on: 'ligado',
  error: 'não funcionou',
}

/**
 * Conexões → Câmera do celular: o celular lê o QR code, abre a página no navegador (sem instalar nada) e manda a
 * câmera para o VJesus. Na mesma rede vai direto; de fora (4G, outra igreja) passa pelo túnel grátis da Cloudflare.
 */
export function PhoneCameraPanel() {
  const [info, setInfo] = useState<PhoneCamInfo | null>(null)
  useEffect(() => {
    const off = onMessage((m) => { if (m.type === 'phoneCam') setInfo(m) })
    send({ type: 'phoneCamInfo' })
    return off
  }, [])
  if (!info) return <p className="meta">Carregando…</p>
  const tunnelOn = info.tunnel !== 'off' && info.tunnel !== 'error'

  return (
    <section className="phone-cam">
      <h2>Câmera do celular</h2>
      <p className="meta">Use a câmera de um celular no telão sem cabo e sem placa de captura. No celular, leia o QR code com a câmera,
        toque em <b>Começar a transmitir</b> e deixe a tela ligada. Depois, no VJesus, clique numa célula vazia e escolha o celular em
        <b> Celulares conectados</b>. Ele só manda imagem enquanto o clip está no ar, para poupar bateria e internet.</p>
      {info.error && <div className="meta warn">{info.error}</div>}

      <h3>Na mesma rede (Wi-Fi da igreja)</h3>
      {info.lanUrl ? <LinkBox url={info.lanUrl} /> : <p className="meta">indisponível</p>}
      <p className="meta">Na primeira vez o celular avisa que a conexão “não é particular”: é o certificado do próprio VJesus.
        Toque em <b>Avançado → Continuar</b> (Android) ou <b>Mostrar detalhes → visitar este site</b> (iPhone). Se o Windows perguntar,
        permita o VJesus nas redes privadas do Firewall.</p>

      <h3>De fora da rede (4G, internet)</h3>
      <label className="check">
        <input type="checkbox" checked={tunnelOn} onChange={(e) => send({ type: 'phoneTunnel', on: e.target.checked })} />
        Link pela internet
        <span className="meta"> · {TUNNEL_LABEL[info.tunnel]}</span>
      </label>
      {info.tunnelMessage && <p className="meta">{info.tunnelMessage}</p>}
      {info.internetUrl && <LinkBox url={info.internetUrl} />}
      <p className="meta">Usa o túnel gratuito da Cloudflare (sem conta). O link muda cada vez que é ligado e só dá acesso à página da câmera,
        nunca ao controle do VJesus. Desligue quando não precisar. Atraso típico: menos de 1 s na rede local, 1 a 2 s pela internet.</p>

      <h3>Celulares conectados</h3>
      {info.phones.length === 0
        ? <p className="meta">nenhum ainda</p>
        : <ul className="phone-list">{info.phones.map((p) => (
          <li key={p.name}><b>{p.name}</b> · {p.width}×{p.height} · {p.format === 'h264' ? 'H.264' : 'JPEG'}
            {p.viewers > 0 ? <span className="phone-air"> ● no ar</span> : <span className="meta"> · aguardando</span>}
            {p.device && <span className="meta"> · {p.device}</span>}</li>
        ))}</ul>}

      <div className="row">
        <button className="small" title="Os links e QR codes antigos param de funcionar (use se alguém de fora estiver com o link)"
          onClick={() => send({ type: 'phoneNewLink' })}>Gerar links novos</button>
      </div>

      <h3>Câmera IP ou app de câmera (RTSP, SRT, HTTP)</h3>
      <p className="meta">Câmeras IP e apps como DroidCam, IP Webcam e Larix também funcionam: clique numa célula vazia →
        <b> Câmera da rede por endereço…</b> e cole o endereço que o app mostra (ex.: rtsp://192.168.0.20:8554/live ou http://192.168.0.20:4747/video).</p>
    </section>
  )
}
