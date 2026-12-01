import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { onMessage, send, type ColorMode, type CompMode, type DecodeMode, type PerformanceState } from './bridge'

const MODES: { id: DecodeMode; label: string; hint: string }[] = [
  { id: 'auto', label: 'Automático (recomendado)', hint: 'Vídeos pesados (maiores que Full HD, HEVC, AV1, VP9) vão para a placa de vídeo; os leves ficam no processador, que abre sem esforço.' },
  { id: 'gpu', label: 'Placa de vídeo', hint: 'Todos os vídeos que a placa aceita vão para ela (HAP continua como está, já é leve).' },
  { id: 'cpu', label: 'Processador', hint: 'Como era antes. Use se algum driver de vídeo der problema.' },
]

const FPS: { id: 'auto' | '60' | '30'; label: string; hint: string }[] = [
  { id: 'auto', label: 'Automático (recomendado)', hint: '60 enquanto o computador aguenta; se começar a faltar, passa a 30 sozinho (sem engasgos) e volta a 60 quando sobrar folga.' },
  { id: '60', label: '60 fps (mais suave)', hint: 'Transições, letras animadas e fundos animados mais fluidos. Pede o dobro da placa de vídeo.' },
  { id: '30', label: '30 fps (mais leve)', hint: 'Metade do trabalho da placa de vídeo. Bom para computador fraco ou notebook; vídeos comuns (30 fps) ficam iguais.' },
]

const COMP: { id: CompMode; label: string; hint: string }[] = [
  { id: 'auto', label: 'Automática (recomendado)', hint: '1280×720 com o modo computador fraco ligado ou quando todas as telas de saída têm até 1280×720 (projetor 1024×768, TV 720p) e não há Spout/NDI; senão 1920×1080.' },
  { id: '1080', label: '1920×1080 (Full HD)', hint: 'Imagem mais nítida em telão Full HD ou maior.' },
  { id: '720', label: '1280×720 (mais leve)', hint: 'Menos da metade do trabalho da placa de vídeo em cada efeito e mistura. Letras e posições ficam no mesmo lugar, só um pouco menos nítidas num telão Full HD.' },
]

const COLOR: { id: ColorMode; label: string; hint: string }[] = [
  { id: 'gpu', label: 'Placa de vídeo (recomendado)', hint: 'O processador só entrega o vídeo como sai do arquivo e a placa faz a conversão das cores. Bem mais leve para computador fraco.' },
  { id: 'cpu', label: 'Processador', hint: 'Como era antes. Use se as cores dos vídeos aparecerem erradas ou se o vídeo não aparecer.' },
]

const NAME: Record<DecodeMode, string> = { auto: 'Automático', gpu: 'Placa de vídeo', cpu: 'Processador' }

/** Menu → Desempenho do vídeo: onde decodificar os vídeos e um teste para descobrir o melhor neste PC. */
export function PerformanceDialog({ onClose }: { onClose: () => void }) {
  const [st, setSt] = useState<PerformanceState | null>(null)
  useEffect(() => {
    const off = onMessage((m) => { if (m.type === 'performance') setSt(m) })
    send({ type: 'performanceGet' })
    const timer = setInterval(() => send({ type: 'performanceGet' }), 2000)
    return () => { off(); clearInterval(timer) }
  }, [])

  const test = st?.test
  // fora do topo da tela (lá o texto não quebra linha e a posição é relativa à barra)
  return createPortal(
    <div className="modal-back" onMouseDown={onClose}>
      <div className="modal perf-dialog" onMouseDown={(e) => e.stopPropagation()}>
        <h3>Desempenho do vídeo</h3>
        {st?.device && <p className={st.device.includes('WARP') || st.device.startsWith('DirectX 10') ? 'warn-text' : 'meta'}>Placa de vídeo: {st.device}{st.device.includes('WARP') ? ' (sem placa compatível, o telão fica lento; instale o driver de vídeo)' : st.device.startsWith('DirectX 10') ? ' (modo compatível; ligue o modo computador fraco)' : ''}</p>}
        <label className={`perf-low ${st?.lowEnd ? 'on' : ''}`}>
          <input type="checkbox" checked={!!st?.lowEnd} onChange={(e) => send({ type: 'performanceSet', lowEnd: e.target.checked })} />
          <span>
            <b>Modo computador fraco</b>
            <small>Para PC antigo ou notebook simples: telão a 30 fps, prévias da tela de controle mais leves, não abre o próximo vídeo antes da hora e letra animada em 720p. O que vai para o público continua igual, só menos fluido nas animações.</small>
          </span>
        </label>
        <p className="meta">Onde os vídeos são decodificados neste computador. A escolha fica salva neste PC e vale para os vídeos que começarem a tocar depois.</p>
        <div className="perf-modes">
          {MODES.map((m) => (
            <label key={m.id} className={`perf-mode ${st?.decode === m.id ? 'on' : ''}`}>
              <input type="radio" name="decode" checked={st?.decode === m.id} onChange={() => send({ type: 'performanceSet', decode: m.id })} />
              <span><b>{m.label}</b><small>{m.hint}</small></span>
            </label>
          ))}
        </div>

        <h4 className="perf-sub">Quadros por segundo do telão</h4>
        <div className="perf-modes">
          {FPS.map((m) => (
            <label key={m.id} className={`perf-mode ${(st?.fps ?? 'auto') === m.id ? 'on' : ''}`}>
              <input type="radio" name="fps" checked={(st?.fps ?? 'auto') === m.id} onChange={() => send({ type: 'performanceSet', fps: m.id })} />
              <span><b>{m.label}</b><small>{m.hint}</small></span>
            </label>
          ))}
        </div>

        {st?.lowEnd && <p className="meta">Com o modo computador fraco ligado, o telão fica em 30 fps.</p>}
        {!st?.lowEnd && st?.fps === 'auto' && st.fpsNow && <p className="meta">Agora: {st.fpsNow} fps{st.fpsNow === 30 ? ' (o computador não estava aguentando 60; volta sozinho quando sobrar folga)' : ''}</p>}
        <h4 className="perf-sub">Resolução da composição</h4>
        <div className="perf-modes">
          {COMP.map((m) => (
            <label key={m.id} className={`perf-mode ${(st?.comp ?? 'auto') === m.id ? 'on' : ''}`}>
              <input type="radio" name="comp" checked={(st?.comp ?? 'auto') === m.id} onChange={() => send({ type: 'performanceSet', comp: m.id })} />
              <span><b>{m.label}</b><small>{m.hint}</small></span>
            </label>
          ))}
        </div>
        {st?.compNow && <p className="meta">Agora: {st.compNow === 720 ? '1280×720' : '1920×1080'}. Spout e NDI saem nesse mesmo tamanho.</p>}

        <h4 className="perf-sub">Conversão de cor dos vídeos</h4>
        <div className="perf-modes">
          {COLOR.map((m) => (
            <label key={m.id} className={`perf-mode ${(st?.color ?? 'gpu') === m.id ? 'on' : ''}`}>
              <input type="radio" name="color" checked={(st?.color ?? 'gpu') === m.id} onChange={() => send({ type: 'performanceSet', color: m.id })} />
              <span><b>{m.label}</b><small>{m.hint}</small></span>
            </label>
          ))}
        </div>
        <p className="meta">Vale para os vídeos que começarem a tocar depois. HAP, vídeos com transparência e imagens não mudam.</p>
        <div className="perf-test">
          <button disabled={!st || st.testing} onClick={() => send({ type: 'performanceTest' })}>
            {st?.testing ? 'Testando… (uns 15 segundos)' : 'Testar este computador'}
          </button>
          <span className="meta">Toca os vídeos mais pesados da grade por alguns segundos, sem aparecer no telão, dos dois jeitos.</span>
        </div>
        {test && 'error' in test && <p className="warn-text">{test.error}</p>}
        {test && 'cpu' in test && (
          <div className="perf-result">
            <table>
              <thead><tr><th /><th>Fluidez</th><th>Processador usado</th></tr></thead>
              <tbody>
                <tr><td>Processador</td><td>{test.cpu.smooth}%</td><td>{test.cpu.usage}%</td></tr>
                <tr>
                  <td>Placa de vídeo{test.gpu.count !== test.gpu.total ? ` (${test.gpu.count} de ${test.gpu.total} vídeos)` : ''}</td>
                  <td>{test.gpu.count ? `${test.gpu.smooth}%` : '—'}</td><td>{test.gpu.count ? `${test.gpu.usage}%` : '—'}</td>
                </tr>
              </tbody>
            </table>
            <p><b>Sugestão: {NAME[test.suggestion]}.</b> {test.why}</p>
            {st && st.decode !== test.suggestion && (
              <button onClick={() => send({ type: 'performanceSet', decode: test.suggestion })}>Usar {NAME[test.suggestion]}</button>
            )}
            <p className="meta">Vídeos testados: {test.files.join(', ')}</p>
          </div>
        )}

        {st && st.layers.length > 0 && (
          <div className="perf-layers">
            <div className="meta">Tocando agora:</div>
            {st.layers.map((l, i) => (
              <div key={i} className="perf-layer">
                <span>{l.layer}: {l.clip}</span>
                <span className="meta">{l.size} · {l.codec}</span>
                <span className={l.gpu ? 'perf-tag gpu' : 'perf-tag'}>{l.gpu ? 'placa de vídeo' : 'processador'}</span>
              </div>
            ))}
          </div>
        )}
        <div className="modal-actions"><button onClick={onClose}>Fechar</button></div>
      </div>
    </div>,
    document.body,
  )
}
