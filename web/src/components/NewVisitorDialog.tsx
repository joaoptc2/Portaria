import { useState } from 'react'
import { api } from '../api'
import { PhotoCapture } from './PhotoCapture'
import { emptyPerson, PersonPicker, type PersonDraft } from './PersonPicker'
import { Dialog, useToast } from './ui'

/**
 * Bloco de foto depois do CPF: quem já tem foto no cadastro pode usá-la (padrão) ou tirar outra;
 * quem não tem precisa tirar. Foto nova exige confirmar que a pessoa foi avisada.
 */
export function PhotoForPerson({ person, photo, setPhoto, useStored, setUseStored, consent, setConsent, consentText, facing = 'user' }: {
  person: PersonDraft
  photo: Blob | null
  setPhoto: (b: Blob | null) => void
  useStored: boolean
  setUseStored: (v: boolean) => void
  consent: boolean
  setConsent: (v: boolean) => void
  consentText: string
  facing?: 'user' | 'environment'
}) {
  const hasStored = Boolean(person.person?.photoDataUrl)
  const takingNew = !hasStored || !useStored
  return (
    <div className="photo-for-person">
      {hasStored && (
        <div className="segmented">
          <label className={useStored ? 'on' : ''}><input type="radio" checked={useStored} onChange={() => setUseStored(true)} />Usar a foto do cadastro</label>
          <label className={!useStored ? 'on' : ''}><input type="radio" checked={!useStored} onChange={() => setUseStored(false)} />Tirar foto nova (rosto mudou)</label>
        </div>
      )}
      {takingNew && (
        <>
          <PhotoCapture value={photo} onChange={setPhoto} facing={facing} />
          <label className="check">
            <input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} />
            <span>{consentText}</span>
          </label>
        </>
      )}
    </div>
  )
}

/** Portaria: pessoa chegou → CPF → (cadastro) → foto → pedido vai para o consultório com alerta. */
export function NewVisitorDialog({ officeId, officeName, onClose }: { officeId: string; officeName: string; onClose: () => void }) {
  const toast = useToast()
  const [person, setPerson] = useState<PersonDraft>(emptyPerson)
  const [notes, setNotes] = useState('')
  const [photo, setPhoto] = useState<Blob | null>(null)
  const [useStored, setUseStored] = useState(true)
  const [consent, setConsent] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const identified = person.status === 'found' || person.status === 'new'
  const needsNewPhoto = !person.person?.photoDataUrl || !useStored

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    setError(null)
    if (!identified) return setError('Digite o CPF da pessoa.')
    if (person.status === 'new' && person.name.trim().length < 3) return setError('Informe o nome completo.')
    if (needsNewPhoto && !photo) return setError('Tire a foto da pessoa — é ela que vai abrir a catraca.')
    if (needsNewPhoto && !consent) return setError('Confirme que a pessoa foi informada sobre o uso da foto.')
    setBusy(true)
    try {
      const form = new FormData()
      form.append('officeId', officeId)
      form.append('cpf', person.cpf)
      if (person.status === 'new') form.append('visitorName', person.name.trim())
      if (notes.trim()) form.append('notes', notes.trim())
      if (needsNewPhoto && photo) {
        form.append('photo', photo, 'visitante.jpg')
        form.append('consent', 'true')
      }
      await api('/api/requests', { method: 'POST', body: form })
      toast(`Pedido enviado para ${officeName}`)
      onClose()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Dialog title={`Visitante para ${officeName}`} onClose={onClose} wide>
      <form className="visitor-form" onSubmit={submit}>
        <div className="fields">
          <PersonPicker value={person} onChange={setPerson} />
          {identified && (
            <label>Observação (opcional)<input value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={300} placeholder="Ex.: entrega, consulta das 15h" /></label>
          )}
        </div>
        {identified && (
          <PhotoForPerson person={person} photo={photo} setPhoto={setPhoto} useStored={useStored} setUseStored={setUseStored}
            consent={consent} setConsent={setConsent}
            consentText="Informei a pessoa que a foto fica no cadastro do prédio e é usada só para liberar a catraca." />
        )}
        {error && <p className="field-error span-all">{error}</p>}
        <div className="dialog-actions span-all">
          <button type="button" className="btn" onClick={onClose}>Cancelar</button>
          <button className="btn btn-primary btn-lg" disabled={busy || !identified}>{busy ? 'Enviando…' : 'Pedir liberação'}</button>
        </div>
      </form>
    </Dialog>
  )
}
