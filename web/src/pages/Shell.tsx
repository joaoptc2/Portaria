import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react'
import { NavLink, useNavigate } from 'react-router-dom'
import { api } from '../api'
import { isPortaria, useAuth } from '../auth'
import { isViewingOffice } from '../activeView'
import { beep, blinkTitle, disablePushForLogout, enablePush, pushState, refreshPushSubscription, setBadge, setTitleCount, unlockAudio, type PushState } from '../notify'
import { useRealtime } from '../realtime'
import type { BridgeStatus, Conversation, Message } from '../types'
import { useToast } from '../components/ui'

type InstallEvent = Event & { prompt: () => Promise<void>; userChoice: Promise<{ outcome: string }> }

interface Notice {
  id: number
  officeId: string
  title: string
  body: string
  urgent: boolean
}

/**
 * Casca do app: topo, navegação, avisos de mensagem nova dentro do app, alertas sonoros,
 * contadores (menu, aba do navegador e ícone do app instalado) e o controle das notificações.
 */
export function Shell({ children }: { children: ReactNode }) {
  const { me, logout } = useAuth()
  const rt = useRealtime()
  const toast = useToast()
  const navigate = useNavigate()
  const [push, setPush] = useState<PushState | null>(null)
  const [install, setInstall] = useState<InstallEvent | null>(null)
  const [bridge, setBridge] = useState<BridgeStatus | null>(null)
  const [menu, setMenu] = useState(false)
  const [unread, setUnread] = useState(0)
  const [notices, setNotices] = useState<Notice[]>([])
  const [hideBanner, setHideBanner] = useState(() => { try { return localStorage.getItem('portaria.hidePushBanner') === '1' } catch { return false } })
  const closeBanner = () => { setHideBanner(true); try { localStorage.setItem('portaria.hidePushBanner', '1') } catch { /* sem armazenamento */ } }
  const portaria = isPortaria(me)
  const conversations = useRef<Map<string, string>>(new Map())

  useEffect(() => { pushState().then(setPush).catch(() => setPush('unsupported')) }, [])
  useEffect(() => { void refreshPushSubscription() }, [me?.id])

  useEffect(() => {
    const onPrompt = (e: Event) => { e.preventDefault(); setInstall(e as InstallEvent) }
    window.addEventListener('beforeinstallprompt', onPrompt)
    return () => window.removeEventListener('beforeinstallprompt', onPrompt)
  }, [])

  // Toque na notificação do sistema → o service worker pede para abrir a conversa certa.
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

  const openOffice = useCallback((officeId: string) => {
    navigate(portaria ? `/?office=${officeId}` : '/')
  }, [navigate, portaria])

  const dismiss = (id: number) => setNotices((l) => l.filter((n) => n.id !== id))

  // Aviso de mensagem nova dentro do app: quem mandou + o texto, clicável, em qualquer tela.
  // Não aparece para a conversa que já está aberta na frente da pessoa.
  useEffect(() => {
    const offs = [
      rt.onMessage((m: Message) => {
        if (m.senderUserId === me?.id) return
        const urgent = m.kind === 'AccessRequest'
        if (urgent) { beep('urgent'); blinkTitle('Visitante na portaria') }
        else if (m.kind === 'Text') { beep('soft'); blinkTitle('Nova mensagem') }
        if (isViewingOffice(m.officeId)) return
        const from = portaria
          ? (conversations.current.get(m.officeId) ?? 'Consultório')
          : 'Portaria'
        const title = m.kind === 'Text' ? `${m.senderName ?? from}${portaria ? ` · ${from}` : ''}` : from
        const notice: Notice = { id: Date.now() + Math.random(), officeId: m.officeId, title, body: m.body, urgent }
        setNotices((l) => [...l.slice(-3), notice])
        if (!urgent) window.setTimeout(() => dismiss(notice.id), 9000)
      }),
      rt.onRequest((r) => {
        if (r.accessStatus === 'Failed') beep('urgent')
      }),
    ]
    return () => offs.forEach((off) => off())
  }, [rt, me, portaria])

  // Contadores: não lidas + visitantes aguardando → menu, título da aba e ícone do app.
  useEffect(() => {
    const update = () => api<Conversation[]>('/api/conversations')
      .then((list) => {
        conversations.current = new Map(list.map((c) => [c.officeId, c.officeName]))
        const total = list.reduce((n, c) => n + c.unread + c.pendingRequests, 0)
        setUnread(total)
        setBadge(total)
        setTitleCount(total)
      })
      .catch(() => {})
    update()
    let timer: number | undefined
    const soon = () => { window.clearTimeout(timer); timer = window.setTimeout(update, 400) }
    const offs = [rt.onMessage(soon), rt.onRequest(soon), rt.onResync(update)]
    const onVis = () => { if (document.visibilityState === 'visible') update() }
    document.addEventListener('visibilitychange', onVis)
    return () => { offs.forEach((off) => off()); document.removeEventListener('visibilitychange', onVis); window.clearTimeout(timer) }
  }, [rt])

  // Situação da Ponte (só a portaria precisa saber).
  useEffect(() => {
    if (!portaria) return
    const load = () => api<BridgeStatus>('/api/bridge/status').then(setBridge).catch(() => {})
    load()
    const t = window.setInterval(load, 60000)
    return () => window.clearInterval(t)
  }, [portaria, rt.bridgeConnected])

  const bridgeOnline = rt.bridgeConnected ?? bridge?.connected ?? null

  const turnOnPush = async () => {
    setMenu(false)
    try {
      const state = await enablePush()
      setPush(state)
      if (state === 'on') toast('Alertas ativados neste aparelho')
      else if (state === 'denied') toast('O navegador bloqueou os alertas. Libere em Notificações, no cadeado ao lado do endereço.', 'error')
    } catch (e) {
      toast(`Não foi possível ativar: ${(e as Error).message}`, 'error')
      setPush(await pushState())
    }
  }

  const testPush = async () => {
    setMenu(false)
    try {
      const r = await api<{ devices: number; sent: number; problems: string[] }>('/api/push/test', { method: 'POST' })
      if (r.sent > 0) toast(`Teste enviado para ${r.sent} aparelho(s). Se não aparecer em alguns segundos, veja as permissões de notificação do aparelho.`)
      if (r.problems.length) toast(r.problems.join(' '), 'error')
    } catch (e) { toast((e as Error).message, 'error') }
  }

  const doLogout = async () => {
    await disablePushForLogout()
    logout()
    navigate('/')
  }

  const homeLabel = portaria ? 'Conversas' : 'Portaria'

  return (
    <div className="shell">
      <header className="topbar">
        <div className="brand">
          <svg viewBox="0 0 64 64" width="26" height="26" aria-hidden="true"><rect width="64" height="64" rx="14" fill="rgba(255,255,255,.15)" /><path d="M20 50V18a4 4 0 0 1 4-4h16a4 4 0 0 1 4 4v32M14 50h36" fill="none" stroke="#fff" strokeWidth="4" strokeLinecap="round" strokeLinejoin="round" /><circle cx="37" cy="33" r="2.6" fill="#fff" /></svg>
          <span>{me?.officeName ?? me?.buildingName}</span>
        </div>
        <nav className="tabs">
          <NavLink to="/" end>{homeLabel}{unread > 0 && <span className="tab-badge">{unread > 99 ? '99+' : unread}</span>}</NavLink>
          {portaria ? (
            <>
              <NavLink to="/hoje">Hoje</NavLink>
              {me?.role === 'Admin' && <NavLink to="/pessoas">Pessoas</NavLink>}
              {me?.role === 'Admin' && <NavLink to="/admin">Admin</NavLink>}
            </>
          ) : (
            <NavLink to="/pre-cadastros">Pré-cadastros</NavLink>
          )}
        </nav>
        <div className="topbar-right">
          {rt.status !== 'online' && <span className="conn-pill conn-bad">{rt.status === 'reconnecting' ? 'Reconectando…' : 'Sem conexão'}</span>}
          {portaria && bridgeOnline !== null && (
            <span className={`conn-pill conn-bridge ${bridgeOnline ? 'conn-ok' : 'conn-bad'}`}
              title={bridgeOnline ? 'O servidor das catracas está conectado.' : 'O servidor das catracas está desconectado: liberações ficam na fila até ele voltar.'}>
              Catracas {bridgeOnline ? 'online' : 'offline'}
            </span>
          )}
          <div className="user-menu">
            <button className="user-btn" onClick={() => setMenu((v) => !v)} aria-expanded={menu} aria-label="Menu do usuário">
              <span className="user-name">{me?.displayName}</span>
              <span className="avatar" aria-hidden="true">{(me?.displayName ?? '?').slice(0, 1).toUpperCase()}</span>
            </button>
            {menu && (
              <>
                <div className="menu-backdrop" onClick={() => setMenu(false)} />
                <div className="menu">
                  <div className="menu-head">{me?.displayName}</div>
                  {push !== 'on' && push !== 'unsupported' && <button onClick={turnOnPush}>Ativar alertas neste aparelho</button>}
                  <button onClick={testPush}>Testar notificação</button>
                  <NavLink to="/senha" onClick={() => setMenu(false)}>Trocar senha</NavLink>
                  <button onClick={doLogout}>Sair</button>
                </div>
              </>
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
      {push === 'denied' && !hideBanner && (
        <div className="banner banner-warn banner-row">
          <span>Alertas bloqueados neste navegador. Libere em “Notificações” no cadeado ao lado do endereço (celular: Configurações → Apps → navegador → Notificações).</span>
          <button className="icon-btn" aria-label="Fechar aviso" onClick={closeBanner}>✕</button>
        </div>
      )}
      {push === 'needs-install' && !hideBanner && (
        <div className="banner banner-row">
          <span>No iPhone, toque em <b>Compartilhar → Adicionar à Tela de Início</b> e abra pelo ícone para receber alertas.</span>
          <button className="icon-btn" aria-label="Fechar aviso" onClick={closeBanner}>✕</button>
        </div>
      )}
      {install && (
        <div className="banner">
          <span>Instale o app para abrir com um toque e receber alertas como um programa.</span>
          <button className="btn btn-sm" onClick={async () => { await install.prompt(); setInstall(null) }}>Instalar</button>
        </div>
      )}

      <main className="main">{children}</main>

      {notices.length > 0 && (
        <div className="notices" role="status" aria-live="polite">
          {notices.map((n) => (
            <div key={n.id} className={`notice ${n.urgent ? 'notice-urgent' : ''}`}>
              <button className="notice-body" onClick={() => { dismiss(n.id); openOffice(n.officeId) }}>
                <strong>{n.title}</strong>
                <span>{n.body}</span>
              </button>
              <button className="icon-btn" aria-label="Fechar aviso" onClick={() => dismiss(n.id)}>✕</button>
            </div>
          ))}
        </div>
      )}
    </div>
  )
}
