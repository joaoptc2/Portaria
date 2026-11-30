import { useCallback, useEffect, useState } from 'react'
import { api, fetchImage } from '../api'
import { fmtFull, fmtWhen } from '../format'
import type { PersonDetail, PersonRow } from '../types'
import { Dialog, Empty, Pill, Spinner, useToast } from '../components/ui'

/** Administração: cadastro de todas as pessoas que já entraram no prédio, com histórico. */
export function People() {
  const toast = useToast()
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)
  const [data, setData] = useState<{ items: PersonRow[]; total: number } | null>(null)
  const [open, setOpen] = useState<string | null>(null)

  const load = useCallback((term: string, p: number) => {
    api<{ items: PersonRow[]; total: number }>(`/api/admin/people?q=${encodeURIComponent(term)}&page=${p}`)
      .then(setData).catch((e) => toast(e.message, 'error'))
  }, [toast])

  useEffect(() => {
    const t = window.setTimeout(() => load(q, page), 250)
    return () => window.clearTimeout(t)
  }, [q, page, load])

  const pages = data ? Math.max(1, Math.ceil(data.total / 50)) : 1

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>Pessoas</h1>
          <p className="muted">Todos que já entraram no prédio. Portaria e consultórios só buscam pelo CPF; a lista completa é só da administração.</p>
        </div>
        <div className="toolbar">
          <input type="search" placeholder="Nome ou CPF" value={q} onChange={(e) => { setQ(e.target.value); setPage(1) }} />
        </div>
      </div>

      {!data ? <div className="center-pad"><Spinner /></div> : data.items.length === 0 ? (
        <Empty title="Ninguém encontrado">{q ? 'Nada com essa busca.' : 'O cadastro é preenchido sozinho a cada visita.'}</Empty>
      ) : (
        <>
          <div className="table-wrap">
            <table className="table table-click">
              <thead><tr><th>Nome</th><th>CPF</th><th>Visitas</th><th>Última visita</th><th>Foto</th></tr></thead>
              <tbody>
                {data.items.map((p) => (
                  <tr key={p.id} onClick={() => setOpen(p.id)} tabIndex={0} onKeyDown={(e) => { if (e.key === 'Enter') setOpen(p.id) }}>
                    <td><strong>{p.name}</strong>{p.phone && <div className="muted small">{p.phone}</div>}</td>
                    <td className="nowrap">{p.cpf}</td>
                    <td>{p.visits}</td>
                    <td>{p.lastVisitAtUtc ? fmtWhen(p.lastVisitAtUtc) : <span className="muted">nunca entrou</span>}</td>
                    <td>{p.hasPhoto ? <Pill tone="ok">Sim</Pill> : <Pill tone="muted">Não</Pill>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="pager">
            <span className="muted">{data.total} pessoa(s)</span>
            {pages > 1 && (
              <>
                <button className="btn btn-sm" disabled={page <= 1} onClick={() => setPage(page - 1)}>‹ Anterior</button>
                <span>{page} de {pages}</span>
                <button className="btn btn-sm" disabled={page >= pages} onClick={() => setPage(page + 1)}>Próxima ›</button>
              </>
            )}
          </div>
        </>
      )}

      {open && <PersonDialog id={open} onClose={() => setOpen(null)} onChanged={() => load(q, page)} />}
    </div>
  )
}

function PersonDialog({ id, onClose, onChanged }: { id: string; onClose: () => void; onChanged: () => void }) {
  const toast = useToast()
  const [p, setP] = useState<PersonDetail | null>(null)
  const [photo, setPhoto] = useState<string | null>(null)
  const [edit, setEdit] = useState(false)
  const [name, setName] = useState('')
  const [phone, setPhone] = useState('')
  const [tab, setTab] = useState<'acessos' | 'visitas'>('acessos')

  const load = useCallback(() => {
    api<PersonDetail>(`/api/admin/people/${id}`).then((d) => { setP(d); setName(d.name); setPhone(d.phone ?? '') })
      .catch((e) => toast(e.message, 'error'))
  }, [id, toast])
  useEffect(() => { load() }, [load])
  useEffect(() => {
    if (!p?.hasPhoto) { setPhoto(null); return }
    let url: string | null = null
    fetchImage(`/api/admin/people/${id}/photo`).then((u) => { url = u; setPhoto(u) })
    return () => { if (url) URL.revokeObjectURL(url) }
  }, [id, p?.hasPhoto, p?.photoUpdatedAtUtc])

  const save = async () => {
    try {
      await api(`/api/admin/people/${id}`, { method: 'PUT', json: { name, phone } })
      toast('Cadastro atualizado'); setEdit(false); load(); onChanged()
    } catch (e) { toast((e as Error).message, 'error') }
  }
  const removePhoto = async () => {
    if (!confirm('Apagar a foto? Na próxima visita será preciso tirar outra.')) return
    try { await api(`/api/admin/people/${id}/photo`, { method: 'DELETE' }); toast('Foto apagada'); load(); onChanged() }
    catch (e) { toast((e as Error).message, 'error') }
  }
  const erase = async () => {
    if (!confirm(`Apagar o cadastro de ${p?.name}? Nome, CPF e foto saem do sistema (o histórico dos consultórios fica sem identificação). Não dá para desfazer.`)) return
    try { await api(`/api/admin/people/${id}`, { method: 'DELETE' }); toast('Cadastro apagado'); onChanged(); onClose() }
    catch (e) { toast((e as Error).message, 'error') }
  }

  return (
    <Dialog title={p?.name ?? 'Cadastro'} onClose={onClose} wide>
      {!p ? <Spinner /> : (
        <div className="person-detail">
          <div className="person-head">
            <div className="person-photo">{photo ? <img src={photo} alt={`Foto de ${p.name}`} /> : <span>sem foto</span>}</div>
            <div className="fields">
              {edit ? (
                <>
                  <label>Nome<input value={name} onChange={(e) => setName(e.target.value)} maxLength={120} /></label>
                  <label>Celular<input value={phone} onChange={(e) => setPhone(e.target.value)} maxLength={40} /></label>
                  <div className="dialog-actions"><button className="btn" onClick={() => setEdit(false)}>Cancelar</button><button className="btn btn-primary" onClick={save}>Salvar</button></div>
                </>
              ) : (
                <dl className="kv">
                  <dt>CPF</dt><dd>{p.cpf}</dd>
                  <dt>Celular</dt><dd>{p.phone ?? '—'}</dd>
                  <dt>Cadastrado</dt><dd>{fmtFull(p.createdAtUtc)}{p.createdByName ? ` por ${p.createdByName}` : ''}</dd>
                  <dt>Foto</dt><dd>{p.photoUpdatedAtUtc ? `atualizada ${fmtWhen(p.photoUpdatedAtUtc)}` : 'sem foto'}</dd>
                  <dt>Consentimento</dt><dd>{p.consentAtUtc ? fmtFull(p.consentAtUtc) : '—'}</dd>
                </dl>
              )}
              {!edit && (
                <div className="req-actions">
                  <button className="btn btn-sm" onClick={() => setEdit(true)}>Editar</button>
                  {p.hasPhoto && <button className="btn btn-sm" onClick={removePhoto}>Apagar foto</button>}
                  <button className="btn btn-sm btn-danger-outline" onClick={erase}>Apagar cadastro (LGPD)</button>
                </div>
              )}
            </div>
          </div>

          <div className="subtabs">
            <button className={tab === 'acessos' ? 'on' : ''} onClick={() => setTab('acessos')}>Passagens ({p.events.length})</button>
            <button className={tab === 'visitas' ? 'on' : ''} onClick={() => setTab('visitas')}>Pedidos ({p.visits.length})</button>
          </div>
          {tab === 'acessos' ? (
            p.events.length === 0 ? <p className="muted">Nenhuma passagem pela catraca ainda.</p> : (
              <div className="table-wrap">
                <table className="table">
                  <thead><tr><th>Quando</th><th>Sentido</th><th>Leitora</th><th>Consultório</th></tr></thead>
                  <tbody>
                    {p.events.map((e, i) => (
                      <tr key={i}><td className="nowrap">{fmtFull(e.occurredAtUtc)}</td>
                        <td>{e.direction === 'Entry' ? <Pill tone="info">Entrada</Pill> : <Pill tone="warn">Saída</Pill>}</td>
                        <td>{e.turnstileName ?? '—'}</td><td>{e.officeName}</td></tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )
          ) : (
            <div className="table-wrap">
              <table className="table">
                <thead><tr><th>Data</th><th>Consultório</th><th>Tipo</th><th>Situação</th><th>Entrou / saiu</th></tr></thead>
                <tbody>
                  {p.visits.map((v) => (
                    <tr key={v.requestId}><td className="nowrap">{fmtFull(v.createdAtUtc)}</td><td>{v.officeName}</td>
                      <td>{v.origin === 'Portaria' ? 'Portaria' : 'Pré-cadastro'}</td><td>{statusLabel(v.status)}</td>
                      <td className="nowrap">{v.enteredAtUtc ? fmtWhen(v.enteredAtUtc) : '—'} / {v.exitedAtUtc ? fmtWhen(v.exitedAtUtc) : '—'}</td></tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}
    </Dialog>
  )
}

const statusLabel = (s: string) => ({
  Pending: 'Aguardando', Approved: 'Liberado', Denied: 'Recusado', Cancelled: 'Cancelado', Expired: 'Expirado', AwaitingPhoto: 'Aguardando foto',
} as Record<string, string>)[s] ?? s
