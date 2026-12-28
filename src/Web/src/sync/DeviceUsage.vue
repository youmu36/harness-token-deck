<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { amounts, cloudRevision, hidden, names, num, page, pct, publication, state } from '../store'
import { useRead } from '../useRead'
import { useCloud } from './cloud'

type Row = {
  day: string; device: string; model: string; requests: string; tokens: string; input: string; output: string
  read: string; written: string; cacheSamples: string; writeSamples: string; unknown: string; compact: string
  classified: string; breaks: string; largeMisses: string; hitPercent: string | null; tps: string | null
  estimated: boolean; interim: boolean; cost: Record<string,string>
}
const { status } = useCloud(true)
const { read, data, loading, cancel } = useRead<{ total: Row; rows: Row[]; models: string[]; count: number }>('deviceUsage')
const first = ref(''), last = ref(''), device = ref(''), source = ref(''), model = ref(''), history = ref('')
const group = ref('day'), index = ref(0)
const total = computed(() => data.value?.total)
const count = (s: string) => BigInt(s).toLocaleString('zh-CN')
const tps = (row: Row) => (row.estimated ? '≈ ' : '') + num(row.tps,1)
const alias = (id: string) => id === status.value?.identity?.device ? '本机' :
  (status.value?.devices.find(d=>d.device===id)?.alias || '其他设备') + ' · ' + id.slice(0,6)
watch([device,source,history,first,last],()=>{model.value=''})
const invalid = computed(()=>!!last.value && first.value>last.value)
watch([first,last,device,source,history,model,group,cloudRevision],()=>index.value=0)
watch([first,last,device,source,history,model,group,index,publication,cloudRevision,hidden,()=>status.value?.identity?.space],()=>{
  if (!status.value?.identity || hidden.value || invalid.value) return cancel()
  void read({ first:first.value||null, last:last.value||null, device:device.value||null, source:source.value||null,
    model:model.value||null, history:history.value===''?null:history.value==='history', group:group.value, page:index.value })
},{immediate:true})
</script>
<template>
  <section v-if="status && !status.connected" class="panel stack">
    <h2>按设备查看日用量</h2>
    <p>连接同一个 OneDrive 空间，在用量来源设备开启日用量上传。</p>
    <div><button class="primary" @click="page=names[4]">前往跨设备汇总</button></div>
  </section>
  <template v-else-if="status?.identity">
    <section class="panel stack">
      <div class="spread wrap">
        <h2>设备用量</h2>
        <div class="subnav">
          <button v-for="(label,key) in {day:'逐日对照',device:'按设备',model:'按模型'}" :key="key"
            :aria-pressed="group===key" @click="group=key">{{ label }}</button>
        </div>
      </div>
      <div class="fields">
        <label>设备<select v-model="device"><option value="">全部设备</option>
          <option :value="status.identity.device">本机 · {{status.identity.settings.alias}}</option>
          <option v-for="d in status.devices" :key="d.lineage" :value="d.device">{{alias(d.device)}}</option>
        </select></label>
        <label>来源<select v-model="source"><option value="">全部来源</option>
          <option v-for="s in state.sources" :key="s.name">{{s.name}}</option>
        </select></label>
        <label>模型<select v-model="model"><option value="">全部模型</option>
          <option v-for="m in data?.models" :key="m">{{m}}</option>
        </select></label>
        <label>记录类型<select v-model="history"><option value="">含历史补采</option><option value="live">仅实时</option><option value="history">仅历史补采</option></select></label>
        <label>开始日期<input type="date" v-model="first" :max="last" /></label>
        <label>结束日期<input type="date" v-model="last" :min="first" /></label>
      </div>
      <div class="spread wrap">
        <small>本机取已发布用量，其他设备取最近同步的共享范围。按来源设备账务日归属，费用沿用记录时的计价结果。</small>
        <button v-if="first||last||model||source||history||device" class="link" @click="first=last=model=source=history=device=''">清空筛选</button>
      </div>
      <small v-if="invalid" class="warning">开始日期不能晚于结束日期。</small>
      <small v-else-if="!status.devices.length">尚未收到其他设备的数据。请在来源设备的「管理同步」勾选日用量，并在两端同步。</small>
    </section>
    <section v-if="loading" class="panel" role="status">正在汇总设备用量…</section>
    <section v-else-if="total && data" class="panel stack">
      <div class="fields counters">
        <div><small>Token</small><strong>{{count(total.tokens)}}</strong></div>
        <div><small>估算成本</small><strong>{{amounts(total.cost)}}</strong></div>
        <div><small>请求</small><strong>{{count(total.requests)}}</strong></div>
        <div><small>缓存命中率</small><strong>{{pct(total.hitPercent)}}</strong></div>
        <div><small>平均 TPS</small><strong>{{tps(total)}}</strong></div>
      </div>
      <small v-if="total.unknown!=='0'" class="warning">{{count(total.unknown)}} 笔未定价，成本仅含已知金额。</small>
      <small v-if="total.interim">带 * 的行包含尚未结束或未完成汇总的账务日。</small>
      <div v-if="data.rows.length" class="table">
        <table>
          <thead><tr><th v-if="group==='day'">账务日</th><th>{{group==='model'?'模型':'设备'}}</th>
            <th>Token</th><th>估算成本</th><th>TPS</th><th>命中率</th><th>请求</th><th>输入</th><th>输出</th>
            <th>缓存读取</th><th>缓存写入</th><th>压缩</th><th>断缓存</th><th>大额未命中</th><th>未定价</th></tr></thead>
          <tbody><tr v-for="r in data.rows" :key="r.day+r.device+r.model">
            <th v-if="group==='day'">{{r.day}}</th>
            <th>{{group==='model'?r.model||'未共享模型名':alias(r.device)}}{{r.interim?' *':''}}</th>
            <td>{{count(r.tokens)}}</td><td>{{amounts(r.cost)}}</td><td>{{tps(r)}}</td><td>{{pct(r.hitPercent)}}</td>
            <td>{{count(r.requests)}}</td><td>{{count(r.input)}}</td><td>{{count(r.output)}}</td>
            <td>{{r.cacheSamples==='0'?'—':count(r.read)}}</td><td>{{r.writeSamples==='0'?'—':count(r.written)}}</td>
            <td>{{count(r.compact)}}</td><td>{{r.classified==='0'?'—':count(r.breaks)}}</td>
            <td>{{r.classified==='0'?'—':count(r.largeMisses)}}</td><td>{{count(r.unknown)}}</td>
          </tr></tbody>
        </table>
      </div>
      <p v-else class="empty">当前范围没有已同步的日用量。</p>
      <div class="spread wrap">
        <small>输入已包含缓存读取。命中率按有缓存记录的输入计算，TPS 按输出量和计时汇总。≈ 表示含估算。</small>
        <div v-if="data.count>31 || index" class="row">
          <button :disabled="!index" @click="index--">上一页</button>
          <span>{{index+1}} / {{Math.ceil(data.count/31)}}</span>
          <button :disabled="(index+1)*31>=data.count" @click="index++">下一页</button>
        </div>
      </div>
    </section>
  </template>
</template>
<style scoped>
.fields{grid-template-columns:repeat(auto-fit,minmax(148px,1fr))}
.counters strong{font-size:18px;font-variant-numeric:tabular-nums}
.table{overflow:auto;max-width:100%}
th,td{white-space:nowrap}
</style>
