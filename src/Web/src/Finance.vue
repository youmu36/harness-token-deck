<script lang="ts">
import {ref,reactive,computed,watch} from 'vue'
import {financeReady,hidden,tab,walletId,wallets,overview,vendor,uid,money,date,save,call,revision,loginState,type Charge} from './store'
const creating=ref(false), opening=reactive({id:uid(),name:'',currency:'USD',credit:'0',spent:'0',amount:''})
type Movement={id:string;revision:number;day:string;at:number;kind:string;amount:string;credit:string;gift:string;paid:string|null;unit:string|null;note:string|null;before:string|null;after:string|null;balanceDelta:string|null}
type Entry={other:string;pending:string;day:string;local:string|null;expense:Charge;estimate:string|null;income:string;gift:string;change:string;refund:string;missing:number}
</script>
<script setup lang="ts">
import {ask} from './confirm'
import Icon from './Icon.vue'
import StatementList from './StatementList.vue'
import StatementDate from './StatementDate.vue'
import Remote from './Remote.vue'
import Supplier from './Supplier.vue'
import Sheet from './Sheet.vue'
const local=ref(false),list=ref('active'),action=ref(''),section=ref('本地资金流水')
const diaryRemote=ref(localStorage.getItem('diaryView')==='remote')
const period=ref(''),readingDiary=ref(false)
watch(diaryRemote,remote=>localStorage.setItem('diaryView',remote?'remote':'local'))
const flowNames=['本地资金流水','远程观测流水']
const hiddenFlow=ref(localStorage.getItem('hiddenFlow')||'')
const panes=computed(()=>[...flowNames.filter(n=>n!==hiddenFlow.value),'日记账本','本地消费校准',...(account.value?.available.pending?['待核对']:[])])
function toggleFlow(n:string){
 hiddenFlow.value=hiddenFlow.value===n?'':n
 localStorage.setItem('hiddenFlow',hiddenFlow.value)
 if(section.value===hiddenFlow.value)section.value=panes.value[0]
}
const account=computed(()=>vendor(walletId.value)), provider=computed(()=>account.value!.provider), w=computed(()=>account.value!.wallet)
section.value=panes.value[0]
const filtered=computed(()=>wallets.value.filter(x=>x.provider.state===list.value))
const fields=computed<Record<string,string>>(()=>({'累计消费':w.value.netSpent,'历史消费':w.value.pastSpent,'消费总额':w.value.totalSpent,'历史充值':w.value.pastCredit}))
const correction=reactive({field:'消费总额',target:'',linked:true,note:''})
const receipts=ref<Movement[]>([]),receiptPage=ref(0)
async function chooseReceipt(p=0){
 const provider=walletId.value
 const data=await call<Movement[]>('receipts',{provider,page:p})
 if(provider!==walletId.value||section.value!=='本地消费校准')return
 receipts.value=data;receiptPage.value=p;action.value='调整充值与赠送'
}
function editReceipt(m:Movement){
 action.value=''
 if(m.kind==='入账')modify(m)
 else classify(m.id)
}
const diary=ref<Entry[]>([]),target=ref(''),remoteId=ref('')
function fresh(){return {id:uid() as string,expected:null as number|null,credit:'0',gift:'0',paid:'',unit:provider.value.currency,note:''}}
const fund=ref<ReturnType<typeof fresh>>(),original=ref('')
async function localType(kind:string){
 if(!fund.value||!original.value)return
 if(kind==='赠送'){fund.value.credit='0';fund.value.gift=original.value}
 if(kind==='充值'){fund.value.credit=original.value;fund.value.gift='0'}
}
watch([walletId,tab],()=>{section.value=panes.value[0];action.value='';diary.value=[];remoteId.value='';local.value=false;list.value='active'})
watch([walletId,tab,section,diaryRemote],()=>{period.value='';remoteId.value=''})
watch(period,()=>{diary.value=[]},{flush:'sync'})
let seq=0
async function statement(){
 const provider=walletId.value,n=++seq
 if(!provider||hidden.value||tab.value!=='钱包'||!period.value)return
 if(section.value==='日记账本'){
  readingDiary.value=true
  try{
   const data=await call<Entry[]>('diary',{provider,month:period.value,remote:diaryRemote.value})
   if(seq===n)diary.value=data
  }finally{if(seq===n)readingDiary.value=false}
 }
}
watch([revision,walletId,tab,period,section,diaryRemote,hidden],()=>statement(),{immediate:true})
async function create(){const x=opening;if (await save('create',{provider:{id:x.id,name:x.name,currency:x.currency},opening:x.amount===''?null:x.amount,credit:x.credit,spent:x.spent},'供应商与主钱包已开立')){creating.value=false;walletId.value=x.id;Object.assign(x,{id:uid(),name:'',amount:'',credit:'0',spent:'0'})}}
function modify(m?:Movement){
 original.value=m?.amount||''
 fund.value=m?{id:m.id,expected:m.revision,credit:m.credit,gift:m.gift,paid:m.paid??'',unit:m.unit||provider.value.currency,note:m.note||''}:fresh()
 action.value=m?'更正与校准':'登记到账'
}
async function record(){
 const f=fund.value!
 if(f.paid&&+f.credit===0&&!await ask('改为赠送后将移除这笔实际支付，确认？'))return
 if(await save('fund',{...f,provider:walletId.value,paid:f.paid===''?null:f.paid})){action.value='';section.value=panes.value[0]}
}
function correct(field='消费总额'){
 Object.assign(correction,{field,target:field.startsWith('历史')?fields.value[field]:'',linked:!field.startsWith('历史'),note:''})
 action.value='更正账目'
}
async function correctAmount(){
 const provider=walletId.value
 const data={provider,...correction,expected:fields.value[correction.field],expectedBalance:w.value.balance}
 const preview=await call<Movement>('correction',{...data,confirm:false})
 if(provider!==walletId.value||!await ask(data.field+' '+preview.before+' → '+preview.after+'，本地余额变动 '+preview.balanceDelta+'。保留原用量和每日消费，确认更正？'))return
 if(await save('correction',{...data,confirm:true})){action.value='';section.value=panes.value[0]}
}
async function adjust(){
 if(target.value==='')return
 const providerId=walletId.value
 const {expected,balance,delta}=await call<{expected:string;balance:string;delta:string}>('adjustment',{expected:w.value.balance,balance:target.value})
 if(providerId===walletId.value&&await ask(`本地余额 ${expected} → ${balance}，调整 ${delta}，确认？`))
  if(await save('adjust',{provider:providerId,expected,balance})){target.value='';action.value=''}
}
const small=ref<Movement[]>([]),chosen=ref<string[]>([])
async function reviewSmall(){
 const provider=walletId.value
 const rows=await call<Movement[]>('smallReceipts',{provider})
 if(provider!==walletId.value)return
 small.value=rows;chosen.value=[]
 action.value='复核旧版小额充值'
}
async function dismissSmall(){
 if(!chosen.value.length||!await ask('将选中的 '+chosen.value.length+' 笔删除，并从累计充值和默认实付中剔除？余额保持不变。'))return
 if(await save('dismissSmall',{provider:walletId.value,ids:chosen.value},'已排除所选记录')){action.value=''}
}
function classify(id:string){remoteId.value=id.slice(7)}
function label(m:Movement){return m.kind==='入账'?+m.credit===0?'赠送':+m.gift===0?'充值':'充值与赠送':m.kind}
</script>
<template>
<p v-if="!financeReady">正在读取账户…</p>
<template v-else-if="!account">
 <div class="spread wrap">
  <h2>{{tab==='供应商'?'本地供应商':'钱包总览'}}</h2>
  <div class="row wrap">
   <select v-if="wallets.some(x=>x.provider.state!=='active')" v-model="list" aria-label="显示范围">
    <option value="active">使用中</option><option value="archived">已归档</option><option value="deleted" v-if="tab==='钱包'">已删除 · 历史账目</option>
   </select>
   <button class="primary" v-if="tab==='供应商'||!wallets.length" @click="creating=true"><Icon name="plus"/>创建供应商</button>
  </div>
 </div>
 <Sheet v-if="creating" title="创建供应商" @close="creating=false"><form class="stack" @submit.prevent="create"><div class="fields"><label>供应商名称<input v-model.trim="opening.name" required/></label><label>账户币种<select v-model="opening.currency"><option>USD</option><option>CNY</option></select></label><label>历史充值<input inputmode="decimal" pattern="[0-9]*\.?[0-9]+" v-model="opening.credit" required/></label><label>历史消费<input inputmode="decimal" pattern="[0-9]*\.?[0-9]+" v-model="opening.spent" required/></label><label>当前余额<input inputmode="decimal" placeholder="历史充值减历史消费" v-model="opening.amount"/></label></div><button class="primary">创建并开账</button></form></Sheet>
 <template v-if="tab==='钱包'&&list==='active'">
  <section class="panel fields" v-for="b in overview" :key="b.currency">
   <div v-for="(v,k) in {'可用余额':b.balance,'今日消费':b.day,'本月消费':b.month,'本月实际支付':b.paid}">
    <small>{{k}} · {{b.currency}} {{k==='今日消费'?b.daySource:k==='本月消费'?b.monthSource:''}}</small><h2>{{money(v,b.currency)}}</h2>
   </div>
   <small v-if="b.monthMissing">今日 {{b.dayMissing}} 笔、本月 {{b.monthMissing}} 笔未计价，仅列已知小计</small>
  </section>
 </template>
 <div v-if="filtered.length" class="grid">
  <button class="card account stack" v-for="a in filtered" :key="a.provider.id" @click="walletId=a.provider.id">
   <div class="spread"><h2>{{a.provider.name}}</h2><Icon name="arrow"/></div>
   <strong>{{money(a.available.amount,a.provider.currency)}}</strong>
   <small>{{a.available.source}} · {{a.provider.currency}} {{a.wallet.missing?'· 存在未计价用量':''}}</small>
   <span v-if="tab==='供应商'">{{a.groupCount}} 个价格组 · {{a.available.remote?.state||(a.available.webSite?'已连接网页倍率':'未连接')}}</span>
   <span v-else>今日 {{money(a.today.amount,a.provider.currency)}} · 本月 {{money(a.thisMonth.amount,a.provider.currency)}}<small>{{a.today.source}} / {{a.thisMonth.source}}</small></span>
   <small v-if="tab==='供应商'&&loginState.busy&&loginState.provider===a.provider.id" role="status">{{loginState.text}}</small>
   <span class="warning" v-if="a.available.pending">{{a.available.pending}} 笔待核对</span>
  </button>
 </div>
 <div v-else class="empty panel">{{wallets.length?'此范围内没有账户':'暂无供应商，创建后将同步开立本地主钱包。'}}</div>
</template>
<template v-else>
 <div class="spread wrap"><button class="link" @click="walletId=''">← 返回总览</button><h2>{{provider.name}} · {{provider.currency}}</h2><button v-if="provider.state!=='deleted'" @click="tab=tab==='钱包'?'供应商':'钱包'">{{tab==='钱包'?'配置供应商':'查看钱包'}}</button></div>
 <Supplier v-if="tab==='供应商'" :key="provider.id" :account="account"/>
 <template v-else>
  <section class="panel stack wallet-summary">
   <header><div><div class="row wrap"><small>{{local?'本地余额':account.available.source}}</small><button class="link" v-if="account.available.remote" @click="local=!local">{{local?'查看默认余额':'查看本地余额'}}</button><small v-if="w.missing">{{w.missing}} 笔未定价</small></div><h1>{{money(local?w.balance:account.available.amount,provider.currency)}}</h1></div>
    <div class="row wrap" v-if="provider.state==='active'"><button @click="target='';action='余额校准'">校准余额</button><button @click="correct()">更正账目</button><button class="primary" @click="modify()"><Icon name="plus"/>登记到账</button></div><small v-else>历史账目 · 只读</small>
   </header>
   <div class="metrics"><div v-for="(v,k) in {'累计充值':account.credit,'历史充值':w.pastCredit,'充值总额':account.totalCredit,'累计消费':account.postedSpend,'历史消费':w.pastSpent,'消费总额':account.postedTotal}"><button class="link history-edit" v-if="provider.state==='active'&&k.startsWith('历史')" @click="correct(k)" :aria-label="'调整'+k">调整</button><small>{{k}}{{k==='累计消费'&&account.available.remote?' · 本地':''}}</small><b>{{money(v,provider.currency)}}</b><small v-if="k==='历史充值'">累计赠送　{{money(w.gift,provider.currency)}}</small>
    <small class="pending-money" v-if="k==='累计消费'" title="已计入本地余额，分支结算后转入累计消费">待处理 {{money(account.pendingSpend,provider.currency,10)}}</small>
    <small class="pending-money" v-if="k==='累计充值'" title="待核对的远程到账，可能与本地登记重复">待核对 {{money(account.pendingReceipt,provider.currency,10)}}</small>
   </div></div>
   <small v-if="Number(account.pendingSpend)||Number(account.pendingRemote)">本地消费已从余额扣除，生成流水后计入累计和总额。<template v-if="Number(account.pendingRemote)">远程待结算{{account.available.remote?.period?.debit==null?'净减少':'消费'}} {{money(account.pendingRemote,provider.currency,10)}}，仅供对照。</template></small>
  </section>
  <div v-if="account.available.smallCount&&provider.state==='active'" class="spread wrap review">
   <span>旧版有 {{account.available.smallCount}} 笔低于 1.00 的远程充值，共 {{money(account.available.smallTotal,provider.currency,10)}}。余额波动可能被误记为充值。</span>
   <button @click="reviewSmall">复核小额充值</button>
  </div>
  <div class="spread wrap">
   <div class="subnav"><button v-for="n in panes" :aria-pressed="section===n" @click="section=n">{{n}}{{n==='待核对'?' · '+account.available.pending:''}}</button></div>
   <details class="flow-settings"><summary>流水显示</summary><label v-for="n in flowNames" class="check"><input type="checkbox" :checked="hiddenFlow!==n" @change="toggleFlow(n)"/>{{n}}</label></details>
  </div>
  <section v-if="section==='本地资金流水'||section==='日记账本'" class="panel stack">
   <small v-if="section==='本地资金流水'">本地消费按分支结算，远程消费按整个账户汇总。两者用于对照，不重复扣款。</small>
   <template v-else>
    <div class="spread wrap">
     <div class="tabs" aria-label="日记账本视图">
      <button :class="{active:!diaryRemote}" :aria-pressed="!diaryRemote" @click="diaryRemote=false">本地账本</button>
      <button :class="{active:diaryRemote}" :aria-pressed="diaryRemote" @click="diaryRemote=true">远程账本</button>
     </div>
     <StatementDate :key="walletId+diaryRemote" v-model="period" :provider="walletId" :remote="diaryRemote" monthly/>
    </div>
    <small>{{diaryRemote?'优先显示覆盖当日的实扣，否则汇总已结区间。跨日区间计入结束日，余额推算仅供参考。':'按请求发生日汇总。充值和赠送包含已同步到账，消费采用校准后的本地金额。'}}</small>
   </template>
   <StatementDate v-if="section==='本地资金流水'" :key="walletId" v-model="period" :provider="walletId" :remote="false"/>
   <!-- @vue-generic {Movement} -->
   <StatementList v-if="section==='本地资金流水'" :provider="walletId" :day="period" :remote="false" :label="section" v-slot="{row:m}">
    <div class="spread wrap movement" :key="m.id">
     <div><small>{{m.at?date(m.at,true):m.day}}</small><b>{{label(m)}}</b> {{m.note}}<small v-if="m.before!=null">{{money(m.before,provider.currency)}} → {{money(m.after,provider.currency)}} {{m.balanceDelta!==null?' · 本地余额变动 '+money(m.balanceDelta,provider.currency):''}}</small></div>
     <div class="row wrap"><span>{{money(m.amount,provider.currency)}} <small v-if="m.unit">支付 {{money(m.paid??m.credit,m.unit)}} {{m.paid==null?'（默认）':''}}</small><small v-else-if="m.id.startsWith('remote:')&&+m.credit>0">实付未知</small></span>
      <template v-if="provider.state==='active'"><button v-if="m.kind==='入账'" @click="modify(m)">更正与校准</button><button v-else-if="m.id.startsWith('remote:')" @click="classify(m.id)">更正与校准</button></template>
     </div>
    </div>
   </StatementList>
   <div v-else class="ledger-scroll" :key="section+period+diaryRemote" tabindex="0" :aria-label="section">
    <div class="table" v-if="diary.length"><table>
     <thead><tr><th>账务日</th><th>充值</th><th>赠送</th><th>消费</th>
      <template v-if="diaryRemote"><th>退款</th><th>其他</th><th>待核对</th></template>
      <template v-else><th>原始估算</th><th>余额调整</th></template>
     </tr></thead>
     <tbody><tr v-for="d in diary" :key="d.day"><th>{{d.day}}</th>
      <td>{{money(d.income,provider.currency)}}</td><td>{{money(d.gift,provider.currency)}}</td>
      <td>{{money(d.expense.amount,provider.currency)}}<small v-if="diaryRemote">{{d.expense.source}} {{d.expense.through?date(d.expense.through).slice(-5):''}}</small><small v-else-if="d.missing">{{d.missing}} 笔未计价</small></td>
      <template v-if="diaryRemote"><td>{{money(d.refund,provider.currency)}}</td><td>{{money(d.other,provider.currency)}}</td><td>{{money(d.pending,provider.currency)}}</td></template>
      <template v-else><td>{{money(d.estimate,provider.currency)}}</td><td>{{money(d.change,provider.currency)}}</td></template>
     </tr></tbody>
    </table></div><div v-else class="empty">{{readingDiary?'正在读取账目…':'本期没有账目'}}</div>
   </div>
  </section>
  <div class="row" v-if="section==='本地消费校准'&&provider.state==='active'"><button @click="chooseReceipt()">调整充值与赠送</button></div>
  <Remote v-if="remoteId||!['本地资金流水','日记账本'].includes(section)" :key="provider.id+section" :account="account" :mode="section" :edit-id="remoteId" @close="remoteId='';if(section==='待核对'&&!account.available.pending)section=panes[0]"/>
  <Sheet v-if="action" :title="action==='更正账目'&&correction.field.startsWith('历史')?'调整'+correction.field:action" @close="action=''">
   <template v-if="action==='调整充值与赠送'">
    <div class="ledger-scroll">
     <div v-if="!receipts.length" class="empty">暂无到账记录</div>
     <div v-for="m in receipts" :key="m.id" class="movement spread">
      <div><small>{{m.day}} · {{label(m)}}　{{m.note}}</small>充值 {{money(m.credit,provider.currency)}}　赠送 {{money(m.gift,provider.currency)}}</div>
      <button @click="editReceipt(m)">调整</button>
     </div>
    </div>
    <div v-if="receiptPage||receipts.length===25" class="row"><button :disabled="!receiptPage" @click="chooseReceipt(receiptPage-1)">上一页</button><button :disabled="receipts.length<25" @click="chooseReceipt(receiptPage+1)">下一页</button></div>
   </template>
   <form v-else-if="action==='余额校准'" class="stack" @submit.prevent="adjust"><label>本地余额 · {{provider.currency}}<input v-model="target" inputmode="decimal" placeholder="目标余额" required/></label><button class="primary">校准本地余额</button></form>
   <form v-else-if="action==='更正账目'" class="stack" @submit.prevent="correctAmount">
    <small v-if="Number(account.pendingSpend)">更正按含待处理消费的金额计算，当前待处理 {{money(account.pendingSpend,provider.currency,10)}}。</small>
    <div class="fields"><label>更正项目<select v-model="correction.field" @change="correction.target=''"><option v-for="(_,k) in fields">{{k}}</option></select></label>
    <label>目标金额 · {{provider.currency}}<input inputmode="decimal" v-model="correction.target" :placeholder="'当前 '+money(fields[correction.field],provider.currency)" required/></label></div>
    <label class="check"><input type="checkbox" v-model="correction.linked"/>同步调整本地余额</label>
    <label>备注<input v-model="correction.note" maxlength="256"/></label>
    <small>更正总额时先调整累计消费，低于历史消费的部分同步修正历史消费。原用量、每日消费和远程余额保持不变。</small><button class="primary">预览更正</button>
   </form>
   <template v-else-if="action==='复核旧版小额充值'">
    <p>仅勾选你确认没有真实到账的记录。排除后不再保留该笔分类，无法恢复。</p>
    <label class="check"><input type="checkbox" :checked="chosen.length===small.length" @change="chosen=chosen.length===small.length?[]:small.map(m=>m.id)"/>全选 {{small.length}} 笔</label>
    <div class="ledger-scroll"><label v-for="m in small" :key="m.id" class="check"><input type="checkbox" :value="m.id" v-model="chosen"/>{{date(m.at,true)}} · {{m.amount}} {{provider.currency}}</label></div>
    <button class="primary" :disabled="!chosen.length" @click="dismissSmall">排除记录 · {{chosen.length}} 笔</button>
   </template>
   <template v-else-if="fund"><form class="stack receipt-form" @submit.prevent="record"><div class="row wrap" v-if="original"><b>原到账 {{original}} {{provider.currency}}</b><button type="button" @click="localType('充值')">全部充值</button><button type="button" @click="localType('赠送')">全部赠送</button></div><div class="fields"><label>充值部分<input v-model="fund.credit" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" required/></label><label>赠送部分<input v-model="fund.gift" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" required/></label><label>实际支付<input v-model="fund.paid" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" placeholder="默认等额同币种"/></label><label>支付币种<select v-model="fund.unit"><option>USD</option><option>CNY</option></select></label><label class="note">备注<input v-model="fund.note" maxlength="256"/></label></div><small v-if="original">更正后的到账金额为充值与赠送之和。差额同步调整本地余额，原有实付按填写值保留。</small><div class="row"><button class="primary">保存到账</button></div></form></template>
  </Sheet>
 </template>
</template>
</template>

<style scoped>
.wallet-summary .metrics{grid-template-columns:repeat(3,minmax(0,1fr));padding:0;border:0}
.wallet-summary .metrics>div{border:1px solid var(--line);border-radius:12px;padding:14px;background:var(--bg);font-variant-numeric:tabular-nums}
.wallet-summary .metrics b{font-size:clamp(16px,1.55vw,21px);margin:6px 0}
.history-edit{float:right;font-size:12px;padding:0}
.flow-settings{font-size:13px;cursor:pointer}.flow-settings label{padding:6px}
</style>
