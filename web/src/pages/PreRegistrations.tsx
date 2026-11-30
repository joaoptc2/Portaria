import { useCallback, useEffect, useState } from 'react'
import { api } from '../api'
import { localToIso, todayInput } from '../format'
import { useRealtime } from '../realtime'
import type { AccessRequest } from '../types'
import { PhotoCapture } from '../components/PhotoCapture'
import { RequestCard } from '../components/RequestCard'
import { Dialog, Empty, Spinner, useToast } from '../components/ui'

/** Consultório: cadastrar quem vem, para entrar direto pela catraca. */
export function PreRegistrations() {
  const rt = useRealtime()
  const [items, setItems] = useState<AccessRequest[] | null>(null)
  const [creating, setCreating] = useState(false)
  const [link, setLink] = useState<{ request: AccessRequest; url: string } | null>(null)

  const load = useCallback(() => {
    api<AccessRequest[]>('/api/requests?scope=upcoming').then(setItems).catch(() => setItems([]))
  }, [])
  useEffect(() => { load() }, [load])
  useEffect(() => {
    const offs = [rt.onRequest(() => load()), rt.onResync(load)]
    return () => offs.forEach((off) => off())
  }, [rt, load])

  const awaiting = items?.filter((r) => r.status === 'AwaitingPhoto') ?? []
  const ready = items?.filter((r) => r.status !== 'AwaitingPhoto') ?? []

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>Pré-cadastros</h1>
          <p className="muted">Quem tem pré-cadastro entra direto pela catraca no horário marcado, sem parar na portaria.</p>
        </div>
        <button className="btn btn-primary btn-lg" onClick={() => setCreating(true)}>+ Novo pré-cadastro</button>
      </div>

      {!items ? <div className="center-pad"><Spinner /></div> : items.length === 0 ? (
        <Empty title="Nenhum pré-cadastro futuro">Cadastre pacientes e visitantes com antecedência para agilizar a entrada.</Empty>
      ) : (
        <>
          {awaiting.length > 0 && (
            <section className="group">
              <h2>Aguardando a foto do visitante</h2>
              {awaiting.map((r) => (
                <div key={r.id} className="with-side">
                  <RequestCard request={r} />
                  {r.selfiePath && (
                    <button className="btn btn-sm" onClick={() => setLink({ request: r, url: location.origin + r.selfiePath })}>Enviar link de novo</button>
                  )}
                </div>
              ))}
            </section>
          )}
          {ready.length > 0 && (
            <section className="group">
              <h2>Confirmados</h2>
              {ready.map((r) => <RequestCard key={r.id} request={r} />)}
            </section>
          )}
        </>
      )}

      {creating && (
        <NewPreRegistration
          onClose={() => setCreating(false)}
          onCreated={(r) => {
            setCreating(false)
            load()
            if (r.selfiePath) setLink({ request: r, url: location.origin + r.selfiePath })
          }}
        />
      )}
      {link && <SelfieLinkDialog request={link.request} url={link.url} onClose={() => setLink(null)} />}
    </div>
  )
}

function NewPreRegistration({ onClose, onCreated }: { onClose: () => void; onCreated: (r: AccessRequest) => void }) {
  const toast = useToast()
  const [name, setName] = useState('')
  const [doc, setDoc] = useState('')
  const [phone, setPhone] = useState('')
  const [notes, setNotes] = useState('')
  const [date, setDate] = useState(todayInput())
  const [from, setFrom] = useState('08:00')
  const [until, setUntil] = useState('18:00')
  const [endDate, setEndDate] = useState('')
  const [mode, setMode] = useState<'link' | 'photo'>('link')
  const [photo, setPhoto] = useState<Blob | null>(null)
  const [consent, setConsent] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    setError(null)
    if (name.trim().length < 3) return setError('Informe o nome completo.')
    const validFrom = localToIso(date, from)
    const validUntil = localToIso(endDate || date, until)
    if (new Date(validUntil) <= new Date(validFrom)) return setError('O horário final precisa ser depois do inicial.')
    if (new Date(validUntil) <= new Date()) return setError('Esse horário já passou.')
    if (mode === 'photo' && !photo) return setError('Tire ou escolha a foto — ou envie o link para o visitante.')
    if (mode === 'photo' && !consent) return setError('Confirme que o visitante autorizou o uso da foto.')
    if (mode === 'link' && !phone.trim()) return setError('Informe o celular para enviar o link (ou tire a foto agora).')

    setBusy(true)
    try {
      const form = new FormData()
      form.append('visitorName', name.trim())
      if (doc.trim()) form.append('document', doc.trim())
      if (phone.trim()) form.append('phone', phone.trim())
      if (notes.trim()) form.append('notes', notes.trim())
      form.append('validFrom', validFrom)
      form.append('validUntil', validUntil)
      if (mode === 'photo' && photo) form.append('photo', photo, 'visitante.jpg')
      const r = await api<AccessRequest>('/api/preregistrations', { method: 'POST', body: form })
      toast('Pré-cadastro criado')
      onCreated(r)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Dialog title="Novo pré-cadastro" onClose={onClose} wide>
      <form className="pre-form" onSubmit={submit}>
        <div className="fields">
          <label>Nome completo<input value={name} onChange={(e) => setName(e.target.value)} maxLength={120} autoComplete="off" /></label>
          <div className="row">
            <label>Celular<input value={phone} onChange={(e) => setPhone(e.target.value)} inputMode="tel" maxLength={40} placeholder="(31) 99999-9999" /></label>
            <label>Documento (opcional)<input value={doc} onChange={(e) => setDoc(e.target.value)} maxLength={40} /></label>
          </div>
          <div className="row">
            <label>Dia<input type="date" value={date} min={todayInput()} onChange={(e) => setDate(e.target.value)} /></label>
            <label>Das<input type="time" value={from} onChange={(e) => setFrom(e.target.value)} /></label>
            <label>Até<input type="time" value={until} onChange={(e) => setUntil(e.target.value)} /></label>
          </div>
          <details>
            <summary>Vale por vários dias?</summary>
            <label>Último dia<input type="date" value={endDate} min={date} onChange={(e) => setEndDate(e.target.value)} /></label>
          </details>
          <label>Observação (opcional)<input value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={300} placeholder="Ex.: consulta com Dr. Paulo" /></label>

          <fieldset className="segmented">
            <legend>Foto para a catraca</legend>
            <label className={mode === 'link' ? 'on' : ''}><input type="radio" checked={mode === 'link'} onChange={() => setMode('link')} />Enviar link para o visitante tirar a selfie</label>
            <label className={mode === 'photo' ? 'on' : ''}><input type="radio" checked={mode === 'photo'} onChange={() => setMode('photo')} />Tirar ou anexar a foto agora</label>
          </fieldset>
        </div>

        {mode === 'photo' && (
          <div className="pre-photo">
            <PhotoCapture value={photo} onChange={setPhoto} />
            <label className="check">
              <input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} />
              <span>O visitante autorizou o uso da foto para entrar pela catraca neste período.</span>
            </label>
          </div>
        )}

        {error && <p className="field-error">{error}</p>}
        <div className="dialog-actions">
          <button type="button" className="btn" onClick={onClose}>Cancelar</button>
          <button className="btn btn-primary btn-lg" disabled={busy}>{busy ? 'Salvando…' : 'Criar pré-cadastro'}</button>
        </div>
      </form>
    </Dialog>
  )
}

function SelfieLinkDialog({ request, url, onClose }: { request: AccessRequest; url: string; onClose: () => void }) {
  const toast = useToast()
  const message = `Olá, ${request.visitorName.split(' ')[0]}! Para entrar no prédio pelo reconhecimento facial, tire uma selfie por este link: ${url}`
  const digits = (request.phone ?? '').replace(/\D/g, '')
  const wa = `https://wa.me/${digits.length <= 11 ? '55' + digits : digits}?text=${encodeURIComponent(message)}`

  const copy = async () => {
    try { await navigator.clipboard.writeText(message); toast('Mensagem copiada') } catch { toast('Copie o link manualmente', 'error') }
  }
  const share = async () => {
    try { await navigator.share({ title: 'Selfie para a portaria', text: message }) } catch { /* cancelado */ }
  }

  return (
    <Dialog title="Envie o link para o visitante" onClose={onClose}>
      <p>O visitante abre o link no celular, tira a selfie e pronto: no dia, ele entra direto pela catraca. O link vale uma vez só.</p>
      <div className="link-box">{url}</div>
      <div className="dialog-actions wrap">
        {digits && <a className="btn btn-success" href={wa} target="_blank" rel="noreferrer">Enviar por WhatsApp</a>}
        {'share' in navigator && <button className="btn" onClick={share}>Compartilhar</button>}
        <button className="btn" onClick={copy}>Copiar mensagem</button>
        <button className="btn btn-primary" onClick={onClose}>Pronto</button>
      </div>
    </Dialog>
  )
}
