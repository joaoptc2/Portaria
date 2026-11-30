import { useEffect, useRef, useState } from 'react'
import { shrinkPhoto } from '../photo'

interface Props {
  value: Blob | null
  onChange: (photo: Blob | null) => void
  /** "user" = câmera frontal (selfie); "environment" = traseira (celular da portaria apontado para o visitante). */
  facing?: 'user' | 'environment'
  hint?: string
}

/**
 * Foto do visitante: câmera ao vivo (webcam da portaria ou do celular) com moldura de rosto, ou
 * arquivo. A câmera é desligada assim que a foto é tirada ou o componente sai da tela.
 */
export function PhotoCapture({ value, onChange, facing = 'user', hint }: Props) {
  const videoRef = useRef<HTMLVideoElement>(null)
  const streamRef = useRef<MediaStream | null>(null)
  const fileRef = useRef<HTMLInputElement>(null)
  const [live, setLive] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [preview, setPreview] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    if (!value) { setPreview(null); return }
    const url = URL.createObjectURL(value)
    setPreview(url)
    return () => URL.revokeObjectURL(url)
  }, [value])

  const stop = () => {
    streamRef.current?.getTracks().forEach((t) => t.stop())
    streamRef.current = null
    setLive(false)
  }
  useEffect(() => stop, [])

  const start = async () => {
    setError(null)
    if (!navigator.mediaDevices?.getUserMedia) {
      setError('Este navegador não dá acesso à câmera. Use "Escolher arquivo".')
      return
    }
    try {
      const stream = await navigator.mediaDevices.getUserMedia({
        video: { facingMode: facing, width: { ideal: 1280 }, height: { ideal: 960 } },
        audio: false,
      })
      streamRef.current = stream
      setLive(true)
      onChange(null)
      requestAnimationFrame(() => {
        if (videoRef.current) {
          videoRef.current.srcObject = stream
          void videoRef.current.play()
        }
      })
    } catch (e) {
      const name = (e as DOMException).name
      setError(name === 'NotAllowedError'
        ? 'A câmera foi bloqueada. Libere o acesso no cadeado ao lado do endereço do site.'
        : name === 'NotFoundError' ? 'Nenhuma câmera encontrada. Use "Escolher arquivo".'
        : 'Não foi possível abrir a câmera. Use "Escolher arquivo".')
    }
  }

  const shoot = async () => {
    const v = videoRef.current
    if (!v || !v.videoWidth) return
    setBusy(true)
    try {
      const canvas = document.createElement('canvas')
      canvas.width = v.videoWidth
      canvas.height = v.videoHeight
      const ctx = canvas.getContext('2d')!
      // Câmera frontal aparece espelhada na tela; a foto sai na orientação real.
      ctx.drawImage(v, 0, 0)
      const raw = await new Promise<Blob | null>((r) => canvas.toBlob(r, 'image/jpeg', 0.92))
      if (raw) onChange(await shrinkPhoto(raw))
      stop()
    } finally {
      setBusy(false)
    }
  }

  const onFile = async (file: File | undefined) => {
    if (!file) return
    setError(null)
    setBusy(true)
    try {
      onChange(await shrinkPhoto(file))
      stop()
    } catch {
      setError('Não foi possível ler essa imagem. Tente outra foto.')
    } finally {
      setBusy(false)
      if (fileRef.current) fileRef.current.value = ''
    }
  }

  return (
    <div className="photo-capture">
      <div className={`photo-frame ${live ? 'is-live' : ''}`}>
        {live && <video ref={videoRef} playsInline muted className={facing === 'user' ? 'mirror' : ''} />}
        {!live && preview && <img src={preview} alt="Foto do visitante" />}
        {!live && !preview && (
          <div className="photo-placeholder">
            <svg viewBox="0 0 24 24" width="40" height="40" aria-hidden="true"><path fill="currentColor" d="M12 12a5 5 0 1 0 0-10 5 5 0 0 0 0 10Zm0 2c-4.4 0-8 2.2-8 5v1h16v-1c0-2.8-3.6-5-8-5Z" /></svg>
            <span>{hint ?? 'Rosto de frente, sem óculos escuros nem boné'}</span>
          </div>
        )}
        {live && <div className="face-guide" aria-hidden="true" />}
      </div>

      <div className="photo-actions">
        {live ? (
          <>
            <button type="button" className="btn btn-primary" onClick={shoot} disabled={busy}>Tirar foto</button>
            <button type="button" className="btn" onClick={stop}>Cancelar</button>
          </>
        ) : (
          <>
            <button type="button" className="btn btn-primary" onClick={start} disabled={busy}>
              {preview ? 'Tirar outra' : 'Abrir câmera'}
            </button>
            <button type="button" className="btn" onClick={() => fileRef.current?.click()} disabled={busy}>Escolher arquivo</button>
          </>
        )}
        <input ref={fileRef} type="file" accept="image/jpeg,image/png,image/webp" capture={facing}
          hidden onChange={(e) => onFile(e.target.files?.[0])} />
      </div>
      {error && <p className="field-error">{error}</p>}
    </div>
  )
}
