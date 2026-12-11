import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import App from './App.tsx'
import { OutsideRiskHost } from './components/OutsideRiskDialog.tsx'
import './index.css'
import { watchVisibleArea } from './lib/visibleArea.ts'

watchVisibleArea()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
    <OutsideRiskHost />
  </StrictMode>,
)
