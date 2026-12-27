<script setup lang="ts">
import {computed,ref,onUnmounted} from 'vue'
import {type SupplierAccount,type PriceGroup,call,catalog,save,date,error} from './store'
import Sheet from './Sheet.vue'
type SitePrices={nonce:string;groups:{group:string;factor:string}[];tokens:{id:number;alias:string;mask:string;group:string}[]}
const props=defineProps<{account:SupplierAccount;group:PriceGroup}>()
const emit=defineEmits<{close:[];bind:[];saved:[]}>()
const provider=props.account.provider
const account=computed(()=>props.account.available.remote)
const saved=computed(()=>catalog.links.find(l=>l.groupId===props.group.id))
const enabled=ref(saved.value?.enabled??false)
const webSite=computed(()=>props.account.available.webSite)
const bound=computed(()=>!!webSite.value||account.value?.kind==='New API'||account.value?.kind==='sub2api 账户')
const result=ref<SitePrices>(),loading=ref(false),token=ref<number|null>(null),search=ref('')
const factor=computed(()=>catalog.versions.find(v=>v.groupId===props.group.id)?.factor)
const options=computed(()=>{
 const list=result.value
 if(!list)return []
 const rates=new Map(list.groups.map(g=>[g.group,g.factor]))
 return list.tokens.map(t=>({...t,factor:rates.get(t.group)}))
  .filter(r=>(r.alias+' '+r.group+' '+r.mask).toLowerCase().includes(search.value.trim().toLowerCase()))
})
const picked=computed(()=>options.value.find(t=>t.id===token.value))
const syncing=ref(false)
async function syncLinked(){
 if(!saved.value||syncing.value)return
 const {provider,group,groupId,revision}=saved.value
 syncing.value=true
 try{await call('ratio',{provider,group,groupId,revision})}
 finally{syncing.value=false}
}
async function lookup(){
 loading.value=true;error.value='';search.value='';token.value=null;result.value=undefined
 try{result.value=await call<SitePrices>('sitePrices',{provider:provider.id,groupId:props.group.id})}
 finally{loading.value=false}
}
onUnmounted(()=>void call('closeSelection'))
async function submit(sync:boolean){
 if(!picked.value?.factor||!result.value)return
 if(await save('link',{nonce:result.value.nonce,tokenId:token.value,enabled:enabled.value,sync},sync||enabled.value?'已核对并同步倍率':'已关联，保留本地倍率'))emit('saved')
}
async function stop(clear:boolean){
 if(await save(clear?'clearFactor':'pauseFactor',{provider:provider.id,groupId:props.group.id,group:props.group.name},clear?'已解除关联，保留本地倍率':'已暂停，保留关联与当前倍率'))emit('close')
}
</script>
<template>
<Sheet class="factor-editor" :title="group.name+' · 同步倍率'" @close="emit('close')">
 <div class="stack">
  <div v-if="saved" class="binding"><b>已关联 · {{saved.remote}} {{saved.tokenMask}}</b><small>{{saved.enabled?'自动同步':'手动同步'}} · {{saved.status}} {{saved.verifiedAt?' · 上次确认 '+date(saved.verifiedAt,true):''}}</small>
   <div class="row wrap"><button v-if="saved.tokenId&&!result" class="primary" :disabled="syncing||loading" @click="syncLinked">{{syncing?'正在同步…':'立即同步已关联倍率'}}</button><button v-if="saved.enabled" @click="stop(false)">暂停自动同步</button><button @click="stop(true)">解除关联，保留倍率</button></div>
  </div>
  <div v-if="!bound" class="stack">
   <p>{{provider.name}} {{account?'当前的绑定仅支持余额查询。':'尚未绑定远程账户。'}}请在远程账户使用 New API 或 sub2api 的网页登录或访问令牌。</p>
   <button class="primary" @click="emit('bind')">前往远程账户</button>
  </div>
  <template v-else>
   <div class="spread wrap"><small>已绑定 · {{provider.name}} / {{webSite?'sub2api · '+webSite:account?.kind==='sub2api 账户'?'sub2api':account?.kind}}</small><button class="link" @click="emit('bind')">管理远程账户</button></div>
   <p v-if="!group.mask">请先在价格组中绑定本地调用密钥。</p>
   <template v-else>
    <div class="spread"><small>请确认远程密钥与本地调用密钥 {{group.mask}} 对应。</small>
     <button :disabled="loading||syncing" @click="lookup">{{loading?'正在加载…':(result?'刷新':'加载')+'密钥别名'}}</button>
    </div>
    <template v-if="result">
     <input type="search" placeholder="搜索别名或分组" aria-label="搜索密钥别名" v-model="search"/>
     <div class="pick-list" role="radiogroup" aria-label="远程密钥">
      <label v-for="item in options" :key="item.id" class="choice" :class="{selected:token===item.id}">
       <input type="radio" name="ratio" :checked="token===item.id" :disabled="!item.factor" @change="token=item.id"/>
       <b>{{item.alias}} · #{{item.id}}</b><span>{{item.mask}} · {{item.group}}</span><b>{{item.factor?item.factor+'×':'无固定倍率'}}</b>
      </label>
      <div class="empty" v-if="!options.length">没有可选的密钥</div>
     </div>
     <small v-if="!picked" class="warning">请选择有固定倍率的密钥，再保存设置。</small>
     <div v-else class="spread"><span>{{picked.alias}} {{picked.mask}} → {{picked.group}}</span><b class="badge">本地 {{factor}}× → 远程 {{picked.factor}}×</b></div>
    </template>
    <label class="check"><input type="checkbox" v-model="enabled"/>自动同步远程倍率</label>
    <small>开启后，新会话首次使用和活跃期间每 30 分钟检查。新倍率只影响后续用量。</small>
    <div class="row wrap actions">
     <button class="primary" :disabled="!picked?.factor" @click="submit(true)">保存并同步</button>
     <button v-if="!enabled" :disabled="!picked?.factor" @click="submit(false)">仅保存设置</button>
    </div>
   </template>
  </template>
 </div>
</Sheet>
</template>
<style scoped>
.factor-editor{width:min(740px,92vw);overflow-wrap:anywhere}
.actions{position:sticky;bottom:-24px;background:var(--surface);padding:10px 0}
.binding{padding:12px;background:var(--bg);border-radius:10px}
.binding small{margin-top:5px}
.pick-list{max-height:clamp(130px,28vh,300px);overflow:auto;overscroll-behavior:contain;border:1px solid var(--line);border-radius:10px;scrollbar-gutter:stable}
.choice{cursor:pointer;align-items:center;grid-template-columns:20px minmax(0,1fr) auto auto;gap:14px;padding:10px}
.choice span{color:var(--muted);max-width:230px}
.choice input{accent-color:var(--accent)}
.choice:hover{background:var(--bg)}
.choice.selected{background:var(--soft);color:var(--accent)}
</style>
