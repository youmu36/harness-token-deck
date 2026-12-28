<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue'
import Sheet from '../Sheet.vue'
import { call, cloudRevision, date, error, money, refresh, state, toast, uid } from '../store'
import type { Link } from './cloud'
type Preview = {previewId: string; before: string; target: string; through: string; delta: string; devices: number}
const props = defineProps<{ link: Pick<Link,'alias'|'provider'|'unit'>; minimum?: string }>()
const emit = defineEmits<{ close: [] }>()
const yesterday = date(state.now - 86400000, true).slice(0,10)
const through = ref(yesterday), target = ref(''), preview = ref<Preview>(), saving = ref(false)
let commandId = ''
function discard() {
  if (preview.value) void call('discardSyncPreview', {previewId: preview.value.previewId})
  preview.value = undefined
  error.value = ''
}
onBeforeUnmount(discard)
async function submit() {
  if (saving.value) return
  saving.value = true
  try {
    if (!preview.value) {
      preview.value = await call<Preview>('syncPreviewBalance', {
        provider: props.link.provider, through: through.value, target: target.value
      })
      commandId = uid()
    } else {
      await call('syncConfirmBalance', {previewId: preview.value.previewId, commandId})
      preview.value = undefined
      cloudRevision.value++
      emit('close')
      await refresh()
      toast('共享余额已校准，下次同步后其他设备可见')
    }
  } finally { saving.value = false }
}
</script>
<template>
  <Sheet title="校准共同余额" :locked="saving" @close="emit('close')">
    <form class="stack" @submit.prevent="submit">
      <h2>{{ link.alias }} · {{ link.unit }}</h2>
      <template v-if="!preview">
        <p>请先同步两台电脑，再填写已结束账务日的期末总余额。校准只影响全部设备的合计，不修改本机流水。</p>
        <div class="fields">
          <label>截至账务日<input required type="date" v-model="through" :max="yesterday" :min="minimum" /></label>
          <label>期末余额<input v-model.trim="target" required inputmode="decimal" maxlength="36" pattern="-?[0-9]*\.?[0-9]+" /></label>
        </div>
      </template>
      <template v-else>
        <span>截至 {{ preview.through }} · 已读取 {{ preview.devices }} 台设备的发布版本</span>
        <div class="review stack">
          <div class="spread"><span>原合计余额</span><b>{{ money(preview.before,link.unit) }}</b></div>
          <div class="spread"><span>目标余额</span><b>{{ money(preview.target,link.unit) }}</b></div>
          <div class="spread"><span>本次差额</span><b>{{ money(preview.delta,link.unit) }}</b></div>
        </div>
        <small>截止日以前的收支若有补录，将重算差额并提示复核。之后的新收支正常计入。</small>
      </template>
      <div class="spread">
        <button type="button" :disabled="saving" @click="preview ? discard() : emit('close')">{{ preview ? '返回修改' : '取消' }}</button>
        <button class="primary" :disabled="saving">{{ preview ? '确认共同余额' : '预览共同余额' }}</button>
      </div>
    </form>
  </Sheet>
</template>
