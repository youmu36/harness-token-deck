<script setup lang="ts">
import {watchEffect,onMounted,onErrorCaptured,defineAsyncComponent,ref} from 'vue'
import {question} from './confirm'
import ConfirmDialog from './ConfirmDialog.vue'
import {firstPaint,state,refresh,error,notice,hidden,ready,page,names,visible,source,save,priceTab,tab,walletId,statTab} from './store'
import Icon from './Icon.vue'
import {balanceWarnings} from './state'
import Usage from './Usage.vue'
const BalanceNotice=defineAsyncComponent(()=>import('./BalanceNotice.vue'))
const Pricing=defineAsyncComponent(()=>import('./Pricing.vue'))
const Finance=defineAsyncComponent(()=>import('./Finance.vue'))
const Analytics=defineAsyncComponent(()=>import('./Analytics.vue'))
const DeviceUsage=defineAsyncComponent(()=>import('./sync/DeviceUsage.vue'))
const Cloud=defineAsyncComponent(()=>import('./sync/CloudHub.vue'))
const Settings=defineAsyncComponent(()=>import('./Settings.vue'))
const mounted=ref(false),alert=ref<HTMLElement>()
watchEffect(cleanup=>{
 const el=alert.value
 if(!el)return
 const main=el.parentElement!
 const observer=new ResizeObserver(()=>main.style.setProperty('--warning-height',el.offsetHeight+8+'px'))
 observer.observe(el)
 cleanup(()=>{observer.disconnect();main.style.removeProperty('--warning-height')})
})
firstPaint(()=>mounted.value)
onMounted(()=>refresh())
onErrorCaptured(e=>{if(e.name!=='AbortError')error.value=e.message;return false})
function navigate(i:number){page.value=names[i];if(i===2)walletId.value=''}
</script>
<template>
<div class="shell" :data-ready="ready||undefined">
  <aside><div class="brand"><img src="./Deck.svg" width="38" height="38" alt=""/><div>Harness<small>Token Deck</small></div></div>
    <nav><template v-for="(n,i) in names" :key="n">
      <button :class="{selected:page===n}" @click="navigate(i)" :title="n"><Icon :name="['ledger','price','wallet','stats','cloud','settings'][i]"/><span>{{n}}</span></button>
      <div class="sources" v-if="i===0"><button v-for="s in visible" :key="s.name" :title="s.name+' · '+s.status" :class="{chosen:page===n&&source===s.name}" @click="source=s.name;page=n"><i :class="{live:s.reviewed&&!s.paused}"></i><span>{{s.name}}</span><b>{{s.name==='WorkBuddy'?'W':s.name==='Codex'?'Co':s.name[0]}}</b></button></div>
    </template></nav>
    <footer><button class="plain" :aria-label="state.settings.dark?'浅色模式':'深色模式'" @click="save('settings',{...state.settings,dark:!state.settings.dark})"><Icon :name="state.settings.dark?'sun':'moon'"/><span>{{state.settings.dark?'浅色模式':'深色模式'}}</span></button></footer>
  </aside>
  <main>
    <div v-if="error||balanceWarnings.length" ref="alert" class="notices">
      <div v-if="error" class="alert" role="alert">{{error}}<button class="plain" @click="error=''" aria-label="关闭提示"><Icon name="close"/></button></div>
      <BalanceNotice v-if="balanceWarnings.length"/>
    </div>
    <Suspense v-if="ready" :key="page" @pending="mounted=false" @resolve="mounted=true"><div class="page-content">
      <Usage v-if="page===names[0]&&source" :key="source"/>
      <template v-else-if="page!==names[0]"><header><h1>{{page}}</h1></header>
        <div class="tabs" v-if="page===names[1]"><button v-for="t in ['模型池','未定价模型','历史价格重算']" :class="{active:priceTab===t}" @click="priceTab=t">{{t}}</button></div>
        <div class="tabs" v-if="page===names[2]"><button v-for="t in ['供应商','钱包']" :class="{active:tab===t}" @click="tab=t;walletId=''">{{t}}</button></div>
        <div class="tabs" v-if="page===names[3]"><button v-for="t in ['用量与成本','数据分析','设备用量']" :class="{active:statTab===t}" @click="statTab=t">{{t}}</button></div>
        <Pricing v-if="page===names[1]"/><Finance v-if="page===names[2]"/><DeviceUsage v-if="page===names[3]&&statTab==='设备用量'"/><Analytics v-else-if="page===names[3]"/><Cloud v-if="page===names[4]"/><Settings v-if="page===names[5]"/>
      </template>
    </div></Suspense><p v-else-if="!hidden&&!error">正在打开本地账本…</p>
  </main>
  <ConfirmDialog v-if="question"/>
  <div v-if="notice" role="status" class="toast">{{notice}}</div>
</div>
</template>
<style scoped>
.notices{position:sticky;top:0;z-index:7;display:grid;gap:8px;max-height:35dvh;overflow:auto;overscroll-behavior:contain}
.notices>.alert{position:static;overflow-wrap:anywhere}
.page-content{display:contents}
.page-content>:deep(*){flex:none;min-width:0}
</style>
