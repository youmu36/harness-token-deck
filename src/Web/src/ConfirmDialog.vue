<script setup lang="ts">
import {onMounted,onBeforeUnmount,ref} from 'vue'
import {question,answer} from './confirm'
const dialog=ref<HTMLDialogElement>()
onMounted(()=>dialog.value?.showModal())
onBeforeUnmount(()=>dialog.value?.close())
</script>
<template>
<dialog ref="dialog" class="sheet confirm" aria-labelledby="confirm-title" aria-describedby="confirm-body" @cancel.prevent="answer(false)">
 <h2 id="confirm-title">{{question?.title}}</h2>
 <p id="confirm-body">{{question?.message}}</p>
 <div class="row"><button autofocus @click="answer(false)">取消</button><button class="primary" @click="answer(true)">{{question?.accept}}</button></div>
</dialog>
</template>
<style scoped>
.confirm{width:min(430px,90vw)}
p{white-space:pre-line;overflow-wrap:anywhere;line-height:1.8}
.row{justify-content:flex-end}
button{min-width:80px}
</style>
