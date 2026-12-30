<script setup lang="ts">
import {ref} from 'vue'
import Sheet from '../Sheet.vue'
import {call,cloudRevision,toast} from '../store'
import {ask} from '../confirm'
type Preview={id:string;device:string;sequence:number;files:number}
const emit=defineEmits<{close:[]}>()
const category=ref('usage'),month=ref(''),operation=ref('withdraw'),busy=ref(false)
const draft=ref<Preview>()
async function submit(){
  if(busy.value)return
  busy.value=true
  try{
    if(!draft.value){
      const clean=operation.value==='clean'
      draft.value=await call<Preview>('previewAction',{operation:operation.value,category:clean?'parts':category.value,
        month:clean||category.value==='prices'?null:month.value})
    }else{
      if(!await ask('将提交当前设备所选范围的管理操作。保留本机账目及其他设备的贡献。','再次确认','确认执行'))return
      await call('syncAction',{id:draft.value.id})
      cloudRevision.value++
      toast('管理操作已完成，请核对同步状态')
      emit('close')
    }
  }finally{busy.value=false}
}
</script>
<template>
<Sheet title="管理云端数据" :locked="busy" @close="emit('close')">
  <form class="stack" @submit.prevent="submit">
    <label>操作<select v-model="operation" :disabled="!!draft">
      <option value="withdraw">撤回本机共享</option>
      <option value="replace">覆盖云端的本机贡献</option>
      <option value="clean">清理历史文件</option>
    </select></label>
    <template v-if="operation!=='clean'">
      <label>范围<select v-model="category" :disabled="!!draft">
        <option value="usage">已归属日用量</option><option value="unassigned">未归属日用量</option><option value="prices">计价快照</option>
      </select></label>
      <label v-if="category!=='prices'">账务月份<input type="month" required v-model="month" :disabled="!!draft"/></label>
      <p v-if="operation==='withdraw'">撤回后，接收端下次拉取会移除对应报表或计价候选。保留本机原账、已导入的价格和供应商总额。旧版钱包附带用量仍可能显示。</p>
      <p v-else>使用本机当前版本重新发布所选范围，同时恢复该范围共享。旧版本保留。供应商钱包请在钱包管理单独校准。</p>
    </template>
    <p v-else>只清理本次安装确认上传中断、内容未变且无清单引用的分片。保留有依赖的历史、钱包版本和其他设备的文件。目录模式仅操作本机 OneDrive 目录。</p>
    <div v-if="draft" class="review">设备 {{draft.device.slice(0,8)}} · 发布版本 {{draft.sequence}}
      <small v-if="operation==='clean'">可检查 {{draft.files}} 个孤立分片，删除后无法通过应用恢复。</small>
    </div>
    <div class="spread">
      <button type="button" @click="draft?draft=undefined:emit('close')">{{draft?'返回':'取消'}}</button>
      <button class="primary" :disabled="busy">{{draft?'确认范围':'预览影响'}}</button>
    </div>
  </form>
</Sheet>
</template>
