<script setup lang="ts">
import {ref,onBeforeUnmount,computed,defineAsyncComponent} from 'vue'
import {call,date,money,amounts,error} from '../store'
import Sheet from '../Sheet.vue'
import {useConfirmation} from './commands'
import type {ReviewItem as Item,ReceiptDecision} from './receipts'
const ReceiptEditor=defineAsyncComponent(()=>import('./ReviewReceipt.vue'))
type Review={id:string;revision:number;complete:boolean;history:boolean;issue?:string;count:number;pending:number;
  excluded:number;credit:string;gift:string;paid:Record<string,string>;page:number;rows:Item[];first:number|null;last:number|null;
  pages:number;from:number|null;through:number|null;paidUnit:string|null}
const props=defineProps<{kind?:string;provider:string;candidateId?:string;site:string;unit:string;lastUnit?:string|null;historyOnly?:boolean}>()
const emit=defineEmits<{close:[];committed:[];adopt:[id:string,amount:string]}>()
const history=ref(!!props.candidateId||!!props.historyOnly)
const address=ref(''),busy=ref(false),result=ref<Review>()
const first=ref(''),whole=ref(false)
const byMonth=computed(()=>props.kind==='New API' && !!first.value)
const {preview,saving,review,commit,back}=useConfirmation(()=>{emit('committed');emit('close')})
const pending=computed(()=>busy.value||saving.value)
const moyuu=['moyuu.cc','long.moyuu.cc'].includes(new URL(props.site).hostname)
const recommended=['moyuu.cc','long.moyuu.cc','sub.vankit.top'].includes(new URL(props.site).hostname)?'CNY':''
const paidUnit=ref(props.lastUnit||recommended)
const row=ref<Item>()
let adopted=false,live=true
function discard(){
 if(result.value&&!adopted)void call('receiptDiscard',{id:result.value.id})
 result.value=undefined
}
onBeforeUnmount(()=>{live=false;discard()})
async function load(){
 if(pending.value)return
 busy.value=true;error.value=''
 try{
   const data=await call<Review|null>('receiptStart',{provider:props.provider,candidateId:props.candidateId,
      address:address.value||null,paidUnit:paidUnit.value,history:history.value,
      first:byMonth.value?first.value:null,whole:byMonth.value&&whole.value})
   if(!data)return
   if(live){result.value=data;paidUnit.value=data.paidUnit??''}
   else void call('receiptDiscard',{id:data.id})
 }finally{busy.value=false}
}
async function turn(page:number){
 if(!result.value||pending.value)return
 busy.value=true
 try{result.value=await call<Review>('receiptRows',{id:result.value.id,page})}finally{busy.value=false}
}
async function update(decision?:ReceiptDecision,unit?:string){
 const data=result.value
 if(!data||pending.value)return
 busy.value=true
 error.value=''
 try{
   const scope={id:data.id,page:data.page,revision:data.revision}
   result.value=decision?await call<Review>('receiptDecide',{...scope,decisions:[decision]}):
     await call<Review>('receiptCurrency',{...scope,unit})
   paidUnit.value=result.value.paidUnit??''
   row.value=undefined
 }finally{busy.value=false}
}
function currency(event:Event){
 const menu=event.target as HTMLSelectElement
 const value=menu.value
 menu.value=paidUnit.value
 void update(undefined,value)
}
async function accept(){
 const data=result.value!
 if(props.candidateId){adopted=true;emit('adopt',data.id,data.credit);return}
 await review('receiptPreview',{id:data.id,revision:data.revision})
}
</script>
<template>
<Teleport to="body"><Sheet title="收集充值记录" :locked="pending" @close="emit('close')">
 <form v-if="!result" class="stack" @submit.stop.prevent="load">
  <p>在独立窗口登录并进入记录页，点「从当前页收集」。只读取记录列表，关闭窗口可取消。授权与明细保留在本机。</p>
  <label>记录页网址（选填）<input v-model.trim="address" type="url" :placeholder="site+' · 打开站点选页'"/></label>
  <div class="fields">
   <label>核对范围<select v-model="history" :disabled="!!candidateId||historyOnly">
    <option :value="true">开账前全部历史</option><option :value="false">开账后 · 当前筛选范围</option>
   </select></label>
   <label>默认实付币种<select v-model="paidUnit" aria-label="默认实付币种">
    <option value="">读取后确认</option><option>CNY</option><option>USD</option>
   </select></label>
  </div>
  <template v-if="kind==='New API'">
   <div v-if="moyuu" class="row wrap">
    <button type="button" @click="address=site+'/wallet';first=''">查看近期订单</button>
    <button type="button" @click="address=site+'/usage-logs/common'">核对通用日志</button>
    <small>钱包的订单历史仅供对照。早期或缺失的记录请从通用日志核对。</small>
   </div>
   <label>按月分段的起始日（选填）<input type="date" v-model="first" @change="whole=false"/></label>
   <small>留空时沿用页面范围。填写后会按账务时区逐月设置起止时间并搜索，无法核对日期或缺页时停止。</small>
   <label v-if="byMonth&&history" class="check"><input type="checkbox" v-model="whole"/>我已核实起始日不晚于开户日，且站点记录可完整追溯至该日</label>
  </template>
  <small>钱包额度使用 {{unit}}。实付币种只用于分类汇总，不换算金额。范围不完整时只显示小计。</small>
  <div class="spread"><button type="button" :disabled="pending" @click="emit('close')">取消</button>
   <button type="submit" class="primary" :disabled="pending">{{pending?'正在读取…':'打开只读窗口'}}</button></div>
 </form>
 <template v-else-if="preview">
  <p>已记本金 {{money(preview.before,unit)}}，核对后 {{money(preview.after,unit)}}。</p>
  <h2>差额 {{money(preview.delta,unit)}}</h2>
  <p v-if="preview.outcome==='rejected'" class="warning">低于已记金额，请复核范围，不能调低历史。</p>
  <p v-else>{{history?'只补开账前的充值差额，不计入当日收支。':'同一笔凭据只采用一次，保留已确认的分类。'}}站点余额保持不变。</p>
  <div class="spread"><button @click="back" :disabled="pending">返回预览</button>
   <button v-if="preview.outcome!=='rejected'" class="primary" :disabled="pending" @click="commit('充值记录已核对')">确认核对</button></div>
 </template>
 <template v-else>
  <div class="spread wrap">
   <div><small>充值本金</small><b>{{money(result.credit,unit)}}</b></div>
   <div><small>赠送</small><b>{{money(result.gift,unit)}}</b></div>
   <div><small>实付</small><b>{{amounts(result.paid)}}</b></div>
   <div><small>{{result.count}} 条 · 已排除 {{result.excluded}}</small><b>待核对 {{result.pending}}</b></div>
  </div>
  <small>已读取 {{result.pages}} 页 · {{result.complete?'列表已读完':'覆盖不足，仅供参考'}}
    <template v-if="result.from!=null&&result.through!=null"> · 查询范围 {{date(result.from,true)}} 至 {{date(result.through,true)}}</template>
    <template v-if="result.first!=null&&result.last!=null"><br/>记录时间 {{date(result.first,true)}} 至 {{date(result.last,true)}}</template>
  </small>
  <label>默认实付币种
    <select :value="paidUnit" aria-label="调整默认实付币种" :disabled="pending" @change="currency">
      <option disabled value="">请确认</option><option>CNY</option><option>USD</option>
    </select>
    <small>仅调整未标明币种、未经逐笔确认的实付。额度保持不变，不进行换算。</small>
  </label>
  <p v-if="result.issue" class="warning">{{result.issue}}</p>
  <div class="ledger-scroll stack" :key="result.page">
   <div v-for="item in result.rows" class="spread wrap movement" :key="item.index">
    <div>{{date(item.at,true)}}<small>{{item.kind==='excluded'?'已排除':item.issue||({credit:'充值',gift:'赠送',mixed:'混合',excluded:'已排除'} as Record<string,string>)[item.kind]}}</small></div>
    <span>到账 {{money(item.amount,unit)}} · 实付 {{item.kind==='gift'?'—':money(item.paid,item.unit||'')}}</span>
    <button @click="row=item" :disabled="pending||(item.kind==='excluded'&&item.blocked)">{{item.review?'核对':'调整'}}</button>
   </div>
  </div>
  <div class="row" v-if="result.count>25"><button @click="turn(result.page-1)" :disabled="pending||!result.page">上一页</button>
   第 {{result.page+1}} / {{Math.ceil(result.count/25)}} 页<button @click="turn(result.page+1)" :disabled="pending||(result.page+1)*25>=result.count">下一页</button></div>
  <div class="spread wrap"><button :disabled="pending" @click="discard">重新选择范围</button>
    <button class="primary" :disabled="pending||!result.complete||!!result.pending" @click="accept">{{candidateId?'采用历史充值':'预览变更'}}</button>
  </div>
  <ReceiptEditor v-if="row" :item="row" :unit="unit" :default-unit="paidUnit" :pending="pending"
    @close="row=undefined" @decide="update"/>
 </template>
</Sheet></Teleport>
</template>
