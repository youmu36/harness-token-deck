<script lang="ts">
import type { UsagePreferences } from './usage/useUsageReport'
const preferences: Record<string, UsagePreferences> = {}
</script>
<script setup lang="ts">
import ManualGroups from './ManualGroups.vue'
import { defineAsyncComponent, computed, ref, reactive, nextTick } from 'vue'
import {
  changing,
  error,
  tab,
  walletId,
  state,
  source,
  current,
  scan,
  now,
  save,
  locate,
  label,
  page,
  type Version
} from './store'
import { useUsageReport } from './usage/useUsageReport'
import { useSessionMonitor } from './usage/useSessionMonitor'
import { useDisplayedGroups } from './usage/useDisplayedGroups'
import DisplayPicker from './DisplayPicker.vue'
import SessionPicker from './SessionPicker.vue'
import Metrics from './Metrics.vue'
import Icon from './Icon.vue'
import Breakdown from './Breakdown.vue'
import MinuteBars from './MinuteBars.vue'
const SessionDetails = defineAsyncComponent(() => import('./SessionDetails.vue'))
const Reprice = defineAsyncComponent(() => import('./Reprice.vue'))
const ProviderRoutes = defineAsyncComponent(() => import('./ProviderRoutes.vue'))
const key = source.value,
  p = reactive<UsagePreferences>((preferences[key] ??= { rolling: false, hours: false, providers: [] }))
const { report, fixed, minute } = useUsageReport(key, p)
const { monitor, recent, readMinute } = useSessionMonitor(key, p, minute)
const { autoReason, sessions, displayGroups, pinned, unknown, accounts } = useDisplayedGroups(key, p, monitor)
const remaining = computed(() => Math.min(30, Math.max(0, Math.ceil((state.scan.deadline - now.value) / 1000))))
function caption(v: Version) {
  return label(v) + ' · ' + v.factor + '×'
}
async function autoChange(e: Event) {
  const el = e.target as HTMLInputElement,
    enabled = el.checked
  el.checked = !enabled
  await save('automatic', { name: key, enabled }, enabled ? '已开启自动选组' : '已切换到手动分组')
}
const reprice = ref(false)
async function enable() {
  const path = await locate(key)
  if (path)
    await save(
      'source',
      { name: key, root: path, review: true, paused: false, visible: true },
      '已定位并启用 ' + key
    )
  else {
    const msg = error.value
    page.value = '设置'
    await nextTick()
    error.value = msg
  }
}
function manageGroups() {
  tab.value='供应商'
  walletId.value=''
  page.value='供应商与钱包'
}
</script>
<template>
  <template v-if="current">
    <header class="usage-head">
      <div class="grow">
        <h1>{{ key }}</h1>
        <div v-if="current.root" class="muted path" :title="current.root">{{ current.root }}</div>
        <button v-else class="link" @click="enable"><Icon name="folder" :size="16" />自动定位并启用</button>
      </div>
      <div class="end">
        <div class="row tools">
          <span
            class="ring"
            :style="{ '--progress': remaining * 12 + 'deg' }"
            v-if="state.settings.countdown"
            :title="`距下一轮 ${remaining} 秒`"
            ><b>{{ remaining }}</b></span
          ><button class="primary" :disabled="state.scan.busy" @click="scan">
            <Icon name="refresh" />{{ state.scan.busy ? '更新中' : '立即更新' }}</button
          ><span class="status" :title="state.scan.status"
            ><i :class="{ live: current.reviewed && !current.paused }"></i>{{ current.status }}</span
          >
        </div>
        <DisplayPicker :items="accounts" :selected="p.balance" @select="p.balance = $event" />
      </div>
    </header>
    <div class="spread wrap group-bar">
      <div class="tabs">
        <button :class="{ active: !p.rolling }" @click="p.rolling = false">今天</button
        ><button :class="{ active: p.rolling }" @click="p.rolling = true">近 24 小时</button>
      </div>
      <div class="row wrap">
        <label class="check"
          ><input
            type="checkbox"
            :checked="current.autoGroup"
            :disabled="changing || (!current.autoGroup && !!autoReason)"
            :aria-describedby="autoReason ? 'auto-reason' : undefined"
            @change="autoChange"
          />自动选组</label
        >
        <small v-if="autoReason" id="auto-reason">{{ autoReason }}</small>
        <div class="group-column">
          <ProviderRoutes v-if="current.autoGroup" :name="key" :notice="current.groupNotice">
            <span class="group-name" :title="pinned ? caption(pinned) : current.groupNotice || '查看识别详情'">{{
              pinned ? caption(pinned) : '未识别'
            }}</span>
            <small v-if="pinned && unknown" class="warning">{{ unknown }} 待核对</small>
          </ProviderRoutes>
          <ManualGroups v-else :name="key" :groups="displayGroups" :sessions="sessions">
            <span class="group-name" :title="pinned ? caption(pinned) : '手动选组'">{{
              pinned ? caption(pinned) : '手动选组'
            }}</span>
          </ManualGroups>
          <div class="additional" v-for="v in displayGroups.slice(1)" :key="v.groupId" :title="caption(v)">
            {{ caption(v) }}
          </div>
        </div>
        <button @click="reprice = !reprice"><Icon name="calc" :size="16" />重算</button>
      </div>
    </div>
    <div class="row wrap" v-if="!current.autoGroup && current.groupNotice">
      <span class="warning">{{ current.groupNotice }}</span
      ><button
        class="link"
        @click="manageGroups"
      >
        管理价格组
      </button>
    </div>
    <Reprice v-if="reprice" :fixed="key" :session="recent?.session" :serial="recent?.serial" mode="time" />
    <template v-if="report">
      <Metrics :t="report.total" ledger />
      <section v-if="monitor" class="panel monitor">
        <div class="spread">
          <h2>近期缓存监控</h2>
          <SessionPicker :items="monitor.sessions" :selected="monitor.selected" @select="readMinute" />
        </div>
        <MinuteBars :items="monitor.minutes" :end="monitor.end" />
      </section>
      <section v-if="report.total.count" class="panel">
        <h2>模型明细</h2>
        <Breakdown :rows="report.models" title="模型" :fixed="fixed?.models" />
      </section>
      <section v-if="report.total.count" class="panel">
        <button class="plain section" @click="p.hours = !p.hours" :aria-expanded="p.hours">
          {{ p.hours ? '▾' : '▸' }} 小时明细</button
        ><Breakdown v-if="p.hours" :rows="report.hours" title="小时" :fixed="fixed?.hours" />
      </section>
      <section v-if="report.total.count" class="panel">
        <button class="plain section" @click="p.sessions = !p.sessions" :aria-expanded="!!p.sessions">
          {{ p.sessions ? '▾' : '▸' }} 会话明细
        </button>
        <SessionDetails v-if="p.sessions" :source="key" :rolling="p.rolling" :refresh="current.revision" :minute="minute"/>
      </section> </template
  ></template>
</template>
<style scoped>
.usage-head .end {
  max-width: 100%;
}
.group-bar,
.group-bar > .row {
  align-items: flex-start;
}
.group-bar > .row {
  max-width: 100%;
}
.group-bar > .row > small {
  padding: 9px 0;
}
.group-column {
  display: grid;
  gap: 4px;
  max-width: min(340px, 42vw);
  min-width: 0;
}
.group-name,
.additional {
  text-overflow: ellipsis;
  overflow: hidden;
  white-space: nowrap;
}
.additional {
  font-size: 13px;
  padding: 4px 12px;
  border-left: 2px solid var(--line);
  color: var(--muted);
  max-width: 100%;
}
.group-column > button {
  justify-content: space-between;
}
</style>
