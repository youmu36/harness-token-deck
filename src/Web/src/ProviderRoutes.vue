<script setup lang="ts">
import Icon from './Icon.vue'
import {useRead} from './useRead'
import {computed,ref,watch} from 'vue'
import {save,groupPrice,label,hidden,current,date} from './store'
import {ask} from './confirm'
import Sheet from './Sheet.vue'
type Route={reference:number|null;tag:string;groupId:string|null;matched:string|null;notice:string|null;modified:number;since:number;until:number|null;previous:{group:string;since:number;until:number}|null}
const props=defineProps<{name:string;notice:string|null}>()
const query=useRead<Route[]>('routes')
const rows=computed(()=>query.data.value??[])
const open=ref(false)
watch([open,()=>props.name,()=>current.value?.revision,hidden],()=>{
 if(hidden.value||!open.value){query.cancel();return}
 return query.read({name:props.name})
},{immediate:true})
async function confirmKey(row:Route){
 if(await ask('确认「'+row.tag+'」的请求密钥编号 '+row.reference+' 对应「'+label(groupPrice(row.matched!))+'」？此后可用于同一来源的匹配和手选纠错。'))
  await save('confirmReference',{name:props.name,tag:row.tag,number:row.reference,group:row.matched},'已确认凭据引用')
}
async function clear(row:Route){
 if(await ask('解除旧绑定「'+label(groupPrice(row.groupId!))+'」？后续按本机密钥识别，历史费用不变。'))
  await save('clearRoute',{name:props.name,tag:row.tag,expected:row.groupId},'旧绑定已解除')
}
</script>
<template>
<button aria-label="识别详情" aria-haspopup="dialog" :title="notice||'查看识别详情'" @click="open=true"><slot/><Icon name="down" :size="14"/></button>
<Sheet v-if="open" :title="name+' · 自动选组'" @close="open=false">
 <p v-if="notice" class="warning">{{notice}}</p>
 <p>在价格组中绑定调用密钥。每笔请求按来源配置、完整密钥和生效时间在本机匹配。日志提供密钥编号时，可确认该编号供后续手选纠错使用。未匹配的用量可手动重算。</p>
 <div v-if="rows.length" class="table"><table>
  <thead><tr><th>来源配置</th><th>供应商 · 价格组</th><th>生效时间</th></tr></thead>
  <tbody><tr v-for="r in rows" :key="r.tag">
   <th>{{r.tag==='!'?'不明确':r.tag|| (name==='Zcode'?'未指定':'默认配置')}}</th>
   <td><span :class="{warning:r.notice}">{{r.notice||(r.matched?label(groupPrice(r.matched)):'等待请求')}}</span>
    <small v-if="r.previous">上次匹配 {{label(groupPrice(r.previous.group))}} · {{date(r.previous.since)}} 至 {{date(r.previous.until)}}</small>
    <button v-if="r.reference&&r.matched" class="link" @click="confirmKey(r)">确认密钥编号 #{{r.reference}}</button>
    <button v-if="r.groupId" class="link" @click="clear(r)">解除旧绑定</button></td>
   <td>{{r.until?'—':date(r.since,true)}}<small v-if="r.modified">配置修改于 {{date(r.modified,true)}}</small></td>
  </tr></tbody>
 </table></div>
 <div v-else class="empty">等待来源提供可识别的请求</div>
</Sheet>
</template>
