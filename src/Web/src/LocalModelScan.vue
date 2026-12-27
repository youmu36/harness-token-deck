<script setup lang="ts">
import { computed, ref } from 'vue'
import { catalog, changing, save } from './store'
import { useRead } from './useRead'

const props = defineProps<{ group: string }>()
const emit = defineEmits<{ added: [] }>()
const group = ref(props.group)
const { data, loading, read, cancel } = useRead<{ names: string[]; sources: string[]; skipped: number }>('scanLocalModels')
const existing = computed(() => new Set(catalog.models.map(m => m.name)))
const candidates = computed(() => data.value?.names.filter(n => !existing.value.has(n)) ?? [])
const checked = ref<string[]>([])
const selected = computed(() => checked.value.filter(n => !existing.value.has(n)))
async function scan() {
  cancel()
  checked.value = []
  await read({})
  checked.value = [...candidates.value]
}
async function add() {
  if (selected.value.length && await save('addLocalModels', { models: selected.value, category: group.value || null },
      '已添加所选模型，已有报价和分组保持不变')) emit('added')
}
</script>
<template>
  <div class="stack">
    <div class="spread wrap">
      <div><h2>最近 7 个账务日</h2><small>含今天。只读取已启用来源的模型名，不补采用量。</small></div>
      <button v-if="loading" @click="cancel()">取消扫描</button>
      <button v-else @click="scan">{{ data ? '重新扫描' : '开始扫描' }}</button>
    </div>
    <small v-if="loading" role="status">正在读取本地会话记录…</small>
    <template v-else-if="data">
      <small v-if="!data.sources.length">暂无已启用的来源，请在设置中复核来源路径。</small>
      <small v-else role="status">{{ data.sources.join('、') }} · 找到 {{ data.names.length }} 个模型，其中 {{ data.names.length - candidates.length }} 个已在模型池</small>
      <small v-if="data.skipped" class="warning">有 {{ data.skipped }} 处文件或目录未能读取，结果可能不完整。</small>
      <template v-if="candidates.length">
        <label>添加到分组<select v-model="group"><option value="">按模型名称自动分组</option><option v-for="g in catalog.categories" :key="g">{{ g }}</option></select></label>
        <div class="spread wrap"><b>可添加 {{ candidates.length }} 个</b>
          <button class="link" @click="checked = selected.length===candidates.length ? [] : [...candidates]">{{ selected.length===candidates.length ? '取消全选' : '全选' }}</button>
        </div>
        <div class="choices"><label class="check" v-for="name in candidates" :key="name"><input type="checkbox" :value="name" v-model="checked" />{{ name }}</label></div>
        <button class="primary" :disabled="!selected.length || changing" @click="add">添加所选模型（{{ selected.length }}）</button>
      </template>
      <div v-else-if="data.sources.length" class="empty">未发现可添加的新模型</div>
    </template>
  </div>
</template>
<style scoped>
.choices{max-height:32vh;overflow:auto;display:grid;gap:10px;overflow-wrap:anywhere}
</style>
