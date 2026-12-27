<script setup lang="ts">
import {ask} from './confirm'
import {useRead} from './useRead'
import {computed,ref,watch} from 'vue'
import {hidden,revision,call,save,money,date,type Wallet} from './store'
import Sheet from './Sheet.vue'
type Line={id:string;from:number;until:number;remote:string;exact:boolean;estimate:string;effective:string;difference:string;balance:string;count:number;missing:number;revision:string|null;expired:boolean;unsettled:boolean}
const props=defineProps<{account:Wallet}>()
const {id:provider,currency}=props.account.provider
const query=useRead<Line[]>('comparisons')
const rows=computed(()=>query.data.value??[])
const page=ref(0),selected=ref<Line>(),target=ref(''),reviewed=ref(false)
function reload(){if(!hidden.value)return query.read({provider,page:page.value})}
watch([revision,page,hidden],reload,{immediate:true})
function edit(r:Line){
 selected.value=r;target.value=r.exact?r.remote:'';reviewed.value=false
}
async function preview(undo=false){
 const expected=selected.value
 if(!expected)return
 const args={provider,expected,target:undo?null:target.value}
 const p=await call<Line>('calibrate',{...args,confirm:false})
 if(selected.value!==expected||!await ask((undo?'撤销校准':'应用校准')+'？时段本地消费 '+money(expected.effective,currency)+' → '+money(p.effective,currency)+'，本地余额 '+money(expected.balance,currency)+' → '+money(p.balance,currency)+' '+currency+'。仅调整钱包和日账。'))return
 if(await save('calibrate',{...args,confirm:true})){selected.value=undefined;await reload()}
}
</script>
<template>
<section class="panel stack">
 <div class="spread"><h2>本地消费校准</h2><button @click="reload">更新对照</button></div>
 <small>仅显示含今天在内近 7 天的完整结算时段。仅在确认后调整本地账目。</small>
 <div class="ledger-scroll" tabindex="0">
  <div v-if="!rows.length" class="empty">暂无已结算的远程消费。需先取得消费前余额，等待关联分支结束并确认余额稳定。</div>
  <div class="movement spread wrap" v-for="r in rows" :key="r.id">
   <div><b>{{date(r.from,true)}} 至 {{date(r.until,true)}}</b><small>{{r.expired?'逐笔证据已过期':r.count+' 笔 · 缺价 '+r.missing+' 笔'}} {{r.unsettled?'· 待结算':''}} {{r.revision?'· 已校准':''}}</small></div>
   <span>本地 {{money(r.count?r.effective:null,currency)}}<small>原估算 {{money(r.count?r.estimate:null,currency)}}</small></span>
   <span>{{r.exact?'远程消费':'净减少'}} {{money(r.remote,currency)}}<small>差额 {{money(r.count?r.difference:null,currency)}}</small></span>
   <button v-if="account.provider.state==='active'" :disabled="r.expired||!r.revision&&(!r.count||!!r.missing||r.unsettled)" @click="edit(r)">处理差额</button>
  </div>
 </div>
 <div class="row" v-if="page||rows.length===25"><button :disabled="!page" @click="page--">上一页</button><button :disabled="rows.length<25" @click="page++">下一页</button></div>
</section>
<Sheet v-if="selected" title="校准本地消费" @close="selected=undefined">
 <form class="stack" @submit.prevent="preview()">
  <b>{{date(selected.from,true)}} 至 {{date(selected.until,true)}} · {{currency}}</b>
  <span>远程{{selected.exact?'消费':'余额净减少'}} {{selected.remote}} · 本地 {{selected.effective}}</span>
  <small>请先排除其他设备消费。余额净减少仅作参考。差额按原估算比例计入对应日期，保留模型和分支估算。</small>
  <label>本地消费目标<input v-model="target" inputmode="decimal" required/></label>
  <label class="check"><input type="checkbox" required v-model="reviewed"/>已核实本时段的消费归属</label>
  <div class="row"><button class="primary" :disabled="!selected.count||!!selected.missing||selected.unsettled||!reviewed">预览校准</button><button type="button" v-if="selected.revision" @click="preview(true)">撤销校准</button></div>
 </form>
</Sheet>
</template>
