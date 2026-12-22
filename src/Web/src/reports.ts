import {computed,onUnmounted,ref,shallowRef,watch} from 'vue'
import {call,date,error,hidden,state,type Report} from './store'

export const defaults=()=>({source:null as string|null,provider:null as string|null,groupId:null as string|null,model:null as string|null,
 mode:'7',month:'',includeToday:false,categories:[] as string[]})
export type Filter=ReturnType<typeof defaults>
export type Range=Pick<Report,'revision'|'from'|'to'|'through'|'pending'|'incomplete'>
export type Drill={model?:string;groupId?:string;provider?:string}
export function normalized(f:Filter,standard=false){
 return {...f,source:standard?null:f.source,mode:standard?'7':f.mode,includeToday:!standard&&f.includeToday,
  month:!standard&&['month','year'].includes(f.mode)&&f.month||null,categories:[...f.categories].sort()}
}
export function useDay(){
 const clock=ref(Date.now())
 let timer:number
 watch([hidden,()=>state.settings.offset],()=>{
  clearTimeout(timer)
  function tick(){
   clock.value=Date.now()
   timer=window.setTimeout(tick,86400000-(clock.value+state.settings.offset*60000)%86400000+20)
  }
  if(!hidden.value)tick()
 },{immediate:true})
 onUnmounted(()=>clearTimeout(timer))
 return computed(()=>date(clock.value,true).slice(0,10))
}
export function endpoints(f:Filter,today:string){
 const start=Date.parse(today),iso=(n:number)=>new Date(n).toISOString().slice(0,10)
 let end=start+(f.includeToday?86400000:0)
 let first=end-(f.mode==='30'?30:7)*86400000
 if(f.mode==='month'||f.mode==='year'){
  const month=f.month||today.slice(0,7)
  first=Date.parse((f.mode==='year'?month.slice(0,4)+'-01':month)+'-01')
  const d=new Date(first)
  end=Math.min(end,d.setUTCMonth(d.getUTCMonth()+(f.mode==='year'?12:1)))
 }
 return [iso(first),iso(end-86400000)]
}
export class Budget<T>{
 private readonly recent=new Map<string,{data:T;size:number}>()
 constructor(private readonly count:number){}
 clear(){this.recent.clear()}
 get(key:string){
  const item=this.recent.get(key)
  if(item){this.recent.delete(key);this.recent.set(key,item)}
  return item?.data
 }
 set(key:string,data:T){
  const size=JSON.stringify(data).length*2
  this.recent.delete(key)
  if(size>524288)return
  const total=()=>[...this.recent.values()].reduce((n,x)=>n+x.size,size)
  while(this.recent.size&&(this.recent.size>=this.count||total()>524288))this.recent.delete(this.recent.keys().next().value!)
  this.recent.set(key,{size,data})
 }
}
let nextScope=0
// Each mounted consumer owns a cancellation lane. Only its latest request may publish a result or error.
export function useRead<T>(method:string){
 const scope=method+'-'+(++nextScope),data=shallowRef<T>(),loading=ref(false)
 let serial=0
 function cancel(release=true){
  serial++
  if(loading.value)void call('cancelRead',{method,scope})
  loading.value=false
  if(release)data.value=undefined
 }
 watch(hidden,v=>{if(v)cancel()},{flush:'sync'})
 onUnmounted(()=>cancel())
 async function read(args:object,accept:(r:T)=>boolean=()=>true){
  const n=++serial
  loading.value=true
  try{
   const result=await call<T>(method,args,scope)
   if(n===serial&&!hidden.value&&accept(result))data.value=result
  }catch(e){if(n===serial&&!hidden.value&&e instanceof Error&&e.name!=='AbortError')error.value=e.message}
  finally{if(n===serial)loading.value=false}
 }
 return {data,loading,cancel,read}
}

// The desktop sends decimal amounts as strings. Keep that precision until the chart scales to pixels.
export function sumMoney(values:string[],divisor=1){
 const scale=28
 let sum=0n
 for(const v of values){
  const [integer,fraction='']=v.split('.')
  sum+=BigInt(integer+fraction.padEnd(scale,'0'))
 }
 const result=sum/BigInt(divisor)
 const digits=(result<0n?-result:result).toString().padStart(scale+1,'0')
 return (result<0n?'-':'')+digits.slice(0,-scale)+'.'+digits.slice(-scale)
}
export function compareMoney(a:string,b:string){
 const [x,ax='']=a.split('.'),[y,by='']=b.split('.'),n=Math.max(ax.length,by.length)
 const left=BigInt(x+ax.padEnd(n,'0')),right=BigInt(y+by.padEnd(n,'0'))
 return left===right?0:left>right?1:-1
}
