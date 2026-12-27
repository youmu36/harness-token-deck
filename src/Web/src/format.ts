import type { Rates } from './contracts'
import { state } from './state'
export function speed(t: { tps: string | null; basis: string | null }) {
  return t.tps == null ? '—' : (t.basis === '生成计时' ? '' : '≈ ') + num(t.tps, 1)
}
export const columns = ['input', 'output', 'read', 'write'] as const
export const labels = ['新增输入', '输出', '缓存命中', '创建缓存']
export const blank = (): Rates => ({ input: null, output: null, read: null, write: '0' })
export function priceUnit(unit: number) {
  return unit === 1000000 ? '百万 Token' : unit === 1000 ? '千 Token' : 'Token'
}
const formats = new Map<number, Intl.NumberFormat>()
export function num(n?: number | string | null, max = 3) {
  if (n == null) return '—'
  let format = formats.get(max)
  if (!format) {
    format = new Intl.NumberFormat('zh-CN', { maximumFractionDigits: max })
    formats.set(max, format)
  }
  return format.format(Number(n))
}
export function short(n?: number | null) {
  return n == null
    ? '—'
    : Math.abs(n) >= 1e9
      ? num(n / 1e9, 2) + 'B'
      : Math.abs(n) >= 1e6
        ? num(n / 1e6, 2) + 'M'
        : Math.abs(n) >= 1e5
          ? num(n / 1e3, 1) + 'K'
          : num(n, 6)
}
export function pct(n?: number | string | null) {
  return n == null ? '—' : num(n, 1) + '%'
}
export function money(n: number | string | null | undefined, c = 'USD', places = 4) {
  if (n == null || (typeof n === 'number' && !Number.isFinite(n))) return '—'
  const raw =
    typeof n === 'number' ? n.toLocaleString('en-US', { useGrouping: false, maximumFractionDigits: 20 }) : n
  const [whole, frac = ''] = raw.replace(/^-/, '').split('.')
  const digits = places === 2 ? frac.slice(0, 2).padEnd(2, '0') : frac.slice(0, places).replace(/0+$/, '')
  const sign = raw.startsWith('-') && (+whole || +digits) ? '-' : ''
  return (
    sign +
    (c === 'USD' ? '$' : c === 'CNY' ? '¥' : '') +
    whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',') +
    (digits ? '.' + digits : '')
  )
}
export function amounts(map: Record<string, string>, places = 4) {
  return (
    Object.entries(map)
      .map(([c, v]) => money(v, c, places))
      .join(' / ') || '—'
  )
}
export function date(ms: number, full = false) {
  return new Date(ms + state.settings.offset * 60000)
    .toISOString()
    .slice(full ? 0 : 5, 16)
    .replace('T', ' ')
}
export function uid() {
  return crypto.randomUUID()
}
// The desktop sends decimal amounts as strings. Keep that precision until the chart scales to pixels.
export function sumMoney(values: string[], divisor = 1) {
  const scale = 28
  let sum = 0n
  for (const v of values) {
    const [integer, fraction = ''] = v.split('.')
    sum += BigInt(integer + fraction.padEnd(scale, '0'))
  }
  const result = sum / BigInt(divisor)
  const digits = (result < 0n ? -result : result).toString().padStart(scale + 1, '0')
  return (result < 0n ? '-' : '') + digits.slice(0, -scale) + '.' + digits.slice(-scale)
}
export function compareMoney(a: string, b: string) {
  const [x, ax = ''] = a.split('.'),
    [y, by = ''] = b.split('.'),
    n = Math.max(ax.length, by.length)
  const left = BigInt(x + ax.padEnd(n, '0')),
    right = BigInt(y + by.padEnd(n, '0'))
  return left === right ? 0 : left > right ? 1 : -1
}
