import { useCallback, useEffect, useState } from 'react'
import { api } from '../api'
import { useAuth } from '../auth'
import type { Office, Role, User } from '../types'
import { Turnstiles } from './Turnstiles'
import { Dialog, Pill, Spinner, useToast } from '../components/ui'

const roleLabel: Record<Role, string> = { Admin: 'Administrador', Portaria: 'Portaria', Consultorio: 'Consultório' }

export function Admin() {
  const toast = useToast()
  const { me } = useAuth()
  const [offices, setOffices] = useState<Office[] | null>(null)
  const [users, setUsers] = useState<User[] | null>(null)
  const [editOffice, setEditOffice] = useState<Partial<Office> | null>(null)
  const [editUser, setEditUser] = useState<(Partial<User> & { password?: string }) | null>(null)

  const load = useCallback(() => {
    api<Office[]>('/api/admin/offices').then(setOffices).catch((e) => toast(e.message, 'error'))
    api<User[]>('/api/admin/users').then(setUsers).catch((e) => toast(e.message, 'error'))
  }, [toast])
  useEffect(() => { load() }, [load])

  return (
    <div className="page">
      <div className="page-head">
        <div><h1>Administração</h1><p className="muted">Consultórios do prédio e quem acessa o sistema.</p></div>
      </div>

      <Turnstiles />

      <section className="card">
        <div className="card-head">
          <h2>Consultórios</h2>
          <button className="btn btn-primary" onClick={() => setEditOffice({ active: true, rule: 'SingleUse' })}>+ Consultório</button>
        </div>
        {!offices ? <Spinner /> : (
          <div className="table-wrap">
            <table className="table">
              <thead><tr><th>Nome</th><th>Andar</th><th>Sala</th><th>Regra de saída</th><th>Situação</th><th></th></tr></thead>
              <tbody>
                {offices.map((o) => (
                  <tr key={o.id}>
                    <td><strong>{o.name}</strong></td><td>{o.floor ?? '—'}</td><td>{o.room ?? '—'}</td>
                    <td>{o.rule === 'ExitRelease' ? <Pill tone="warn">Com liberação</Pill> : <Pill tone="info">1 entrada + 1 saída</Pill>}</td>
                    <td>{o.active ? <Pill tone="ok">Ativo</Pill> : <Pill tone="muted">Desativado</Pill>}</td>
                    <td className="right"><button className="btn btn-sm" onClick={() => setEditOffice(o)}>Editar</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="card">
        <div className="card-head">
          <h2>Usuários</h2>
          <button className="btn btn-primary" onClick={() => setEditUser({ role: 'Consultorio', active: true })}>+ Usuário</button>
        </div>
        {!users ? <Spinner /> : (
          <div className="table-wrap">
            <table className="table">
              <thead><tr><th>Nome</th><th>Login</th><th>Perfil</th><th>Consultório</th><th>Situação</th><th></th></tr></thead>
              <tbody>
                {users.map((u) => (
                  <tr key={u.id}>
                    <td><strong>{u.displayName}</strong></td><td>{u.username}</td><td>{roleLabel[u.role]}</td><td>{u.officeName ?? '—'}</td>
                    <td>{u.active ? <Pill tone="ok">Ativo</Pill> : <Pill tone="muted">Desativado</Pill>}</td>
                    <td className="right"><button className="btn btn-sm" onClick={() => setEditUser(u)}>Editar</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {editOffice && <OfficeDialog office={editOffice} onClose={() => setEditOffice(null)} onSaved={() => { setEditOffice(null); load() }} />}
      {editUser && offices && (
        <UserDialog user={editUser} offices={offices} isSelf={editUser.id === me?.id}
          onClose={() => setEditUser(null)} onSaved={() => { setEditUser(null); load() }} />
      )}
    </div>
  )
}

function OfficeDialog({ office, onClose, onSaved }: { office: Partial<Office>; onClose: () => void; onSaved: () => void }) {
  const toast = useToast()
  const [form, setForm] = useState({ name: office.name ?? '', floor: office.floor ?? '', room: office.room ?? '', active: office.active ?? true, rule: office.rule ?? 'SingleUse' })
  const [error, setError] = useState<string | null>(null)
  const save = async (e: React.FormEvent) => {
    e.preventDefault()
    try {
      await api(office.id ? `/api/admin/offices/${office.id}` : '/api/admin/offices', { method: office.id ? 'PUT' : 'POST', json: form })
      toast('Consultório salvo')
      onSaved()
    } catch (err) { setError((err as Error).message) }
  }
  return (
    <Dialog title={office.id ? 'Editar consultório' : 'Novo consultório'} onClose={onClose}>
      <form className="fields" onSubmit={save}>
        <label>Nome<input value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} maxLength={120} /></label>
        <div className="row">
          <label>Andar<input value={form.floor} onChange={(e) => setForm({ ...form, floor: e.target.value })} maxLength={40} placeholder="5º andar" /></label>
          <label>Sala<input value={form.room} onChange={(e) => setForm({ ...form, room: e.target.value })} maxLength={40} placeholder="501" /></label>
        </div>
        <fieldset className="segmented">
          <legend>Regra da facial dos visitantes</legend>
          <label className={form.rule === 'SingleUse' ? 'on' : ''}>
            <input type="radio" checked={form.rule === 'SingleUse'} onChange={() => setForm({ ...form, rule: 'SingleUse' })} />
            <span><b>1 entrada + 1 saída.</b> A face abre a entrada uma vez e a saída uma vez; depois é cancelada da leitora.</span>
          </label>
          <label className={form.rule === 'ExitRelease' ? 'on' : ''}>
            <input type="radio" checked={form.rule === 'ExitRelease'} onChange={() => setForm({ ...form, rule: 'ExitRelease' })} />
            <span><b>Saída com liberação.</b> A face abre a entrada; a saída só abre depois que o consultório clicar em "Liberar saída".</span>
          </label>
        </fieldset>
        <label className="check"><input type="checkbox" checked={form.active} onChange={(e) => setForm({ ...form, active: e.target.checked })} /><span>Ativo</span></label>
        {error && <p className="field-error">{error}</p>}
        <div className="dialog-actions"><button type="button" className="btn" onClick={onClose}>Cancelar</button><button className="btn btn-primary">Salvar</button></div>
      </form>
    </Dialog>
  )
}

function UserDialog({ user, offices, isSelf, onClose, onSaved }: {
  user: Partial<User>; offices: Office[]; isSelf: boolean; onClose: () => void; onSaved: () => void
}) {
  const toast = useToast()
  const [form, setForm] = useState({
    username: user.username ?? '', displayName: user.displayName ?? '', role: user.role ?? 'Consultorio',
    officeId: user.officeId ?? offices.find((o) => o.active)?.id ?? '', password: '', active: user.active ?? true,
  })
  const [error, setError] = useState<string | null>(null)
  const save = async (e: React.FormEvent) => {
    e.preventDefault()
    try {
      await api(user.id ? `/api/admin/users/${user.id}` : '/api/admin/users', {
        method: user.id ? 'PUT' : 'POST',
        json: { ...form, officeId: form.role === 'Consultorio' ? form.officeId : null, password: form.password || null },
      })
      toast('Usuário salvo')
      onSaved()
    } catch (err) { setError((err as Error).message) }
  }
  return (
    <Dialog title={user.id ? 'Editar usuário' : 'Novo usuário'} onClose={onClose}>
      <form className="fields" onSubmit={save}>
        <label>Nome de exibição<input value={form.displayName} onChange={(e) => setForm({ ...form, displayName: e.target.value })} maxLength={120} placeholder="Ana — Recepção" /></label>
        <label>Login<input value={form.username} onChange={(e) => setForm({ ...form, username: e.target.value })} maxLength={60} autoComplete="off" /></label>
        <label>Perfil
          <select value={form.role} disabled={isSelf} onChange={(e) => setForm({ ...form, role: e.target.value as Role })}>
            <option value="Consultorio">Consultório</option>
            <option value="Portaria">Portaria</option>
            <option value="Admin">Administrador</option>
          </select>
        </label>
        {form.role === 'Consultorio' && (
          <label>Consultório
            <select value={form.officeId} onChange={(e) => setForm({ ...form, officeId: e.target.value })}>
              {offices.map((o) => <option key={o.id} value={o.id}>{o.name}{o.active ? '' : ' (desativado)'}</option>)}
            </select>
          </label>
        )}
        <label>{user.id ? 'Nova senha (deixe vazio para manter)' : 'Senha (mínimo 8 caracteres)'}
          <input type="password" value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value })} autoComplete="new-password" />
        </label>
        {!isSelf && <label className="check"><input type="checkbox" checked={form.active} onChange={(e) => setForm({ ...form, active: e.target.checked })} /><span>Ativo</span></label>}
        {error && <p className="field-error">{error}</p>}
        <div className="dialog-actions"><button type="button" className="btn" onClick={onClose}>Cancelar</button><button className="btn btn-primary">Salvar</button></div>
      </form>
    </Dialog>
  )
}
