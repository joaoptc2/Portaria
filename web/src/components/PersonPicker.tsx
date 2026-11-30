import { useEffect, useRef, useState } from 'react'
import { api, ApiError } from '../api'
import { fmtWhen, isValidCpf, maskCpf } from '../format'
import type { PersonLookup } from '../types'

export interface PersonDraft {
  cpf: string
  /** idle: CPF incompleto · searching · found: já tem cadastro · new: CPF sem cadastro */
  status: 'idle' | 'searching' | 'found' | 'new'
  person: PersonLookup | null
  name: string
  phone: string
  error: string | null
}

export const emptyPerson: PersonDraft = { cpf: '', status: 'idle', person: null, name: '', phone: '', error: null }

/**
 * Todo cadastro começa pelo CPF: busca exata no cadastro do prédio. Achou → mostra nome e foto
 * para conferir o rosto. Não achou → pede nome (e celular) para cadastrar. Só a administração
 * consulta o cadastro de outro jeito.
 */
export function PersonPicker({ value, onChange, askPhone }: { value: PersonDraft; onChange: (v: PersonDraft) => void; askPhone?: boolean }) {
  const inputRef = useRef<HTMLInputElement>(null)
  const [touched, setTouched] = useState(false)
  const latest = useRef(value)
  latest.current = value

  const search = async (cpf: string) => {
    onChange({ ...latest.current, cpf, status: 'searching', error: null })
    try {
      const person = await api<PersonLookup>(`/api/people/by-cpf/${cpf.replace(/\D/g, '')}`)
      onChange({ ...latest.current, cpf, status: 'found', person, name: person.name, phone: person.phone ?? '', error: null })
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) onChange({ ...latest.current, cpf, status: 'new', person: null, error: null })
      else onChange({ ...latest.current, cpf, status: 'idle', error: (e as Error).message })
    }
  }

  const onCpf = (raw: string) => {
    const cpf = maskCpf(raw)
    const complete = cpf.replace(/\D/g, '').length === 11
    if (complete && isValidCpf(cpf)) {
      void search(cpf)
      return
    }
    onChange({ ...emptyPerson, cpf, error: complete ? 'CPF inválido. Confira os números.' : null })
  }

  useEffect(() => { inputRef.current?.focus() }, [])

  const reset = () => {
    onChange({ ...emptyPerson })
    setTimeout(() => inputRef.current?.focus(), 0)
  }

  return (
    <div className="person-picker">
      {value.status !== 'found' && (
        <label>CPF
          <input ref={inputRef} value={value.cpf} inputMode="numeric" autoComplete="off" placeholder="000.000.000-00"
            onChange={(e) => { setTouched(true); onCpf(e.target.value) }} aria-invalid={Boolean(value.error)} />
        </label>
      )}
      {value.status === 'searching' && <p className="muted small">Procurando no cadastro…</p>}
      {value.error && touched && <p className="field-error">{value.error}</p>}

      {value.status === 'found' && value.person && (
        <div className="person-found">
          {value.person.photoDataUrl
            ? <img src={value.person.photoDataUrl} alt={`Foto de ${value.person.name}`} />
            : <div className="person-nophoto">sem foto</div>}
          <div className="person-found-info">
            <span className="pill pill-ok">Já cadastrado</span>
            <strong>{value.person.name}</strong>
            <span className="muted small">CPF {value.person.cpf}</span>
            {value.person.lastVisitAtUtc && <span className="muted small">Última visita: {fmtWhen(value.person.lastVisitAtUtc)}</span>}
            <button type="button" className="link-btn" onClick={reset}>Trocar CPF</button>
          </div>
        </div>
      )}

      {value.status === 'new' && (
        <>
          <p className="hint-box">CPF sem cadastro. Preencha para cadastrar — nas próximas visitas basta o CPF.</p>
          <label>Nome completo
            <input value={value.name} onChange={(e) => onChange({ ...value, name: e.target.value })} maxLength={120} autoComplete="off" autoFocus />
          </label>
          {askPhone && (
            <label>Celular
              <input value={value.phone} onChange={(e) => onChange({ ...value, phone: e.target.value })} inputMode="tel" maxLength={40} placeholder="(31) 99999-9999" />
            </label>
          )}
        </>
      )}
    </div>
  )
}
