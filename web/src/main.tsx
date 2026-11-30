import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom'
import { AuthProvider, isPortaria, useAuth } from './auth'
import { RealtimeProvider } from './realtime'
import { ToastProvider, Spinner } from './components/ui'
import { Shell } from './pages/Shell'
import { Home } from './pages/Home'
import { Today } from './pages/Today'
import { PreRegistrations } from './pages/PreRegistrations'
import { Admin } from './pages/Admin'
import { People } from './pages/People'
import { ChangePassword, Login, Selfie } from './pages/Public'
import './index.css'

function App() {
  const { me, loading } = useAuth()
  if (loading) return <div className="auth-page"><Spinner /></div>

  return (
    <Routes>
      {/* Pública: o visitante abre pelo celular, sem login. */}
      <Route path="/selfie/:token" element={<Selfie />} />
      <Route path="*" element={!me ? <Login /> : (
        <RealtimeProvider>
          <Shell>
            <Routes>
              <Route path="/" element={<Home />} />
              <Route path="/senha" element={<ChangePassword />} />
              {isPortaria(me) && <Route path="/hoje" element={<Today />} />}
              {me.role === 'Admin' && <Route path="/admin" element={<Admin />} />}
              {me.role === 'Admin' && <Route path="/pessoas" element={<People />} />}
              {me.role === 'Consultorio' && <Route path="/pre-cadastros" element={<PreRegistrations />} />}
              <Route path="*" element={<Navigate to="/" replace />} />
            </Routes>
          </Shell>
        </RealtimeProvider>
      )} />
    </Routes>
  )
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <ToastProvider>
        <AuthProvider>
          <App />
        </AuthProvider>
      </ToastProvider>
    </BrowserRouter>
  </StrictMode>,
)

if ('serviceWorker' in navigator && import.meta.env.PROD) {
  window.addEventListener('load', () => { navigator.serviceWorker.register('/sw.js').catch(() => {}) })
}
