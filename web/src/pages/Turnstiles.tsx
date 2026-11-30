import { useCallback, useEffect, useState } from 'react'
import { api } from '../api'
import { fmtWhen } from '../format'
import type { RemoteTurnstile, Turnstile, TurnstilesPage } from '../types'
import { Dialog, Pill, Spinner, useToast } from '../components/ui'

const dirLabel = (d: string) => (d === 'Exit' ? 'Saída' : 'Entrada')

/**
 * Catracas (leitoras faciais) do térreo: cadastro técnico feito no AcessoFacial pela Ponte, na
 * hora, e o sentido de cada leitora (entrada ou saída), que as regras dos consultórios usam.
 */
export function Turnstiles() {
  const toast = useToast()
  const [page, setPage] = useState<TurnstilesPage | null>(null)
  const [editing, setEditing] = useState<Partial<Turnstile> | null>(null)
  const [linking, setLinking] = useState<RemoteTurnstile | null>(null)
  const [busyId, setBusyId] = useState<string | null>(null)

  const load = useCallback(() => {
    api<TurnstilesPage>('/api/admin/turnstiles').then(setPage).catch((e) => toast(e.message, 'error'))
  }, [toast])
  useEffect(() => { load() }, [load])

  const test = async (t: Turnstile) => {
    setBusyId(t.id)
    try {
      const r = await api<{ message: string }>(`/api/admin/turnstiles/${t.id}/test`, { method: 'POST' })
      toast(r.message)
    } catch (e) { toast((e as Error).message, 'error') } finally { setBusyId(null) }
  }

  const remove = async (t: Turnstile) => {
    const alsoRemote = confirm(`Excluir "${t.name}" também do AcessoFacial?\n\nOK = excluir do AcessoFacial e do Portal\nCancelar = só desvincular do Portal`)
    if (!alsoRemote && !confirm(`Desvincular "${t.name}" do Portal? (continua no AcessoFacial)`)) return
    setBusyId(t.id)
    try {
      await api(`/api/admin/turnstiles/${t.id}${alsoRemote ? '?remover=true' : ''}`, { method: 'DELETE' })
      toast(alsoRemote ? 'Leitora excluída' : 'Leitora desvinculada')
      load()
    } catch (e) { toast((e as Error).message, 'error') } finally { setBusyId(null) }
  }

  const entries = page?.items.filter((t) => t.direction === 'Entry' && t.active).length ?? 0
  const exits = page?.items.filter((t) => t.direction === 'Exit' && t.active).length ?? 0

  return (
    <section className="card">
      <div className="card-head">
        <h2>Catracas</h2>
        <button className="btn btn-primary" disabled={!page?.bridgeOnline} onClick={() => setEditing({ direction: 'Entry', active: true, port: 8000 })}>+ Leitora</button>
      </div>
      {!page ? <Spinner /> : (
        <>
          {!page.bridgeOnline && (
            <p className="hint-box hint-warn">Servidor do prédio (Ponte) desconectado: dá para ver e mudar o sentido das leitoras, mas cadastrar, editar o aparelho e testar só com ele online. {page.bridgeError}</p>
          )}
          {(entries === 0 || exits === 0) && (
            <p className="hint-box hint-warn">
              {entries === 0 ? 'Nenhuma leitora de ENTRADA ativa: ninguém consegue ser liberado. ' : ''}
              {exits === 0 ? 'Nenhuma leitora de SAÍDA ativa: as regras de saída não funcionam.' : ''}
            </p>
          )}
          <div className="table-wrap">
            <table className="table">
              <thead><tr><th>Leitora</th><th>Sentido</th><th>IP</th><th>Situação</th><th></th></tr></thead>
              <tbody>
                {page.items.length === 0 && <tr><td colSpan={5} className="muted">Nenhuma leitora cadastrada.</td></tr>}
                {page.items.map((t) => (
                  <tr key={t.id}>
                    <td><strong>{t.name}</strong>{t.serialNumber && <div className="muted small">SN {t.serialNumber}</div>}</td>
                    <td><Pill tone={t.direction === 'Exit' ? 'warn' : 'info'}>{dirLabel(t.direction)}</Pill>{!t.active && <> <Pill tone="muted">Inativa</Pill></>}</td>
                    <td>{t.ipAddress ?? '—'}</td>
                    <td>
                      {t.online === null ? <span className="muted">—</span>
                        : t.online ? <Pill tone="ok">Online</Pill> : <Pill tone="danger">Offline</Pill>}
                      {t.lastSeenUtc && !t.online && <div className="muted small">visto {fmtWhen(t.lastSeenUtc)}</div>}
                      {t.lastError && <div className="small field-inline-error">{t.lastError}</div>}
                    </td>
                    <td className="right nowrap">
                      <button className="btn btn-sm" disabled={busyId === t.id || !page.bridgeOnline} onClick={() => test(t)}>Testar</button>{' '}
                      <button className="btn btn-sm" onClick={() => setEditing(t)}>Editar</button>{' '}
                      <button className="btn btn-sm" disabled={busyId === t.id} onClick={() => remove(t)}>Excluir</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {page.unlinked.length > 0 && (
            <div className="unlinked">
              <h3>Leitoras do AcessoFacial ainda não usadas pela Portaria</h3>
              <ul>
                {page.unlinked.map((r) => (
                  <li key={r.id}>
                    <span><b>{r.name}</b> · {r.ipAddress} {r.online ? <Pill tone="ok">Online</Pill> : <Pill tone="muted">Offline</Pill>}</span>
                    <button className="btn btn-sm" onClick={() => setLinking(r)}>Usar nesta portaria</button>
                  </li>
                ))}
              </ul>
            </div>
          )}
        </>
      )}

      {editing && (
        <TurnstileDialog value={editing} bridgeOnline={page?.bridgeOnline ?? false}
          onClose={() => setEditing(null)} onSaved={() => { setEditing(null); load() }} />
      )}
      {linking && <LinkDialog remote={linking} onClose={() => setLinking(null)} onSaved={() => { setLinking(null); load() }} />}
    </section>
  )
}

function TurnstileDialog({ value, bridgeOnline, onClose, onSaved }: { value: Partial<Turnstile>; bridgeOnline: boolean; onClose: () => void; onSaved: () => void }) {
  const toast = useToast()
  const isNew = !value.id
  const [form, setForm] = useState({
    name: value.name ?? '', ipAddress: value.ipAddress ?? '', port: value.port ?? 8000,
    serialNumber: value.serialNumber ?? '', password: '', direction: value.direction ?? 'Entry', active: value.active ?? true,
  })
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const save = async (e: React.FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await api(isNew ? '/api/admin/turnstiles' : `/api/admin/turnstiles/${value.id}`, {
        method: isNew ? 'POST' : 'PUT',
        json: { ...form, port: Number(form.port), password: form.password || null },
      })
      toast(isNew ? 'Leitora cadastrada no AcessoFacial' : 'Leitora atualizada')
      onSaved()
    } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }

  return (
    <Dialog title={isNew ? 'Nova leitora' : `Editar ${value.name}`} onClose={onClose}>
      <form className="fields" onSubmit={save}>
        {!bridgeOnline && <p className="hint-box hint-warn">Ponte desconectada: não é possível salvar agora.</p>}
        <label>Nome<input value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} maxLength={120} placeholder="Catraca 1 — entrada" /></label>
        <fieldset className="segmented segmented-row">
          <legend>Sentido</legend>
          <label className={form.direction === 'Entry' ? 'on' : ''}><input type="radio" checked={form.direction === 'Entry'} onChange={() => setForm({ ...form, direction: 'Entry' })} />Entrada</label>
          <label className={form.direction === 'Exit' ? 'on' : ''}><input type="radio" checked={form.direction === 'Exit'} onChange={() => setForm({ ...form, direction: 'Exit' })} />Saída</label>
        </fieldset>
        <div className="row">
          <label>IP<input value={form.ipAddress} onChange={(e) => setForm({ ...form, ipAddress: e.target.value })} inputMode="decimal" placeholder="192.168.0.50" /></label>
          <label>Porta<input value={form.port} onChange={(e) => setForm({ ...form, port: Number(e.target.value.replace(/\D/g, '')) || 0 })} inputMode="numeric" /></label>
        </div>
        <label>Número de série (16 caracteres, etiqueta do aparelho)
          <input value={form.serialNumber} onChange={(e) => setForm({ ...form, serialNumber: e.target.value.trim() })} maxLength={16} autoComplete="off" />
        </label>
        <label>Senha de comunicação {isNew ? '(vazio = senha padrão)' : '(vazio = manter)'}
          <input type="password" value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value })} autoComplete="new-password" />
        </label>
        <label className="check"><input type="checkbox" checked={form.active} onChange={(e) => setForm({ ...form, active: e.target.checked })} /><span>Ativa (usada nos próximos cadastros)</span></label>
        {error && <p className="field-error">{error}</p>}
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Cancelar</button>
          <button className="btn btn-primary" disabled={busy || !bridgeOnline}>{busy ? 'Salvando…' : 'Salvar'}</button>
        </div>
      </form>
    </Dialog>
  )
}

function LinkDialog({ remote, onClose, onSaved }: { remote: RemoteTurnstile; onClose: () => void; onSaved: () => void }) {
  const toast = useToast()
  const [direction, setDirection] = useState<'Entry' | 'Exit'>('Entry')
  const [error, setError] = useState<string | null>(null)
  const save = async () => {
    try {
      await api('/api/admin/turnstiles/link', { method: 'POST', json: { id: remote.id, name: remote.name, direction } })
      toast('Leitora vinculada')
      onSaved()
    } catch (e) { setError((e as Error).message) }
  }
  return (
    <Dialog title={`Usar "${remote.name}"`} onClose={onClose}>
      <div className="fields">
        <p>Esta leitora já existe no AcessoFacial ({remote.ipAddress}). Escolha o sentido dela na portaria:</p>
        <fieldset className="segmented segmented-row">
          <label className={direction === 'Entry' ? 'on' : ''}><input type="radio" checked={direction === 'Entry'} onChange={() => setDirection('Entry')} />Entrada</label>
          <label className={direction === 'Exit' ? 'on' : ''}><input type="radio" checked={direction === 'Exit'} onChange={() => setDirection('Exit')} />Saída</label>
        </fieldset>
        {error && <p className="field-error">{error}</p>}
        <div className="dialog-actions">
          <button className="btn" onClick={onClose}>Cancelar</button>
          <button className="btn btn-primary" onClick={save}>Vincular</button>
        </div>
      </div>
    </Dialog>
  )
}
