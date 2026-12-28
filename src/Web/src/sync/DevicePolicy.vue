<script setup lang="ts">
import { computed, ref } from 'vue'
import { date, state } from '../store'
import { ask } from '../confirm'
import Sheet from '../Sheet.vue'
import type { Status } from './cloud'
const props = defineProps<{ status: Status; busy: boolean }>()
const emit = defineEmits<{ close: []; apply: [string, object] }>()
const selected = ref(props.status.devices[0]?.lineage)
const device = computed(() => props.status.devices.find(d => d.lineage === selected.value))
const excluded = computed(() => props.status.exclusions.filter(x => x.lineage === selected.value))
const source = ref(state.sources[0]?.name)
const first = ref(''), last = ref(''), through = ref('')
async function retire() {
  const current = device.value
  if (!current || !through.value) return
  if (await ask('本机只计入这台旧设备截止所选日期的汇总。旧设备仍可独立记账，云端文件不会删除。','确认接管范围','保留截止日及以前'))
    emit('apply', 'syncRetire', { device: current.device, lineage: current.lineage, through: through.value })
}
</script>
<template>
  <Sheet title="设备和重复来源" @close="emit('close')">
    <label>其他设备<select v-model="selected">
      <option v-for="d in status.devices" :key="d.lineage" :value="d.lineage">{{ d.alias }} · {{ d.device.slice(0,6) }}</option>
    </select></label>
    <template v-if="device">
      <small>上次发布 {{ date(device.uploadedAt, true) }}{{ device.retired ? ' · 已接管，保留至 ' + device.through : '' }}</small>
      <form class="stack" @submit.prevent="emit('apply','syncExclude',{device:device.device,lineage:device.lineage,source,first,last,exclude:true})">
        <h2>排除重复采集的用量</h2>
        <small>仅影响本机报表及钱包中的用量估算。不同电脑使用了同一份日志时，选择重复的来源和日期。资金流水不受影响。</small>
        <div class="fields">
          <label>来源<select v-model="source"><option v-for="s in state.sources" :key="s.name">{{ s.name }}</option></select></label>
          <label>首日<input type="date" v-model="first" required /></label>
          <label>末日<input type="date" v-model="last" :min="first" required /></label>
        </div>
        <button :disabled="busy || !source">排除此范围</button>
        <div class="spread" v-for="row in excluded" :key="row.source+row.first+row.last">
          <span>{{ row.source }} · {{ row.first }} 至 {{ row.last }}</span>
          <button type="button" :disabled="busy" @click="emit('apply','syncExclude',{...row,exclude:false})">恢复计入</button>
        </div>
      </form>
      <form class="stack" @submit.prevent="retire">
        <h2>接管旧设备</h2>
        <small>适用于换机或恢复账本。接管范围影响本机查看的所有钱包，请先核对重复日期。</small>
        <div class="spread wrap">
          <label>旧设备保留至<input type="date" required v-model="through" /></label>
          <button :disabled="busy || !through">设置截止日</button>
        </div>
      </form>
    </template>
  </Sheet>
</template>
