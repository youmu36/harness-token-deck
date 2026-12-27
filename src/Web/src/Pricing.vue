<script lang="ts">
import {reactive,ref,computed,watch,onUnmounted,shallowRef} from 'vue'
import {catalog,call,save,priceTab,money,type Model,type Quote,blank,columns,labels,priceUnit} from './store'
const legacy=ref(false)
const destination=ref(''),batch=ref('')
const query=ref(''),groupName=ref(''),todo=ref('')
const draft=reactive({name:'',category:'待分组',quote:{currency:'USD',unit:1000000,prices:blank(),final:false} as Quote})
</script>
<script setup lang="ts">
import {defineAsyncComponent} from 'vue'
import {ask} from './confirm'
import Icon from './Icon.vue'
import Sheet from './Sheet.vue'
import QuoteFields from './QuoteFields.vue'
import PriceImport from './PriceImport.vue'
import LocalModelScan from './LocalModelScan.vue'
const Reprice=defineAsyncComponent(()=>import('./Reprice.vue'))
const editing=ref(false),existing=ref(false),mode=ref<'single'|'bulk'|'local'>('single'),opened=ref(''),rename=ref(''),newName=ref('')
let sequence=0
const preview=shallowRef<{line:number;name:string;category:string;quote:Quote|null;error:string|null}[]>([])
async function validate(){
 const id=++sequence
 const text=batch.value,category=destination.value||null,legacyOrder=legacy.value
 const result=await call<typeof preview.value>('quotes',{text,category,legacyOrder,confirm:false})
 if(sequence===id&&editing.value&&mode.value==='bulk'&&legacyOrder===legacy.value&&batch.value===text&&(destination.value||null)===category)preview.value=result
}
function clearPreview(){sequence++;preview.value=[]}
watch([editing,mode,priceTab],clearPreview,{flush:'sync'})
onUnmounted(clearPreview)
const groups=computed(()=>catalog.categories.map((name,index)=>({
 name,index,items:catalog.models.filter(m=>m.category===name&&m.name.toLowerCase().includes(query.value.trim().toLowerCase())&&(priceTab.value==='模型池'||!m.quote||m.missing>0))
})))
const details=computed(()=>groups.value.filter(g=>(priceTab.value==='未定价模型'||query.value.trim())&&g.items.length))
const members=computed(()=>catalog.models.filter(m=>m.category===opened.value))
const memberSearch=ref('')
const visibleMembers=computed(()=>members.value.filter(m=>m.name.toLowerCase().includes(memberSearch.value.toLowerCase())))
const original=ref('')
const dirty=()=>editing.value&&(!!batch.value.trim()||original.value!==JSON.stringify(draft))
async function discard(){return !dirty()||await ask('放弃尚未保存的报价？')}
async function close(){if(await discard()){editing.value=false;opened.value='';batch.value=''}}
function view(name:string){
 opened.value=name;memberSearch.value=''
 edit(name,members.value[0])
}
async function showMember(m?:Model){
 if(existing.value&&m?.name===draft.name)return
 if(await discard()){
  edit(opened.value,m)
  document.querySelector('.quote-pane')?.scrollTo(0,0)
 }
}
async function manage(name:string|null,order?:number){
 if(!rename.value)return
 if(name===null&&order==null&&!await ask('解散此分组？组内模型将移入待分组。'))return
 if(await save('category',{old:rename.value,name,order})){
  if(opened.value===rename.value&&order==null)opened.value=name||'待分组'
  rename.value=''
 }
}
async function apply(){
 if(await save('quotes',{text:batch.value,category:destination.value||null,legacyOrder:legacy.value,confirm:true},'已更新模型池，已有价格组不变')){
  preview.value=[];batch.value='';editing.value=false
  if(opened.value)view(opened.value)
 }
}
function edit(category:string,m?:Model,grouped=true){
 draft.name=m?.name||'';draft.category=category;draft.quote=m?.quote?JSON.parse(JSON.stringify(m.quote)):{currency:'USD',unit:1000000,prices:blank(),final:false};editing.value=true;existing.value=!!m
 if(!batch.value){destination.value=grouped?category:'';legacy.value=false}
 mode.value=!m&&batch.value?'bulk':'single';clearPreview();original.value=JSON.stringify(draft)
}
async function submit(remove=false){
 const data=JSON.parse(JSON.stringify(draft),(_,v)=>v===''?null:v)
 if(remove){
  if(!await ask('移除「'+draft.name+'」的模型池报价？已导入的价格组和历史费用不变。'))return
  data.quote=null
 }
 if(!existing.value)data.name=draft.name=draft.name.trim().toLowerCase().replace(/[\s_-]+/g,'-').replace(/^-|-$/g,'')
 if(!existing.value&&catalog.models.some(x=>x.name===draft.name.trim())&&!await ask('同名模型已存在，更新此条目？'))return
 if(await save('model',data,remove?'已移除报价':'已保存模型池报价，已有价格组不变')){
  editing.value=false
  if(opened.value)edit(opened.value,members.value.find(m=>m.name===data.name)||members.value[0])
 }
}
</script>
<template>
<Reprice v-if="priceTab==='历史价格重算'" mode="branches"/>
<template v-else>
 <div class="spread wrap">
  <input type="search" placeholder="搜索全部模型" aria-label="搜索模型" v-model="query"/>
  <form v-if="priceTab==='模型池'" class="row wrap" @submit.prevent="save('category',{name:groupName}).then(ok=>{if(ok)groupName=''})">
   <input placeholder="新分组名称" aria-label="新分组" v-model.trim="groupName" required/><button>新建分组</button>
   <PriceImport/>
   <button type="button" class="primary" @click="edit('待分组',undefined,false)"><Icon name="plus"/>添加模型</button>
  </form>
 </div>
 <div v-if="priceTab==='模型池'&&!query.trim()" class="categories">
  <article v-for="g in groups" :key="g.name" class="card category">
   <button class="plain category-title" aria-haspopup="dialog" @click="view(g.name)">
    <span class="spread"><b :title="g.name">{{g.name}}</b><small>{{g.items.length}} 个模型</small></span>
    <span class="examples" v-if="g.items.length">
     <small v-for="m in g.items.slice(0,3)" :key="m.name" :title="m.name">{{m.name}}</small>
    </span>
    <small class="vacant" v-else>暂无模型</small>
   </button>
   <div class="spread">
    <button class="link" aria-haspopup="dialog" @click="view(g.name)">查看<Icon name="arrow" :size="14"/></button>
    <button class="plain" v-if="g.index" @click="rename=g.name;newName=g.name"><Icon name="settings" :size="14"/>管理</button>
    <small v-else>默认分组</small>
   </div>
  </article>
 </div>
 <Reprice v-if="priceTab==='未定价模型'&&todo" :key="todo" :model="todo" mode="missing"/>
 <div v-if="!details.length&&(query.trim()||priceTab==='未定价模型')" class="empty panel">{{query.trim()?'没有匹配的模型':'暂无待补价的模型'}}</div>
 <section v-for="g in details" :key="g.name" class="panel model-group">
  <div class="spread"><h2>{{g.name}} · {{g.items.length}}</h2><button class="link" v-if="priceTab==='模型池'" @click="edit(g.name)"><Icon name="plus"/>添加模型</button></div>
  <div class="empty" v-if="!g.items.length">还没有模型，可手动添加、批量导入或扫描本地。</div>
<div class="table" v-if="g.items.length"><table><thead><tr><th>模型</th><th>计价单位</th><th v-for="n in labels">{{n}}</th><th>未计价</th><th>操作</th></tr></thead>
<tbody><tr v-for="m in g.items"><th :title="m.name">{{m.name}}</th><td>{{m.quote?`${m.quote.currency} / ${priceUnit(m.quote.unit)}`:'缺基础价'}}</td><td v-for="k in columns">{{m.quote?money(m.quote.prices[k],m.quote.currency):'—'}}</td><td>{{m.missing}} 笔</td><td><button class="link" @click="edit(g.name,m)">编辑</button><button class="link" v-if="m.missing&&priceTab==='未定价模型'" @click="todo=m.name">补算</button></td></tr></tbody></table></div>
 </section>
 <Sheet v-if="rename" :title="'管理分组 · '+rename" @close="rename=''">
  <form class="stack" @submit.prevent="manage(newName)">
   <label>分组名称<input v-model.trim="newName" required autofocus/></label>
   <div class="row wrap"><button class="primary" :disabled="newName===rename">保存名称</button>
    <button type="button" :disabled="catalog.categories.indexOf(rename)<=1" @click="manage(null,catalog.categories.indexOf(rename)-1)">上移</button>
    <button type="button" :disabled="catalog.categories.at(-1)===rename" @click="manage(null,catalog.categories.indexOf(rename)+1)">下移</button>
    <button type="button" class="warning" @click="manage(null)">解散至待分组</button>
   </div>
  </form>
 </Sheet>
 <Sheet v-if="editing" class="model-editor" :class="{grouped:opened}" :title="opened?opened+' · 模型报价':existing?'编辑报价':'添加模型'" @close="close">
  <div class="model-workspace">
   <div v-if="opened" class="member-side">
    <button @click="showMember()"><Icon name="plus"/>添加模型</button>
    <input type="search" v-model.trim="memberSearch" placeholder="组内搜索" aria-label="组内搜索"/>
    <div class="members">
     <button type="button" :aria-pressed="existing&&draft.name===m.name" v-for="m in visibleMembers" :key="m.name" @click="showMember(m)">
      <b :title="m.name">{{m.name}}</b><small>{{m.quote?m.quote.currency+' / '+priceUnit(m.quote.unit):'待报价'}}</small>
     </button>
     <small v-if="!visibleMembers.length">{{members.length?'无匹配模型':'还没有模型'}}</small>
    </div>
   </div>
   <div class="stack quote-pane">
  <div class="tabs" v-if="!existing">
    <button :class="{active:mode==='single'}" @click="mode='single'">单个添加</button>
    <button :class="{active:mode==='bulk'}" @click="mode='bulk'">批量导入</button>
    <button :class="{active:mode==='local'}" @click="mode='local'">扫描本地</button>
  </div>
  <LocalModelScan v-if="mode==='local'" :group="opened||destination" @added="opened?view(opened):editing=false"/>
  <template v-else-if="mode==='bulk'">
   <label>导入分组<select v-model="destination" @change="preview=[]"><option value="">自动分组，保留已有归属</option><option v-for="g in catalog.categories">{{g}}</option></select></label>
<div class="stack">
<label class="check"><input type="checkbox" v-model="legacy" @change="preview=[]"/>使用旧版列顺序</label>
<small>每行填写模型、币种、单位、{{legacy?'新增输入、缓存命中、创建缓存、输出':'新增输入、输出、缓存命中、创建缓存'}}。逗号或制表符分隔。{{legacy?'空价均为未知。':'创建缓存留空按 0，其他空价为未知。'}}同名模型会替换现行报价与高级规则。</small>
<textarea v-model="batch" @input="preview=[]" rows="5" :placeholder="legacy?'model,USD,1000000,2,0.2,0,10':'model,USD,1000000,2,10,0.2,0'" aria-label="报价列表"></textarea>
<div class="row"><button @click="validate" :disabled="!batch.trim()">预览报价</button><button @click="apply" class="primary" :disabled="!preview.length||preview.some(x=>x.error)">确认导入</button></div>
<small v-if="preview.length">预览顺序 · {{labels.join(' / ')}}</small><div v-for="r in preview" :key="r.line">第 {{r.line}} 行 · {{r.name}} · {{r.error||r.category}} <span v-if="r.quote">{{r.quote.currency}} / {{r.quote.unit}} · {{columns.map(k=>money(r.quote!.prices[k],r.quote!.currency)).join(' / ')}}</span></div></div>
  </template>
  <form v-else class="stack" @submit.prevent="submit()">
<div class="metadata"><label>模型名称<input required v-model.trim="draft.name" :disabled="existing"/></label><label>分组<select v-model="draft.category"><option v-for="g in catalog.categories">{{g}}</option></select></label><label>币种<select v-model="draft.quote.currency"><option>USD</option><option value="CNY">人民币 CNY</option></select></label><label>计价单位<select v-model="draft.quote.unit"><option v-for="v in [1,1000,1000000]" :value="v">每{{priceUnit(v)}}</option></select></label></div>

   <QuoteFields :key="existing?draft.name:''" :quote="draft.quote"/>
   <div class="row wrap editor-actions"><button class="primary">保存到模型池</button><button type="button" @click="close">{{opened?'关闭':'取消'}}</button><button v-if="existing&&catalog.models.find(m=>m.name===draft.name)?.quote" class="plain warning" type="button" @click="submit(true)">移除现行报价</button></div>
  </form>
   </div>
  </div>
 </Sheet>
</template>
</template>
<style scoped>
.categories{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(220px,100%),1fr));gap:16px}
.category{display:flex;flex-direction:column;padding:16px;min-height:196px}
.category-title{display:block;flex:1;text-align:left;padding:0 2px 12px;width:100%}
.category-title b,.examples small,.members b{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;display:block}
.category-title b{font-size:17px}
.category-title small{flex-shrink:0}
.examples,.vacant{margin-top:16px;display:grid;gap:5px;min-height:74px;align-content:start}
.examples small,.members b,.metadata input{font-size:15px}
.category>.spread{border-top:1px solid var(--line);padding-top:10px;gap:4px}
.category .spread button{font-size:13px;padding-inline:3px}
.model-editor{width:min(790px,92vw)}
.grouped{width:min(1040px,95vw);overflow:auto}
.grouped .model-workspace{display:grid;grid-template-columns:minmax(160px,23%) minmax(0,1fr);gap:20px;height:min(465px,calc(86vh - 126px))}
.member-side{display:grid;grid-template-rows:auto auto 1fr;gap:10px;min-height:0;border-right:1px solid var(--line);padding-right:14px}
.members,.grouped .quote-pane{overflow:auto;overscroll-behavior:contain;min-height:0}
.grouped .quote-pane{padding:3px 10px 3px 3px}
.members button{display:block;text-align:left;width:100%;background:none;border:none;line-height:1.8}
.members button[aria-pressed=true]{background:var(--soft);color:var(--accent)}
.metadata{display:grid;grid-template-columns:minmax(0,1.6fr) minmax(0,1fr) minmax(0,1fr) minmax(0,1fr);gap:10px}
.metadata input:disabled{opacity:1;color:var(--ink);background:var(--bg)}
.editor-actions{position:sticky;bottom:-3px;background:var(--surface);border-top:1px solid var(--line);padding:12px 0 4px}
@media(max-width:980px){.metadata{grid-template-columns:repeat(2,minmax(0,1fr))}}
h2{overflow-wrap:anywhere}
</style>
