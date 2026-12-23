<script lang="ts">
import { ref, reactive, watch } from 'vue'
import { call, state, save, toast, date, refresh, activeVersions, locate, label, type Source } from './store'
const paths = reactive<Record<string, string>>({}),
  target = ref('')
export const busy = ref(false)
watch(activeVersions, (items) => {
  if (target.value && !items.some((v) => v.id === target.value)) target.value = ''
})
</script>
<script setup lang="ts">
import { ask } from './confirm'
import Icon from './Icon.vue'
async function detect(s: Source) {
  const root = await locate(s.name)
  if (!root) return
  paths[s.name] = root
  if (!s.root) await update(s, 'enable')
}
async function pick(name: string) {
  const file = await call<string | null>('pick', { name })
  if (file) paths[name] = file
}
async function update(s: Source, action: string) {
  const root = paths[s.name] ?? s.root,
    review = action === 'enable'
  if (
    review &&
    s.root &&
    !(await ask(
      `确认复核 ${s.name} 日志位置：${root}？${root !== s.root ? '从此刻起记账。' : '继续已登记的采集。'}`
    ))
  )
    return
  const ok = await save('source', {
    name: s.name,
    root: review ? root : s.root,
    visible: action === 'visible' ? !s.visible : s.visible,
    paused: review ? false : action === 'pause' ? !s.paused : s.paused,
    review
  })
  if (ok && review) delete paths[s.name]
}
async function backfill(s: Source) {
  busy.value = true
  try {
    const pending = await call<{
      id: string
      files: number
      index: number
      count: number
      version: string | null
    } | null>('pending', { source: s.name })
    if (
      pending &&
      (await ask(
        `已完成 ${pending.index} / ${pending.files} 个文件，已提交 ${pending.count} 笔。继续原区间和报价？取消后可重新预览。`
      ))
    ) {
      const n = await call<number>('import', { id: pending.id })
      toast(`累计补采 ${n} 笔`)
      return
    }
    const p = await call<{ id: string; files: number; since: number; until: number; from: number | null }>('plan', {
      source: s.name,
      from: stamp(from.value),
      until: stamp(until.value)
    })
    if (!p.files) {
      await call('discardImport', { id: p.id })
      toast(s.name === 'Codex' && !s.paused ? '尚无可补采的对话，出现新日志后会自动采集' : '没有可补采的文件')
      return
    }
    if (
      await ask(
        `${s.name} · 已固定 ${p.files} 个文件，补采 ${p.from ? date(p.from, true) : '最早'} 至 ${date(p.until, true)}（不含）。不会扣款或生成实时会话。`
      )
    ) {
      const n = await call<number>('import', { id: p.id, target: target.value || null })
      toast(`已补采 ${n} 笔`)
    } else await call('discardImport', { id: p.id })
  } finally {
    busy.value = false
    await refresh()
  }
}
const from = ref(''),
  until = ref('')
function stamp(value: string) {
  return value ? Date.parse(value + 'Z') - state.settings.offset * 60000 : null
}
</script>
<template>
  <section class="panel stack">
    <div class="spread">
      <h2>采集来源</h2>
      <small>仅从启用时刻开始入账</small>
    </div>
    <div class="setting" v-for="s in state.sources">
      <div class="spread wrap">
        <b
          >{{ s.name }} <small>{{ s.status }}</small></b
        >
        <div class="row">
          <button class="link" @click="update(s, 'visible')">{{ s.visible ? '隐藏' : '显示' }}</button
          ><button v-if="s.reviewed" @click="update(s, 'pause')">{{ s.paused ? '继续采集' : '暂停采集' }}</button
          ><button v-if="s.reviewed" @click="backfill(s)" :disabled="busy">历史补采</button>
        </div>
      </div>
      <div class="row wrap">
        <button :class="{ primary: !s.root }" @click="detect(s)">
          {{ s.root ? '重新定位' : '自动定位并启用' }}</button
        ><input
          :aria-label="s.name + ' 路径'"
          class="grow"
          :placeholder="
            s.name === 'Zcode'
              ? '选择 db.sqlite'
              : s.name === 'Codex'
                ? '选择 .codex 或 sessions 目录'
                : '选择日志目录'
          "
          :value="paths[s.name] ?? s.root"
          @input="paths[s.name] = ($event.target as HTMLInputElement).value"
        /><button @click="pick(s.name)" :aria-label="'浏览 ' + s.name"><Icon name="folder" /></button
        ><button
          @click="update(s, 'enable')"
          :disabled="!(paths[s.name] ?? s.root) || (s.reviewed && (paths[s.name] ?? s.root) === s.root)"
          class="primary"
        >
          复核并启用
        </button>
      </div>
    </div>
    <small
      >Codex 尚无对话时可选择 .codex 目录。目录还没创建时，可手填 .codex 的本机完整路径，程序会等待 sessions
      出现。启用前的记录可用「历史补采」补入。</small
    >
    <div class="row wrap">
      <label>补采起点（可选）<input type="datetime-local" v-model="from" /></label
      ><label>截止（默认启用时刻）<input type="datetime-local" v-model="until" /></label
      ><label
        >补采价格组<select v-model="target">
          <option value="">仅补采，不计价</option>
          <option v-for="v in activeVersions" :value="v.id">{{ label(v) }}</option>
        </select></label
      ><button v-if="busy" @click="call('cancel')">取消补采</button>
    </div>
  </section>
</template>
