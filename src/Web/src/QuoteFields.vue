<script setup lang="ts">
import {computed} from 'vue'
import {type Quote,blank,columns,labels,priceUnit} from './store'
const props=defineProps<{quote:Quote;requireSpecial?:boolean}>()
const days=['周一','周二','周三','周四','周五','周六','周日']
const hours=Array.from({length:24},(_,i)=>i)
const thresholdK=computed({
 get:()=>props.quote.threshold==null?'':String(props.quote.threshold/1000),
 set:(v:string)=>{props.quote.threshold=v===''?null:Math.round(Number(v)*1000)}
})
function tier(){
 const q=props.quote
 q.above=q.above?null:blank()
 q.threshold=q.above?200000:null
 q.additional=null
}
function schedule(on:boolean){
 const q=props.quote
 q.startMinute=q.endMinute=null
 q.weekdays=on?[1,2,3,4,5,6,7]:null
 q.hours=on?hours.slice(0,8):null
}
const scheduled=computed(()=>!!props.quote.peak||props.quote.peakFactor!=null)
function peak(){
 const q=props.quote
 q.peak=scheduled.value?null:blank()
 q.peakFactor=null
 schedule(!!q.peak)
}
function clock(minute:number){return String(Math.floor(minute/60)).padStart(2,'0')+':'+String(minute%60).padStart(2,'0')}
function toggle(list:number[],n:number){
 if(!list.includes(n))list.push(n)
 else if(list.length>1)list.splice(list.indexOf(n),1)
 list.sort((a,b)=>a-b)
}
</script>
<template>
<div class="rates">
 <div class="spread"><b>基础单价 · {{quote.currency}} / {{priceUnit(quote.unit)}}</b><small>留空表示未知，免费填 0</small></div>
 <div class="fields"><label v-for="(c,i) in columns" :key="c">{{labels[i]}}<input inputmode="decimal" pattern="[0-9]*\.?[0-9]+" placeholder="未知" v-model="quote.prices[c]"/></label></div>
</div>
<details :open="!!(quote.above||scheduled)">
 <summary>高级计价 · 阶梯与峰谷</summary>
 <label class="check"><input type="checkbox" v-model="quote.final"/>已含倍率，按最终价计费</label>
 <div class="rule">
  <button type="button" @click="tier">{{quote.above?'移除':'添加'}}整笔阶梯</button>
  <template v-if="quote.above">
   <div class="row wrap"><label>基础价输入上限（k Token）<input type="number" min="0" max="1000000000" step="0.001" v-model="thresholdK" required/></label>
    <div><button type="button" v-for="n in [200,272]" :aria-pressed="quote.threshold===n*1000" @click="quote.threshold=n*1000">{{n}}k</button></div>
   </div>
   <small>1k = 1,000 Token。单次总输入（含缓存）不超过 {{(quote.threshold??0).toLocaleString()}} Token 时用基础价，超过后整笔按下方单价计费。</small>
   <div class="fields"><label v-for="(c,i) in columns" :key="c">{{labels[i]}}<input inputmode="decimal" pattern="[0-9]*\.?[0-9]+" placeholder="未知" :required="requireSpecial" v-model="quote.above[c]"/></label></div>
   <div v-for="(step,index) in quote.additional" :key="index" class="rule">
    <div class="row"><label>超过以下输入量时换价（Token）<input type="number" min="1" max="1000000000000" step="1" required v-model.number="step.threshold"/></label>
     <button type="button" @click="quote.additional?.splice(index,1)">移除此档</button></div>
    <div class="fields"><label v-for="(c,i) in columns" :key="c">{{labels[i]}}<input inputmode="decimal" pattern="[0-9]*\.?[0-9]+" placeholder="未知" :required="requireSpecial" v-model="step.prices[c]"/></label></div>
   </div>
  </template>
 </div>
 <div class="rule">
  <button type="button" @click="peak">{{scheduled?'移除':'添加'}}峰谷价格</button>
  <template v-if="scheduled">
   <template v-if="quote.weekdays&&quote.hours">
    <div class="spread"><b>适用星期</b><div><button type="button" class="link" @click="quote.weekdays=[1,2,3,4,5]">周一至周五</button><button type="button" class="link" @click="quote.weekdays=[6,7]">周末</button><button type="button" class="link" @click="quote.weekdays=[1,2,3,4,5,6,7]">每天</button></div></div>
    <div class="picks weekdays"><button type="button" v-for="(day,i) in days" :aria-pressed="quote.weekdays.includes(i+1)" @click="toggle(quote.weekdays!,i+1)">{{day}}</button></div>
    <div class="spread"><b>适用小时 · 账务时间</b><div><button type="button" class="link" @click="quote.hours=[...hours]">全天</button><button type="button" class="link" @click="quote.hours=[0,1,2,3,4,5,6,7]">00:00 至 08:00 前</button></div></div>
    <div class="picks hours"><button type="button" v-for="h in hours" :aria-label="h+' 时'" :aria-pressed="quote.hours.includes(h)" @click="toggle(quote.hours!,h)">{{String(h).padStart(2,'0')}}</button></div>
    <small>按请求完成时间判断。选中 09 表示 09:00 至 10:00 前，星期和小时可多选，各至少保留一项。</small>
   </template>
   <div v-else>每天 {{clock(quote.startMinute!)}} 至 {{clock(quote.endMinute!)}}（不含结束时间）<button type="button" @click="schedule(true)">改为按星期和小时选择</button></div>
   <label v-if="quote.peakFactor!=null">分时倍率（按所选时段内每笔请求命中的档位计算）
    <input required inputmode="decimal" pattern="[0-9]*\.?[0-9]+" v-model="quote.peakFactor"/>
   </label>
   <small v-else>所选时段优先使用下方单价，其他时间按基础价或阶梯价计费。</small>
   <div v-if="quote.peak" class="fields"><label v-for="(c,i) in columns" :key="c">{{labels[i]}}<input inputmode="decimal" pattern="[0-9]*\.?[0-9]+" placeholder="未知" :required="requireSpecial" v-model="quote.peak[c]"/></label></div>
  </template>
 </div>
</details>
</template>
<style scoped>
details{padding:12px 14px;border:1px solid var(--line);border-radius:10px}
summary,.rates,.rule{font-size:13px}
.rule{margin-top:8px;border-top:1px solid var(--line);padding-top:6px}
.fields{grid-template-columns:repeat(4,minmax(0,1fr));gap:10px;margin-top:10px}
.rule small{margin:8px 0;line-height:1.65}
.picks{display:grid;gap:4px}
.weekdays{grid-template-columns:repeat(7,1fr)}
.hours{grid-template-columns:repeat(12,1fr)}
.picks button{margin:0;padding:4px;min-height:32px;font-variant-numeric:tabular-nums}
.rule [aria-pressed=true]{border-color:var(--accent);color:var(--accent);background:var(--soft)}
@media(max-width:750px){.hours{grid-template-columns:repeat(6,1fr)}.fields{grid-template-columns:repeat(2,1fr)}}
</style>
