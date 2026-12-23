<script lang="ts">
import {defineAsyncComponent,ref,reactive,watch} from 'vue'
import {call,state,save,toast,date,refresh,activeVersions,locate,label,type Source} from './store'
const paths=reactive<Record<string,string>>({}),result=ref(''),busy=ref(false),target=ref('')
watch(activeVersions,items=>{if(target.value&&!items.some(v=>v.id===target.value))target.value=''})
</script>
<script setup lang="ts">
import {ask} from './confirm'
import Icon from './Icon.vue'
const Guide=defineAsyncComponent(()=>import('./Guide.vue'))
const guide=ref(false),version=import.meta.env.VITE_APP_VERSION
function pref(key:string,value:boolean|number){return save('settings',{...state.settings,[key]:value})}
async function detect(s:Source){
 const root=await locate(s.name)
 if(!root)return
 paths[s.name]=root
 if(!s.root)await update(s,'enable')
}
async function pick(name:string){const file=await call<string|null>('pick',{name});if(file)paths[name]=file}
async function update(s:Source,action:string){
 const root=paths[s.name]??s.root, review=action==='enable'
 if(review&&s.root&&!await ask(`确认复核 ${s.name} 日志位置：${root}？${root!==s.root?'从此刻起记账。':'继续已登记的采集。'}`))return
 const ok=await save('source',{name:s.name,root:review?root:s.root,visible:action==='visible'?!s.visible:s.visible,paused:review?false:action==='pause'?!s.paused:s.paused,review})
 if(ok&&review)delete paths[s.name]
}
async function backfill(s:Source){
 busy.value=true
 try{
 const pending=await call<{id:string;files:number;index:number;count:number;version:string|null}|null>('pending',{source:s.name})
 if(pending&&await ask(`已完成 ${pending.index} / ${pending.files} 个文件，已提交 ${pending.count} 笔。继续原区间和报价？取消后可重新预览。`)){
  const n=await call<number>('import',{id:pending.id});toast(`累计补采 ${n} 笔`);return
 }
 const p=await call<{id:string;files:number;since:number;until:number;from:number|null}>('plan',{source:s.name,from:stamp(from.value),until:stamp(until.value)})
 if(await ask(`${s.name} · 已固定 ${p.files} 个文件，补采 ${p.from?date(p.from,true):'最早'} 至 ${date(p.until,true)}（不含）。不会扣款或生成实时会话。`)){
 const n=await call<number>('import',{id:p.id,target:target.value||null});toast(`已补采 ${n} 笔`)}
 else await call('discardImport',{id:p.id})
 }finally{busy.value=false;await refresh()}
}
const from=ref(''),until=ref('')
function stamp(value:string){return value?Date.parse(value+'Z')-state.settings.offset*60000:null}
const options={dark:'深色模式',countdown:'显示倒计时',tray:'关闭至托盘',startup:'登录后启动至托盘'} as const
</script>
<template>
<section class="panel stack">
<div class="spread wrap"><h2>显示与后台运行</h2>
 <div class="row"><small>Harness Token Deck · v{{version}}</small><button aria-haspopup="dialog" @click="guide=true">使用指南</button></div>
</div>
<div class="row wrap"><label class="check" v-for="(v,k) in options"><input type="checkbox" :checked="state.settings[k]" @change="pref(k,!state.settings[k])"/>{{v}}</label></div>
<div class="row wrap"><label>账务时区 · 仅对之后生效<select :value="state.settings.offset" @change="pref('offset',Number(($event.target as HTMLSelectElement).value))"><option v-for="i in 105" :value="(i-49)*15">UTC {{i>=49?'+':''}}{{(i-49)/4}}</option></select></label><label>活跃余额间隔偏好<select :value="state.settings.interval" @change="pref('interval',Number(($event.target as HTMLSelectElement).value))"><option v-for="i in 5" :value="i">{{i}} 分钟</option></select></label><small>空闲时每 5 分钟查询已绑定账户</small></div></section>
<section class="panel stack"><div class="spread"><h2>采集来源</h2><small>仅从启用时刻开始入账</small></div>
<div class="setting" v-for="s in state.sources"><div class="spread wrap"><b>{{s.name}} <small>{{s.status}}</small></b><div class="row"><button class="link" @click="update(s,'visible')">{{s.visible?'隐藏':'显示'}}</button><button v-if="s.reviewed" @click="update(s,'pause')">{{s.paused?'继续采集':'暂停采集'}}</button><button v-if="s.reviewed" @click="backfill(s)" :disabled="busy">历史补采</button></div></div>
<div class="row wrap"><button :class="{primary:!s.root}" @click="detect(s)">{{s.root?'重新定位':'自动定位并启用'}}</button><input :aria-label="s.name+' 路径'" class="grow" :placeholder="s.name==='Zcode'?'选择 db.sqlite':s.name==='Codex'?'选择 .codex 或 sessions 目录':'选择日志目录'" :value="paths[s.name]??s.root" @input="paths[s.name]=($event.target as HTMLInputElement).value"/><button @click="pick(s.name)" :aria-label="'浏览 '+s.name"><Icon name="folder"/></button><button @click="update(s,'enable')" :disabled="!(paths[s.name]??s.root)||s.reviewed&&(paths[s.name]??s.root)===s.root" class="primary">复核并启用</button></div></div>
<small>Codex 尚无对话时可选择 .codex 目录，程序会等待 sessions 出现。启用前的记录可用「历史补采」补入。</small>
<div class="row wrap"><label>补采起点（可选）<input type="datetime-local" v-model="from"/></label><label>截止（默认启用时刻）<input type="datetime-local" v-model="until"/></label><label>补采价格组<select v-model="target"><option value="">仅补采，不计价</option><option v-for="v in activeVersions" :value="v.id">{{label(v)}}</option></select></label><button v-if="busy" @click="call('cancel')">取消补采</button></div></section>
<section class="panel stack"><h2>数据管理</h2><span class="muted">数据库　{{state.home}}\deck.sqlite</span><div class="row wrap"><button :disabled="busy" @click="call('moveDatabase')">迁移数据库文件夹</button><button @click="call<string>('backup').then(r=>result=r)">创建备份</button><button @click="call<string>('restore').then(r=>result=r)">恢复至独立目录</button></div><small>备份包含本地路径和账户账目，请妥善保管。恢复后须逐一复核来源。</small><p v-if="result">{{result}}</p></section>
<section class="panel spread wrap"><div><h2>卸载软件</h2>
 <small v-if="!state.canUninstall">当前目录没有安装清单或卸载程序。便携版可在退出后移除程序目录。</small>
 <small v-else-if="state.customHome">当前使用独立数据目录。卸载仅移除程序，保留所有数据。</small>
 <small v-else>退出后打开卸载向导。默认保留数据，也可选择删除当前账本和本机设置。</small>
 </div><button :disabled="busy||!state.canUninstall" @click="call('uninstall')">卸载 Harness Token Deck</button></section>
<Guide v-if="guide" @close="guide=false"/>
</template>
