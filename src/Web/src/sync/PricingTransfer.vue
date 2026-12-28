<script setup lang="ts">
import { computed, ref, shallowRef, watch } from 'vue'
import { call, catalog, cloudRevision, columns, date, error, hidden, labels, money, priceUnit, refresh, toast,
  wallets, type Quote, type Rates } from '../store'
import { ask } from '../confirm'
import { useRead } from '../useRead'
import type { Status } from './cloud'

type Source = {device:string;lineage:string;id:string;alias:string;uploadedAt:number}
type Group = {name:string;factor:string;quotes:Record<string,Quote>}
type Supplier = {name:string;currency:string;groups:Group[]}
type Model = {name:string;category:string;quote:Quote|null}
type Preview = {id:string;prices:{models:Model[];suppliers:Supplier[];offset:number};targets:(string|null)[];existing:string[]}
const props=defineProps<{status:Status}>()
defineEmits<{settings:[]}>()
const {read,data:sources,loading}=useRead<Source[]>('pricingSources')
const preview=shallowRef<Preview>()
const source=ref(''),busy=ref(false),replace=ref(false)
const checked=ref<string[]>([]),groups=ref<string[][]>([]),targets=ref<(string|null)[]>([])
const active=computed(()=>wallets.value.filter(w=>w.provider.state==='active'))
const total=computed(()=>groups.value.reduce((n,g)=>n+g.length,0))
const existing=computed(()=>new Set(preview.value?.existing))
const sameGroup=(index:number,name:string)=>catalog.groups.some(g=>g.provider===targets.value[index]&&g.name===name&&g.state==='active')
function describe(q:Quote|null) {
  if(!q)return '未定价'
  const rates=(r:Rates)=>columns.map(k=>money(r[k],q.currency)).join(' / ')
  const lines=[q.currency+' / '+priceUnit(q.unit)+' · '+rates(q.prices)+(q.final?' · 最终价':'')]
  if(q.above)lines.push('输入 > '+q.threshold+' · '+rates(q.above))
  for(const step of q.additional??[])lines.push('输入 > '+step.threshold+' · '+rates(step.prices))
  if(q.peak||q.peakFactor!=null){
    const clock=(n:number)=>[Math.floor(n/60),n%60].map(x=>String(x).padStart(2,'0')).join(':')
    const when=q.hours&&q.weekdays?'周'+q.weekdays.map(d=>'一二三四五六日'[d-1]).join('、')+' '+q.hours.join('、')+' 时':
      clock(q.startMinute!)+' 至 '+clock(q.endMinute!)
    lines.push(when+' · '+(q.peak?rates(q.peak):q.peakFactor+'×'))
  }
  return lines.join('\n')
}
watch([cloudRevision,hidden],()=>{
  preview.value=undefined
  if(!hidden.value) void read({},rows=>{
    if(!rows.some(s=>s.id===source.value)) source.value=rows[0]?.id??''
    return true
  })
},{immediate:true})
async function show(){
  const selected=sources.value?.find(s=>s.id===source.value)
  if(!selected||busy.value)return
  busy.value=true
  error.value=''
  try{
    const result=await call<Preview>('syncPreviewPricing',selected)
    targets.value=result.targets.slice()
    checked.value=result.prices.models.filter(m=>!result.existing.includes(m.name)).map(m=>m.name)
    groups.value=result.prices.suppliers.map((s,i)=>s.groups.filter(g=>!sameGroup(i,g.name)).map(g=>g.name))
    replace.value=false
    preview.value=result
  }finally{busy.value=false}
}
async function apply(){
  const plan=preview.value
  if(!plan||busy.value)return
  const suppliers=groups.value.map((names,index)=>({index,provider:targets.value[index],groups:names})).filter(s=>s.groups.length)
  const args={id:plan.id,models:checked.value,suppliers,replace:replace.value}
  const message='已选择 '+checked.value.length+' 个模型和 '+total.value+' 个价格组。'+
    (replace.value?'同名报价和组内设置将被替换，可能影响后续计费。':'保留已有报价和同名价格组。')+'历史用量不会重算。'
  if(!await ask(message,'确认导入计价设置','确认导入') || preview.value!==plan)return
  busy.value=true
  error.value=''
  try{
    await call('syncImportPricing',args)
    preview.value=undefined
    cloudRevision.value++
    await refresh()
    toast('已导入计价设置，调用密钥和来源选组需在本机配置')
  }finally{busy.value=false}
}
</script>
<template>
  <section class="panel stack">
    <div class="spread wrap">
      <h2>模型池与供应商价格组</h2>
      <button @click="$emit('settings')">{{status.identity?.settings.pricing?'本机上传已开启':'设置本机上传'}}</button>
    </div>
    <small>上传模型分类、原价、组内报价及当时的倍率。导入只使用选中设备的快照，不带密钥、网址、自动倍率关联或登录信息。</small>
    <div v-if="sources?.length" class="row wrap">
      <label>来源设备<select v-model="source" @change="preview=undefined" :disabled="busy">
        <option v-for="s in sources" :key="s.id" :value="s.id">{{s.alias}} · {{s.device.slice(0,6)}} · {{date(s.uploadedAt,true)}}</option>
      </select></label>
      <button :disabled="busy||status.busy" @click="show">预览计价设置</button>
    </div>
    <p v-else class="empty">{{loading?'正在查找快照…':'暂无其他设备的计价快照。请在来源设备开启计价设置上传并完成一次同步。'}}</p>
  </section>
  <section v-if="preview" class="panel stack">
    <div class="spread wrap">
      <h2>模型池 · {{preview.prices.models.length}}</h2>
      <button class="link" @click="checked=checked.length===preview.prices.models.length?[]:preview.prices.models.map(m=>m.name)">
        {{checked.length===preview.prices.models.length?'取消全选':'选择全部模型'}}</button>
    </div>
    <small>单价依次为{{labels.join('、')}}。阶梯和分时规则随报价导入。来源账务时区 UTC {{preview.prices.offset/60}}。</small>
    <div class="choices stack">
      <label class="check" v-for="m in preview.prices.models" :key="m.name">
        <input type="checkbox" v-model="checked" :value="m.name"/>
        <span>{{m.name}} · {{m.category}}{{existing.has(m.name)?' · 本机已有报价':''}}<small>{{describe(m.quote)}}</small></span>
      </label>
    </div>
    <h2>供应商价格组 · {{total}} 组选中</h2>
    <small>请核对每个供应商的本机目标。新建供应商时初始余额为零。需要恢复云端收支时，可先到「钱包管理」恢复，再导入价格组。</small>
    <div v-for="(s,i) in preview.prices.suppliers" :key="i" class="review stack">
      <div class="spread wrap">
        <b>{{s.name}} · {{s.currency}}</b>
        <label>导入至<select v-model="targets[i]">
          <option :value="null">新建同名供应商</option>
          <option v-for="w in active.filter(w=>w.provider.currency===s.currency)" :key="w.provider.id" :value="w.provider.id">{{w.provider.name}}</option>
        </select></label>
      </div>
      <div v-for="g in s.groups" :key="g.name">
        <label class="check"><input type="checkbox" v-model="groups[i]" :value="g.name"/>
          {{g.name}} · {{g.factor}}×{{sameGroup(i,g.name)?' · 已有同名组':''}}
        </label>
        <details><summary>{{Object.keys(g.quotes).length}} 个模型的组内报价</summary>
          <small v-for="(q,name) in g.quotes" :key="name">{{name}} · {{describe(q)}}</small>
        </details>
      </div>
    </div>
    <label class="check"><input type="checkbox" v-model="replace"/>替换所选同名报价和价格组（默认跳过已有报价和同名组）</label>
    <small>缺少的组内模型会加入模型池，未选的模型原价不会导入。自动倍率同步中的分组需先暂停才可改倍率。</small>
    <div class="spread wrap">
      <span>{{checked.length}} 个模型 · {{total}} 个价格组</span>
      <button class="primary" :disabled="busy||status.busy||(!checked.length&&!total)" @click="apply">导入所选设置</button>
    </div>
  </section>
</template>
<style scoped>
.choices{max-height:36vh;overflow:auto}
.choices small,details small{white-space:pre-line}
.stack{overflow-wrap:anywhere}
select{max-width:100%}
</style>
