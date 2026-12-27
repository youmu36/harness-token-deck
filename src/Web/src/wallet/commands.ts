import {ref,onBeforeUnmount} from 'vue'
import {call,uid,refresh,toast,error} from '../store'

export type Candidate={
  candidateId:string;providerId:string;revision:number;site:string;kind:string;unit:string
  balance:string;observedAt:number;renew:boolean;expiresAt:number;used:string|null;maskedAccount:string|null
}
export type HistoryChoice={choice:string;value:string;evidenceSetId?:string;collected?:string}
export type WalletPreview={
  previewId:string;providerId:string;kind:'upgrade'|'renew'|'downgrade'|'supplement'
  expiresAt:number;cutoff:number;before:string;after:string;balanceDelta:string
  credit:string|null;spend:string|null;delta:string;outcome:'applied'|'aligned'|'rejected'|null
}
export type LoginResult={status:string;message:string;candidate?:Candidate}
export function discard(previewId?:string){
  if(previewId)void call('discardWalletPreview',{previewId})
}
export function useConfirmation(done:()=>void){
  const preview=ref<WalletPreview>(),saving=ref(false)
  let commandId='',live=true
  function back(){
    discard(preview.value?.previewId)
    preview.value=undefined
    commandId=''
    error.value=''
  }
  onBeforeUnmount(()=>{live=false;if(!saving.value)discard(preview.value?.previewId)})
  async function review(method:string,body:object){
    if(saving.value)return
    saving.value=true
    try{
      back()
      const draft=await call<WalletPreview>(method,body)
      if(!live){discard(draft.previewId);return}
      commandId=uid()
      preview.value=draft
    } finally {saving.value=false}
  }
  async function commit(message:string){
    if(!preview.value||saving.value)return
    saving.value=true
    try{
      await call('confirmWallet',{previewId:preview.value.previewId,commandId})
      preview.value=undefined
      done()
      await refresh()
      toast(message)
    } finally {saving.value=false}
  }
  return {saving,preview,back,review,commit}
}
