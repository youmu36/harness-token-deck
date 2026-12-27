<script setup lang="ts">
import {ref,computed} from 'vue'
import {type Quote,type Model,money,blank,columns,labels,priceUnit} from './store'
import QuoteFields from './QuoteFields.vue'
import Sheet from './Sheet.vue'
const props=defineProps<{models:Model[];categories:string[];currency:string;factor:string;quotes:Map<string,Quote>}>()
const importing=ref(false),query=ref(''),checked=ref<string[]>([])
const editing=ref<{name:string;quote:Quote}>()
const available=computed(()=>props.models.filter(m=>(m.category+' '+m.name).toLowerCase().includes(query.value.toLowerCase())&&!props.quotes.has(m.name)))
const companies=computed(()=>{
 const sections=new Map(props.categories.map(c=>[c,[] as Model[]]))
 for(const model of available.value)sections.get(model.category)?.push(model)
 return [...sections].filter(([,models])=>models.length)
})
const pending=computed(()=>Array.from(props.quotes).filter(([,q])=>[q.above,q.peak,...(q.additional??[]).map(s=>s.prices)].some(r=>r&&columns.some(k=>r[k]==null||r[k]===''))))
function fromPool(m:Model):Quote {
 const q:Quote=m.quote?JSON.parse(JSON.stringify(m.quote)):{currency:props.currency,prices:blank(),unit:1000000,final:false}
 if(q.currency!==props.currency){q.currency=props.currency;q.prices=blank();q.final=false
  if(q.above)q.above=blank()
  if(q.peak)q.peak=blank()
  for(const step of q.additional??[])step.prices=blank()
 }
 return q
}
function open(){
 checked.value=[];query.value='';importing.value=true
}
function add(){
 for(const m of props.models)if(checked.value.includes(m.name)&&!props.quotes.has(m.name))props.quotes.set(m.name,fromPool(m))
 importing.value=false
}
function toggle(models:Model[]){
 const names=models.map(m=>m.name)
 checked.value=names.every(n=>checked.value.includes(n))?checked.value.filter(n=>!names.includes(n)):[...new Set([...checked.value,...names])]
}
function update(){
 if(!editing.value)return
 const {name,quote}=editing.value
 props.quotes.set(name,JSON.parse(JSON.stringify(quote),(_,v)=>v===''?null:v))
 editing.value=undefined
}
function price(v:string|null,final:boolean){
 if(v==null)return '—'
 if(final)return money(v,props.currency)
 if(!/^\d*\.?\d+$/.test(props.factor)||props.factor.length>36||!/^\d*\.?\d+$/.test(v))return '—'
 const [a,b='']=v.split('.'),[c,d='']=props.factor.split('.')
 const places=b.length+d.length
 const product=(BigInt(a+b)*BigInt(c+d)).toString().padStart(places+1,'0')
 return money(places?product.slice(0,-places)+'.'+product.slice(-places):product,props.currency)
}
</script>
<template>
<div class="spread wrap"><b>可用模型 · {{quotes.size}} 个</b><button type="button" @click="open">从模型池导入</button></div>
<div v-if="quotes.size" class="table">
 <table><thead><tr><th>模型 / 计价单位</th><th v-for="n in labels">{{n}}</th><th>操作</th></tr></thead>
 <tbody><tr v-for="[name,q] in quotes" :key="name">
  <th :title="name">{{name}}<small>{{currency}} / {{priceUnit(q.unit)}} · {{q.final?'最终价':factor+'×'}} {{q.above?'阶梯':''}} {{q.peak||q.peakFactor!=null?'峰谷':''}}</small>
  <small v-if="pending.some(([n])=>n===name)" class="warning">待填阶梯或峰谷价</small><small v-else-if="columns.some(k=>q.prices[k]==null)" class="warning">部分单价未知</small></th>
  <td v-for="k in columns"><small v-if="!q.final">{{money(q.prices[k],currency)}}</small>{{price(q.prices[k],q.final)}}</td>
  <td><button type="button" class="link" @click="editing={name,quote:JSON.parse(JSON.stringify(q))}">改价</button>
  <button type="button" class="plain" @click="quotes.delete(name)">移除</button></td>
 </tr></tbody></table>
</div>
<small v-if="!quotes.size">尚未导入模型，空组仅记录用量。</small>
<small v-else>上方为原价，下方为组内实价。空价表示未知，最终价不再乘倍率。组内改价不会修改模型池。</small>
<small class="warning" v-if="pending.length">请为 {{pending.length}} 个模型填写阶梯或峰谷价格，或在「改价」中取消相应规则。</small>
<Teleport to="body">
 <Sheet v-if="importing" title="从模型池导入" @close="importing=false">
  <div class="row wrap"><input v-model.trim="query" type="search" placeholder="搜索公司或模型" autofocus/>
   <button v-if="available.length" class="link" @click="toggle(available)">{{available.every(m=>checked.includes(m.name))?'取消全选':'全选当前结果'}}</button>
  </div>
  <small>只显示尚未导入的模型。同币种保留阶梯和峰谷报价，不同币种需填写 {{currency}} 报价。</small>
  <div class="choices">
   <details v-for="[name,models] in companies" :key="name" :open="!!query">
    <summary>{{name}} · {{models.length}} 个模型
     <button type="button" class="link" @click.prevent="toggle(models)">{{models.every(m=>checked.includes(m.name))?'取消本组':'全选本组'}}</button>
    </summary>
    <label v-for="m in models" :key="m.name" class="check"><input type="checkbox" v-model="checked" :value="m.name"/><span class="grow">{{m.name}}</span>
     <small>{{!m.quote?'缺基础价':m.quote.currency!==currency?'需换币种报价':[m.quote.final?'最终价':'统一倍率',m.quote.above?'阶梯':'',m.quote.peak||m.quote.peakFactor!=null?'峰谷':''].filter(Boolean).join(' · ')}}</small>
    </label>
   </details>
   <div class="empty" v-if="!available.length">没有可导入的模型</div>
  </div>
  <button class="primary" @click="add" :disabled="!checked.length">导入所选 · {{checked.length}}</button>
 </Sheet>
 <Sheet v-if="editing" :title="editing.name+' · 组内改价'" @close="editing=undefined">
  <form class="stack" @submit.prevent="update">
   <div class="row wrap"><label>计价单位<select v-model="editing.quote.unit"><option v-for="v in [1,1000,1000000]" :value="v">每{{priceUnit(v)}}</option></select></label>
    <button type="button" class="link" v-if="props.models.some(m=>m.name===editing?.name&&m.quote?.currency===currency)" @click="editing.quote=fromPool(props.models.find(m=>m.name===editing?.name)!)">重新载入模型池报价</button>
   </div>
   <QuoteFields :quote="editing.quote" require-special/>
   <button class="primary">应用到本组</button>
  </form>
 </Sheet>
</Teleport>
</template>
<style scoped>
.choices{overflow:auto;max-height:44vh}
.choices summary{cursor:pointer;background:var(--bg);padding:5px 10px;margin:3px 0;border-radius:8px}
.choices summary button{margin-left:12px}
.choices label{border-bottom:1px solid var(--line);padding:12px 4px;cursor:pointer;overflow-wrap:anywhere;font-size:15px}
.choices label:hover{background:var(--bg)}
</style>
