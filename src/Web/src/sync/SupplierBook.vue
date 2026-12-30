<script setup lang="ts">
import { onMounted, ref, onUnmounted } from 'vue'
import { call, cloudRevision, date, money, toast } from '../store'
import Sheet from '../Sheet.vue'

type Field = {value:string|null;through:number|null;conflict:boolean;held:number;site:string|null}
type Totals = {credit:Field;spend:Field}
type Target = {axis:string;before:string;value:string;kind:string;through:number|null}
type Packet = {id:string;device:string;stamp:number;targets:Target[];changes:{id:string;axis:string;amount:string;occurred:number|null}[]}
type Details = {alias:string;unit:string;pending:number;used:string|null;recharged:string|null;observedAt:number|null;totals:Totals;history:Packet[]}
type Preview = {id:string;before:Totals;after:Totals}
const props=defineProps<{walletId:string}>()
const emit=defineEmits<{close:[]}>()
const info=ref<Details>(),draft=ref<Preview>(),busy=ref(false),site=ref(false)
const values=ref({credit:'',spend:''}),until=ref({credit:'',spend:''})
const axes=['credit','spend'] as const
const label=(axis:string)=>axis==='credit'?'总充值':'总消费'
function discard(){
  if(draft.value)void call('discardSyncPreview',{previewId:draft.value.id})
  draft.value=undefined
}
onUnmounted(discard)
async function load(){
  busy.value=true
  try{info.value=await call<Details>('syncReadBook',{walletId:props.walletId})}
  finally{busy.value=false}
}
onMounted(load)
function changeMode(useSite:boolean){
  site.value=useSite
  values.value={credit:'',spend:''}
  discard()
}
async function submit(){
  if(busy.value)return
  busy.value=true
  try{
    if(!draft.value){
      const stamp=(value:string)=>value?new Date(value).getTime():null
      draft.value=await call<Preview>('previewSupplier',{walletId:props.walletId,credit:values.value.credit||null,
        spend:values.value.spend||null,site:site.value,creditThrough:stamp(until.value.credit),spendThrough:stamp(until.value.spend)})
    }else{
      await call('syncManage',{previewId:draft.value.id})
      cloudRevision.value++
      toast('已提交选定字段，各设备本机金额保持不变')
      emit('close')
    }
  }finally{busy.value=false}
}
</script>
<template>
<Sheet :title="'供应商钱包 · '+(info?.alias||'核对版本')" :locked="busy" @close="emit('close')">
  <div v-if="!info">{{busy?'正在拉取该钱包…':'尚无完整快照，请先合并或重试。'}}</div>
  <form v-else class="stack" @submit.prevent="submit">
    <div class="fields">
      <div v-for="axis in axes" :key="axis" class="review">
        <small>{{label(axis)}}</small>
        <h2>{{money(info.totals[axis].value,info.unit)}}</h2>
        <small>{{info.totals[axis].through?'网站截至 '+date(info.totals[axis].through!,true):'尚无网站截止范围'}}</small>
        <small v-if="info.totals[axis].conflict||info.totals[axis].held" class="warning">待核对 · {{info.totals[axis].held}} 笔归属不明或目标冲突</small>
      </div>
    </div>
    <small v-if="info.pending" class="warning">本机有待办，请先合并该钱包后再调整。</small>
    <template v-else-if="!draft">
      <div class="tabs"><button type="button" :class="{active:!site}" @click="changeMode(false)">校准总额</button>
        <button type="button" :class="{active:site}" @click="changeMode(true)">网站核对</button></div>
      <small v-if="site">余额观测于 {{info.observedAt?date(info.observedAt,true):'暂无有效读数'}}。请核实累计值口径和实际统计截止时间（本机时区），未核实请暂不采用。</small>
      <template v-for="axis in axes" :key="axis">
        <label v-if="!site">{{label(axis)}}目标<input v-model.trim="values[axis]" inputmode="decimal" maxlength="36" pattern="[0-9]*\.?[0-9]+" placeholder="留空不改，0 为清零" /></label>
        <template v-else-if="(axis==='credit'?info.recharged:info.used)!=null">
          <label class="check"><input type="checkbox" v-model="values[axis]" :true-value="axis==='credit'?info.recharged:info.used" false-value="" />
            采用网站{{label(axis)}} {{money(axis==='credit'?info.recharged:info.used,info.unit)}}</label>
          <label v-if="values[axis]">网站有效截止时间<input type="datetime-local" v-model="until[axis]" step="1" required /></label>
        </template>
        <small v-else>网站{{label(axis)}}不可用，余额和订单小计不能代替。</small>
      </template>
      <button class="primary" :disabled="busy||(!values.credit&&!values.spend)">预览变更</button>
    </template>
    <template v-else>
      <div v-for="axis in axes" :key="axis">{{label(axis)}}　{{money(draft.before[axis].value,info.unit)}} → {{money(draft.after[axis].value,info.unit)}}</div>
      <p>仅提交选定字段。各设备本机金额与站点余额保持不变。</p>
      <div class="spread"><button type="button" @click="discard">返回</button><button class="primary" :disabled="busy">确认提交</button></div>
    </template>
    <details><summary>变动记录 · 最近 100 次提交</summary>
      <div v-for="row in info.history" :key="row.id" class="review">
        <small>{{date(row.stamp,true)}} · 设备 {{row.device.slice(0,8)}}</small>
        <p v-for="t in row.targets" :key="t.axis">{{t.kind==='site'?'网站采用':t.kind==='manual'?'手工校准':'开账'}} · {{label(t.axis)}} {{money(t.before,info.unit)}} → {{money(t.value,info.unit)}} {{t.through?'· 截至 '+date(t.through,true):''}}</p>
        <small v-for="c in row.changes" :key="c.id">{{label(c.axis)}} {{money(c.amount,info.unit)}} · {{c.occurred?date(c.occurred,true):'未指定原账'}}</small>
      </div>
    </details>
  </form>
</Sheet>
</template>
