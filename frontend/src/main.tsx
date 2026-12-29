import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter } from 'react-router-dom'
import '@fontsource-variable/inter'
import './tokens.css'
import './app.css'
import App from './App.tsx'
import { AppProvider } from './context/AppContext.tsx'
import { installErrorReporting } from './errorReporting.ts'

installErrorReporting()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <AppProvider>
        <App />
      </AppProvider>
    </BrowserRouter>
  </StrictMode>,
)
