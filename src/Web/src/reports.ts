import {computed,onUnmounted,ref,watch} from 'vue'
import {date,hidden,state,type Report} from './store'
export {useRead} from './useRead'
export {sumMoney,compareMoney} from './format'

export const defaults=()=>({device:null as string|null,lineage:null as string|null,space:null as string|null,source:null as string|null,provider:null as string|null,groupId:null as string|null,model:null as string|null,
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
