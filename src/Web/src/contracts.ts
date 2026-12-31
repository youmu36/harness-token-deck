export type Source = {
  manualGroups: string[] | null
  balanceProvider: string | null
  autoGroup: boolean
  groupNotice: string | null
  name: string
  root: string
  visible: boolean
  paused: boolean
  reviewed: boolean
  since: number
  status: string
  version: string | null
  revision: number
}
export type Totals = {
  covered: number
  classified: number
  breaks: number
  largeMisses: number
  basis: string | null
  input: number
  output: number
  read: number
  fresh: number | null
  rate: string | null
  tps: string | null
  count: number
  unknown: number
  total: number
  samples: number
  compact: number
  cacheSamples: number
  priced?: Totals
  components: string[]
  cost: Record<string, string>
}
export type SessionInfo = {
  cost: Record<string, string>
  unknown: number
  tokens: number
  assignedGroup: string | null
  averageTps: string | null
  averageBasis: string | null
  groupId: string | null
  session: string
  serial: number
  started: number
  model: string
  state: string
  rate: string | null
  tps: string | null
  basis: string | null
}
export type Branch = {
  id: number
  serial: number
  started: number
  session: string
  number: number
  first: number
  last: number
  model: string
  state: string
  eligible: boolean
}
export type Point = {
  cost?: Record<string, string>
  unknown?: number
  read?: number
  covered?: number
  samples?: number
}
export type ReportDimensions = {
  providers: Record<string,string>
  groups: Record<string,string>
  models: string[]
  components: Record<string,string[]>
  hasComponents: boolean
  partial: boolean
  devices: number
}
export type Report = {
  dimensions?: ReportDimensions | null
  modelCount: number
  missingByDay: Record<string, string[]>
  ranking: Record<string, { model: string; amount: string }[]>
  adjustments: Record<string, string>
  page: number
  more: boolean
  pending: boolean
  incomplete: boolean
  revision: number
  through: number
  providers: Record<string, Totals>
  actual: Record<string, Charge>
  trends: Record<string, Record<string, Point>>
  total: Totals
  models: Record<string, Totals>
  hours: Record<string, Totals>
  periods: Record<string, Totals>
  groups: Record<string, Totals>
  from: string
  to: string
}
export type Minute = {
  flags: number
  rate: string | null
  tps: string | null
  basis: string | null
  cost: Record<string, string> | null
}
export type Monitor = { selected: string | null; sessions: SessionInfo[]; minutes: (Minute | null)[]; end: number }
export type Charge = { amount: string | null; source: string; through: number | null }
export type WalletMode = 'local' | 'remote'
export type PeriodOption = {id:string; mode:WalletMode; start:number; end:number|null; closingBalance:string|null}
export type WalletSnapshot = {
  linked:boolean
  calibrationDay:string|null
  recalculated:string
  partialDays:number
  conflicts:number
  creditConflict:boolean
  spendConflict:boolean
  syncPending:boolean
  providerId:string
  periodId:string
  mode:WalletMode
  status:'local'|'stale'|'connected'|'offline'|'expired'|'replica'
  revision:number
  observedAt:number|null
  cutoff:number
  creditPending:boolean
  spendPending:boolean
  modern:boolean
  paymentRate:string
  paymentCurrency:string
  paidUnit:string|null
  periods:PeriodOption[]
  estimate:string|null
  actual:string|null
  difference:string|null
  basis:string
  paidByUnit:Record<string,string>
  receipts:{state:string;issue:string|null;through:number;count:number}|null
}
export type Wallet = {
  history: {credit:string;spend:string}
  localTotals: {credit:string;spend:string}
  split:boolean
  checks: {axis:'credit'|'spend';entry:{id:string;at:number;from:number|null;gross:string;kind:string;revision:number;reference?:string}}[]
  local: { credit: string; spend: string }
  snapshot:WalletSnapshot
  postedSpend: string
  postedTotal: string
  pendingSpend: string
  pendingReceipt: string
  pendingRemote: string | null
  available: {
    amount: string
    source: string
    pending: number
    smallCount: number
    smallTotal: string
    webSite: string | null
    previousSite?: { kind: string; address: string } | null
    remote: {
      needsLogin: boolean
      detailState: string | null
      keyGroup: string | null
      period: { from: number; debit: string | null } | null
      user: string | null
      kind: string
      address: string
      state: string
      stale: boolean
      last: { balance: string; at: number } | null
    } | null
  }
  credit: string
  totalCredit: string
  provider: { id: string; name: string; currency: string; state: string }
  wallet: {
    netSpent: string
    balance: string
    pastCredit: string
    pastSpent: string
    credit: string
    spent: string
    totalCredit: string
    totalSpent: string
    missing: number
    gift: string
  }
}
export type Summary = {
  daySource: string
  monthSource: string
  currency: string
  balance: string | null
  day: string | null
  month: string | null
  paid: string | null
  dayMissing: number
  monthMissing: number
}
export type Rates = { input: string | null; read: string | null; write: string | null; output: string | null }
export type Quote = {
  currency: string
  unit: number
  prices: Rates
  final: boolean
  threshold?: number | null
  above?: Rates | null
  additional?: {threshold:number;prices:Rates}[] | null
  peak?: Rates | null
  peakFactor?: string | null
  startMinute?: number | null
  endMinute?: number | null
  weekdays?: number[] | null
  hours?: number[] | null
}
export type PriceGroup = {
  review?: boolean
  id: string
  name: string
  provider: string
  state: string
  mask: string | null
}
export type Version = {
  groupId: string
  id: string
  provider: string
  group: string
  factor: string
  modelCount: number
}
export type Model = { name: string; category: string; quote: Quote | null; missing: number }
export type Scan = { round: number; deadline: number; busy: boolean; status: string }
export type Settings = {
  dark: boolean
  offset: number
  tray: boolean
  startup: boolean
  countdown: boolean
  interval: number
}
export type State = {
  cloudConnected: boolean
  balanceRevision?: number
  canUninstall: boolean
  customHome: boolean
  catalogRevision: number
  hasPending: boolean
  sources: Source[]
  settings: Settings
  scan: Scan
  now: number
  home: string
  settlementRevision: number
}
export type Catalog = {
  candidates: string[]
  routes: Record<string, string[]>
  groups: PriceGroup[]
  links: {
    provider: string
    groupId: string
    revision: string | null
    verifiedAt: number
    group: string
    remote: string
    enabled: boolean
    status: string
    checked: number
    tokenId: number | null
    tokenMask: string | null
  }[]
  categories: string[]
  models: Model[]
  versions: Version[]
}

export type BalanceCard = Pick<Wallet, 'provider'> & { available: Pick<Wallet['available'], 'amount' | 'source'> }
export type NavigationAccount = Pick<Wallet, 'provider'> & {
  available?: Partial<BalanceCard['available']> & { remote: { kind: string } | null }
}
export type SupplierSummary = Pick<Wallet, 'provider'> & {
  groupCount: number
  wallet: Pick<Wallet['wallet'], 'missing'>
  available: Pick<Wallet['available'], 'amount' | 'source' | 'pending' | 'webSite'> & {
    remote: { state: string } | null
  }
}

export type SupplierAccount = Pick<Wallet, 'provider' | 'available'> &
  Pick<SupplierSummary, 'groupCount' | 'wallet'> & {mode:WalletMode}
export type WalletSummary = Pick<Wallet, 'provider'> & {
  wallet: Pick<Wallet['wallet'], 'missing'>
  available: Pick<Wallet['available'], 'amount' | 'source' | 'pending'>
  today: Charge
  thisMonth: Charge
}
export type OverviewRow = WalletSummary | SupplierSummary
export type AccountRow = Wallet | SupplierAccount | OverviewRow
