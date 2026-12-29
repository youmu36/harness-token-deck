<script setup lang="ts">
import {ref} from 'vue'
import {balanceWarnings, wallet, call,loginTarget,date,type BalanceWarning} from './store'
import {dismissWarning} from './balanceWarnings'
import Icon from './Icon.vue'

const waiting=ref('')
function open(w:BalanceWarning){
  loginTarget.value=w.needsLogin?w.provider:''
  wallet(w.provider)
}
async function retry(id:string){
  if(waiting.value)return
  waiting.value=id
  try { await call('remote',{provider:id}) }
  finally { waiting.value='' }
}
</script>
<template>
  <div v-for="w in balanceWarnings" :key="w.provider" class="balance-warning" role="alert">
    <div><strong>{{w.name}} · 余额同步失败</strong>
      <div>{{w.reason}}。<template v-if="!w.needsLogin">请检查网络连接，或手动重试同步。</template><template v-if="w.lastSuccess">仍显示 {{date(w.lastSuccess,true)}} 的余额。</template></div>
    </div>
    <button v-if="!w.needsLogin||w.canRetry" :disabled="!!waiting" @click="retry(w.provider)">{{waiting===w.provider?'正在同步…':'立即重试'}}</button>
    <button @click="open(w)">{{w.needsLogin?'重新登录':'查看钱包'}}</button>
    <button class="plain" aria-label="关闭同步提醒" @click="dismissWarning(w)"><Icon name="close"/></button>
  </div>
</template>
<style scoped>
.balance-warning{display:flex;gap:12px;align-items:center;flex-wrap:wrap;background:var(--surface);border:1px solid #c68a40;border-left-width:4px;padding:14px 18px;border-radius:12px;line-height:1.7;overflow-wrap:anywhere;flex:none}
.balance-warning>div{flex:1;min-width:210px}
</style>
