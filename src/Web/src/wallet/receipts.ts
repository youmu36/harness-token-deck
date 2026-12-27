export type ReviewItem = {
  index: number
  at: number
  amount: string | null
  paid: string | null
  unit: string | null
  kind: string
  gift: string
  review: boolean
  issue?: string
  blocked: boolean
}

export type ReceiptDecision = {
  index: number
  kind: string
  gift: string
  unit: string | null
}
