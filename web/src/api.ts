const TOKEN_KEY = 'portaria.token'

export function getToken(): string | null {
  try { return localStorage.getItem(TOKEN_KEY) } catch { return null }
}

export function setToken(token: string | null) {
  try {
    if (token) localStorage.setItem(TOKEN_KEY, token)
    else localStorage.removeItem(TOKEN_KEY)
  } catch { /* modo privado: segue só na memória da aba */ }
}

export class ApiError extends Error {
  status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

/** Chamado quando o servidor diz que a sessão acabou (401). O AuthProvider liga isso ao logout. */
let onUnauthorized: () => void = () => {}
export function setUnauthorizedHandler(fn: () => void) { onUnauthorized = fn }

async function readError(res: Response): Promise<string> {
  try {
    const text = await res.text()
    if (!text) return defaultMessage(res.status)
    try {
      const j = JSON.parse(text)
      return j.detail || j.title || defaultMessage(res.status)
    } catch {
      return text
    }
  } catch {
    return defaultMessage(res.status)
  }
}

function defaultMessage(status: number) {
  if (status === 401) return 'Sua sessão expirou. Entre de novo.'
  if (status === 403) return 'Você não tem permissão para isso.'
  if (status === 404) return 'Não encontrado.'
  if (status === 429) return 'Muitas tentativas. Aguarde um minuto.'
  return 'Não foi possível concluir. Verifique a internet e tente de novo.'
}

export async function api<T = unknown>(path: string, init: RequestInit & { json?: unknown } = {}): Promise<T> {
  const headers = new Headers(init.headers)
  const token = getToken()
  if (token) headers.set('Authorization', `Bearer ${token}`)
  let body = init.body
  if (init.json !== undefined) {
    headers.set('Content-Type', 'application/json')
    body = JSON.stringify(init.json)
  }
  let res: Response
  try {
    res = await fetch(path, { ...init, headers, body })
  } catch {
    throw new ApiError(0, 'Sem conexão com o servidor. Verifique a internet.')
  }
  if (res.status === 401 && token && !path.startsWith('/api/auth/')) onUnauthorized()
  if (!res.ok) throw new ApiError(res.status, await readError(res))
  if (res.status === 204) return undefined as T
  const type = res.headers.get('content-type') || ''
  return (type.includes('json') ? await res.json() : await res.text()) as T
}

/** Baixa uma imagem protegida (o <img> não manda o token) e devolve uma URL local. */
export async function fetchImage(path: string): Promise<string | null> {
  const token = getToken()
  try {
    const res = await fetch(path, { headers: token ? { Authorization: `Bearer ${token}` } : {} })
    if (!res.ok) return null
    return URL.createObjectURL(await res.blob())
  } catch {
    return null
  }
}
