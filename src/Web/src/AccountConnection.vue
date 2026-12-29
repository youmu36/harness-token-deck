<script setup lang="ts">
import {computed,ref,defineAsyncComponent} from 'vue'
import {ask} from './confirm'
import {loginState,type SupplierAccount,call,save,money,date} from './store'
const WalletWizard=defineAsyncComponent(()=>import('./wallet/WalletWizard.vue'))
const PriceImport=defineAsyncComponent(()=>import('./PriceImport.vue'))
const props=defineProps<{account:SupplierAccount}>()
const {id:provider,currency}=props.account.provider
const remote=computed(()=>props.account.available.remote)
const webSite=computed(()=>props.account.available.webSite)
const show=ref(false)
const loading=ref(false)
async function logout(){
 if(await ask('移除本机授权后将清除此供应商的登录档案，停止余额与倍率同步。远程钱包与上次读数保留。继续吗？'))
   await save('unbind',{provider},'本机授权已移除')
}
async function refreshBalance(){
 if(loading.value)return
 loading.value=true
 try{await call('remote',{provider})}finally{loading.value=false}
}
</script>
<template>
<section class="panel stack">
 <div class="spread wrap">
  <div><h2>{{account.mode==='remote'?'远程钱包':'余额与记账'}}</h2>
    <small v-if="remote">{{remote.kind.startsWith('sub2api')?'sub2api':remote.kind}} · {{remote.address}} {{remote.user?' · 用户 ID '+remote.user:''}}</small>
    <small v-else>{{account.mode==='remote'?'本机尚未授权，保留上次余额。':'当前使用本地钱包，核对余额后可切换为远程记账。'}}</small>
  </div>
  <button class="primary" :disabled="loginState.busy" @click="show=true">{{remote&&!remote.needsLogin?'更换绑定':account.mode==='remote'?'重新登录':'绑定远程账户'}}</button>
 </div>
 <div class="reading spread wrap">
  <div><small>{{account.available.source}}</small><strong>{{money(account.available.amount,currency)}}</strong>
    <small v-if="remote" :class="{warning:remote.stale}">{{remote.state}} {{remote.last?date(remote.last.at,true):''}}</small>
  </div>
  <div class="row wrap" v-if="remote||webSite">
    <button v-if="remote" :disabled="loading" @click="refreshBalance">{{loading?'同步中…':remote.needsLogin?'重试原授权':'刷新余额'}}</button>
    <PriceImport v-if="remote?.kind==='New API'||remote?.kind==='sub2api 账户'" :fixed="provider"/>
    <button class="plain" :disabled="loginState.busy" @click="logout">移除本机授权</button>
  </div>
 </div>
 <small v-if="webSite||remote?.kind==='sub2api'">旧版授权仅覆盖部分功能。请用 sub2api 网页或账户访问令牌重新绑定。</small>
</section>
<WalletWizard v-if="show" :account="account" @close="show=false"/>
</template>
<style scoped>.reading{padding:16px 20px;background:var(--bg);border-radius:12px}.panel small{margin-top:5px;overflow-wrap:anywhere}</style>
