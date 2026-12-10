import qrcode from 'qrcode-generator'

// acentos e emojis em UTF-8 (o padrão da biblioteca corta cada letra em 1 byte e "ç" virava lixo no celular)
qrcode.stringToBytes = (s: string) => Array.from(new TextEncoder().encode(s))

export type QrType = 'link' | 'texto' | 'pix' | 'wifi' | 'whatsapp'

/** Tudo o que o editor de QR code precisa para refazer a imagem (fica guardado no clip). */
export type QrSettings = {
  type: QrType
  text: string // link ou texto livre
  pixKey: string
  pixName: string
  pixCity: string
  pixAmount: string // "" = a pessoa digita o valor no app do banco
  pixMessage: string
  wifiSsid: string
  wifiPassword: string
  wifiSecurity: 'WPA' | 'WEP' | 'nopass'
  wifiHidden: boolean
  phone: string
  message: string
  caption: string // legenda embaixo do QR ("" = sem legenda)
  fg: string
  bg: string
  transparent: boolean
  margin: number // em "quadradinhos" do QR (4 é o recomendado)
  ecc: 'L' | 'M' | 'Q' | 'H'
}

export const DEFAULT_QR: QrSettings = {
  type: 'link', text: 'https://', pixKey: '', pixName: '', pixCity: '', pixAmount: '', pixMessage: '',
  wifiSsid: '', wifiPassword: '', wifiSecurity: 'WPA', wifiHidden: false, phone: '', message: '',
  caption: '', fg: '#000000', bg: '#FFFFFF', transparent: false, margin: 4, ecc: 'M',
}

/** Tira acentos e o que o Pix não aceita nos campos de nome e cidade. */
export function plainAscii(s: string): string {
  return s.normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[^\x20-\x7E]/g, '').trim()
}

/** Campo do BR Code: id + tamanho com 2 dígitos + valor. */
function emv(id: string, value: string): string {
  return id + String(value.length).padStart(2, '0') + value
}

/** CRC16-CCITT (polinômio 0x1021, começa em 0xFFFF), o do final do Pix copia e cola. */
export function crc16(s: string): string {
  let crc = 0xffff
  for (const b of new TextEncoder().encode(s)) {
    crc ^= b << 8
    for (let i = 0; i < 8; i++) crc = crc & 0x8000 ? ((crc << 1) ^ 0x1021) & 0xffff : (crc << 1) & 0xffff
  }
  return crc.toString(16).toUpperCase().padStart(4, '0')
}

/** Chave Pix como o banco espera: CPF/CNPJ só números, telefone com +55, e-mail em minúsculas. */
export function normalizePixKey(key: string): string {
  const k = key.trim()
  if (k.includes('@')) return k.toLowerCase()
  if (/^\+[\d\s().-]+$/.test(k)) return '+' + k.replace(/\D/g, '')
  if (/^[\d\s./()-]+$/.test(k)) return k.replace(/\D/g, '')
  return k // chave aleatória (com hífens) ou outra: como veio
}

/** Valor em reais com ponto e 2 casas ("10,5" → "10.50"); "" quando vazio ou inválido. */
export function pixAmount(v: string): string {
  const n = Number(v.trim().replace(/\s|R\$/gi, '').replace(/\.(?=\d{3}(\D|$))/g, '').replace(',', '.'))
  return v.trim() && Number.isFinite(n) && n > 0 ? n.toFixed(2) : ''
}

/** Pix copia e cola (BR Code estático do Banco Central). */
export function pixPayload(s: Pick<QrSettings, 'pixKey' | 'pixName' | 'pixCity' | 'pixAmount' | 'pixMessage'>): string {
  const key = normalizePixKey(s.pixKey)
  const name = plainAscii(s.pixName).slice(0, 25) || 'IGREJA'
  const city = plainAscii(s.pixCity).slice(0, 15) || 'BRASIL'
  const gui = emv('00', 'br.gov.bcb.pix') + emv('01', key)
  // a conta (campo 26) cabe em 99 caracteres: a mensagem usa o que sobrar
  const room = 99 - gui.length - 4
  const msg = room > 0 ? plainAscii(s.pixMessage).slice(0, room) : ''
  const account = gui + (msg ? emv('02', msg) : '')
  const amount = pixAmount(s.pixAmount)
  const body = emv('00', '01') + emv('26', account) + emv('52', '0000') + emv('53', '986') + (amount ? emv('54', amount) : '')
    + emv('58', 'BR') + emv('59', name) + emv('60', city) + emv('62', emv('05', '***')) + '6304'
  return body + crc16(body)
}

/** Escapa os caracteres especiais do formato WIFI: dos celulares. */
function wifiEscape(s: string): string {
  return s.replace(/([\\;,:"])/g, '\\$1')
}

export function wifiPayload(s: Pick<QrSettings, 'wifiSsid' | 'wifiPassword' | 'wifiSecurity' | 'wifiHidden'>): string {
  const pass = s.wifiSecurity === 'nopass' ? '' : `P:${wifiEscape(s.wifiPassword)};`
  return `WIFI:T:${s.wifiSecurity};S:${wifiEscape(s.wifiSsid)};${pass}${s.wifiHidden ? 'H:true;' : ''};`
}

/** Link do WhatsApp (wa.me) com DDI 55 quando o número veio só com DDD. */
export function whatsappPayload(phone: string, message: string): string {
  let digits = phone.replace(/\D/g, '')
  if (!phone.trim().startsWith('+') && (digits.length === 10 || digits.length === 11)) digits = '55' + digits
  return `https://wa.me/${digits}` + (message.trim() ? `?text=${encodeURIComponent(message.trim())}` : '')
}

/** O que vai dentro do QR, ou um aviso do que falta preencher. */
export function qrPayload(s: QrSettings): { text: string } | { error: string } {
  switch (s.type) {
    case 'pix':
      if (!s.pixKey.trim()) return { error: 'Digite a chave Pix.' }
      if (!plainAscii(s.pixName)) return { error: 'Digite o nome de quem recebe (como está no banco).' }
      if (!plainAscii(s.pixCity)) return { error: 'Digite a cidade.' }
      if (s.pixAmount.trim() && !pixAmount(s.pixAmount)) return { error: 'Valor inválido. Exemplo: 50,00 (ou deixe vazio).' }
      return { text: pixPayload(s) }
    case 'wifi':
      if (!s.wifiSsid.trim()) return { error: 'Digite o nome da rede Wi-Fi.' }
      if (s.wifiSecurity !== 'nopass' && !s.wifiPassword) return { error: 'Digite a senha do Wi-Fi (ou escolha "sem senha").' }
      return { text: wifiPayload(s) }
    case 'whatsapp':
      if (s.phone.replace(/\D/g, '').length < 10) return { error: 'Digite o número com DDD.' }
      return { text: whatsappPayload(s.phone, s.message) }
    case 'link': {
      const t = s.text.trim()
      if (!t || t === 'https://' || t === 'http://') return { error: 'Digite o link.' }
      return { text: /^[a-z][a-z0-9+.-]*:/i.test(t) ? t : 'https://' + t }
    }
    default:
      return s.text.trim() ? { text: s.text } : { error: 'Digite o texto.' }
  }
}

/** Nome do clip na grade. */
export function qrName(s: QrSettings): string {
  if (s.caption.trim()) return s.caption.trim().split('\n')[0].slice(0, 40)
  switch (s.type) {
    case 'pix': return 'QR Pix'
    case 'wifi': return `QR Wi-Fi ${s.wifiSsid.trim()}`.trim()
    case 'whatsapp': return 'QR WhatsApp'
    case 'link': return 'QR ' + s.text.trim().replace(/^https?:\/\//i, '').replace(/^www\./i, '').split(/[/?#]/)[0]
    default: return 'QR code'
  }
}

/** Matriz do QR (true = quadradinho escuro). Lança erro quando o conteúdo não cabe. */
export function qrMatrix(text: string, ecc: QrSettings['ecc']): boolean[][] {
  const qr = qrcode(0, ecc)
  qr.addData(text, 'Byte')
  qr.make()
  const n = qr.getModuleCount()
  return Array.from({ length: n }, (_, r) => Array.from({ length: n }, (_, c) => qr.isDark(r, c)))
}

/** Luminância relativa de uma cor #RRGGBB (0 = preto, 1 = branco). */
export function luminance(hex: string): number {
  const m = /^#?([0-9a-f]{6})$/i.exec(hex)
  if (!m) return 0
  const v = parseInt(m[1], 16)
  const ch = (x: number) => { const c = x / 255; return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4 }
  return 0.2126 * ch((v >> 16) & 255) + 0.7152 * ch((v >> 8) & 255) + 0.0722 * ch(v & 255)
}

/** Aviso quando as cores deixam o QR difícil de ler (claro sobre escuro, ou pouco contraste). */
export function qrColorWarning(s: QrSettings): string | null {
  if (s.transparent) return luminance(s.fg) > 0.4 ? 'Com fundo transparente, use quadradinhos escuros e ponha o QR sobre um fundo claro.' : null
  const f = luminance(s.fg), b = luminance(s.bg)
  if (f > b) return 'Quadradinhos mais claros que o fundo: muitos celulares não leem. Use escuro sobre claro.'
  if ((b + 0.05) / (f + 0.05) < 4) return 'Pouco contraste entre as cores: o celular pode não ler de longe.'
  return null
}

/**
 * Desenha o QR (e a legenda embaixo) num canvas de ~1080 px. A imagem é nítida (cada quadradinho é um número
 * inteiro de pixels) e o tamanho na tela se ajusta nas propriedades do clip, como qualquer imagem.
 */
export function drawQr(canvas: HTMLCanvasElement, matrix: boolean[][], s: QrSettings, target = 1080) {
  const n = matrix.length
  const margin = Math.max(0, Math.min(10, Math.round(s.margin)))
  const total = n + margin * 2
  const cell = Math.max(2, Math.floor(target / total))
  const side = total * cell
  const lines = s.caption.trim() ? s.caption.trim().split('\n').slice(0, 3) : []
  const fontPx = Math.round(side * 0.075)
  const lineH = Math.round(fontPx * 1.25)
  const captionH = lines.length ? lines.length * lineH + Math.round(fontPx * 0.6) + (margin === 0 ? Math.round(fontPx * 0.4) : 0) : 0
  canvas.width = side
  canvas.height = side + captionH
  const ctx = canvas.getContext('2d')!
  ctx.clearRect(0, 0, canvas.width, canvas.height)
  if (!s.transparent) { ctx.fillStyle = s.bg; ctx.fillRect(0, 0, canvas.width, canvas.height) }
  ctx.fillStyle = s.fg
  for (let r = 0; r < n; r++)
    for (let c = 0; c < n; c++)
      if (matrix[r][c]) ctx.fillRect((c + margin) * cell, (r + margin) * cell, cell, cell)
  if (lines.length) {
    ctx.font = `bold ${fontPx}px "Segoe UI", Arial, sans-serif`
    ctx.textAlign = 'center'
    ctx.textBaseline = 'top'
    // a legenda fica logo abaixo do QR (a margem de baixo do QR já separa)
    let y = side - Math.round(margin * cell * 0.5) + (margin === 0 ? Math.round(fontPx * 0.4) : 0)
    for (const line of lines) {
      let size = fontPx
      // linha comprida: diminui a letra para caber na largura
      while (size > 12 && ctx.measureText(line).width > side * 0.94) { size -= 2; ctx.font = `bold ${size}px "Segoe UI", Arial, sans-serif` }
      ctx.fillText(line, side / 2, y)
      ctx.font = `bold ${fontPx}px "Segoe UI", Arial, sans-serif`
      y += lineH
    }
  }
}
