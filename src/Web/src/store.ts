import {ref, reactive, computed, watch, nextTick, toRaw} from 'vue'
export type Source={manualGroups:string[]|null;balanceProvider:string|null;autoGroup:boolean;groupNotice:string|null;name:string;root:string;visible:boolean;paused:boolean;reviewed:boolean;since:number;status:string;version:string|null;revision:number}
export type Totals={covered:number;classified:number;breaks:number;largeMisses:number;basis:string|null;input:number;output:number;read:number;fresh:number|null;rate:string|null;tps:string|null;count:number;unknown:number;total:number;samples:number;compact:number;cacheSamples:number;priced?:Totals;components:string[];cost:Record<string,string>}
export type SessionInfo={cost:Record<string,string>;unknown:number;tokens:number;assignedGroup:string|null;averageTps:string|null;averageBasis:string|null;groupId:string|null;session:string;serial:number;started:number;model:string;state:string;rate:string|null;tps:string|null;basis:string|null}
export type Branch={id:number;serial:number;started:number;session:string;number:number;first:number;last:number;model:string;state:string;eligible:boolean}
export type Point={cost?:Record<string,string>;unknown?:number;read?:number;covered?:number;samples?:number}
export type Report={modelCount:number;missingByDay:Record<string,string[]>;ranking:Record<string,{model:string;amount:string}[]>;adjustments:Record<string,string>;page:number;more:boolean;pending:boolean;incomplete:boolean;revision:number;through:number;providers:Record<string,Totals>;actual:Record<string,Charge>;trends:Record<string,Record<string,Point>>;total:Totals;models:Record<string,Totals>;hours:Record<string,Totals>;periods:Record<string,Totals>;groups:Record<string,Totals>;from:string;to:string}
export type Minute={flags:number;rate:string|null;tps:string|null;basis:string|null;cost:Record<string,string>|null}
export type Monitor={selected:string|null;sessions:SessionInfo[];minutes:(Minute|null)[];end:number}
export function speed(t:{tps:string|null;basis:string|null}){return t.tps==null?'—':(t.basis==='生成计时'?'':'≈ ')+num(t.tps,1)}
export type Charge={amount:string|null;source:string;through:number|null}
export type Wallet={groupCount?:number;postedSpend:string;postedTotal:string;pendingSpend:string;pendingReceipt:string;pendingRemote:string|null;today:Charge;thisMonth:Charge;available:{amount:string;source:string;pending:number;smallCount:number;smallTotal:string;webSite:string|null;remote:{detailState:string|null;keyGroup:string|null;period:{from:number;debit:string|null}|null;user:string|null;kind:string;address:string;state:string;stale:boolean;last:{balance:string;at:number}|null}|null};credit:string;totalCredit:string;provider:{id:string;name:string;currency:string;state:string};wallet:{netSpent:string;balance:string;pastCredit:string;pastSpent:string;credit:string;spent:string;totalCredit:string;totalSpent:string;missing:number;gift:string};day:Totals;month:Totals;paid:Record<string,string>}
type Summary={daySource:string;monthSource:string;currency:string;balance:string|null;day:string|null;month:string|null;paid:string|null;dayMissing:number;monthMissing:number}
export const overview=ref<Summary[]>([])
export type Rates={input:string|null;read:string|null;write:string|null;output:string|null}
export type Quote={currency:string;unit:number;prices:Rates;final:boolean;threshold?:number|null;above?:Rates|null;peak?:Rates|null;startMinute?:number|null;endMinute?:number|null;weekdays?:number[]|null;hours?:number[]|null}
export type PriceGroup={review?:boolean;id:string;name:string;provider:string;state:string;mask:string|null}
export type Version={groupId:string;id:string;provider:string;group:string;factor:string;modelCount:number}
export type Model={name:string;category:string;quote:Quote|null;missing:number}
export type Scan={round:number;deadline:number;busy:boolean;status:string}
export type Settings={dark:boolean;offset:number;tray:boolean;startup:boolean;countdown:boolean;interval:number}
type State={balanceRevision?:number;canUninstall:boolean;customHome:boolean;catalogRevision:number;hasPending:boolean;sources:Source[];settings:Settings;scan:Scan;now:number;home:string;settlementRevision:number}
type Catalog={candidates:string[];routes:Record<string,string[]>;groups:PriceGroup[];links:{provider:string;groupId:string;revision:string|null;verifiedAt:number;group:string;remote:string;enabled:boolean;status:string;checked:number;tokenId:number|null;tokenMask:string|null}[];categories:string[];models:Model[];versions:Version[]}
export const error=ref(''), notice=ref(''), hidden=ref(false), now=ref(Date.now()), ready=ref(false), changing=ref(false)
export const page=ref('用量账本'),source=ref(''), tab=ref('供应商'), walletId=ref(''),priceTab=ref('模型池'),statTab=ref('用量与成本')
export const state=reactive<State>({canUninstall:false,customHome:false,catalogRevision:0,hasPending:false,sources:[],settings:{dark:false,offset:480,tray:true,startup:false,countdown:true,interval:2},scan:{round:0,deadline:0,busy:false,status:''},now:0,home:'',settlementRevision:0})
export const catalog=reactive<Catalog>({candidates:[],routes:{},groups:[],links:[],categories:[],models:[],versions:[]}), wallets=ref<Wallet[]>([]), revision=ref(0)
export const publication=ref<{revision:number;days:string[];official:boolean;pending:boolean}>()
export const current=computed(()=>state.sources.find(x=>x.name===source.value)), visible=computed(()=>state.sources.filter(x=>x.visible))
export const names=['用量账本','价格与模型','供应商与钱包','数据统计与分析','设置']
const web=(window as any).chrome?.webview
try{
 const nav=JSON.parse(localStorage.getItem('navigation')||'{}')
 if(names.includes(nav.page))page.value=nav.page
 if(typeof nav.source==='string')source.value=nav.source
 if(['供应商','钱包'].includes(nav.tab))tab.value=nav.tab
 if(['模型池','未定价模型','历史价格重算'].includes(nav.priceTab))priceTab.value=nav.priceTab
 if(['用量与成本','数据分析'].includes(nav.statTab))statTab.value=nav.statTab
}catch{}
watch([page,source,tab,priceTab,statTab],()=>{
 try{localStorage.setItem('navigation',JSON.stringify({page:page.value,source:source.value,tab:tab.value,priceTab:priceTab.value,statTab:statTab.value}))}catch{}
})
let loading=false, reading=false, localPending=false, balancePending=false
let batchTimer:number|undefined
let seq=0, update=0, timer:number|undefined, toastTimer:number|undefined
const pending=new Map<number,{scoped:boolean;resolve:(v:any)=>void;reject:(e:Error)=>void}>()
const activity=ref(0)
export function firstPaint(mounted:()=>boolean){
 // Wait for async page components, their initial reads and two painted frames.
 const stop=watch([ready,hidden,activity,mounted],(_,__,cleanup)=>{
  if(hidden.value){stop();return}
  if(!ready.value||!mounted()||pending.size)return
  let frame=0
  const idle=window.setTimeout(()=>{
   frame=requestAnimationFrame(()=>{frame=requestAnimationFrame(()=>{
    if(!hidden.value&&!pending.size&&ready.value&&mounted()){
     stop()
     void call('painted')
    }
   })})
  },500)
  cleanup(()=>{clearTimeout(idle);cancelAnimationFrame(frame)})
 },{flush:'post'})
}
export function call<T=unknown>(method:string,args:object={},scope=''):Promise<T>{
  if(JSON.stringify(args).length>125000)return Promise.reject(new Error('内容过长，请拆分成较小的批次'))
  if(!web) return Promise.reject(new Error('请从 Harness Token Deck 桌面程序打开'))
  const id=++seq;activity.value++
  return new Promise((resolve,reject)=>{pending.set(id,{resolve,reject,scoped:!!scope});web.postMessage(JSON.parse(JSON.stringify({id,method,scope,args:toRaw(args)})))})
}
function accept(s:Scan){const old=state.scan;if(s.round>old.round||s.round===old.round&&(old.busy||!s.busy))state.scan=s}
export async function scan(){if(state.scan.busy)return;accept(await call<Scan>('scan'))}
function tick(){
 clearTimeout(timer);now.value=Date.now()
 if(!hidden.value&&page.value===names[0]){
  const period=state.settings.countdown?1000:60000
  timer=window.setTimeout(tick,period-now.value%period+2)
 }
}
web?.addEventListener('message',({data:d}:any)=>{
  if(d.id!=null){const job=pending.get(d.id);pending.delete(d.id);activity.value++;if(d.cancelled){job?.reject(new DOMException("查询已取消","AbortError"));return}if(d.error){if(!job?.scoped)error.value=d.error;job?.reject(new Error(d.error))}else job?.resolve(d.value);return}
  if(d.login&&loginState.provider===d.login.provider&&loginState.request===d.login.request&&loginState.busy){
   loginState.text=d.login.text;loginState.cancellable=d.login.cancellable
  }
  if(d.cleanup)error.value=d.cleanup
  if(d.hidden!=null){hidden.value=d.hidden;if(d.hidden){++update;clearTimeout(toastTimer);notice.value=''}tick()}
  if(d.scan){accept(d.scan);if(d.scan.busy)tick()}
  if(hidden.value)return
  if(d.publication){publication.value=d.publication;state.hasPending=d.publication.pending;return}
  if(d.hidden===false||d.refresh){void refresh();return}
  if(d.factor?.group){void updateFactor(d.factor.provider,d.factor.group);return}
  if(d.balances){balancePending=true;state.balanceRevision=(state.balanceRevision||0)+1}
  if(d.committed||d.scan&&!d.scan.busy)localPending=true
  scheduleReads()
})
watch([page,()=>state.settings.countdown],tick)
watch(()=>state.settings.dark,v=>document.documentElement.classList.toggle('dark',v),{immediate:true})
export function toast(text:string){if(hidden.value)return;notice.value=text;clearTimeout(toastTimer);toastTimer=window.setTimeout(()=>notice.value='',3500)}
export const loginState=reactive({provider:'',kind:'',request:0,busy:false,cancellable:false,text:'',status:''})
export async function updateAuthorization(provider:string){
 const id=update
 if(hidden.value||page.value!==names[2]||tab.value!=='供应商'||walletId.value!==provider)return
 const data=await call<{available:Wallet['available'];links:Catalog['links']}>('supplierAuthorization',{provider})
 if(id!==update||hidden.value||walletId.value!==provider)return
 const account=vendor(provider)
 if(account)account.available=data.available
 catalog.links=[...catalog.links.filter(l=>l.provider!==provider),...data.links]
}
async function updateFactor(provider:string,group:string){
 const id=update
 if(page.value===names[2]&&(tab.value==='钱包'||walletId.value!==provider)||!ready.value)return
 try{
  const data=await call<Catalog>('catalog',{provider,group},group)
  if(id!==update||hidden.value)return
  if(data.versions[0]){
   const i=catalog.versions.findIndex(v=>v.groupId===group)
   if(i>=0){
    const previous=catalog.versions[i]
    catalog.versions[i]=data.versions[0]
    for(const s of state.sources)if(s.version===previous.id)s.version=data.versions[0].id
   }
  }
  catalog.links=[...catalog.links.filter(l=>l.groupId!==group),...data.links]
  catalog.candidates=[...catalog.candidates.filter(g=>g!==group),...data.candidates]
 }catch(e){if(id===update&&e instanceof Error&&e.name!=='AbortError')error.value=e.message}
}
export const financeReady=ref(false)
async function readWallets(id:number){
 const w=await call<{accounts:Wallet[];overview:Summary[]}>(tab.value==='钱包'?'wallets':'supplierAccounts',{provider:walletId.value||null})
 if(id!==update||hidden.value)return
 wallets.value=w.accounts;overview.value=w.overview
}
// Merge the first commit and completion of a quick scan. A slow scan can still
// publish the first batch. Never cancel page initialization for a background read.
function scheduleReads(){
 if(loading||reading||hidden.value||!ready.value||batchTimer!=null||!(localPending||balancePending))return
 batchTimer=window.setTimeout(readChanges,40)
}
async function readChanges(){
 batchTimer=undefined
 if(loading||hidden.value||!ready.value)return
 const id=update,local=localPending,balance=balancePending
 localPending=balancePending=false
 reading=true
 try{
  let modelsChanged=false,usage=false,settled=false,day=false,minute=false
  if(local){
   const data=await call<State>('state')
   if(id!==update||hidden.value)return
   accept(data.scan)
   day=date(state.now,true).slice(0,10)!==date(data.now,true).slice(0,10)
   minute=Math.floor(data.now/60000)!==Math.floor(state.now/60000)
   settled=data.settlementRevision!==state.settlementRevision
   modelsChanged=state.catalogRevision!==data.catalogRevision
   state.catalogRevision=data.catalogRevision;state.hasPending=data.hasPending
   state.now=data.now;state.settlementRevision=data.settlementRevision
   for(const next of data.sources){
    const s=state.sources.find(x=>x.name===next.name)
    if(!s)continue
    if(s.revision!==next.revision)usage=true
    Object.assign(s,next)
   }
  }
  if(page.value===names[0]&&(balance||usage)&&wallets.value.length){
   const cards=await call<{id:string;amount:string;source:string}[]>('balanceCards')
   if(id!==update||hidden.value)return
   for(const card of cards){
    const account=vendor(card.id)
    if(account){account.available.amount=card.amount;account.available.source=card.source}
   }
  }
  // A current-day actual charge expires when its last covered minute ends.
  const expiring=minute&&wallets.value.some(w=>w.today?.source==='实扣'||w.thisMonth?.source==='实扣')
  if(page.value===names[2]&&(usage||settled||day||balance||expiring)){
   await readWallets(id)
   if(id!==update||hidden.value)return
   revision.value++
  }
  if((usage||modelsChanged)&&page.value===names[1]||modelsChanged&&page.value===names[3]){
   const c=await call<Pick<Catalog,'models'|'routes'>>('modelChanges',{page:page.value===names[3]?'analysis':''})
   if(id!==update||hidden.value)return
   catalog.models=c.models;catalog.routes=c.routes
  }
 }catch(e){if(id===update&&!(e instanceof Error&&e.name==='AbortError'))error.value=String(e)}
 finally{reading=false;scheduleReads()}
}
export async function refresh(){
  if(hidden.value)return
  const id=++update
  loading=true
  localPending=balancePending=false
  try{
    const data=await call<State>('state')
    if(id!==update||hidden.value)return
    const {scan:s,settings,...other}=data;accept(s);Object.assign(state.settings,settings);Object.assign(state,other)
    if(!visible.value.some(x=>x.name===source.value))source.value=(visible.value.find(x=>x.root)||visible.value[0])?.name||''
    if(!source.value&&page.value===names[0])page.value=names[4]
    if(page.value!==names[2]){
      const scope=page.value===names[1]?'pricing':page.value===names[3]?'analysis':page.value===names[4]?'settings':''
      const nav=await call<{candidates:string[];accounts:Wallet[];versions:Version[];groups:PriceGroup[];models:Model[];categories:string[]}>('navigation',{page:scope})
      if(id!==update||hidden.value)return
      wallets.value=nav.accounts;overview.value=[]
      Object.assign(catalog,{candidates:nav.candidates,routes:{},categories:nav.categories,links:[],models:nav.models,groups:nav.groups,versions:nav.versions})
    }else{
      if(tab.value==='供应商'&&walletId.value){
       const c=await call<Catalog>('catalog',{provider:walletId.value})
       if(id!==update||hidden.value)return
       Object.assign(catalog,c,{models:[],categories:[]})
      }else Object.assign(catalog,{models:[],categories:[],groups:[],links:[],versions:[],routes:{},candidates:[]})
      await readWallets(id)
      if(id!==update||hidden.value)return
    }
    financeReady.value=page.value===names[2];revision.value++;ready.value=true;tick()
  }catch(e){if(id===update&&!(e instanceof Error&&e.name==='AbortError'))error.value=String(e)}
  finally{if(id===update){loading=false;scheduleReads()}}
}
export async function save(method:string,args:object,message='已保存'){
  if(changing.value)return false
  changing.value=true;error.value=''
  try{await call(method,args);await refresh();toast(message);return true}catch{return false}finally{changing.value=false}
}
export function vendor(id?:string|null){return wallets.value.find(x=>x.provider.id===id)}
export function version(id?:string|null){return catalog.versions.find(x=>x.id===id)}
export const activeVersions=computed(()=>catalog.versions.filter(v=>vendor(v.provider)?.provider.state==='active'&&catalog.groups.some(g=>g.id===v.groupId&&g.state==='active')))
export function groupPrice(id:string){return catalog.versions.find(v=>v.groupId===id)}
export function label(v?:Version){
 if(!v)return '未选价格组'
 const p=vendor(v.provider)?.provider,g=catalog.groups.find(g=>g.id===v.groupId)
 const status=p?.state==='deleted'||g?.state==='deleted'?'（已删除）':p?.state==='archived'||g?.state==='archived'?'（已归档）':''
 return (p?.name||'未知供应商')+' · '+(g?.name||v.group)+status
}
export const columns=['input','output','read','write'] as const
export const labels=['新增输入','输出','缓存命中','创建缓存']
export const blank=():Rates=>({input:null,output:null,read:null,write:'0'})
export function priceUnit(unit:number){return unit===1000000?'百万 Token':unit===1000?'千 Token':'Token'}
export function wallet(id:string){walletId.value=id;tab.value='钱包';page.value=names[2]}
export function num(n?:number|string|null,max=3){return n==null?'—':Number(n).toLocaleString('zh-CN',{maximumFractionDigits:max})}
export function short(n?:number|null){return n==null?'—':Math.abs(n)>=1e9?num(n/1e9,2)+'B':Math.abs(n)>=1e6?num(n/1e6,2)+'M':Math.abs(n)>=1e5?num(n/1e3,1)+'K':num(n,6)}
export function pct(n?:number|string|null){return n==null?'—':num(n,1)+'%'}
export function money(n:number|string|null|undefined,c='USD',places=4){
 if(n==null || typeof n==='number'&&!Number.isFinite(n))return '—'
 const raw=typeof n==='number'?n.toLocaleString('en-US',{useGrouping:false,maximumFractionDigits:20}):n
 const [whole,frac='']=raw.replace(/^-/,'').split('.')
 const digits=places===2?frac.slice(0,2).padEnd(2,'0'):frac.slice(0,places).replace(/0+$/,'')
 const sign=raw.startsWith('-')&&(+whole||+digits)?'-':''
 return sign+(c==='USD'?'$':c==='CNY'?'¥':'')+whole.replace(/\B(?=(\d{3})+(?!\d))/g,',')+(digits?'.'+digits:'')
}
export async function locate(name:string){
 const root=await call<string|null>('locate',{name})
 if(!root)error.value=name==='Codex'?'未找到 Codex。请先启动 Codex，或在设置中选择 .codex 目录，也可填写本机 CODEX_HOME 下的 sessions 路径。':'未找到 '+name+' 的用量来源，请确认已运行过该工具，或在设置中手动选择路径。'
 return root
}
export function amounts(map:Record<string,string>){return Object.entries(map).map(([c,v])=>money(v,c)).join(' / ')||'—'}
export function date(ms:number,full=false){return new Date(ms+state.settings.offset*60000).toISOString().slice(full?0:5,16).replace('T',' ')}
export function uid(){return crypto.randomUUID()}
const scroll=new Map<string,number>()
watch(page,async (p,old)=>{ready.value=false;update++;void call("cancelReads");const main=document.querySelector('main');if(main)scroll.set(old,main.scrollTop);error.value='';await nextTick();if(main)main.scrollTop=scroll.get(p)||0;await refresh()})

watch([tab,walletId],()=>{
 if(page.value!==names[2])return
 financeReady.value=false
 void refresh()
})
