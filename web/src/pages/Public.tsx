import { useEffect, useState } from 'react'
import { useParams } from 'react-router-dom'
import { api } from '../api'
import { useAuth } from '../auth'
import { fmtWindow } from '../format'
import { PhotoCapture } from '../components/PhotoCapture'
import { Spinner, useToast } from '../components/ui'

export function Login() {
  const { login } = useAuth()
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try { await login(username, password) } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }

  return (
    <div className="auth-page">
      <form className="auth-card" onSubmit={submit}>
        <img src="/icons/icon-192.png" alt="" width="56" height="56" />
        <h1>Portaria</h1>
        <p className="muted">Entre com o usuário do seu consultório ou da portaria.</p>
        <label>Usuário<input value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="username" autoCapitalize="none" autoFocus /></label>
        <label>Senha<input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" /></label>
        {error && <p className="field-error">{error}</p>}
        <button className="btn btn-primary btn-lg block" disabled={busy}>{busy ? 'Entrando…' : 'Entrar'}</button>
      </form>
    </div>
  )
}

export function ChangePassword() {
  const toast = useToast()
  const { logout } = useAuth()
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [confirm, setConfirm] = useState('')
  const [error, setError] = useState<string | null>(null)

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (next !== confirm) return setError('A confirmação não confere.')
    try {
      await api('/api/me/password', { method: 'POST', json: { current, new: next } })
      toast('Senha alterada. Entre de novo com a nova senha.')
      logout()
    } catch (err) { setError((err as Error).message) }
  }

  return (
    <div className="page narrow">
      <h1>Trocar senha</h1>
      <form className="card fields" onSubmit={submit}>
        <label>Senha atual<input type="password" value={current} onChange={(e) => setCurrent(e.target.value)} autoComplete="current-password" /></label>
        <label>Nova senha (mínimo 8 caracteres)<input type="password" value={next} onChange={(e) => setNext(e.target.value)} autoComplete="new-password" /></label>
        <label>Confirme a nova senha<input type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="new-password" /></label>
        {error && <p className="field-error">{error}</p>}
        <div className="dialog-actions"><button className="btn btn-primary">Salvar</button></div>
      </form>
    </div>
  )
}

interface SelfieInfo { buildingName: string; officeName: string; visitorName: string; validFromUtc: string; validUntilUtc: string }

/** Página pública (sem login): o visitante do pré-cadastro tira a própria selfie. */
export function Selfie() {
  const { token } = useParams()
  const [info, setInfo] = useState<SelfieInfo | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [photo, setPhoto] = useState<Blob | null>(null)
  const [consent, setConsent] = useState(false)
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)

  useEffect(() => {
    api<SelfieInfo>(`/api/selfie/${token}`).then(setInfo).catch((e) => setError((e as Error).message))
  }, [token])

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (!photo) return setError('Tire a selfie primeiro.')
    if (!consent) return setError('Para continuar, marque que concorda com o uso da foto.')
    setBusy(true)
    setError(null)
    try {
      const form = new FormData()
      form.append('photo', photo, 'selfie.jpg')
      form.append('consent', 'true')
      await api(`/api/selfie/${token}`, { method: 'POST', body: form })
      setDone(true)
    } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }

  if (!info && !error) return <div className="auth-page"><Spinner /></div>

  return (
    <div className="auth-page">
      <div className="auth-card selfie-card">
        {done ? (
          <>
            <div className="big-ok" aria-hidden="true">✓</div>
            <h1>Tudo certo!</h1>
            <p>No dia, é só olhar para a câmera da catraca na entrada do prédio — sem passar pela portaria.</p>
            {info && <p className="muted">{info.officeName} · {fmtWindow(info.validFromUtc, info.validUntilUtc)}</p>}
          </>
        ) : !info ? (
          <>
            <h1>Link indisponível</h1>
            <p>{error}</p>
            <p className="muted">Peça um novo link ao consultório.</p>
          </>
        ) : (
          <form onSubmit={submit}>
            <h1>Olá, {info.visitorName.split(' ')[0]}!</h1>
            <p><b>{info.officeName}</b> cadastrou sua entrada no <b>{info.buildingName}</b> para <b>{fmtWindow(info.validFromUtc, info.validUntilUtc)}</b>.</p>
            <p className="muted">Tire uma selfie: de frente, rosto inteiro aparecendo, sem óculos escuros, boné ou máscara, em lugar iluminado.</p>
            <PhotoCapture value={photo} onChange={setPhoto} facing="user" hint="Rosto de frente, bem iluminado" />
            <label className="check">
              <input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} />
              <span>Autorizo o uso da minha foto apenas para liberar minha entrada pela catraca neste período.
                A foto é apagada da internet assim que chega ao servidor do prédio, e do servidor do prédio quando o acesso vence.</span>
            </label>
            {error && <p className="field-error">{error}</p>}
            <button className="btn btn-primary btn-lg block" disabled={busy}>{busy ? 'Enviando…' : 'Enviar selfie'}</button>
          </form>
        )}
      </div>
    </div>
  )
}
