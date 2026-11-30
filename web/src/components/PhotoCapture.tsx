import { useCallback, useEffect, useRef, useState } from 'react'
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
 *
 * Correção da "tela cinza": antes o vídeo recebia a câmera num requestAnimationFrame logo após
 * mudar o estado — às vezes o <video> ainda não existia nesse momento e a imagem nunca aparecia.
 * Agora o stream fica no estado e um efeito liga stream e <video> quando os dois existem; o
 * botão "Tirar foto" só habilita quando o vídeo de fato tem imagem.
 */
export function PhotoCapture({ value, onChange, facing = 'user', hint }: Props) {
  const videoRef = useRef<HTMLVideoElement>(null)
  const fileRef = useRef<HTMLInputElement>(null)
  const [stream, setStream] = useState<MediaStream | null>(null)
  const [ready, setReady] = useState(false)
  const [starting, setStarting] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [preview, setPreview] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    if (!value) { setPreview(null); return }
    const url = URL.createObjectURL(value)
    setPreview(url)
    return () => URL.revokeObjectURL(url)
  }, [value])

  const stop = useCallback(() => {
    setStream((s) => { s?.getTracks().forEach((t) => t.stop()); return null })
    setReady(false)
  }, [])

  // Desliga a câmera ao sair da tela (fechar o diálogo, trocar de página).
  const streamRef = useRef<MediaStream | null>(null)
  streamRef.current = stream
  useEffect(() => () => streamRef.current?.getTracks().forEach((t) => t.stop()), [])

  // Liga o stream ao <video> quando os dois existem.
  useEffect(() => {
    const v = videoRef.current
    if (!v || !stream) return
    v.srcObject = stream
    const onReady = () => {
      v.play().then(() => setReady(v.videoWidth > 0)).catch(() => setReady(v.videoWidth > 0))
    }
    v.addEventListener('loadedmetadata', onReady)
    if (v.readyState >= 1) onReady()
    // Se em 5 s não vier imagem, avisa em vez de deixar a tela cinza.
    const timer = window.setTimeout(() => {
      if (!v.videoWidth) setError('A câmera abriu mas não mandou imagem. Feche outros programas que usam a câmera (Teams, Zoom, WhatsApp) e tente de novo, ou use "Escolher arquivo".')
    }, 5000)
    return () => { v.removeEventListener('loadedmetadata', onReady); window.clearTimeout(timer) }
  }, [stream])

  const start = async () => {
    setError(null)
    if (!window.isSecureContext) {
      setError('A câmera só funciona com o site aberto em https://. Use "Escolher arquivo" ou abra pelo endereço com https.')
      return
    }
    if (!navigator.mediaDevices?.getUserMedia) {
      setError('Este navegador não dá acesso à câmera. Use "Escolher arquivo".')
      return
    }
    setStarting(true)
    stop()
    try {
      let s: MediaStream
      try {
        s = await navigator.mediaDevices.getUserMedia({
          video: { facingMode: facing, width: { ideal: 1280 }, height: { ideal: 960 } },
          audio: false,
        })
      } catch (first) {
        // Algumas webcams recusam as dimensões pedidas: tenta de novo sem exigências.
        if ((first as DOMException).name === 'OverconstrainedError' || (first as DOMException).name === 'NotReadableError') {
          s = await navigator.mediaDevices.getUserMedia({ video: true, audio: false })
        } else throw first
      }
      onChange(null)
      setStream(s)
    } catch (e) {
      const name = (e as DOMException).name
      setError(name === 'NotAllowedError'
        ? 'A câmera foi bloqueada. Libere o acesso no cadeado ao lado do endereço do site e tente de novo.'
        : name === 'NotFoundError' ? 'Nenhuma câmera encontrada. Use "Escolher arquivo".'
        : name === 'NotReadableError' ? 'A câmera está em uso por outro programa. Feche-o e tente de novo.'
        : 'Não foi possível abrir a câmera. Use "Escolher arquivo".')
    } finally {
      setStarting(false)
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
      canvas.getContext('2d')!.drawImage(v, 0, 0)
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

  const live = stream !== null

  return (
    <div className="photo-capture">
      <div className={`photo-frame ${live ? 'is-live' : ''}`}>
        {live && <video ref={videoRef} playsInline muted autoPlay className={facing === 'user' ? 'mirror' : ''} />}
        {live && !ready && <div className="photo-loading">Abrindo a câmera…</div>}
        {!live && preview && <img src={preview} alt="Foto do visitante" />}
        {!live && !preview && (
          <div className="photo-placeholder">
            <svg viewBox="0 0 24 24" width="40" height="40" aria-hidden="true"><path fill="currentColor" d="M12 12a5 5 0 1 0 0-10 5 5 0 0 0 0 10Zm0 2c-4.4 0-8 2.2-8 5v1h16v-1c0-2.8-3.6-5-8-5Z" /></svg>
            <span>{hint ?? 'Rosto de frente, sem óculos escuros nem boné'}</span>
          </div>
        )}
        {live && ready && <div className="face-guide" aria-hidden="true" />}
      </div>

      <div className="photo-actions">
        {live ? (
          <>
            <button type="button" className="btn btn-primary" onClick={shoot} disabled={busy || !ready}>Tirar foto</button>
            <button type="button" className="btn" onClick={stop}>Cancelar</button>
          </>
        ) : (
          <>
            <button type="button" className="btn btn-primary" onClick={start} disabled={busy || starting}>
              {starting ? 'Abrindo…' : preview ? 'Tirar outra' : 'Abrir câmera'}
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
