<script setup lang="ts">
import {defineAsyncComponent,ref,computed,watch} from 'vue'
import {call,loginTarget,type Wallet} from '../store'
const WalletWizard=defineAsyncComponent(()=>import('./WalletWizard.vue'))
const RemoteEdit=defineAsyncComponent(()=>import('./RemoteEdit.vue'))
const props=defineProps<{account:Wallet}>()
const action=ref<'credit'|'spend'|'downgrade'>(),wizard=ref(false),busy=ref(false)
const info=computed(()=>props.account.snapshot)
const remote=computed(()=>props.account.available.remote)
watch(loginTarget,id=>{
  if(id!==props.account.provider.id)return
  loginTarget.value=''
  if(props.account.provider.state==='active')wizard.value=true
},{immediate:true})
async function refresh(){
 if(busy.value)return
 busy.value=true
 try{await call('remote',{provider:props.account.provider.id})}finally{busy.value=false}
}
</script>
<template>
 <template v-if="account.provider.state==='active'">
  <button v-if="info.mode==='local'" @click="wizard=true">绑定远程账户</button>
  <template v-else>
    <button v-if="remote" :class="{primary:!remote.needsLogin}" :disabled="busy" @click="refresh">{{busy?'同步中…':remote.needsLogin?'重试原授权':'刷新余额'}}</button>
    <button v-if="!remote||remote.needsLogin" class="primary" @click="wizard=true">{{info.status==='replica'?'绑定本机账户':'重新登录'}}</button>
    <button v-if="info.status!=='replica'" @click="action='credit'">补记历史充值</button>
    <button v-if="info.status!=='replica'" @click="action='spend'">补记历史消费</button>
    <button class="plain" @click="action='downgrade'">切回本地</button>
  </template>
 </template>
 <WalletWizard v-if="wizard" :account="account" @close="wizard=false"/>
 <RemoteEdit v-if="action" :account="account" :action="action" @close="action=undefined"/>
</template>
