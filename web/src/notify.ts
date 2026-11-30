import { api } from './api'

/* Alertas: som + título piscando com a tela aberta; Web Push com o app fechado. */

let audioCtx: AudioContext | null = null

/** O navegador só libera som depois de um clique. Chamado no primeiro clique da sessão. */
export function unlockAudio() {
  try {
    audioCtx ??= new AudioContext()
    if (audioCtx.state === 'suspended') void audioCtx.resume()
  } catch { /* sem áudio */ }
}

/** Toque curto. "urgent" = três bipes (visitante aguardando). */
export function beep(kind: 'urgent' | 'soft' = 'soft') {
  try {
    audioCtx ??= new AudioContext()
    const ctx = audioCtx
    const notes = kind === 'urgent' ? [880, 660, 880] : [660]
    notes.forEach((freq, i) => {
      const osc = ctx.createOscillator()
      const gain = ctx.createGain()
      osc.type = 'sine'
      osc.frequency.value = freq
      const t = ctx.currentTime + i * 0.22
      gain.gain.setValueAtTime(0.0001, t)
      gain.gain.exponentialRampToValueAtTime(0.25, t + 0.02)
      gain.gain.exponentialRampToValueAtTime(0.0001, t + 0.18)
      osc.connect(gain).connect(ctx.destination)
      osc.start(t)
      osc.stop(t + 0.2)
    })
  } catch { /* sem áudio */ }
}

let blinkTimer: number | undefined
let baseTitle = document.title

/** "(3) Portaria" na aba do navegador quando há não lidas. */
export function setTitleCount(count: number) {
  const clean = baseTitle.replace(/^\(\d+\+?\)\s*/, '')
  baseTitle = count > 0 ? `(${count > 99 ? '99+' : count}) ${clean}` : clean
  if (!blinkTimer) document.title = baseTitle
}

/** Pisca o título da aba até a pessoa voltar para ela. */
export function blinkTitle(text: string) {
  if (document.visibilityState === 'visible') return
  window.clearInterval(blinkTimer)
  let on = false
  blinkTimer = window.setInterval(() => {
    document.title = (on = !on) ? `🔔 ${text}` : baseTitle
  }, 1000)
  const stop = () => {
    if (document.visibilityState !== 'visible') return
    window.clearInterval(blinkTimer)
    blinkTimer = undefined
    document.title = baseTitle
    document.removeEventListener('visibilitychange', stop)
  }
  document.addEventListener('visibilitychange', stop)
}

export function setBadge(count: number) {
  const nav = navigator as Navigator & { setAppBadge?: (n?: number) => Promise<void>; clearAppBadge?: () => Promise<void> }
  try {
    if (count > 0) void nav.setAppBadge?.(count)
    else void nav.clearAppBadge?.()
  } catch { /* não suportado */ }
}

// ---------------------------------------------------------------- push

export type PushState = 'unsupported' | 'denied' | 'off' | 'on' | 'needs-install'

const isIos = () => /iphone|ipad|ipod/i.test(navigator.userAgent)
const isStandalone = () =>
  window.matchMedia('(display-mode: standalone)').matches || (navigator as Navigator & { standalone?: boolean }).standalone === true

export async function pushState(): Promise<PushState> {
  if (!('serviceWorker' in navigator) || !('Notification' in window) || !('PushManager' in window)) {
    // iPhone só tem push com o app instalado na tela inicial.
    return isIos() && !isStandalone() ? 'needs-install' : 'unsupported'
  }
  if (Notification.permission === 'denied') return 'denied'
  const reg = await registration()
  if (!reg) return 'off'
  const sub = await reg.pushManager.getSubscription()
  return sub && Notification.permission === 'granted' ? 'on' : 'off'
}

/**
 * O service worker é quem recebe o push. Antes, se ele não tivesse terminado de instalar, o app
 * esperava para sempre e o aviso "Ativar alertas" nunca aparecia — um dos motivos do push não
 * chegar. Agora registra se faltar e desiste em 8 s.
 */
async function registration(): Promise<ServiceWorkerRegistration | null> {
  try {
    const existing = await navigator.serviceWorker.getRegistration()
    if (!existing) await navigator.serviceWorker.register('/sw.js')
    return await Promise.race([
      navigator.serviceWorker.ready,
      new Promise<null>((r) => setTimeout(() => r(null), 8000)),
    ])
  } catch {
    return null
  }
}

function urlBase64ToUint8Array(base64: string) {
  const padding = '='.repeat((4 - (base64.length % 4)) % 4)
  const raw = atob((base64 + padding).replace(/-/g, '+').replace(/_/g, '/'))
  const out = new Uint8Array(raw.length)
  for (let i = 0; i < raw.length; i++) out[i] = raw.charCodeAt(i)
  return out
}

/** Pede permissão e inscreve este navegador. Precisa ser chamado num clique. */
export async function enablePush(): Promise<PushState> {
  const permission = await Notification.requestPermission()
  if (permission !== 'granted') return permission === 'denied' ? 'denied' : 'off'
  const reg = await registration()
  if (!reg) throw new Error('o serviço de notificações do app não iniciou. Recarregue a página e tente de novo.')
  const { publicKey } = await api<{ publicKey: string }>('/api/push/vapid-public-key')
  let sub = await reg.pushManager.getSubscription()
  if (!sub) {
    sub = await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: urlBase64ToUint8Array(publicKey) })
  }
  await api('/api/push/subscribe', { method: 'POST', json: sub.toJSON() })
  return 'on'
}

/** Garante que a inscrição deste navegador está no nome do usuário logado (troca de usuário no mesmo PC). */
export async function refreshPushSubscription() {
  try {
    if ((await pushState()) !== 'on') return
    const reg = await registration()
    const sub = await reg?.pushManager.getSubscription()
    if (sub) await api('/api/push/subscribe', { method: 'POST', json: sub.toJSON() })
  } catch { /* tenta de novo no próximo login */ }
}

export async function disablePushForLogout() {
  try {
    const reg = await registration()
    const sub = await reg?.pushManager.getSubscription()
    if (sub) {
      await api('/api/push/unsubscribe', { method: 'POST', json: { endpoint: sub.endpoint } }).catch(() => {})
      await sub.unsubscribe()
    }
  } catch { /* nada */ }
}
