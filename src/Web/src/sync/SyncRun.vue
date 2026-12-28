<script setup lang="ts">
import { cloudEvent, date } from '../store'
import type { Status } from './cloud'
defineProps<{ status: Status; disabled?: boolean }>()
const emit = defineEmits<{ run: []; stop: [id: string] }>()
</script>
<template>
  <div v-if="status.identity" class="review stack" aria-live="polite">
    <div class="spread wrap">
      <div>
        <h2>{{ status.identity.settings.alias }}</h2>
        <small>{{ status.identity.settings.environment === 'test' ? '测试空间' : '正式空间' }} · {{ status.pending }} 项待同步</small>
      </div>
      <button v-if="cloudEvent?.busy" :disabled="disabled" @click="emit('stop', cloudEvent.jobId)">取消同步</button>
      <button v-else class="primary" :disabled="disabled" @click="emit('run')">{{ status.issue ? '重试同步' : '立即同步' }}</button>
    </div>
    <span v-if="cloudEvent?.busy">正在同步钱包、日用量和计价设置…</span>
    <span v-else-if="status.issue" class="warning">{{ status.issue }}</span>
    <small v-else-if="cloudEvent?.result">已写入 {{ cloudEvent.result.uploaded }} 个文件，更新 {{ cloudEvent.result.downloaded }} 台设备，{{ cloudEvent.result.skipped }} 台无需更新</small>
    <small>{{ status.identity.lastSuccess ? '上次完成 ' + date(status.identity.lastSuccess, true) : '尚未同步' }}
      · {{ status.identity.settings.transport === 'folder' ? '仅表示本机目录读写完成，云端进度请查看 OneDrive 客户端。' : '微软个人账户 · 应用文件夹' }}
    </small>
  </div>
</template>
