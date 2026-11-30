import { useEffect, useRef, useState, type ReactNode } from 'react'
import { NavLink, useNavigate } from 'react-router-dom'
import { api } from '../api'
import { isPortaria, useAuth } from '../auth'
import { beep, blinkTitle, disablePushForLogout, enablePush, pushState, refreshPushSubscription, setBadge, unlockAudio, type PushState } from '../notify'
import { useRealtime } from '../realtime'
import type { BridgeStatus, Conversation } from '../types'

type InstallEvent = Event & { prompt: () => Promise<void>; userChoice: Promise<{ outcome: string }> }

/** Casca do app: topo, navegação, aviso de notificações, alertas sonoros e contador no ícone. */
export function Shell({ children }: { children: ReactNode }) {
  const { me, logout } = useAuth()
  const rt = useRealtime()
  const navigate = useNavigate()
  const [push, setPush] = useState<PushState | null>(null)
  const [install, setInstall] = useState<InstallEvent | null>(null)
  const [bridge, setBridge] = useState<BridgeStatus | null>(null)
  const [menu, setMenu] = useState(false)
  const portaria = isPortaria(me)

  useEffect(() => { pushState().then(setPush).catch(() => setPush('unsupported')) }, [])
  useEffect(() => { void refreshPushSubscription() }, [me?.id])

  useEffect(() => {
    const onPrompt = (e: Event) => { e.preventDefault(); setInstall(e as InstallEvent) }
    window.addEventListener('beforeinstallprompt', onPrompt)
    return () => window.removeEventListener('beforeinstallprompt', onPrompt)
  }, [])

  // Toque na notificação → o service worker pede para abrir a conversa certa.
  useEffect(() => {
    if (!('serviceWorker' in navigator)) return
    const onMsg = (e: MessageEvent) => {
      if (e.data?.type === 'open' && e.data.url) {
        const u = new URL(e.data.url)
        navigate(u.pathname + u.search)
      }
    }
    navigator.serviceWorker.addEventListener('message', onMsg)
    return () => navigator.serviceWorker.removeEventListener('message', onMsg)
  }, [navigate])

  // Som liberado no primeiro clique (exigência dos navegadores).
  useEffect(() => {
    const once = () => { unlockAudio(); document.removeEventListener('pointerdown', once) }
    document.addEventListener('pointerdown', once)
    return () => document.removeEventListener('pointerdown', once)
  }, [])

  // Alertas sonoros com a tela aberta.
  useEffect(() => {
    const seen = new Set<string>()
    const offs = [
      rt.onRequest((r) => {
        const key = `${r.id}:${r.status}:${r.accessStatus}:${r.enteredAtUtc ?? ''}`
        if (seen.has(key)) return
        seen.add(key)
        if (r.status === 'Pending' && me?.officeId === r.officeId) {
          beep('urgent')
          blinkTitle('Visitante na portaria')
        } else if (portaria && r.origin === 'Portaria' && (r.status === 'Approved' || r.status === 'Denied') && r.accessStatus !== 'Registering') {
          if (r.accessStatus === 'Queued' || r.status === 'Denied' || r.accessStatus === 'Registered') beep('soft')
        } else if (r.accessStatus === 'Failed') {
          beep('urgent')
        }
      }),
      rt.onMessage((m) => {
        if (m.senderUserId && m.senderUserId !== me?.id && m.kind === 'Text') {
          beep('soft')
          blinkTitle('Nova mensagem')
        }
      }),
    ]
    return () => offs.forEach((off) => off())
  }, [rt, me, portaria])

  // Contador no ícone do app instalado (não lidas + visitantes aguardando).
  useEffect(() => {
    const update = () => api<Conversation[]>('/api/conversations')
      .then((list) => setBadge(list.reduce((n, c) => n + c.unread + c.pendingRequests, 0)))
      .catch(() => {})
    update()
    const offs = [rt.onMessage(update), rt.onRequest(update), rt.onResync(update)]
    const onVis = () => { if (document.visibilityState === 'visible') update() }
    document.addEventListener('visibilitychange', onVis)
    return () => { offs.forEach((off) => off()); document.removeEventListener('visibilitychange', onVis) }
  }, [rt])

  // Situação da Ponte (só a portaria precisa saber).
  const bridgeTimer = useRef<number>(undefined)
  useEffect(() => {
    if (!portaria) return
    const load = () => api<BridgeStatus>('/api/bridge/status').then(setBridge).catch(() => {})
    load()
    bridgeTimer.current = window.setInterval(load, 60000)
    return () => window.clearInterval(bridgeTimer.current)
  }, [portaria, rt.bridgeConnected])

  const bridgeOnline = rt.bridgeConnected ?? bridge?.connected ?? null

  const turnOnPush = async () => {
    try { setPush(await enablePush()) } catch { setPush(await pushState()) }
  }

  const doLogout = async () => {
    await disablePushForLogout()
    logout()
    navigate('/')
  }

  return (
    <div className="shell">
      <header className="topbar">
        <div className="brand">
          <svg viewBox="0 0 64 64" width="26" height="26" aria-hidden="true"><rect width="64" height="64" rx="14" fill="rgba(255,255,255,.15)" /><path d="M20 50V18a4 4 0 0 1 4-4h16a4 4 0 0 1 4 4v32M14 50h36" fill="none" stroke="#fff" strokeWidth="4" strokeLinecap="round" strokeLinejoin="round" /><circle cx="37" cy="33" r="2.6" fill="#fff" /></svg>
          <span>{me?.officeName ?? me?.buildingName}</span>
        </div>
        <nav className="tabs">
          {portaria ? (
            <>
              <NavLink to="/" end>Conversas</NavLink>
              <NavLink to="/hoje">Hoje</NavLink>
              {me?.role === 'Admin' && <NavLink to="/admin">Administração</NavLink>}
            </>
          ) : (
            <>
              <NavLink to="/" end>Portaria</NavLink>
              <NavLink to="/pre-cadastros">Pré-cadastros</NavLink>
            </>
          )}
        </nav>
        <div className="topbar-right">
          {rt.status !== 'online' && <span className="conn-pill conn-bad">{rt.status === 'reconnecting' ? 'Reconectando…' : 'Sem conexão'}</span>}
          {portaria && bridgeOnline !== null && (
            <span className={`conn-pill ${bridgeOnline ? 'conn-ok' : 'conn-bad'}`}
              title={bridgeOnline ? 'O servidor das catracas está conectado.' : 'O servidor das catracas está desconectado: liberações ficam na fila até ele voltar.'}>
              Catracas {bridgeOnline ? 'online' : 'offline'}
            </span>
          )}
          <div className="user-menu">
            <button className="user-btn" onClick={() => setMenu((v) => !v)} aria-expanded={menu}>{me?.displayName} ▾</button>
            {menu && (
              <div className="menu" onMouseLeave={() => setMenu(false)}>
                <NavLink to="/senha" onClick={() => setMenu(false)}>Trocar senha</NavLink>
                <button onClick={doLogout}>Sair</button>
              </div>
            )}
          </div>
        </div>
      </header>

      {push === 'off' && (
        <div className="banner">
          <span><b>Ative os alertas</b> para saber na hora quando {portaria ? 'o consultório responder' : 'chegar um visitante'}, mesmo com o app minimizado.</span>
          <button className="btn btn-primary btn-sm" onClick={turnOnPush}>Ativar alertas</button>
        </div>
      )}
      {push === 'denied' && (
        <div className="banner banner-warn">
          <span>Os alertas estão bloqueados neste navegador. Libere em “Notificações” no cadeado ao lado do endereço.</span>
        </div>
      )}
      {push === 'needs-install' && (
        <div className="banner">
          <span>No iPhone, toque em <b>Compartilhar → Adicionar à Tela de Início</b> e abra pelo ícone para receber alertas.</span>
        </div>
      )}
      {install && (
        <div className="banner">
          <span>Instale o app para abrir com um clique e receber alertas como um programa.</span>
          <button className="btn btn-sm" onClick={async () => { await install.prompt(); setInstall(null) }}>Instalar</button>
        </div>
      )}

      <main className="main">{children}</main>
    </div>
  )
}
