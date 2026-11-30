import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { api } from '../api'
import { isPortaria, useAuth } from '../auth'
import { fmtWhen } from '../format'
import { useRealtime } from '../realtime'
import { setActiveOffice } from '../activeView'
import type { AccessRequest, Conversation, Message, MessagesPage } from '../types'
import { RequestCard } from './RequestCard'
import { NewVisitorDialog } from './NewVisitorDialog'
import { Empty, Spinner, useToast } from './ui'

// ---------------------------------------------------------------- lista de conversas (portaria)

export function ConversationList({ selected, onSelect }: { selected: string | null; onSelect: (c: Conversation) => void }) {
  const rt = useRealtime()
  const [items, setItems] = useState<Conversation[] | null>(null)
  const [q, setQ] = useState('')

  // Conversa que acabou de receber mensagem pisca na lista por alguns segundos.
  const [flash, setFlash] = useState<Set<string>>(new Set())
  const lastSeen = useRef<Map<string, number>>(new Map())
  const load = useCallback(() => {
    api<Conversation[]>('/api/conversations').then((list) => {
      const changed = list.filter((c) => {
        const prev = lastSeen.current.get(c.officeId)
        return c.lastMessage && prev !== undefined && c.lastMessage.id > prev && c.unread > 0
      }).map((c) => c.officeId)
      list.forEach((c) => lastSeen.current.set(c.officeId, c.lastMessage?.id ?? 0))
      setItems(list)
      if (changed.length) {
        setFlash(new Set(changed))
        window.setTimeout(() => setFlash(new Set()), 4000)
      }
    }).catch(() => {})
  }, [])
  useEffect(() => { load() }, [load])

  // Qualquer evento pode mudar a ordem/contadores: recarrega (barato, dezenas de consultórios).
  const timer = useRef<number>(undefined)
  const soon = useCallback(() => { window.clearTimeout(timer.current); timer.current = window.setTimeout(load, 250) }, [load])
  useEffect(() => {
    const offs = [rt.onMessage(soon), rt.onRequest(soon), rt.onResync(load)]
    return () => offs.forEach((off) => off())
  }, [rt, soon, load])
  // Ao abrir uma conversa, o contador dela zera.
  useEffect(() => { if (selected) soon() }, [selected, soon])

  const filtered = useMemo(() => {
    const t = q.trim().toLowerCase()
    if (!items) return []
    return t ? items.filter((c) => `${c.officeName} ${c.floor ?? ''} ${c.room ?? ''}`.toLowerCase().includes(t)) : items
  }, [items, q])

  return (
    <aside className="conv-list">
      <div className="conv-search">
        <input type="search" placeholder="Buscar consultório, andar ou sala" value={q} onChange={(e) => setQ(e.target.value)} />
      </div>
      {!items ? <div className="center-pad"><Spinner /></div>
        : filtered.length === 0 ? <Empty title="Nenhum consultório">{q ? 'Nada encontrado com essa busca.' : 'Cadastre os consultórios em Administração.'}</Empty>
        : (
          <ul>
            {filtered.map((c) => (
              <li key={c.officeId}>
                <button className={`conv-item ${selected === c.officeId ? 'active' : ''} ${c.unread > 0 ? 'has-unread' : ''} ${flash.has(c.officeId) ? 'flash' : ''}`} onClick={() => onSelect(c)}>
                  <div className="conv-top">
                    <strong>{c.officeName}</strong>
                    {c.lastMessage && <time>{fmtWhen(c.lastMessage.createdAtUtc)}</time>}
                  </div>
                  <div className="conv-sub">{[c.floor, c.room && `sala ${c.room}`].filter(Boolean).join(' · ') || '—'}</div>
                  <div className="conv-bottom">
                    <span className="conv-last">{c.lastMessage?.body ?? 'Sem mensagens'}</span>
                    {c.pendingRequests > 0 && <span className="badge badge-warn" title="Visitante aguardando">{c.pendingRequests}</span>}
                    {c.unread > 0 && <span className="badge">{c.unread}</span>}
                  </div>
                </button>
              </li>
            ))}
          </ul>
        )}
    </aside>
  )
}

// ---------------------------------------------------------------- conversa

interface ChatProps {
  officeId: string
  title: string
  subtitle?: string
  onBack?: () => void
}

export function ChatPanel({ officeId, title, subtitle, onBack }: ChatProps) {
  const { me } = useAuth()
  const rt = useRealtime()
  const toast = useToast()
  const [messages, setMessages] = useState<Message[]>([])
  const [requests, setRequests] = useState<Record<string, AccessRequest>>({})
  const [hasMore, setHasMore] = useState(false)
  const [loading, setLoading] = useState(true)
  const [text, setText] = useState('')
  const [sending, setSending] = useState(false)
  const [newVisitor, setNewVisitor] = useState(false)
  const listRef = useRef<HTMLDivElement>(null)
  const stickToBottom = useRef(true)

  const merge = (reqs: AccessRequest[]) => setRequests((m) => ({ ...m, ...Object.fromEntries(reqs.map((r) => [r.id, r])) }))

  const markRead = useCallback(() => {
    if (document.visibilityState === 'visible') api(`/api/offices/${officeId}/read`, { method: 'POST' }).catch(() => {})
  }, [officeId])

  const load = useCallback(async () => {
    try {
      const page = await api<MessagesPage>(`/api/offices/${officeId}/messages`)
      setMessages(page.messages)
      setHasMore(page.hasMore)
      merge(page.requests)
      stickToBottom.current = true
      markRead()
    } catch (e) {
      toast((e as Error).message, 'error')
    } finally {
      setLoading(false)
    }
  }, [officeId, markRead, toast])

  useEffect(() => {
    setLoading(true)
    setMessages([])
    setRequests({})
    load()
  }, [load])

  useEffect(() => {
    setActiveOffice(officeId)
    return () => setActiveOffice(null)
  }, [officeId])

  // Consultório com a regra 2: quem está no prédio esperando a liberação da saída.
  const officeUserHere = me?.officeId === officeId
  const [inside, setInside] = useState<AccessRequest[]>([])
  const loadInside = useCallback(() => {
    if (!officeUserHere) return
    api<AccessRequest[]>('/api/requests?scope=inside').then(setInside).catch(() => {})
  }, [officeUserHere])
  useEffect(() => {
    loadInside()
    const offs = [rt.onRequest((r) => { if (r.officeId === officeId) loadInside() }), rt.onResync(loadInside)]
    return () => offs.forEach((off) => off())
  }, [rt, officeId, loadInside])
  const waitingExit = inside.filter((r) => r.rule === 'ExitRelease' && !r.exitReleasedAtUtc)

  useEffect(() => {
    const offs = [
      rt.onMessage((m) => {
        if (m.officeId !== officeId) return
        setMessages((l) => (l.some((x) => x.id === m.id) ? l : [...l, m]))
        markRead()
      }),
      rt.onRequest((r) => { if (r.officeId === officeId) merge([r]) }),
      rt.onResync(load),
    ]
    return () => offs.forEach((off) => off())
  }, [rt, officeId, load, markRead])

  // Rola para o fim quando chega mensagem — a não ser que a pessoa esteja lendo o histórico.
  useLayoutEffect(() => {
    const el = listRef.current
    if (el && stickToBottom.current) el.scrollTop = el.scrollHeight
  }, [messages, requests])

  const onScroll = () => {
    const el = listRef.current
    if (el) stickToBottom.current = el.scrollHeight - el.scrollTop - el.clientHeight < 80
  }

  const loadOlder = async () => {
    if (!messages.length) return
    const el = listRef.current
    const prevHeight = el?.scrollHeight ?? 0
    const page = await api<MessagesPage>(`/api/offices/${officeId}/messages?before=${messages[0].id}`)
    stickToBottom.current = false
    setMessages((l) => [...page.messages, ...l])
    setHasMore(page.hasMore)
    merge(page.requests)
    requestAnimationFrame(() => { if (el) el.scrollTop = el.scrollHeight - prevHeight })
  }

  const send = async (e: React.FormEvent) => {
    e.preventDefault()
    const body = text.trim()
    if (!body) return
    setSending(true)
    try {
      const m = await api<Message>(`/api/offices/${officeId}/messages`, { method: 'POST', json: { body } })
      setMessages((l) => (l.some((x) => x.id === m.id) ? l : [...l, m]))
      setText('')
      stickToBottom.current = true
    } catch (err) {
      toast((err as Error).message, 'error')
    } finally {
      setSending(false)
    }
  }

  const pending = Object.values(requests).filter((r) => r.status === 'Pending')
  const officeUser = me?.officeId === officeId

  return (
    <section className="chat">
      <header className="chat-head">
        {onBack && <button className="icon-btn back" onClick={onBack} aria-label="Voltar">‹</button>}
        <div className="chat-title">
          <strong>{title}</strong>
          {subtitle && <span>{subtitle}</span>}
        </div>
        {isPortaria(me) && (
          <button className="btn btn-primary" onClick={() => setNewVisitor(true)}>+ Visitante</button>
        )}
      </header>

      {/* No consultório, quem está esperando fica sempre à vista, mesmo rolando o histórico. */}
      {officeUser && pending.length > 0 && (
        <div className="pending-strip">
          <div className="pending-label">{pending.length === 1 ? '1 visitante aguardando na portaria' : `${pending.length} visitantes aguardando na portaria`}</div>
          {pending.map((r) => <RequestCard key={r.id} request={r} />)}
        </div>
      )}

      {officeUser && waitingExit.length > 0 && (
        <div className="pending-strip pending-strip-exit">
          <div className="pending-label">{waitingExit.length === 1 ? '1 pessoa no prédio aguardando liberação de saída' : `${waitingExit.length} pessoas no prédio aguardando liberação de saída`}</div>
          {waitingExit.map((r) => <RequestCard key={r.id} request={r} compact />)}
        </div>
      )}

      <div className="chat-messages" ref={listRef} onScroll={onScroll}>
        {loading ? <div className="center-pad"><Spinner /></div> : (
          <>
            {hasMore && <button className="btn btn-sm load-older" onClick={loadOlder}>Carregar anteriores</button>}
            {messages.length === 0 && (
              <Empty title="Nenhuma mensagem ainda">
                {isPortaria(me) ? 'Use "+ Visitante" para pedir liberação, ou escreva abaixo.' : 'As mensagens e pedidos da portaria aparecem aqui.'}
              </Empty>
            )}
            {messages.map((m) => <MessageRow key={m.id} m={m} request={m.accessRequestId ? requests[m.accessRequestId] : undefined} mine={m.senderUserId === me?.id} />)}
          </>
        )}
      </div>

      <form className="composer" onSubmit={send}>
        <textarea
          rows={1}
          placeholder={isPortaria(me) ? `Mensagem para ${title}` : 'Mensagem para a portaria'}
          value={text}
          maxLength={2000}
          onChange={(e) => setText(e.target.value)}
          onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); void send(e) } }}
        />
        <button className="btn btn-primary" disabled={sending || !text.trim()}>Enviar</button>
      </form>

      {newVisitor && <NewVisitorDialog officeId={officeId} officeName={title} onClose={() => setNewVisitor(false)} />}
    </section>
  )
}

function MessageRow({ m, request, mine }: { m: Message; request?: AccessRequest; mine: boolean }) {
  if (m.kind === 'AccessRequest') {
    return (
      <div className="msg-request">
        <div className="msg-meta">{m.senderName ?? 'Portaria'} · {fmtWhen(m.createdAtUtc)}</div>
        {/* No consultório, o pendente com os botões fica na faixa do topo; aqui é só o registro. */}
        {request ? <RequestCard request={request} hideDecision /> : <div className="msg-system">{m.body}</div>}
      </div>
    )
  }
  if (m.kind === 'System') {
    return <div className="msg-system"><span>{m.body}</span><time>{fmtWhen(m.createdAtUtc)}</time></div>
  }
  return (
    <div className={`msg ${mine ? 'msg-mine' : ''}`}>
      <div className="msg-bubble">
        {!mine && <div className="msg-author">{m.senderName}</div>}
        <div className="msg-text">{m.body}</div>
        <time>{fmtWhen(m.createdAtUtc)}</time>
      </div>
    </div>
  )
}
