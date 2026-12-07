'use strict';
const readline = require('node:readline');
const path = require('node:path');
const fs = require('node:fs');
const state = require('./bridge-state');
const input = readline.createInterface({input:process.stdin});
const lines = input[Symbol.asyncIterator]();
const emit = data => process.stdout.write(JSON.stringify(data)+'\n');
console.log = () => {};
console.error = () => {};
const day = () => new Date(Date.now()+8*3600000).toISOString().slice(0,10);
let request, operationDate, releaseLock, intent=false;
function result(status,message) { emit({status,success:status==='success'&&!request.dry,accountId:request.accountId,account:request.account,date:operationDate,message}); }
function readJson(file) {try{return JSON.parse(fs.readFileSync(file,'utf8'));}catch{return null;}}
function saveIntent(ledger,status) {ledger.save(status);}
function confirmed(data) {
 const s=data&&data.statusData;
 return !!(s&&s.status==='SUCCESS'&&typeof s.createTime==='string'&&/^\d{4}-\d{2}-\d{2}(?:[ T]|$)/.test(s.createTime)&&s.createTime.slice(0,10)===operationDate);
}
function undecided(data) {const s=data&&data.statusData;return !!(s&&(s.status==='PROCESSING'||s.status==='SUCCESS'));}
(async () => {
 const first=await lines.next();
 if(first.done)return;
 request=JSON.parse(first.value);
 operationDate=request.date||day();
 if(!/^\d{4}-\d{2}-\d{2}$/.test(operationDate))throw new Error('Invalid date');
 if(!request.account||!request.accountId||!request.dataDir||!Number.isFinite(request.lng)||!Number.isFinite(request.lat))throw new Error('Invalid request');
 fs.mkdirSync(request.dataDir,{recursive:true});
 releaseLock=await state.acquire(request);
 if(!releaseLock){result('pending','此账号已有请求正在处理，本次未重复提交。');return;}
 // 兼容单账号缓存：只迁移认证账号完全一致的文件，不修改旧缓存。
 const credential=path.join(request.dataDir,'.credential.json');
 if(!fs.existsSync(credential)&&request.legacyDataDir) {
  const legacy=path.join(request.legacyDataDir,'.credential.json'), cached=readJson(legacy);
  if(cached&&cached.account===request.account)fs.copyFileSync(legacy,credential,fs.constants.COPYFILE_EXCL);
 }
 const {resolveApi,runOnce}=require('./index');
 const {Store}=require('./lib/store');
 const store=new Store(request.dataDir,request.account);
 const cfg={...request,wait:false,retry:0,jitterSeconds:0,restKey:'',caIsNo:'0'};
 if(request.interactive) {
  global.fzuSmsInput=async()=>{emit({sms:true});const next=await lines.next();return next.done?'':String(JSON.parse(next.value).code||'');};
  global.fzuSmsInput.close=()=>{};
 } else delete global.fzuSmsInput;
 let ledger;
 try{ledger=await state.ledger(request,operationDate);}
 catch(error){
  // A local read/migration failure cannot establish whether a request was sent.
  // Keep an existing pending calendar entry pending; authentication errors below
  // retain their original handling.
  intent=!request.dry;
  throw error;
 }
 // 损坏的账本保持未知，禁止直接覆盖后重新提交。
 intent=ledger.pending;
 const api=await resolveApi(cfg,store,!!request.interactive);
 const initial=await api.init();
 if(request.dry){result('probe',confirmed(initial)?'连接成功，服务器显示今日签到成功；本次只检查连接。':undecided(initial)?'连接成功，服务器状态处理中或日期未确认；本次只检查连接。':'连接成功，已读取服务器状态；本次只检查连接。');return;}
 if(confirmed(initial)){saveIntent(ledger,'success');result('success','服务器已确认今日签到成功。');return;}
 if(request.verifyOnly||intent||undecided(initial)) {
  result('pending','服务器结果尚未确认，仅查询状态，不重复提交。');return;
 }
 // 跨午夜后不新建昨日提交；意图和确认始终绑定请求启动日期。
 if(day()!==operationDate){result('failed','已跨入次日，本次未提交；将按新一天计划执行。');return;}
 // 在沿用原有正常授权提交流程前持久化意图，超时或重启后只复查。
 saveIntent(ledger,'pending');intent=true;
 const outcome=await runOnce(cfg,store,{interactive:!!request.interactive,lng:request.lng,lat:request.lat});
 if(['no-plan','not-open','window-ended','fence-error'].includes(outcome.kind)) {
  saveIntent(ledger,'failed');intent=false;result('failed',outcome.kind==='not-open'?'未到服务器签到时间。':'服务器计划、时段或位置条件未满足，本次未完成签到。');return;
 }
 const verification=await api.init();
 if(confirmed(verification)){saveIntent(ledger,'success');intent=false;result('success','服务器已确认今日签到成功。');}
 else result('pending','请求结果尚未得到当天成功状态确认，后续仅查询，不重复提交。');
})().catch(()=>{
 if(request)result(intent?'pending':request.dry?'unknown':'failed',intent?'请求结果未确认，后续仅查询状态，不重复提交。':'接口登录或请求未完成，请检查账号、密码和网络；需要短信验证时请手动检查连接。');
}).finally(async()=>{
 delete global.fzuSmsInput;
 if(releaseLock)await releaseLock();
 input.close();
});
