<script setup lang="ts">
import {defineAsyncComponent} from 'vue'
import {ask} from './confirm'
import {computed,reactive,ref,shallowRef,onUnmounted} from 'vue'
import {type SupplierAccount,type Model,type Quote,type PriceGroup,catalog,call,refresh,toast,save,date,walletId,state,error,loginState} from './store'
import Sheet from './Sheet.vue'
import Icon from './Icon.vue'
const FactorSettings=defineAsyncComponent(()=>import('./FactorSettings.vue'))
const GroupModels=defineAsyncComponent(()=>import('./GroupModels.vue'))
const AccountConnection=defineAsyncComponent(()=>import('./AccountConnection.vue'))
const props=defineProps<{account:SupplierAccount}>()
const provider=computed(()=>props.account.provider)
const {id,currency}=provider.value
const ownLogin=computed(()=>loginState.busy&&loginState.provider===id)
const pane=ref(ownLogin.value?'远程账户':'价格组'),editor=ref(false),archived=ref(false),sync=ref<PriceGroup>(),profileOpen=ref(false)
const profileName=ref('')
const rows=computed(()=>catalog.groups.filter(x=>x.provider===id&&x.state===(archived.value?'archived':'active')))

const latest=(g:PriceGroup)=>catalog.versions.find(v=>v.groupId===g.id)
const link=(g:PriceGroup)=>catalog.links.find(x=>x.provider===id&&x.group===g.name)
const draft=reactive({groupId:'',group:'',factor:'1',quotes:new Map<string,Quote>(),expected:'',key:false})

function openProfile(){profileName.value=provider.value.name;profileOpen.value=true}
async function saveProfile(){
 if(await save('profile',{name:profileName.value,provider:id},'已更新供应商资料'))profileOpen.value=false
}
const pool=shallowRef<Model[]>([]),categories=ref<string[]>([])
let editing=0
function closeEditor(){
 editing++;editor.value=false;draft.quotes.clear();pool.value=[];categories.value=[]
}
onUnmounted(closeEditor)
async function edit(g?:PriceGroup){
 const v=g&&latest(g),request=++editing
 const data=await call<{quotes:Record<string,Quote>|null;models:Model[];categories:string[]}>('groupEditor',{version:v?.id})
 if(request!==editing)return
 if(g&&latest(g)?.id!==v?.id){error.value='报价已更新，请重新打开';return}
 pool.value=data.models;categories.value=data.categories
 Object.assign(draft,{groupId:g?.id||'',group:g?.name||'',factor:v?.factor??'1',quotes:new Map(Object.entries(data.quotes||{})),expected:v?.id||'',key:false})
 editor.value=true
}
async function bind(group:string){
 if(await call<boolean>('groupKey',{provider:id,group})){await refresh();toast('已绑定分组密钥')}
}
async function confirmClear(){if(await ask('解除分组密钥？自动选组和复用这把密钥的余额查询将停止。'))void save('clearKey',{group:draft.groupId})}
const affected=computed(()=>state.sources.filter(s=>s.version===draft.expected||s.manualGroups?.includes(draft.groupId)||catalog.routes[s.name]?.includes(draft.groupId)).map(s=>s.name))
const saving=ref(false)
async function publish(){
 if(saving.value)return
 if(rows.value.some(x=>x.id!==draft.groupId&&x.name===draft.group)){error.value='已有同名价格组';return}
 const addKey=draft.key
 saving.value=true
 try{
  const data=await call<{groupId:string}>('publish',{group:draft.group,factor:draft.factor,expected:draft.expected,models:[...draft.quotes.keys()],overrides:Object.fromEntries(draft.quotes),groupId:draft.groupId||null,provider:id})
  closeEditor();await refresh();toast('已保存价格组，既有费用不变')
  if(addKey)await bind(data.groupId)
 }finally{saving.value=false}
}
async function transition(status:string,g?:PriceGroup){
 const name=g?.name||provider.value.name
 const action=status==='archived'?'归档':status==='deleted'?'删除':'恢复'
 const affected=state.sources.filter(s=>catalog.versions.some(v=>(v.id===s.version||s.manualGroups?.includes(v.groupId)||catalog.routes[s.name]?.includes(v.groupId))&&v.provider===id&&(!g||g.id===v.groupId))).map(s=>s.name)
 const detail=status==='active'?'恢复后请重新选择价格组并检查同步设置。':
  (affected.length?'将停止为 '+affected.join('、')+' 使用原报价。':'')+(!g||props.account.available.remote?.keyGroup===g.id?'将解除远程账户绑定。':'')+(status==='deleted'?'删除分组密钥，配置无法恢复。':'')+'原有价格快照、用量和账目保留。'
 if(await ask(action+'「'+name+'」？'+detail)&&await save('changeState',{provider:id,group:g?.id,state:status},'已'+action)){
  if(!g)walletId.value=''
  else if(status==='active')archived.value=false
 }
}
</script>
<template>
<div v-if="provider.state==='archived'" class="panel spread"><span>供应商已归档，原有账目保留。</span><button @click="transition('active')">恢复供应商</button><button @click="transition('deleted')">删除供应商</button></div>
<template v-else-if="provider.state==='active'">
<div class="spread wrap">
 <div class="subnav"><button v-for="n in ['价格组','远程账户']" :aria-pressed="pane===n" @click="pane=n">{{n}}</button></div>
 <div class="row"><button class="plain" :disabled="ownLogin" @click="openProfile"><Icon name="settings" :size="15"/>管理供应商</button>
 <template v-if="pane==='价格组'">
  <button class="plain" v-if="archived||catalog.groups.some(g=>g.provider===id&&g.state==='archived')" @click="archived=!archived">{{archived?'返回在用分组':'已归档'}}</button>
  <button v-if="!archived" class="primary" @click="edit()"><Icon name="plus"/>创建分组</button>
 </template></div>
</div>
<section v-if="pane==='价格组'" class="panel">
 <small v-if="ownLogin" role="status">{{loginState.text}} · 在远程账户中查看进度</small>
 <div v-if="rows.length" class="table group-list"><table>
 <thead><tr><th>名称</th><th>API Key</th><th>倍率</th><th>模型</th><th>价格来源</th><th>操作</th></tr></thead>
 <tbody><tr v-for="g in rows" :key="g.id">
  <th><b>{{g.name}}</b></th>
  <td><button v-if="!archived" class="link" @click="bind(g.id)"><code v-if="g.mask">{{g.mask}}</code><template v-else>绑定密钥</template></button><span v-else>{{g.mask||'—'}}</span></td>
  <td><b class="badge">{{latest(g)?.factor}}×</b></td><td><button v-if="!archived" class="link" @click="edit(g)">{{latest(g)?.modelCount??0}} 个模型</button><span v-else>{{latest(g)?.modelCount??0}}</span></td>
  <td class="sync-status"><template v-if="!archived&&link(g)">远程密钥 · {{link(g)?.enabled?'自动':'手动'}}<small>{{link(g)?.remote}} · {{link(g)?.status}}</small><small v-if="link(g)?.checked">{{date(link(g)!.checked)}}</small></template><template v-else>本地<small v-if="g.review">请重新关联密钥</small></template></td>
  <td>
   <template v-if="!archived"><button class="link" @click="edit(g)">编辑</button><button class="link" @click="sync=g">同步倍率</button></template>
   <button class="link" v-else @click="transition('active',g)">恢复</button>
   <button class="plain" v-if="!archived" @click="transition('archived',g)">归档</button>
   <button class="plain warning" @click="transition('deleted',g)">删除</button>
  </td>
 </tr></tbody>
 </table></div>
 <div class="empty" v-else>{{archived?'暂无已归档的分组':'还没有价格组。创建分组即可在本地计价，API Key 选填。'}}</div>
</section>
<AccountConnection v-else-if="pane==='远程账户'" :account="account"/>
<Sheet v-if="profileOpen" title="管理供应商" @close="profileOpen=false">
<form class="stack" @submit.prevent="saveProfile">
 <label>供应商名称<input required maxlength="256" v-model.trim="profileName"/></label>
 <button class="primary">保存资料</button>
</form>
<div class="row wrap"><button @click="transition('archived')">归档供应商</button><button class="warning" @click="transition('deleted')">删除供应商</button></div>
</Sheet>
</template>
<Sheet v-if="editor" :title="draft.groupId?'编辑价格组':'创建分组'" @close="closeEditor">
 <form class="stack" @submit.prevent="publish">
  <div class="fields"><label>分组名称<input required v-model.trim="draft.group" autofocus/></label><label>统一倍率<input maxlength="36" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" required v-model="draft.factor" :readonly="catalog.links.some(l=>l.groupId===draft.groupId&&l.enabled)"/></label></div>
  <div class="row wrap"><label class="check"><input type="checkbox" v-model="draft.key"/>保存后{{rows.find(g=>g.id===draft.groupId)?.mask?'更换':'绑定'}} API Key（选填）</label>
  <button type="button" class="link" v-if="rows.find(g=>g.id===draft.groupId)?.mask" @click="confirmClear">解除密钥</button></div>
  <GroupModels :models="pool" :categories="categories" :currency="currency" :factor="draft.factor" :quotes="draft.quotes"/>
  <small v-if="affected.length">{{affected.join('、')}} 正在使用此组。保存后新用量按本组新报价计费，历史费用不变。</small>
  <button class="primary" :disabled="saving">保存价格组</button>
 </form>
</Sheet>
<FactorSettings v-if="sync" :group="sync" :account="account" @close="sync=undefined" @bind="sync=undefined;pane='远程账户'"/>
</template>
<style scoped>.sync-status{max-width:170px;white-space:normal;overflow-wrap:anywhere}</style>
