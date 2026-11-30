import { useState } from 'react'
import { api } from '../api'
import { PhotoCapture } from './PhotoCapture'
import { Dialog, useToast } from './ui'

/** Portaria: visitante chegou → foto + nome → pedido vai para o consultório com alerta. */
export function NewVisitorDialog({ officeId, officeName, onClose }: { officeId: string; officeName: string; onClose: () => void }) {
  const toast = useToast()
  const [name, setName] = useState('')
  const [doc, setDoc] = useState('')
  const [notes, setNotes] = useState('')
  const [photo, setPhoto] = useState<Blob | null>(null)
  const [informed, setInformed] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    setError(null)
    if (name.trim().length < 3) return setError('Informe o nome completo do visitante.')
    if (!photo) return setError('Tire a foto do visitante — é ela que vai abrir a catraca.')
    if (!informed) return setError('Confirme que o visitante foi informado sobre o uso da foto.')
    setBusy(true)
    try {
      const form = new FormData()
      form.append('officeId', officeId)
      form.append('visitorName', name.trim())
      if (doc.trim()) form.append('document', doc.trim())
      if (notes.trim()) form.append('notes', notes.trim())
      form.append('photo', photo, 'visitante.jpg')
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
        <PhotoCapture value={photo} onChange={setPhoto} facing="user" />
        <div className="fields">
          <label>Nome completo<input value={name} onChange={(e) => setName(e.target.value)} maxLength={120} autoComplete="off" /></label>
          <label>Documento (opcional)<input value={doc} onChange={(e) => setDoc(e.target.value)} maxLength={40} placeholder="RG ou CPF" autoComplete="off" /></label>
          <label>Observação (opcional)<input value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={300} placeholder="Ex.: entrega, consulta das 15h" /></label>
          <label className="check">
            <input type="checkbox" checked={informed} onChange={(e) => setInformed(e.target.checked)} />
            <span>Informei o visitante que a foto será usada só para liberar a catraca hoje e depois apagada.</span>
          </label>
          {error && <p className="field-error">{error}</p>}
          <div className="dialog-actions">
            <button type="button" className="btn" onClick={onClose}>Cancelar</button>
            <button className="btn btn-primary btn-lg" disabled={busy}>{busy ? 'Enviando…' : 'Pedir liberação'}</button>
          </div>
        </div>
      </form>
    </Dialog>
  )
}
