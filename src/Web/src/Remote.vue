<script setup lang="ts">
import {ask} from './confirm'
import {computed,reactive,ref,watch,nextTick} from 'vue'
import {loginState,updateAuthorization,type Wallet,hidden,catalog,call,save,revision,money,date,state,refresh,toast,error} from './store'
import StatementList from './StatementList.vue'
import StatementDate from './StatementDate.vue'
import Calibration from './Calibration.vue'
import Sheet from './Sheet.vue'
import PriceImport from './PriceImport.vue'
type Movement={id:string;amount:string;kind:string;day:string;note:string|null}
import type {Mark,Row} from './observations'
import ObservationRow from './ObservationRow.vue'
type Actual={id:string;refund:string;from:number;until:number;actual:string;estimate:string|null;missing:number}
const props=defineProps<{account:Wallet;mode?:string;editId?:string;setupMode?:boolean}>()
const emit=defineEmits<{close:[]}>()
const moves=ref<Movement[]>([]),batch=ref(''),preview=ref<Actual[]>([]),show=ref(''),refund=ref(''),entry=ref<Actual>()
const manual=ref(false)
const active=computed(()=>props.account.provider.state==='active')
const {id:provider,currency}=props.account.provider
const remote=computed(()=>props.account.available.remote)
const webSite=computed(()=>props.account.available.webSite)
const site=reactive({provider,kind:remote.value?.kind||(webSite.value?'sub2api':'New API'),host:remote.value?.address||webSite.value||'',user:'',keyGroup:''})
const sub=computed(()=>site.kind==='sub2api'||site.kind==='sub2api 账户')
const webHost=computed(()=>webSite.value||remote.value?.address||site.host)
const keyOnly=computed(()=>site.kind==='sub2api'||site.kind==='DeepSeek')
const reusable=computed(()=>catalog.groups.filter(g=>g.provider===provider&&g.state==='active'&&g.mask))
watch([()=>site.kind,()=>site.host,show],()=>site.keyGroup='')
const rows=ref<Row[]>([]),page=ref(0),selected=ref<Row>(),gift=ref(''),actuals=ref<Actual[]>([])
const blank=():Mark=>({kind:'充值',credit:'0',paid:null,unit:currency,link:null,note:null})
const mark=reactive(blank()),amount=ref('')
const range=reactive({from:'',until:'',actual:''})
const period=ref('')
let sequence=0
watch(period,()=>{rows.value=[];page.value=0},{flush:'sync'})
watch([revision,page,hidden,period],async()=>{
 if(hidden.value)return
 if(props.setupMode||props.editId||props.mode==='本地消费校准')return
 const seq=++sequence
 if(props.mode==='实扣登记'){
  const list=await call<Actual[]>('actuals',{provider,page:page.value})
  if(seq===sequence)actuals.value=list
 }else if(props.mode!=='远程观测流水'){
  const data=await call<Row[]>(props.mode==='待核对'?'pendingFunds':'observations',{provider,page:page.value})
  if(seq===sequence)rows.value=data
 }
},{immediate:true})
watch(()=>props.editId,id=>{if(id)void open(id)},{immediate:true})
async function open(id:string){
 const data=await call<Row&{candidates:Movement[]}>('markDetail',{id})
 moves.value=data.candidates
 edit(data)
}
function close(){selected.value=undefined;emit('close')}
async function importBatch(confirm=false){
 const stamp=(v:string)=>Date.parse(v.replace(' ','T')+'Z')-state.settings.offset*60000
 const records=batch.value.trim().split(/\r?\n/).map(s=>{
  const [a,b,actual,extra]=s.split(/[,\t]/).map(t=>t.trim())
  return {from:a&&stamp(a),until:b&&stamp(b),actual:extra===undefined?actual:''}
 })
 if(records.some(x=>!x.actual||!Number.isFinite(x.from)||!Number.isFinite(x.until))){error.value='请检查每行起止时间和金额';return}
 if(confirm){
  if(await save('actualBatch',{provider,records,confirm})){show.value='';batch.value='';preview.value=[];page.value=0}
 }else preview.value=await call<Actual[]>('actualBatch',{provider,records,confirm})
}
async function postRefund(){
 if(entry.value&&await save('refund',{id:entry.value.id,expected:entry.value.refund,amount:refund.value}))show.value=''
}
const loginBusy=computed(()=>loginState.busy)
const ownLogin=computed(()=>loginState.provider===provider)
const webProgress=computed(()=>loginState.text==='正在打开登录窗口…'?loginState.text:
 loginState.text.includes('正在保存')?'正在保存授权…':loginState.text.includes('正在核对')?'正在核对账户…':
 loginState.text.includes('正在读取')?'正在读取分组…':'正在网页登录…')
async function login(kind:'webLogin'|'subLogin'|'newApiLogin'){
 if(loginBusy.value)return
 const web=kind==='webLogin',request=loginState.request+1
 Object.assign(loginState,{provider,kind,request,busy:true,cancellable:false,status:'',text:kind==='subLogin'?'正在打开邮箱登录…':'正在打开登录窗口…'})
 try{
  const result=await call<{status:string;message:string}>(kind,{provider,request,host:web?webHost.value:site.host})
  if(loginState.request!==request)return
  Object.assign(loginState,{text:result.message,status:result.status,cancellable:false})
  if(result.status==='connected'){
   toast(result.message)
   await updateAuthorization(provider)
   if(web){site.kind='sub2api';site.host=webSite.value||site.host}
   show.value=''
  }
 }catch(e){loginState.text=loginState.status==='connected'?'授权已保存，请重新打开此页更新状态':'登录未完成，请重试'}
 finally{if(loginState.request===request){loginState.busy=false;loginState.cancellable=false}}
}
async function webLogout(){
 if(await ask('解除网页授权并清除此登录档案？原倍率保留，相关密钥关联和自动同步将停止。')){
  await call('webLogout',{provider});await updateAuthorization(provider)
  if(ownLogin.value)loginState.text=''
  toast('已解除网页倍率授权')
 }
}
async function bind(){
 if(loginBusy.value)return
 if(await call<boolean>('bind',site)){site.user='';show.value='';await refresh();toast('已绑定，正在查询余额')}
}
async function disconnect(){if(await ask(webSite.value?'解除余额查询授权？网页倍率和原有观测保留。':'解除绑定并移除本机授权？原有观测保留。'))void save('unbind',{provider})}
let splitId=0
async function split(editGift:boolean){
 await nextTick()
 const seq=++splitId
 const part=editGift?gift.value:mark.credit
 if(!part||!selected.value||!amount.value||mark.kind!=='混合'||+part>+amount.value)return
 const rest=await call<string>('split',{total:amount.value,part})
 if(seq===splitId){if(editGift)mark.credit=rest;else gift.value=rest}
}
function edit(row:Row){
 selected.value=row;amount.value=row.observation.net??''
 Object.assign(mark,blank(),row.mark||{})
 mark.unit||=currency
 gift.value=''
 void split(false)
}
async function annotate(){
 if(!selected.value)return
 if(selected.value.mark?.paid&&!['充值','混合'].includes(mark.kind)&&!await ask('更改类型后，此笔远程到账的实际支付将不再计入实付。确认？'))return
 if(mark.kind==='混合'){
  const rest=await call<string>('split',{total:amount.value,part:mark.credit})
  const normalized=(v:string)=>v.replace(/^0+(?=\d)/,'').replace(/(\.\d*?)0+$/,'$1').replace(/\.$/,'')
  if(!gift.value||!/^\d+(\.\d+)?$/.test(gift.value)||normalized(rest)!==normalized(gift.value)){error.value='请核对赠送金额';return}
 }
 const o=selected.value.observation
 if(amount.value!==o.net&&!await ask('到账金额 '+o.net+' → '+amount.value+' '+currency+'。将按新分类更新本地账目，保留原观测。确认更正？'))return
 if(await save('annotate',{id:o.id,expected:o.revision,amount:amount.value,mark:{...mark,paid:mark.paid||null}}))close()
}
async function reconcile(){
 const stamp=(v:string)=>Date.parse(v+'Z')-state.settings.offset*60000
 const args={provider,from:stamp(range.from),until:stamp(range.until),actual:range.actual}
 const p=await call<Actual>('actual',{...args,confirm:false})
 if(await ask('区间实扣 '+money(p.actual,currency)+'，本地估算 '+money(p.estimate,currency)+'，缺价 '+(p.missing<0?'未知':p.missing)+' 笔。确认登记实扣？')&&await save('actual',{...args,confirm:true}))show.value=''
}
</script>
<template>
<template v-if="mode==='本地消费校准'">
 <Calibration :account="account"/>
 <details class="panel"><summary @click="manual=!manual">手工实扣登记与退款</summary>
  <Remote v-if="manual" :account="account" mode="实扣登记"/>
 </details>
</template>
<section v-else-if="!editId&&mode!=='实扣登记'" class="panel stack">
 <div class="spread wrap"><h2>{{setupMode?'远程账户':mode==='待核对'?'核对重复到账' :'远程观测流水'}}</h2>
  <div v-if="remote&&active" class="row wrap"><small>{{remote.state}} {{remote.last?date(remote.last.at,true):''}} · 余额 {{money(remote.last?.balance,currency)}}</small>
  <button @click="save('remote',{provider},'已请求余额')">刷新余额</button><button v-if="setupMode" :disabled="loginBusy" @click="disconnect">解除绑定</button></div>
 </div>
 <template v-if="setupMode">
  <small v-if="loginBusy||ownLogin&&loginState.text" role="status" :class="{warning:!loginBusy&&!['connected','cancelled'].includes(loginState.status)}">{{ownLogin?loginState.text:'其他账户正在登录'}}{{loginBusy?' · 完成或取消后可更换授权':''}}</small>
  <button class="link" v-if="ownLogin&&loginState.cancellable" @click="call('cancelEmailLogin',{request:loginState.request})">{{loginState.kind==='newApiLogin'?'取消账户登录':'取消邮箱登录'}}</button>
  <div v-if="remote" class="stack">
   <div class="row wrap"><b>{{remote.kind}}</b><span>{{remote.address}}</span><span v-if="remote.user">用户 ID {{remote.user}}</span>
   <span v-if="remote.keyGroup">复用密钥 · {{reusable.find(g=>g.id===remote?.keyGroup)?.name}}</span></div>
   <div v-if="!show" class="row wrap"><button @click="show='更换绑定'">更换绑定</button>
    <PriceImport v-if="remote.kind==='New API'||remote.kind==='sub2api 账户'" :fixed="provider"/>
   </div>
  </div>
  <form v-if="!remote||show" class="stack" @submit.prevent="bind">
   <div class="row wrap">
    <label>账户类型<select :disabled="!!webSite||loginBusy" aria-label="站点类型" v-model="site.kind"><option>New API</option><option value="sub2api">sub2api · API Key</option><option>sub2api 账户</option><option>DeepSeek</option></select></label>
    <label v-if="site.kind!=='DeepSeek'" class="grow">站点地址<input type="url" required :readonly="!!webSite||loginBusy" :placeholder="sub?'https://example.com/keys':'https://example.com'" v-model.trim="site.host"/></label>
    <label v-if="site.kind==='New API'">用户 ID（仅令牌方式）<input required type="text" autocomplete="off" inputmode="numeric" pattern="[0-9]{1,20}" aria-label="用户 ID" placeholder="站点个人资料中的数字 ID" v-model.trim="site.user"/></label>
   </div>
   <label v-if="keyOnly&&reusable.length">余额查询授权<select aria-label="余额查询授权" v-model="site.keyGroup">
    <option value="">单独填写 API Key</option><option v-for="g in reusable" :key="g.id" :value="g.id">复用 {{g.name}} · {{g.mask}}</option>
   </select></label>
   <small v-if="site.keyGroup">仅向你确认的 HTTPS 站点查询余额。换站请重新绑定分组密钥，换钥或停用后授权失效。</small>
   <small v-else>{{site.kind==='New API'||site.kind==='sub2api 账户'?'下一步填写账户访问令牌，可查询余额、密钥别名和分组倍率，也可手动导入模型原价。':'下一步填写 API Key，仅支持查询余额。'}}{{remote?'更换后重新建立余额基线。':''}}</small>
   <small v-if="site.kind==='New API'">账号登录可自动取得用户 ID。每台设备单独登录，可在原生窗口选择记住密码。需要网页验证时请使用访问令牌。</small>
   <small v-if="site.kind==='sub2api 账户'">也可使用邮箱登录。密码不保存，站点允许时自动续期。需要人机验证时，可单独登录网页同步倍率。</small>
   <div class="row wrap">
    <button v-if="site.kind==='New API'" type="button" class="primary" :disabled="!site.host||loginBusy" @click="login('newApiLogin')">{{loginBusy&&ownLogin?'正在登录…':'账号登录'}}</button>
    <button v-if="site.kind==='sub2api 账户'" type="button" :disabled="!site.host||loginBusy" @click="login('subLogin')">{{loginBusy&&ownLogin&&loginState.kind==='subLogin'?'正在登录…':'邮箱登录'}}</button>
    <button :class="{primary:site.kind!=='New API'}" :disabled="loginBusy">{{site.keyGroup?'下一步，确认授权':site.kind==='New API'||site.kind==='sub2api 账户'?'下一步，填写访问令牌':'下一步，填写 API Key'}}</button><button v-if="remote" type="button" @click="show='';site.user=''">取消</button></div>
  </form>
  <div v-if="webSite||remote?.kind==='sub2api'||(!remote&&sub)" class="stack web-rates">
   <div class="spread wrap"><b>sub2api 网页倍率</b><span v-if="webSite" class="badge">已连接 · {{webSite}}</span></div>
   <small>{{webSite?'在价格组中点「同步倍率」核对密钥。登录失效时可重新登录，换站前请先解除网页授权。':remote?'使用上方余额站点，在独立窗口完成验证，无需 Passkey。':'填写站点根地址或 /keys 地址，在独立窗口完成站点验证，无需 Passkey。'}}</small>
   <small>登录后点「登录后连接」核对账户和分组权限。仅在加载别名时读取密钥列表，日常同步只核对已关联密钥及倍率。登录状态保存在本机，余额查询单独绑定。</small>
   <div class="row wrap">
    <button type="button" :class="{primary:!webSite}" :disabled="!webHost||loginBusy" @click="login('webLogin')">{{loginBusy&&ownLogin&&loginState.kind==='webLogin'?webProgress:webSite?'重新登录网页':'网页登录同步倍率'}}</button>
    <button v-if="webSite" :disabled="loginBusy" @click="webLogout">解除网页授权</button>
   </div>
  </div>
 </template>
 <template v-else>
  <small v-if="mode==='待核对'">请先核对同期到账和订单依据。待核对记录不增加本地余额、充值和实付，重复记录可关联手工到账或标为其他。</small>
  <small v-else>余额随查询更新。全部关联分支结束、采集追平且余额与扣费不再变化后，按账户汇总。到账推算按 1.00 {{currency}} 门槛向上取整。</small>
  <small v-if="remote?.period&&mode!=='待核对'">自 {{date(remote.period.from,true)}} 起的变动等待汇总。</small>
  <StatementDate v-if="mode==='远程观测流水'" :provider="provider" remote v-model="period"/>
  <!-- @vue-generic {Row} -->
  <StatementList v-if="mode==='远程观测流水'" :provider="provider" :day="period" :remote="true" :label="mode" v-slot="{row:{observation:o,mark:m}}">
   <ObservationRow :observation="o" :mark="m" :active="active" :currency="currency" @open="open"/>
  </StatementList>
  <div v-else class="ledger-scroll" :key="page" tabindex="0" :aria-label="mode">
   <small v-if="!rows.length">{{mode==='待核对'?'暂无待核对到账':'暂无远程观测'}}</small>
   <ObservationRow v-for="{observation:o,mark:m} in rows" :key="o.id" :observation="o" :mark="m" :active="active" :currency="currency" @open="open"/>
  </div>
  <div v-if="mode==='待核对'&&(page||rows.length===100)" class="row"><button :disabled="!page" @click="page--">上一页</button><small>第 {{page+1}} 页</small><button :disabled="rows.length<100" @click="page++">下一页</button></div>
 </template>
</section>
<Sheet v-if="selected" title="更正与校准" @close="close">
  <form class="stack receipt-form" @submit.prevent="annotate">
   <div class="spread wrap"><b>{{account.provider.name}} · {{date(selected.observation.at,true)}}</b><span>原到账 {{selected.observation.original??selected.observation.net}} {{currency}}</span></div>
   <small v-if="selected.observation.proof">{{selected.observation.proof}} {{selected.observation.verifiedAmount}}</small>
   <div class="fields">
    <label>资金类型<select v-model="mark.kind" aria-label="资金类型" @change="split(false)"><option v-for="k in ['充值','赠送','混合','退款','其他','关联']">{{k}}</option></select></label>
    <label>到账金额 · {{currency}}<input v-model="amount" aria-label="到账金额" required pattern="[0-9]*\.?[0-9]+" inputmode="decimal" :readonly="selected.mark?.kind==='关联'" @input="split(false)"/></label>
    <template v-if="mark.kind==='混合'"><label>充值部分<input v-model="mark.credit" inputmode="decimal" @input="split(false)" required/></label><label>赠送部分<input v-model="gift" inputmode="decimal" @input="split(true)" required/></label></template>
    <label v-if="mark.kind==='关联'" class="note">关联手工到账<select v-model="mark.link" required aria-label="关联手工到账"><option :value="null">选择同期手工到账</option><option v-for="m in moves" :value="m.id">{{m.day}} · {{money(m.amount,currency)}} · {{m.note}}</option></select></label>
    <template v-if="['充值','混合'].includes(mark.kind)"><label>实际支付<input v-model="mark.paid" inputmode="decimal" :placeholder="selected.observation.paymentUnknown?'留空不计入实付':'默认等额同币种'"/></label><label>支付币种<select aria-label="支付币种" v-model="mark.unit"><option>USD</option><option>CNY</option></select></label></template>
    <label class="note">备注<input v-model="mark.note" maxlength="256" placeholder="可填写核对依据"/></label>
   </div>
   <small>{{selected.mark?.kind==='关联'?'已关联手工到账，金额锁定。':'充值和赠送按差额更新本地余额，保留原始远程余额与消费。'}}</small>
   <div class="row"><button class="primary">保存更正</button><button type="button" @click="close">取消</button></div>
  </form>
</Sheet>
<section v-if="mode==='实扣登记'" class="panel stack">
 <div class="spread wrap"><h2>实扣区间 · {{currency}}</h2><div v-if="active" class="row"><button @click="show='批量导入'">批量导入</button><button class="primary" @click="show='登记实扣'">登记实扣</button></div></div>
 <div class="ledger-scroll" tabindex="0" aria-label="实扣区间" :key="page">
 <div class="empty" v-if="!actuals.length">暂无实扣记录</div>
 <div v-for="a in actuals" :key="a.id" class="spread wrap movement">
  <div>{{date(a.from,true)}} 至 {{date(a.until,true)}}<small>导入时估算 {{money(a.estimate,currency)}} · {{a.missing<0?'缺少逐笔证据':'缺价 '+a.missing+' 笔'}}</small></div>
  <div class="row">实扣 {{money(a.actual,currency)}} · 已退 {{money(a.refund,currency)}}<button v-if="active" @click="entry=a;refund=a.refund;show='退款核销'">核销退款</button></div>
 </div>
 </div>
 <div class="row" v-if="page||actuals.length===100"><button :disabled="!page" @click="page--">上一页</button><small>第 {{page+1}} 页</small><button :disabled="actuals.length<100" @click="page++">下一页</button></div>
</section>
<Sheet v-if="show&&!setupMode" :title="show" @close="show=''">
 <form v-if="show==='登记实扣'" class="stack" @submit.prevent="reconcile">
  <div class="fields"><label>起点<input type="datetime-local" v-model="range.from" required/></label><label>截止（不含）<input type="datetime-local" v-model="range.until" required/></label><label>实扣 · {{currency}}<input v-model="range.actual" required/></label></div><button class="primary">预览对账</button>
 </form>
 <form v-else-if="show==='批量导入'" class="stack" @submit.prevent="importBatch()">
  <label>每行填起点、截止（不含）、实扣 {{currency}}。使用账务时区，以逗号或制表符分隔。<textarea v-model="batch" @input="preview=[]" placeholder="2026-12-01 00:00,2026-12-02 00:00,1.25" rows="5" required/></label>
  <div class="row"><button>预览</button><button class="primary" v-if="preview.length" type="button" @click="importBatch(true)">确认 {{preview.length}} 条</button></div>
  <div v-for="a in preview">{{date(a.from,true)}} → {{date(a.until,true)}} · 实扣 {{money(a.actual,currency)}} · 估算 {{money(a.estimate,currency)}}</div>
 </form>
 <form v-else-if="entry" class="stack" @submit.prevent="postRefund"><label>该区间累计退款 · {{currency}}<input required v-model="refund"/></label><small>只冲减此区间的实扣，余额和本地估算不变。</small><button class="primary">保存核销</button></form>
</Sheet>
</template>

<style scoped>.web-rates{border-top:1px solid var(--line);padding-top:16px;overflow-wrap:anywhere}</style>
