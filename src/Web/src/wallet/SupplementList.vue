<script setup lang="ts">
import {ref,watch} from 'vue'
import {type Wallet,revision,hidden,date,money,save} from '../store'
import {useRead} from '../useRead'
import Sheet from '../Sheet.vue'
type Supplement={id:string;axis:string;through:number;delta:string;remaining:string;createdAt:number}
type Proof={id:string;day:string;available:string;at:number}
const props=defineProps<{account:Wallet}>()
const providerId=props.account.provider.id,unit=props.account.provider.currency
const page=ref(0),proofPage=ref(0),selected=ref<Supplement>(),proof=ref(''),amount=ref('')
const {data,read}=useRead<Supplement[]>('supplements')
const evidence=useRead<Proof[]>('coverageEntries')
watch([revision,page,hidden],()=>{if(!hidden.value)void read({providerId,page:page.value})},{immediate:true})
watch([selected,proofPage,hidden],()=>{
 evidence.cancel()
 proof.value=amount.value=''
 if(selected.value&&!hidden.value)void evidence.read({providerId,supplementId:selected.value.id,page:proofPage.value})
})
async function apply(){
 if(await save('confirmCoverage',{providerId,supplementId:selected.value?.id,evidenceId:proof.value,amount:amount.value,
    expectedRevision:props.account.snapshot.revision},'已关联迟到凭据'))selected.value=undefined
}
</script>
<template>
<section class="panel stack">
 <h2>历史补记</h2>
 <small>仅当迟到的凭据确实属于已补记的金额，才确认覆盖。关联后保留真实发生日，累计总额扣除重叠部分。</small>
 <div class="empty" v-if="!data?.length">暂无补记</div>
 <div class="spread wrap movement" v-for="s in data" :key="s.id">
   <div><b>{{s.axis==='credit'?'充值':'消费'}} +{{money(s.delta,unit,10)}}</b><small>{{date(s.createdAt,true)}} 补记 · 核对至 {{date(s.through,true)}}</small></div>
   <span>未覆盖 {{money(s.remaining,unit,10)}}</span>
   <button v-if="Number(s.remaining)>0&&s.through>account.snapshot.cutoff&&account.provider.state==='active'"
     @click="proofPage=0;selected=s">关联迟到凭据</button>
 </div>
 <div class="row" v-if="page||data?.length===25"><button :disabled="!page" @click="page--">上一页</button>
   <button :disabled="data?.length!==25" @click="page++">下一页</button></div>
</section>
<Sheet v-if="selected" title="核对重叠金额" @close="selected=undefined">
 <form class="stack" @submit.prevent="apply">
  <label>选择原凭据<select v-model="proof" required><option value="">请选择</option>
   <option v-for="e in evidence.data.value" :value="e.id">{{date(e.at,true)}} · {{money(e.available,unit,10)}}</option>
  </select></label>
  <small v-if="!evidence.data.value?.length">此范围暂无未覆盖的凭据</small>
  <div v-if="proofPage||evidence.data.value?.length===25" class="row">
    <button type="button" :disabled="!proofPage" @click="proofPage--">上一页</button>
    <button type="button" :disabled="evidence.data.value?.length!==25" @click="proofPage++">下一页</button>
  </div>
  <label>重复部分 · {{unit}}<input v-model="amount" required inputmode="decimal"/></label>
  <small>确认后累计金额会扣除这部分重复值，站点余额保持不变。</small>
  <button class="primary">确认覆盖</button>
 </form>
</Sheet>
</template>
