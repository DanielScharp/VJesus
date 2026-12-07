import { Component, type ReactNode } from 'react'
import { send } from './bridge'

// Erros da interface (JavaScript) vão para o registro de erros do VJesus (Menu → Erros e travamentos),
// com a pilha, para o desenvolvedor ver sem a pessoa precisar contar.

let sent = 0
const recent = new Map<string, number>()

export function reportUiError(where: string, message: string, stack?: string | null) {
  try {
    const now = Date.now()
    if (sent >= 30 || now - (recent.get(message) ?? 0) < 10_000) return // erro em laço: não inunda o registro
    recent.set(message, now)
    sent++
    send({ type: 'uiError', where, message: message.slice(0, 500), stack: stack?.slice(0, 4000) ?? null })
  } catch { /* o aviso do erro nunca pode virar outro erro */ }
}

export function installErrorReporting(where: string) {
  window.addEventListener('error', (e) => {
    // imagem ou fonte que não carregou também chega aqui, sem "error": não é erro do programa
    if (!e.error && !e.message) return
    reportUiError(where, e.message || String(e.error), e.error instanceof Error ? e.error.stack : null)
  })
  window.addEventListener('unhandledrejection', (e) => {
    const r = e.reason
    reportUiError(where, r instanceof Error ? r.message : String(r), r instanceof Error ? r.stack : null)
  })
}

/**
 * Se uma parte da tela de controle quebrar ao desenhar, mostra um aviso com "Recarregar" em vez de deixar a
 * janela em branco. O telão não depende desta página: continua no ar.
 */
export class ErrorBoundary extends Component<{ where: string; children: ReactNode }, { failed: string | null }> {
  state = { failed: null as string | null }

  static getDerivedStateFromError(error: unknown) {
    return { failed: error instanceof Error ? error.message : String(error) }
  }

  componentDidCatch(error: unknown, info: { componentStack?: string | null }) {
    reportUiError(this.props.where + ' (desenho)', error instanceof Error ? error.message : String(error),
      (error instanceof Error ? error.stack ?? '' : '') + '\nComponentes:' + (info.componentStack ?? ''))
  }

  render() {
    if (this.state.failed === null) return this.props.children
    return (
      <div className="boot-error">
        <h2>A tela de controle teve um problema</h2>
        <p>O telão continua no ar. Clique em “Recarregar” para voltar; o erro ficou anotado em Menu → Erros e travamentos.</p>
        <p className="meta">{this.state.failed}</p>
        <button onClick={() => location.reload()}>Recarregar a tela de controle</button>
      </div>
    )
  }
}
