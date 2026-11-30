import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr'
import { getToken } from './api'
import type { AccessRequest, Message } from './types'

type Listener<T> = (payload: T) => void

interface Realtime {
  /** "online": conectado; "reconnecting": caiu e está voltando; "offline": sem conexão. */
  status: 'online' | 'reconnecting' | 'offline'
  bridgeConnected: boolean | null
  onMessage: (fn: Listener<Message>) => () => void
  onRequest: (fn: Listener<AccessRequest>) => () => void
  /** Disparado ao reconectar: as telas recarregam o que pode ter chegado enquanto estava fora. */
  onResync: (fn: () => void) => () => void
}

const Ctx = createContext<Realtime | null>(null)

export function RealtimeProvider({ children }: { children: ReactNode }) {
  const [status, setStatus] = useState<Realtime['status']>('offline')
  const [bridgeConnected, setBridgeConnected] = useState<boolean | null>(null)
  const listeners = useRef({
    message: new Set<Listener<Message>>(),
    request: new Set<Listener<AccessRequest>>(),
    resync: new Set<() => void>(),
  })

  useEffect(() => {
    let stopped = false
    const conn: HubConnection = new HubConnectionBuilder()
      .withUrl('/hubs/chat', { accessTokenFactory: () => getToken() ?? '' })
      // Tenta para sempre: 0, 2, 5, 10 s e depois a cada 15 s.
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (c) => [0, 2000, 5000, 10000][c.previousRetryCount] ?? 15000 })
      .configureLogging(LogLevel.Warning)
      .build()

    conn.on('message', (m: Message) => listeners.current.message.forEach((fn) => fn(m)))
    conn.on('request', (r: AccessRequest) => listeners.current.request.forEach((fn) => fn(r)))
    conn.on('bridge', (b: { connected: boolean }) => setBridgeConnected(b.connected))
    conn.onreconnecting(() => setStatus('reconnecting'))
    conn.onreconnected(() => {
      setStatus('online')
      listeners.current.resync.forEach((fn) => fn())
    })
    conn.onclose(() => { if (!stopped) setStatus('offline') })

    const start = async (attempt = 0) => {
      if (stopped) return
      try {
        await conn.start()
        setStatus('online')
        if (attempt > 0) listeners.current.resync.forEach((fn) => fn())
      } catch {
        setStatus('offline')
        setTimeout(() => start(attempt + 1), Math.min(15000, 2000 * (attempt + 1)))
      }
    }
    start()

    // Volta do modo "dormindo" (aba em segundo plano no celular): força recarga dos dados.
    const onVisible = () => {
      if (document.visibilityState !== 'visible') return
      if (conn.state === HubConnectionState.Disconnected) start(1)
      else listeners.current.resync.forEach((fn) => fn())
    }
    document.addEventListener('visibilitychange', onVisible)

    return () => {
      stopped = true
      document.removeEventListener('visibilitychange', onVisible)
      conn.stop()
    }
  }, [])

  const value: Realtime = {
    status,
    bridgeConnected,
    onMessage: (fn) => { listeners.current.message.add(fn); return () => listeners.current.message.delete(fn) },
    onRequest: (fn) => { listeners.current.request.add(fn); return () => listeners.current.request.delete(fn) },
    onResync: (fn) => { listeners.current.resync.add(fn); return () => listeners.current.resync.delete(fn) },
  }
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>
}

export function useRealtime() {
  const ctx = useContext(Ctx)
  if (!ctx) throw new Error('useRealtime fora do RealtimeProvider')
  return ctx
}
