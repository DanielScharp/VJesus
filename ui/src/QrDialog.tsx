import { useEffect, useMemo, useRef, useState } from 'react'
import { ColorInput } from './ColorInput'
import { send } from './bridge'
import { DEFAULT_QR, drawQr, qrColorWarning, qrMatrix, qrName, qrPayload, type QrSettings, type QrType } from './qr'

const TYPES: [QrType, string, string][] = [
  ['pix', 'Pix (oferta)', 'A pessoa aponta a câmera do app do banco e o Pix já vem preenchido.'],
  ['link', 'Link / site', 'Site da igreja, formulário de inscrição, Instagram, YouTube, cardápio da cantina…'],
  ['wifi', 'Wi-Fi', 'O celular entra na rede sem digitar a senha.'],
  ['whatsapp', 'WhatsApp', 'Abre uma conversa com o número (pedido de oração, secretaria…).'],
  ['texto', 'Texto', 'Qualquer texto: versículo, recado, código.'],
]

const ECC: [QrSettings['ecc'], string][] = [
  ['L', 'Baixa (QR menor)'],
  ['M', 'Média (recomendada)'],
  ['Q', 'Alta'],
  ['H', 'Máxima (aguenta reflexo e borrão)'],
]

/**
 * Editor de QR code: conteúdo (Pix, link, Wi-Fi, WhatsApp, texto), cores, margem e legenda, com a imagem ao vivo.
 * "Colocar na grade" desenha um PNG de ~1080 px e manda para o motor, que o põe na célula como imagem.
 */
export function QrDialog({ layer, column, initial, onClose }: {
  layer: number; column: number; initial?: QrSettings | null; onClose: () => void
}) {
  const [s, setS] = useState<QrSettings>({ ...DEFAULT_QR, ...initial })
  const set = (patch: Partial<QrSettings>) => setS((v) => ({ ...v, ...patch }))
  const preview = useRef<HTMLCanvasElement>(null)

  const payload = useMemo(() => qrPayload(s), [s])
  const matrix = useMemo((): { matrix: boolean[][] } | { error: string } => {
    if (!('text' in payload)) return { error: payload.error }
    try { return { matrix: qrMatrix(payload.text, s.ecc) } }
    catch { return { error: 'Conteúdo grande demais para um QR code. Encurte o texto ou baixe a correção de erros.' } }
  }, [payload, s.ecc])

  useEffect(() => {
    if (preview.current && 'matrix' in matrix) drawQr(preview.current, matrix.matrix, s, 360)
  }, [matrix, s])

  const warning = qrColorWarning(s)
  const ok = 'matrix' in matrix

  function place() {
    if (!('matrix' in matrix)) return
    const canvas = document.createElement('canvas')
    drawQr(canvas, matrix.matrix, s)
    send({ type: 'setQrCode', layer, column, png: canvas.toDataURL('image/png'), name: qrName(s), qr: s })
    onClose()
  }

  const field = (label: string, key: keyof QrSettings, placeholder = '', hint?: string) => (
    <label className="qr-field">{label}
      <input value={String(s[key] ?? '')} placeholder={placeholder} onChange={(e) => set({ [key]: e.target.value } as Partial<QrSettings>)} />
      {hint && <span className="meta">{hint}</span>}
    </label>
  )

  return (
    <div className="modal-back" onMouseDown={onClose}>
      <div className="modal gen-panel qr-dialog" onMouseDown={(e) => e.stopPropagation()}>
        <div className="bible-head">
          <h2>{initial ? 'Editar QR code' : 'Criar QR code'}</h2>
          <button className="small primary" disabled={!ok} onClick={place}>{initial ? 'Atualizar na grade' : 'Colocar na grade'}</button>
          <button className="small" onClick={onClose}>Cancelar</button>
        </div>

        <div className="gen-types">
          {TYPES.map(([id, name, hint]) => (
            <button key={id} className={`small ${s.type === id ? 'active' : ''}`} title={hint} onClick={() => set({ type: id })}>{name}</button>
          ))}
        </div>
        <p className="meta">{TYPES.find((t) => t[0] === s.type)?.[2]}</p>

        <div className="qr-body">
          <div className="qr-form">
            {s.type === 'pix' && (
              <>
                {field('Chave Pix', 'pixKey', 'CNPJ, CPF, e-mail, +55 telefone ou chave aleatória', 'Telefone com +55 e DDD (ex.: +55 11 98765-4321).')}
                {field('Nome de quem recebe', 'pixName', 'Como aparece no banco (até 25 letras)')}
                {field('Cidade', 'pixCity', 'Ex.: São Paulo')}
                {field('Valor (opcional)', 'pixAmount', 'Vazio = a pessoa digita o valor', 'Deixe vazio para ofertas e dízimos: cada um escolhe o valor.')}
                {field('Mensagem (opcional)', 'pixMessage', 'Ex.: Oferta missões')}
                <p className="meta">Confira com um celular antes do culto: o nome e o banco que aparecem no app devem ser os da igreja.</p>
              </>
            )}
            {s.type === 'link' && field('Link', 'text', 'https://…')}
            {s.type === 'texto' && (
              <label className="qr-field">Texto
                <textarea rows={4} value={s.text === 'https://' ? '' : s.text} onChange={(e) => set({ text: e.target.value })} />
              </label>
            )}
            {s.type === 'wifi' && (
              <>
                {field('Nome da rede (SSID)', 'wifiSsid', 'Ex.: Igreja Visitantes')}
                <label className="qr-field">Segurança
                  <select value={s.wifiSecurity} onChange={(e) => set({ wifiSecurity: e.target.value as QrSettings['wifiSecurity'] })}>
                    <option value="WPA">WPA / WPA2 / WPA3 (a mais comum)</option>
                    <option value="WEP">WEP (roteador antigo)</option>
                    <option value="nopass">Sem senha</option>
                  </select>
                </label>
                {s.wifiSecurity !== 'nopass' && field('Senha', 'wifiPassword')}
                <label className="check"><input type="checkbox" checked={s.wifiHidden} onChange={(e) => set({ wifiHidden: e.target.checked })} /> Rede oculta</label>
              </>
            )}
            {s.type === 'whatsapp' && (
              <>
                {field('Número com DDD', 'phone', '(11) 98765-4321')}
                {field('Mensagem já escrita (opcional)', 'message', 'Ex.: Quero um pedido de oração')}
              </>
            )}

            <h3>Legenda (embaixo do QR)</h3>
            <textarea rows={2} value={s.caption} placeholder="Ex.: Oferta via Pix (até 3 linhas; vazio = sem legenda)" onChange={(e) => set({ caption: e.target.value })} />

            <h3>Aparência</h3>
            <div className="gen-colors">
              <label className="gen-color"><ColorInput value={s.fg} onChange={(e) => set({ fg: e.target.value.toUpperCase() })} /><span>Quadradinhos</span></label>
              <label className="gen-color"><ColorInput value={s.bg} disabled={s.transparent} onChange={(e) => set({ bg: e.target.value.toUpperCase() })} /><span>Fundo</span></label>
              <div className="qr-checks">
                <label className="check"><input type="checkbox" checked={s.transparent} onChange={(e) => set({ transparent: e.target.checked })} /> Fundo transparente</label>
                <button className="small" onClick={() => set({ fg: '#000000', bg: '#FFFFFF', transparent: false })}>Preto no branco</button>
              </div>
            </div>
            <div className="gen-sliders">
              <label>Margem <output>{s.margin}</output>
                <input type="range" min={0} max={8} step={1} value={s.margin} onChange={(e) => set({ margin: Number(e.target.value) })} />
              </label>
            </div>
            <label className="qr-field">Correção de erros
              <select value={s.ecc} onChange={(e) => set({ ecc: e.target.value as QrSettings['ecc'] })}>
                {ECC.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
              </select>
            </label>
          </div>

          <div className="qr-preview">
            {ok ? <canvas ref={preview} /> : <div className="qr-empty">{matrix.error}</div>}
            {ok && warning && <p className="warn-text">{warning}</p>}
            {ok && <p className="meta">Tamanho e posição no telão: depois, em Propriedades do clip. Para os de trás lerem, deixe o QR grande (pelo menos ⅓ da altura da tela).</p>}
          </div>
        </div>
      </div>
    </div>
  )
}
