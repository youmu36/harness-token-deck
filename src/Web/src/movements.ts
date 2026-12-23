export type Movement = {
  id: string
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
export function label(m: Movement) {
  return m.kind === '入账' ? (+m.credit === 0 ? '赠送' : +m.gift === 0 ? '充值' : '充值与赠送') : m.kind
}
