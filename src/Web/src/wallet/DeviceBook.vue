<script setup lang="ts">
import {ref,watch} from 'vue'
import {call,date,money,page,refresh,toast,uid,type Wallet} from '../store'
import Sheet from '../Sheet.vue'

type Amounts={credit:string;spend:string;revision:number}
type Change={id:string;axis:string;occurred:number|null;stamp:number;amount:string;kind:string}
type View={local:Amounts;period:string;history:Change[];pending:number;stopped:boolean;cloud?:{credit:{value:string|null};spend:{value:string|null}}}
type Preview=Amounts&{creditEffect:string|null;spendEffect:string|null}
const props=defineProps<{account:Wallet}>()
const data=ref<View>(),preview=ref<Preview>(),busy=ref(false)
const mode=ref(''),credit=ref(''),spend=ref(''),original=ref(''),stats=ref<Record<string,number>>({})
const currency=props.account.provider.currency
const provider=props.account.provider.id
const kind=(item:Change)=>item.kind==='fund'?'登记充值':item.kind==='usage'?'本机用量':item.kind==='correct'?'原账更正':'本机校准'
let command=''
async function load(){data.value=await call<View>('deviceBook',{provider})}
watch(()=>props.account,load,{immediate:true})
async function diagnostics(clear=false){stats.value=await call<Record<string,number>>('pollStats',{provider,clear})}
function edit(action:string,id=''){
  mode.value=action
  original.value=id
  command=uid()
  credit.value=spend.value=''
  preview.value=undefined
}
async function next(){
  if(!data.value||busy.value)return
  busy.value=true
  try{
    const payload={provider,period:data.value.period,revision:data.value.local.revision,credit:credit.value||null,
      spend:spend.value||null,original:original.value||null,command,fund:mode.value==='登记本机充值'}
    if(!preview.value){preview.value=await call<Preview>('previewDevice',payload);return}
    await call('editDevice',payload)
    edit('')
    await load()
    await refresh()
    toast('本机钱包已更新，余额保持不变')
  }finally{busy.value=false}
}
</script>
<template>
<section v-if="data" class="stack">
  <div class="spread wrap">
    <h2>本机钱包</h2>
    <div v-if="account.provider.state==='active'" class="row wrap">
      <button @click="edit('本机变动记录')">变动记录</button>
      <button @click="edit('校准本机')">校准本机</button>
      <button v-if="account.snapshot.mode==='remote'" @click="edit('登记本机充值')">登记本机充值</button>
    </div>
  </div>
  <div class="metrics">
    <div><small>本机充值</small><b>{{money(data.local.credit,currency)}}</b><small class="pending-money">待核对 {{money(account.pendingReceipt,currency)}}</small></div>
    <div><small>本机消费</small><b>{{money(data.local.spend,currency)}}</b><small class="pending-money">待处理 {{money(account.pendingSpend,currency)}}</small></div>
  </div>
  <div class="spread wrap">
    <small v-if="data.cloud">{{data.stopped?'已停止更新':'上次同步'}} · 总充值 {{money(data.cloud.credit.value,currency)}} · 总消费 {{money(data.cloud.spend.value,currency)}} {{data.pending?'· 本机变动待合并':''}}</small>
    <small v-else>{{account.snapshot.linked?'等待初次合并或迁移':'供应商钱包未关联'}}</small>
    <button @click="page='云同步'">管理供应商钱包</button>
  </div>
  <details v-if="account.available.remote" @toggle="diagnostics()">
    <summary>余额查询诊断 · 本次运行</summary>
    <small>定时发起 {{stats.scheduled||0}} · 定时失败 {{stats.failed||0}} · 额外请求 {{stats.extra||0}} · 成功 {{stats.success||0}} · 跳过 {{stats.skip||0}} · 限流 {{stats.limited||0}}</small>
    <button @click="diagnostics(true)">清空统计</button>
  </details>
  <Sheet v-if="mode" :title="mode" :locked="busy" @close="edit('')">
    <div v-if="mode==='本机变动记录'" class="stack">
      <small>最近 200 条 · 保留原始流水</small>
      <div class="spread wrap" v-for="item in data.history" :key="item.id">
        <span>{{kind(item)}} · {{item.axis==='credit'?'充值':'消费'}} {{money(item.amount,currency)}}<small>{{date(item.stamp,true)}}</small></span>
        <button v-if="item.occurred" @click="edit('更正原账',item.id)">更正</button>
      </div>
    </div>
    <form v-else class="stack" @submit.prevent="next">
      <template v-if="!preview">
        <small>{{mode==='登记本机充值'?'只登记实际本金，不改变站点余额。':'填写本机目标金额。留空不改，0 为清零。已核对范围内的更正不会改变供应商总额。'}}</small>
        <label v-if="!original||data.history.find(x=>x.id===original)?.axis==='credit'">{{mode==='登记本机充值'?'新增本金':'本机充值目标'}}<input v-model.trim="credit" inputmode="decimal" maxlength="36" pattern="[0-9]*\.?[0-9]+" /></label>
        <label v-if="mode!=='登记本机充值'&&(!original||data.history.find(x=>x.id===original)?.axis==='spend')">本机消费目标<input v-model.trim="spend" inputmode="decimal" maxlength="36" pattern="[0-9]*\.?[0-9]+" /></label>
        <button class="primary" :disabled="busy||(!credit&&!spend)">预览本机变动</button>
      </template>
      <template v-else>
        <p>本机充值 {{money(data.local.credit,currency)}} → {{money(preview.credit,currency)}}</p>
        <p>本机消费 {{money(data.local.spend,currency)}} → {{money(preview.spend,currency)}}</p>
        <small v-if="data.cloud&&!data.stopped">预计总充值变化 {{money(preview.creditEffect,currency)}} · 总消费变化 {{money(preview.spendEffect,currency)}}。以合并时的最新范围为准。</small>
        <small>原始流水与余额保持不变。</small>
        <div class="spread"><button type="button" @click="preview=undefined">返回修改</button><button class="primary" :disabled="busy">确认本机变动</button></div>
      </template>
    </form>
  </Sheet>
</section>
</template>
<style scoped>
.metrics{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));padding:0;border:0}
.metrics>div{border:1px solid var(--line);border-radius:12px;padding:14px;background:var(--bg);font-variant-numeric:tabular-nums}
.metrics b{font-size:clamp(16px,1.55vw,21px);margin:6px 0}
</style>
