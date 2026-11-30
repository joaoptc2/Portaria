import { useCallback, useEffect, useMemo, useState } from 'react'
import { api } from '../api'
import { fmtTime, fmtWindow } from '../format'
import { useRealtime } from '../realtime'
import type { AccessRequest } from '../types'
import { RequestPhoto, statusOf } from '../components/RequestCard'
import { Empty, Pill, Spinner } from '../components/ui'

/** Portaria: quem pode entrar hoje (pedidos e pré-cadastros), para conferir no balcão. */
export function Today() {
  const rt = useRealtime()
  const [items, setItems] = useState<AccessRequest[] | null>(null)
  const [q, setQ] = useState('')
  const [filter, setFilter] = useState<'all' | 'expected' | 'inside'>('all')

  const load = useCallback(() => { api<AccessRequest[]>('/api/requests?scope=today').then(setItems).catch(() => setItems([])) }, [])
  useEffect(() => { load() }, [load])
  useEffect(() => {
    const offs = [rt.onRequest(() => load()), rt.onResync(load)]
    return () => offs.forEach((off) => off())
  }, [rt, load])

  const list = useMemo(() => {
    let l = items ?? []
    const t = q.trim().toLowerCase()
    if (t) l = l.filter((r) => `${r.visitorName} ${r.officeName} ${r.document ?? ''}`.toLowerCase().includes(t))
    if (filter === 'expected') l = l.filter((r) => !r.enteredAtUtc && ['Approved', 'AwaitingPhoto', 'Pending'].includes(r.status))
    if (filter === 'inside') l = l.filter((r) => r.enteredAtUtc)
    return l
  }, [items, q, filter])

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>Hoje</h1>
          <p className="muted">Pedidos da portaria e pré-cadastros válidos hoje.</p>
        </div>
        <div className="toolbar">
          <input type="search" placeholder="Buscar nome, documento ou consultório" value={q} onChange={(e) => setQ(e.target.value)} />
          <select value={filter} onChange={(e) => setFilter(e.target.value as typeof filter)}>
            <option value="all">Todos</option>
            <option value="expected">Ainda não entraram</option>
            <option value="inside">Já entraram</option>
          </select>
        </div>
      </div>

      {!items ? <div className="center-pad"><Spinner /></div> : list.length === 0 ? <Empty title="Nada por aqui">Nenhum visitante para hoje com esse filtro.</Empty> : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr><th></th><th>Visitante</th><th>Consultório</th><th>Tipo</th><th>Validade</th><th>Situação</th></tr>
            </thead>
            <tbody>
              {list.map((r) => {
                const st = statusOf(r)
                return (
                  <tr key={r.id}>
                    <td><RequestPhoto request={r} size="sm" /></td>
                    <td><strong>{r.visitorName}</strong>{r.document && <div className="muted small">{r.document}</div>}</td>
                    <td>{r.officeName}<div className="muted small">{[r.floor, r.room && `sala ${r.room}`].filter(Boolean).join(' · ')}</div></td>
                    <td>{r.origin === 'Portaria' ? 'Portaria' : 'Pré-cadastro'}</td>
                    <td>{fmtWindow(r.validFromUtc, r.validUntilUtc)}</td>
                    <td>
                      <Pill tone={st.tone}>{st.text}</Pill>
                      {r.decidedAtUtc && r.origin === 'Portaria' && r.decidedByName && (
                        <div className="muted small">{r.status === 'Denied' ? 'Recusado' : 'Liberado'} por {r.decidedByName} às {fmtTime(r.decidedAtUtc)}</div>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}
