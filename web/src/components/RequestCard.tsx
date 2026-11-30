import { useEffect, useState } from 'react'
import { api, fetchImage } from '../api'
import { isPortaria, useAuth } from '../auth'
import { fmtAgo, fmtTime, fmtWindow } from '../format'
import type { AccessRequest } from '../types'
import { Pill, useToast } from './ui'

/** Status do pedido + do cadastro na catraca, numa frase que a recepção entende. */
export function statusOf(r: AccessRequest): { tone: 'ok' | 'warn' | 'danger' | 'info' | 'muted'; text: string } {
  if (r.exitedAtUtc) return { tone: 'muted', text: `Saiu às ${fmtTime(r.exitedAtUtc)}` }
  if (r.enteredAtUtc) {
    if (r.rule === 'ExitRelease' && !r.exitReleasedAtUtc) return { tone: 'warn', text: `Entrou às ${fmtTime(r.enteredAtUtc)} · saída bloqueada` }
    return { tone: 'ok', text: `Entrou às ${fmtTime(r.enteredAtUtc)}${r.exitReleasedAtUtc ? ' · saída liberada' : ''}` }
  }
  switch (r.status) {
    case 'Pending': return { tone: 'warn', text: 'Aguardando o consultório' }
    case 'AwaitingPhoto': return { tone: 'warn', text: 'Aguardando a foto do visitante' }
    case 'Denied': return { tone: 'danger', text: 'Recusado' }
    case 'Cancelled': return { tone: 'muted', text: 'Cancelado' }
    case 'Expired': return { tone: 'muted', text: 'Expirado' }
  }
  switch (r.accessStatus) {
    case 'Registered': return { tone: 'ok', text: r.origin === 'Portaria' ? 'Liberado — pode subir' : 'Pronto na catraca' }
    case 'Failed': return { tone: 'danger', text: 'Falha no cadastro da catraca' }
    case 'Scheduled': return { tone: 'info', text: 'Agendado' }
    case 'Registering': return { tone: 'info', text: 'Cadastrando na catraca…' }
    case 'Revoked': return { tone: 'muted', text: 'Acesso removido' }
    default: return { tone: 'info', text: 'Liberado — enviando à catraca…' }
  }
}

export function RequestPhoto({ request, size = 'md' }: { request: AccessRequest; size?: 'sm' | 'md' }) {
  const [url, setUrl] = useState<string | null>(null)
  useEffect(() => {
    if (!request.hasPhoto) { setUrl(null); return }
    let alive = true
    let created: string | null = null
    fetchImage(`/api/requests/${request.id}/photo`).then((u) => {
      created = u
      if (alive) setUrl(u)
    })
    return () => { alive = false; if (created) URL.revokeObjectURL(created) }
  }, [request.id, request.hasPhoto])

  return (
    <div className={`req-photo req-photo-${size}`}>
      {url ? <img src={url} alt={`Foto de ${request.visitorName}`} />
        : <span title={request.hasPhoto ? 'Carregando foto' : 'Sem foto no cadastro'}>{initials(request.visitorName)}</span>}
    </div>
  )
}

const initials = (name: string) => name.split(' ').filter(Boolean).slice(0, 2).map((p) => p[0]).join('').toUpperCase()

export function RequestCard({ request, compact, hideDecision }: { request: AccessRequest; compact?: boolean; hideDecision?: boolean }) {
  const { me } = useAuth()
  const toast = useToast()
  const [busy, setBusy] = useState(false)
  const [denying, setDenying] = useState(false)
  const [note, setNote] = useState('')
  const st = statusOf(request)
  const mineToDecide = request.status === 'Pending' && me?.officeId === request.officeId && !hideDecision
  const canCancel = (request.status === 'Pending' && isPortaria(me))
    || (['Approved', 'AwaitingPhoto'].includes(request.status) && !request.enteredAtUtc && request.accessStatus !== 'Revoked')
  // Regra 2: quem entrou só sai depois que o consultório libera.
  const canReleaseExit = request.rule === 'ExitRelease' && request.status === 'Approved' && !request.exitReleasedAtUtc
    && !request.exitedAtUtc && (me?.officeId === request.officeId || me?.role === 'Admin')
    && (Boolean(request.enteredAtUtc) || request.accessStatus === 'Registered')

  const act = async (path: string, body?: unknown, ok?: string) => {
    setBusy(true)
    try {
      await api(`/api/requests/${request.id}/${path}`, { method: 'POST', json: body ?? {} })
      if (ok) toast(ok)
      setDenying(false)
    } catch (e) {
      toast((e as Error).message, 'error')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className={`req-card ${mineToDecide ? 'req-card-urgent' : ''} ${hideDecision && request.status === 'Pending' ? 'req-card-faded' : ''} ${compact ? 'req-card-compact' : ''}`}>
      <RequestPhoto request={request} />
      <div className="req-info">
        <div className="req-title">
          <strong>{request.visitorName}</strong>
          <Pill tone={st.tone}>{st.text}</Pill>
        </div>
        <div className="req-meta">
          {request.origin === 'Portaria'
            ? <>Na portaria · {fmtAgo(request.createdAtUtc)}{request.createdByName ? ` · por ${request.createdByName}` : ''}</>
            : <>Pré-cadastro · {fmtWindow(request.validFromUtc, request.validUntilUtc)}</>}
          {isPortaria(me) && <> · <b>{request.officeName}</b></>}
        </div>
        {(request.document || request.notes) && (
          <div className="req-meta">
            {request.document && <>CPF {request.document}</>}
            {request.document && request.notes && ' · '}
            {request.notes}
          </div>
        )}
        {request.decisionNote && <div className="req-note">“{request.decisionNote}” — {request.decidedByName}</div>}
        {request.accessStatus === 'Failed' && request.accessMessage && <div className="req-error">{request.accessMessage}</div>}
        {request.accessStatus === 'Registering' && request.accessMessage && <div className="req-warn">{request.accessMessage}</div>}
        {request.rule === 'ExitRelease' && request.status === 'Approved' && !request.exitedAtUtc && (
          <div className="req-meta">
            {request.exitReleasedAtUtc
              ? <>Saída liberada por {request.exitReleasedByName} às {fmtTime(request.exitReleasedAtUtc)}</>
              : <>Saída só com liberação do consultório</>}
          </div>
        )}
        {canReleaseExit && !hideDecision && (
          <div className="req-actions">
            <button className="btn btn-success btn-lg" disabled={busy}
              onClick={() => act('release-exit', {}, 'Saída liberada')}>Liberar saída</button>
          </div>
        )}

        {mineToDecide && !denying && (
          <div className="req-actions">
            <button className="btn btn-success btn-lg" disabled={busy} onClick={() => act('approve', {}, 'Entrada liberada')}>Liberar entrada</button>
            <button className="btn btn-danger-outline btn-lg" disabled={busy} onClick={() => setDenying(true)}>Recusar</button>
          </div>
        )}
        {mineToDecide && denying && (
          <form className="req-deny" onSubmit={(e) => { e.preventDefault(); act('deny', { note }, 'Pedido recusado') }}>
            <input placeholder="Motivo para a portaria (opcional) — ex.: não temos horário hoje" value={note}
              onChange={(e) => setNote(e.target.value)} maxLength={300} autoFocus />
            <div className="req-actions">
              <button className="btn btn-danger" disabled={busy}>Confirmar recusa</button>
              <button type="button" className="btn" onClick={() => setDenying(false)}>Voltar</button>
            </div>
          </form>
        )}
        {!mineToDecide && canCancel && !compact && (
          <div className="req-actions">
            <button className="btn btn-sm" disabled={busy}
              onClick={() => { if (confirm(`Cancelar o acesso de ${request.visitorName}?`)) act('cancel', undefined, 'Acesso cancelado') }}>
              {request.status === 'Pending' ? 'Cancelar pedido' : 'Cancelar acesso'}
            </button>
          </div>
        )}
      </div>
    </div>
  )
}
