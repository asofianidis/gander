const compact = new Intl.NumberFormat('en-US', { notation: 'compact', maximumFractionDigits: 1 })
const full = new Intl.NumberFormat('en-US')

export const formatNumber = (n: number) => (Math.abs(n) < 10_000 ? full.format(n) : compact.format(n))

export function formatCost(usd: number | null) {
  if (usd === null) return '–'
  if (usd === 0) return '$0'
  if (usd < 0.01) return '<$0.01'
  return usd < 1000 ? `$${usd.toFixed(2)}` : `$${compact.format(usd)}`
}

export function formatDuration(seconds: number | null) {
  if (seconds === null) return '–'
  const total = Math.round(seconds)
  return total < 60 ? `${total}s` : `${Math.floor(total / 60)}m ${total % 60}s`
}

export function formatAgo(iso: string, now = Date.now()) {
  const minutes = Math.floor((now - new Date(iso).getTime()) / 60_000)
  if (minutes < 1) return 'just now'
  if (minutes < 60) return `${minutes}m ago`
  if (minutes < 24 * 60) return `${Math.floor(minutes / 60)}h ago`
  if (minutes < 30 * 24 * 60) return `${Math.floor(minutes / (24 * 60))}d ago`
  return new Date(iso).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' })
}

/** Days arrive as plain dates, so they are formatted without shifting time zones. */
export const formatDay = (date: string) =>
  new Date(`${date}T00:00:00Z`).toLocaleDateString('en-US', { month: 'short', day: 'numeric', timeZone: 'UTC' })

export const secondsBetween = (start: string | null, end: string | null) =>
  start && end ? (new Date(end).getTime() - new Date(start).getTime()) / 1000 : null

export const capitalize = (s: string) => s.charAt(0).toUpperCase() + s.slice(1)

export const plural = (n: number, noun: string) => `${formatNumber(n)} ${noun}${n === 1 ? '' : 's'}`

/** Relative change, or null when there is nothing to compare with. */
export const change = (current: number, previous: number) => (previous === 0 ? null : (current - previous) / previous)

export const percent = (part: number, whole: number) => (whole === 0 ? '–' : `${Math.round((part / whole) * 100)}%`)

export const helpfulRate = (up: number, down: number) => percent(up, up + down)
