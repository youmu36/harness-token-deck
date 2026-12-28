import { compareMoney } from './format'

export type Movement = {
  id: string
  origin?: string | null
  revision: number
  day: string
  at: number
  kind: string
  amount: string
  credit: string
  gift: string
  paid: string | null
  unit: string | null
  note: string | null
  before: string | null
  after: string | null
  balanceDelta: string | null
}
export type LocalEdit =
  | { kind: 'fund'; movement?: Movement }
  | { kind: 'correct'; field?: string }
  | { kind: 'adjust' | 'small' | 'receipts' }

export function label(m: Movement) {
  return m.kind === '入账' ? (compareMoney(m.credit, '0') === 0 ? '赠送' : compareMoney(m.gift, '0') === 0 ? '充值' : '充值与赠送') : m.kind
}
