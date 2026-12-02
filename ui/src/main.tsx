import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import App from './App.tsx'
import { StageApp } from './StageApp.tsx'
import { KineticLiveApp } from './KineticLiveApp.tsx'
import './App.css'
import './numberEdit'
import './rangeFill'
import { ErrorBoundary, installErrorReporting } from './errorReport'

// a mesma UI serve a janela de controle e a tela de retorno (index.html#stage)
const isStage = location.hash === '#stage'
const where = isStage ? 'interface (retorno)' : location.hash === '#kinetic' ? 'interface (letra animada)' : 'interface (tela)'
installErrorReporting(where)

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ErrorBoundary where={where}>
      {isStage ? <StageApp /> : location.hash === '#kinetic' ? <KineticLiveApp /> : <App />}
    </ErrorBoundary>
  </StrictMode>,
)
