import {shallowRef} from 'vue'

type Question={message:string;title:string;accept:string;resolve:(ok:boolean)=>void}
export const question=shallowRef<Question>()
export function ask(message:string,title='确认操作',accept='确认'){
 if(question.value)return Promise.resolve(false)
 return new Promise<boolean>(resolve=>{question.value={message,title,accept,resolve}})
}
export function answer(ok:boolean){
 const current=question.value
 question.value=undefined
 current?.resolve(ok)
}
