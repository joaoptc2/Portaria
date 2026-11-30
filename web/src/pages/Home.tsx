import { useEffect, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api } from '../api'
import { isPortaria, useAuth } from '../auth'
import { ChatPanel, ConversationList } from '../components/Chat'
import { Empty } from '../components/ui'
import type { Conversation } from '../types'

/** Portaria: lista de consultórios + conversa. Consultório: a conversa com a portaria. */
export function Home() {
  const { me } = useAuth()
  return isPortaria(me) ? <PortariaHome /> : <OfficeHome />
}

function PortariaHome() {
  const [params, setParams] = useSearchParams()
  const [current, setCurrent] = useState<Conversation | null>(null)
  const selectedId = params.get('office')

  // Abrir pela notificação (?office=...) ou recarregar a página mantém a conversa aberta.
  useEffect(() => {
    if (!selectedId) { setCurrent(null); return }
    if (current?.officeId === selectedId) return
    api<Conversation[]>('/api/conversations')
      .then((l) => setCurrent(l.find((c) => c.officeId === selectedId) ?? null))
      .catch(() => {})
  }, [selectedId, current?.officeId])

  const select = (c: Conversation) => { setCurrent(c); setParams({ office: c.officeId }) }

  return (
    <div className={`split ${current ? 'has-selection' : ''}`}>
      <ConversationList selected={current?.officeId ?? null} onSelect={select} />
      {current ? (
        <ChatPanel
          key={current.officeId}
          officeId={current.officeId}
          title={current.officeName}
          subtitle={[current.floor, current.room && `sala ${current.room}`].filter(Boolean).join(' · ')}
          onBack={() => setParams({})}
        />
      ) : (
        <div className="chat chat-empty">
          <Empty title="Escolha um consultório">Selecione na lista para conversar ou pedir a liberação de um visitante.</Empty>
        </div>
      )}
    </div>
  )
}

function OfficeHome() {
  const { me } = useAuth()
  if (!me?.officeId) return null
  return (
    <div className="single">
      <ChatPanel officeId={me.officeId} title="Portaria" subtitle={me.buildingName} />
    </div>
  )
}
