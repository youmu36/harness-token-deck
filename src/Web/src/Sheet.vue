<script setup lang="ts">
import {ref,onMounted,onBeforeUnmount,useId} from 'vue'
import {error} from './store'
import Icon from './Icon.vue'
defineProps<{title:string;locked?:boolean}>()
const emit=defineEmits<{close:[]}>()
const titleId=useId()
const dialog=ref<HTMLDialogElement>()
onMounted(()=>{error.value='';dialog.value?.showModal()})
onBeforeUnmount(()=>dialog.value?.close())
</script>
<template>
<dialog ref="dialog" class="sheet" @cancel.prevent="!locked&&emit('close')" :aria-labelledby="titleId">
 <div class="spread"><h2 :id="titleId">{{title}}</h2><button class="plain" type="button" :disabled="locked" aria-label="关闭" @click="emit('close')"><Icon name="close"/></button></div>
 <div class="alert" role="alert" v-if="error">{{error}}</div>
 <slot/>
</dialog>
</template>
