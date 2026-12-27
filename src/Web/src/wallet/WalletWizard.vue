<script setup lang="ts">
import {ref,reactive,computed,onBeforeUnmount,watch} from 'vue'
import {date,money,loginState,call,error,type Wallet} from '../store'
import Sheet from '../Sheet.vue'
import SiteLogin from './SiteLogin.vue'
import HistorySource from './HistorySource.vue'
import {discard,useConfirmation,type Candidate,type HistoryChoice} from './commands'
const props=defineProps<{account:Pick<Wallet,'provider'|'available'>}>()
const emit=defineEmits<{close:[]}>()
const candidate=ref<Candidate>(),previous=ref<Pick<Candidate,'site'|'kind'>>()
const expired=ref(false)
watch(candidate,(current,_,cleanup)=>{
  expired.value=false
  if(!current)return
  const timeout=setTimeout(()=>expired.value=true,Math.max(0,current.expiresAt-Date.now()))
  cleanup(()=>clearTimeout(timeout))
})
const {preview,saving,review,commit,back}=useConfirmation(()=>emit('close'))
const axes=['credit','spend'] as const
const labels={credit:'历史充值',spend:'历史消费'}
const choices=reactive<Record<typeof axes[number],HistoryChoice>>({credit:{choice:'skip',value:''},spend:{choice:'skip',value:''}})
const steps=computed(()=>candidate.value?.renew?['核对账户','确认重登']:['核对账户','对齐历史','确认记账'])
const stage=computed(()=>preview.value?steps.value.length-1:candidate.value?1:0)
const locked=computed(()=>saving.value||loginState.busy)
const title=computed(()=>candidate.value?.renew?'重新登录远程账户':
  (props.account.available.remote?.needsLogin||props.account.available.previousSite)?'重新登录远程账户':
  props.account.available.remote?'更换远程账户':'绑定远程账户')
function restart(){
  back()
  const current=candidate.value
  if(current)previous.value={site:current.site,kind:current.kind}
  reset()
}
function reset(){
  discard(candidate.value?.candidateId)
  candidate.value=undefined
  for(const axis of axes)choices[axis]={choice:'skip',value:''}
}
function clearEvidence(){
  if(choices.credit.choice==='auto')choices.credit={choice:'skip',value:''}
  delete choices.credit.evidenceSetId
  delete choices.credit.collected
}
onBeforeUnmount(reset)
async function verified(c:Candidate){
  candidate.value=c
  if(c.renew)await next()
}
async function next(){
  const c=candidate.value!
  const input=(axis:typeof axes[number])=>{
    const item=choices[axis]
    return {choice:item.choice,value:item.choice==='manual'?item.value:null,evidenceSetId:item.choice==='auto'?item.evidenceSetId:null}
  }
  await review('previewUpgrade',{providerId:c.providerId,candidateId:c.candidateId,expectedRevision:c.revision,
    credit:input('credit'),spend:input('spend')})
}
async function recheck(){
  const c=candidate.value!
  saving.value=true
  error.value=''
  try{candidate.value=await call<Candidate>('refreshWalletCandidate',{candidateId:c.candidateId});clearEvidence()}
  finally{saving.value=false}
}
</script>
<template>
<Sheet :title="title+' · '+account.provider.name" :locked="locked" @close="emit('close')">
  <ol class="steps">
    <li v-for="(s,i) in steps" :class="{done:i<stage}" :aria-current="i===stage?'step':undefined"><b>{{i+1}}</b>{{s}}</li>
  </ol>
  <SiteLogin v-if="!candidate" :account="account" :previous="previous" @verified="verified" @close="emit('close')"/>
  <template v-else>
    <div class="verified spread wrap">
      <div><b>{{candidate.kind==='sub2api 账户'?'sub2api':candidate.kind}} · {{candidate.site}}</b>
        <small v-if="candidate.maskedAccount">已核对用户 ID {{candidate.maskedAccount}}</small>
        <small>余额观测于 {{date(candidate.observedAt,true)}} · 本次核对有效 5 分钟</small>
      </div>
      <strong>{{money(candidate.balance,candidate.unit,10)}} <small>{{candidate.unit}}</small></strong>
    </div>
    <div v-if="expired" class="spread wrap">
      <span class="warning" role="alert">核对已过期，原账目未变。请重新登录后核对余额。</span>
      <button type="button" :disabled="locked" @click="restart">返回登录</button>
    </div>
    <form v-else-if="!preview" class="stack" @submit.prevent="next">
      <template v-if="!candidate.renew">
        <div class="spread wrap"><h2>从哪里开始统计</h2>
          <button type="button" class="link" @click="choices.credit.choice=choices.spend.choice='skip'">跳过两项</button>
        </div>
        <HistorySource v-for="axis in axes" :key="axis" :axis="axis" :label="labels[axis]"
          :candidate="candidate" v-model="choices[axis]"/>
        <small>跳过的项目会标记为历史待补。确认后两项均只能补增，不会改变站点余额。</small>
      </template>
      <div class="spread wrap">
        <button type="button" :disabled="locked" @click="restart">上一步</button>
        <button type="button" :disabled="locked" @click="recheck">重新核对余额</button>
        <button class="primary" :disabled="locked">预览记账</button>
      </div>
    </form>
    <div v-else class="stack">
      <p v-if="candidate.renew">已核实为同一账户，沿用原开账时间、历史金额与补记记录。</p>
      <template v-else>
        <div class="spread" v-for="axis in axes"><span>{{labels[axis]}}</span>
          <b>{{preview[axis]==null?'从现在开始 · 历史待补':money(preview[axis],candidate.unit,10)}}</b>
        </div>
        <p>当前账目将封存为只读。此后以站点余额为准，本机用量继续估算，历史金额只可补增。</p>
      </template>
      <div class="spread"><span>可用余额</span><b>{{money(preview.before,candidate.unit,10)}} → {{money(preview.after,candidate.unit,10)}}</b></div>
      <div class="spread">
        <button :disabled="locked" @click="candidate.renew?restart():back()">上一步</button>
        <button class="primary" :disabled="locked" @click="commit('远程钱包已连接')">{{candidate.renew?'确认重新登录':'确认启用远程钱包'}}</button>
      </div>
    </div>
  </template>
</Sheet>
</template>
<style scoped>
.steps{padding:0;list-style:none;display:flex;gap:12px;color:var(--muted)}
.steps li{display:flex;gap:8px;align-items:center;flex:1;padding-bottom:10px;border-bottom:2px solid var(--line)}
.steps b{font-size:12px;display:grid;place-items:center;width:23px;height:23px;border-radius:50%;background:var(--bg)}
.steps [aria-current],.steps .done{color:var(--accent);border-color:currentColor}
.steps [aria-current] b{background:var(--accent);color:var(--on)}
.verified{background:var(--bg);padding:16px;border-radius:12px;overflow-wrap:anywhere}
.verified small{margin-top:4px}.verified strong{color:var(--accent);text-align:right}
</style>
