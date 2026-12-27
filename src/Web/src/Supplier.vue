<script setup lang="ts">
import {ask} from './confirm'
import {computed,defineAsyncComponent,nextTick,reactive,ref,shallowRef,onUnmounted,watch} from 'vue'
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
const batch=ref(false),lines=ref('')
const entries=computed(()=>lines.value.split(/\r?\n/).filter(l=>l.trim()).map(line=>{
 const [group,rate,...extra]=line.split(/[,，\t]/).map(s=>s.trim())
 return {group,factor:extra.length?'':rate??draft.factor}
}))
const draft=reactive({groupId:'',group:'',factor:'1',quotes:new Map<string,Quote>(),expected:'',key:false,remote:false})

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
async function edit(g?:PriceGroup,multiple=false){
 const v=g&&latest(g),request=++editing
 const data=await call<{quotes:Record<string,Quote>|null;models:Model[];categories:string[]}>('groupEditor',{version:v?.id})
 if(request!==editing)return
 if(g&&latest(g)?.id!==v?.id){error.value='报价已更新，请重新打开';return}
 batch.value=multiple;lines.value=''
 pool.value=data.models;categories.value=data.categories
 Object.assign(draft,{groupId:g?.id||'',group:g?.name||'',factor:v?.factor??'1',quotes:new Map(Object.entries(data.quotes||{})),expected:v?.id||'',key:false,remote:false})
 editor.value=true
}
async function bind(group:string){
 if(!await call<boolean>('groupKey',{provider:id,group}))return false
 await refresh();toast('已绑定分组密钥')
 return true
}
// A native key prompt belongs to one group only. Cancelling leaves the created groups intact.
const queue=ref<string[]>([]),linkAfterKey=ref(false),binding=ref(false)
const resumeFactor=ref<string>()
function manageAccount(){
 const remote=props.account.available.remote
 resumeFactor.value=remote&&!remote.needsLogin&&['New API','sub2api 账户'].includes(remote.kind)?undefined:sync.value?.id
 sync.value=undefined
 pane.value='远程账户'
}
watch(()=>props.account.available.remote,account=>{
 if(!resumeFactor.value||!account||account.needsLogin||!['New API','sub2api 账户'].includes(account.kind))return
 const group=rows.value.find(g=>g.id===resumeFactor.value)
 resumeFactor.value=undefined
 if(group){pane.value='价格组';sync.value=group}
})
const nextGroup=computed(()=>rows.value.find(g=>g.id===queue.value[0]))
let disposed=false
onUnmounted(()=>{disposed=true;queue.value=[]})
async function continueBinding(){
 if(binding.value||disposed)return
 binding.value=true
 try{
  while(queue.value.length&&!disposed){
   const group=queue.value[0]
   if(!await bind(group)||disposed)return
   queue.value.shift()
   if(linkAfterKey.value){
    sync.value=rows.value.find(g=>g.id===group)
    if(sync.value)return
   }
  }
 }finally{binding.value=false}
}
async function finishFactor(){
 sync.value=undefined
 await nextTick()
 if(queue.value.length)await continueBinding()
}
async function confirmClear(){if(await ask('解除分组密钥？自动选组和复用这把密钥的余额查询将停止。'))void save('clearKey',{group:draft.groupId})}
const affected=computed(()=>state.sources.filter(s=>s.version===draft.expected||s.manualGroups?.includes(draft.groupId)||catalog.routes[s.name]?.includes(draft.groupId)).map(s=>s.name))
const saving=ref(false)
async function publish(){
 if(saving.value)return
 const groups=batch.value?entries.value:[{group:draft.group,factor:draft.factor}]
 if(!groups.length||groups.length>100){error.value='每批请填写 1 至 100 个分组';return}
 if(groups.some(g=>!g.group||g.group.length>256||g.factor.length>36||!/^\d*\.?\d+$/.test(g.factor)||Number(g.factor)>10000)){error.value='请检查分组名和倍率（0 至 10000），每行填写名称或名称,倍率';return}
 if(new Set(groups.map(g=>g.group)).size!==groups.length){error.value='批次内分组名称重复';return}
 if(groups.some(g=>rows.value.some(x=>x.id!==draft.groupId&&x.name===g.group))){error.value='已有同名价格组';return}
 const addKey=draft.key,remote=draft.remote
 saving.value=true
 try{
  const overrides=Object.fromEntries(draft.quotes)
  const ids=batch.value?await call<string[]>('createGroups',{provider:id,groups,overrides}):
   [(await call<{groupId:string}>('publish',{...groups[0],expected:draft.expected,models:Object.keys(overrides),overrides,groupId:draft.groupId||null,provider:id})).groupId]
  closeEditor();await refresh();toast(batch.value?'已创建 '+ids.length+' 个价格组':'已保存价格组，既有费用不变')
  if(addKey&&!disposed){queue.value=ids;linkAfterKey.value=remote;await continueBinding()}
 }catch(e){if(e instanceof Error)error.value=e.message}
 finally{saving.value=false}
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
 <div class="subnav"><button v-for="n in ['价格组','远程账户']" :aria-pressed="pane===n" @click="pane=n;resumeFactor=undefined">{{n}}</button></div>
 <div class="row wrap"><button class="plain" :disabled="ownLogin" @click="openProfile"><Icon name="settings" :size="15"/>管理供应商</button>
 <template v-if="pane==='价格组'">
  <button class="plain" v-if="archived||catalog.groups.some(g=>g.provider===id&&g.state==='archived')" @click="archived=!archived">{{archived?'返回在用分组':'已归档'}}</button>
  <button v-if="!archived" @click="edit(undefined,true)">批量创建分组</button>
  <button v-if="!archived" class="primary" @click="edit()"><Icon name="plus"/>创建分组</button>
 </template></div>
</div>
<section v-if="pane==='价格组'" class="panel">
 <div v-if="queue.length&&!binding&&!sync" class="row wrap">
  <small>已保存分组，剩余 {{queue.length}} 个待绑定</small>
  <button v-if="nextGroup" @click="continueBinding">继续绑定 · {{nextGroup.name}}</button>
  <button class="link" @click="queue.shift()">跳过本组</button>
  <button class="link" @click="queue=[]">结束绑定</button>
 </div>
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
<Sheet v-if="editor" :locked="saving" :title="batch?'批量创建分组':draft.groupId?'编辑价格组':'创建分组'" @close="closeEditor">
 <form class="stack" @submit.prevent="publish">
  <template v-if="batch">
   <label>分组列表 · {{entries.length}} / 100
    <textarea rows="4" required autofocus v-model="lines" aria-label="分组列表" placeholder="标准组&#10;加速组,1.5&#10;优惠组,0.8"></textarea>
   </label>
   <small>每行一个分组，可用逗号或制表符附上倍率。未填写倍率时使用默认值。各组复制同一份模型报价，之后可独立编辑。</small>
  </template>
  <div class="fields"><label v-if="!batch">分组名称<input required maxlength="256" v-model.trim="draft.group" autofocus/></label><label>{{batch?'默认倍率（下方按此预览）':'统一倍率'}}<input maxlength="36" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" required v-model="draft.factor" :readonly="catalog.links.some(l=>l.groupId===draft.groupId&&l.enabled)"/></label></div>
  <div class="row wrap"><label class="check"><input type="checkbox" v-model="draft.key"/>保存后{{rows.find(g=>g.id===draft.groupId)?.mask?'更换':'绑定'}} API Key（选填）</label>
  <button type="button" class="link" v-if="rows.find(g=>g.id===draft.groupId)?.mask" @click="confirmClear">解除密钥</button></div>
  <label v-if="draft.key" class="check"><input type="checkbox" v-model="draft.remote"/>绑定 API Key 后继续关联远程倍率分组</label>
  <small v-if="batch&&draft.key">按列表顺序逐组绑定。取消时保留已建分组，可稍后继续。</small>
  <GroupModels :models="pool" :categories="categories" :currency="currency" :factor="draft.factor" :quotes="draft.quotes"/>
  <small v-if="affected.length">{{affected.join('、')}} 正在使用此组。保存后新用量按本组新报价计费，历史费用不变。</small>
  <button class="primary" :disabled="saving">{{batch?'批量保存价格组':'保存价格组'}}</button>
 </form>
</Sheet>
<FactorSettings v-if="sync" :key="sync.id" :group="sync" :account="account" @close="sync=undefined" @saved="finishFactor" @bind="manageAccount"/>
</template>
<style scoped>.sync-status{max-width:170px;white-space:normal;overflow-wrap:anywhere}</style>
