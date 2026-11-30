const time = new Intl.DateTimeFormat('pt-BR', { hour: '2-digit', minute: '2-digit' })
const dayMonth = new Intl.DateTimeFormat('pt-BR', { day: '2-digit', month: '2-digit' })
const weekday = new Intl.DateTimeFormat('pt-BR', { weekday: 'short', day: '2-digit', month: '2-digit' })
const full = new Intl.DateTimeFormat('pt-BR', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' })

export const fmtTime = (iso: string) => time.format(new Date(iso))
export const fmtFull = (iso: string) => full.format(new Date(iso))

function sameDay(a: Date, b: Date) {
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate()
}

/** "14:32" hoje, "ontem 14:32", "12/11 14:32" antes disso. */
export function fmtWhen(iso: string) {
  const d = new Date(iso)
  const now = new Date()
  if (sameDay(d, now)) return time.format(d)
  const y = new Date(now); y.setDate(now.getDate() - 1)
  if (sameDay(d, y)) return `ontem ${time.format(d)}`
  return `${dayMonth.format(d)} ${time.format(d)}`
}

/** Janela de validade legível: "hoje, 14:00–18:00" / "qua. 03/12, 09:00–12:00" / "03/12 09:00 até 05/12 18:00". */
export function fmtWindow(fromIso: string, untilIso: string) {
  const a = new Date(fromIso), b = new Date(untilIso)
  if (sameDay(a, b)) {
    const day = sameDay(a, new Date()) ? 'hoje' : weekday.format(a)
    return `${day}, ${time.format(a)}–${time.format(b)}`
  }
  return `${dayMonth.format(a)} ${time.format(a)} até ${dayMonth.format(b)} ${time.format(b)}`
}

export function fmtAgo(iso: string) {
  const s = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 1000))
  if (s < 60) return 'agora'
  const m = Math.round(s / 60)
  if (m < 60) return `há ${m} min`
  const h = Math.round(m / 60)
  return `há ${h} h`
}

export function officeLabel(o: { name?: string; officeName?: string; floor: string | null; room: string | null }) {
  const name = o.name ?? o.officeName ?? ''
  const where = [o.floor, o.room ? `sala ${o.room}` : null].filter(Boolean).join(' · ')
  return where ? `${name} — ${where}` : name
}

/** yyyy-mm-dd e HH:mm locais → ISO UTC. */
export function localToIso(date: string, hm: string) {
  const [y, mo, d] = date.split('-').map(Number)
  const [h, mi] = hm.split(':').map(Number)
  return new Date(y, mo - 1, d, h, mi).toISOString()
}

export function todayInput() {
  const d = new Date()
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

/** Máscara de digitação do CPF: 000.000.000-00 */
export function maskCpf(v: string) {
  const d = v.replace(/\D/g, '').slice(0, 11)
  return d.replace(/^(\d{3})(\d)/, '$1.$2').replace(/^(\d{3})\.(\d{3})(\d)/, '$1.$2.$3').replace(/\.(\d{3})(\d)/, '.$1-$2')
}

/** Confere os dígitos verificadores (mesma regra do servidor). */
export function isValidCpf(v: string) {
  const d = v.replace(/\D/g, '')
  if (d.length !== 11 || /^(\d)\1{10}$/.test(d)) return false
  const check = (len: number) => {
    let sum = 0
    for (let i = 0; i < len; i++) sum += Number(d[i]) * (len + 1 - i)
    const rest = sum % 11
    return rest < 2 ? 0 : 11 - rest
  }
  return check(9) === Number(d[9]) && check(10) === Number(d[10])
}

export const ruleLabel = (r: string) => r === 'ExitRelease' ? 'Saída com liberação do consultório' : 'Uma entrada e uma saída'
