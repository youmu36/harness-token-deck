<script setup lang="ts">
import { ref } from 'vue'
import { call, cloudEvent, date } from '../store'
import type { Status } from './cloud'
defineProps<{ status: Status; disabled?: boolean }>()
const emit = defineEmits<{ run: [args:object]; stop: [id: string] }>()
type Plan={id:string;scope:string;wallets:string[];months:string[];pricing:boolean;daily:boolean;unassigned:boolean;pending:number;frozen:boolean}
const scope=ref('all'),plan=ref<Plan>(),loading=ref(false),pull=ref(false)
async function preview(){
  loading.value=true
  pull.value=true
  try{plan.value=await call<Plan>('syncPlan',{scope:scope.value})}finally{loading.value=false}
}
function run(read:boolean){
  pull.value=read
  emit('run',read?{pullOnly:true}:{scope:plan.value!.scope,previewId:plan.value!.id})
  plan.value=undefined
}
</script>
<template>
  <div v-if="status.identity" class="review stack" aria-live="polite">
    <div class="spread wrap">
      <div>
        <h2>{{ status.identity.settings.alias }}</h2>
        <small>{{ status.identity.settings.environment === 'test' ? '测试空间' : '正式空间' }} · {{ status.pending }} 项待同步</small>
      </div>
      <button v-if="cloudEvent?.busy" :disabled="disabled" @click="emit('stop', cloudEvent.jobId)">取消同步</button>
      <div v-else class="row wrap">
        <select v-model="scope" aria-label="合并范围" @change="plan=undefined" :disabled="disabled||loading">
          <option value="all">全部已授权范围</option>
          <option value="wallets">仅独立钱包</option>
          <option value="reports">报表、计价和旧版备份</option>
          <option v-for="l in status.links.filter(l=>l.modern)" :key="l.walletId" :value="l.walletId">{{l.alias}}</option>
        </select>
        <button :disabled="disabled||loading" @click="run(true)">仅拉取</button>
        <button class="primary" :disabled="disabled||loading" @click="preview">预览合并</button>
      </div>
    </div>
    <small>仅拉取本次不上传，待办保留至下次合并。</small>
    <div v-if="plan" class="stack review">
      <b>将发布 {{plan.pending}} 项待办 · {{plan.wallets.join('、')||'无钱包变动'}}</b>
      <small>已授权 {{[plan.daily?'日用量':'',plan.unassigned?'未归属':'',plan.pricing?'计价':''].filter(Boolean).join('、')||'无额外报表'}} · 月份 {{plan.months.join('、')||'无'}}</small>
      <small v-if="plan.frozen">将先核对上一次未确认的提交。</small>
      <div class="spread"><button @click="plan=undefined">取消预览</button><button class="primary" :disabled="disabled||loading||cloudEvent?.busy" @click="run(false)">确认合并</button></div>
    </div>
    <span v-if="cloudEvent?.busy">{{pull?'正在仅拉取…':'正在同步已选范围…'}}</span>
    <span v-else-if="status.issue" class="warning">{{ status.issue }}</span>
    <small v-else-if="cloudEvent?.result">已写入 {{ cloudEvent.result.uploaded }} 个文件，更新 {{ cloudEvent.result.downloaded }} 台设备，{{ cloudEvent.result.skipped }} 台无需更新</small>
    <small>{{ status.identity.lastSuccess ? '上次完成 ' + date(status.identity.lastSuccess, true) : '尚未同步' }}
      · {{ status.identity.settings.transport === 'folder' ? '仅表示本机目录读写完成，云端进度请查看 OneDrive 客户端。' : '微软个人账户 · 应用文件夹' }}
    </small>
  </div>
</template>
