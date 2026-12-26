'use strict';
const assert=require('node:assert/strict');
const cp=require('node:child_process');
const path=require('node:path');
const fs=require('node:fs');
const os=require('node:os');
const crypto=require('node:crypto');
const bridge=path.resolve(__dirname,'../api/bridge.js');
const root=path.dirname(bridge);
// shuiyilianmian17/fzu-attendance-assistant @ 770932559fa3dfcff6466cf506a113a28c645ce0
// 使用 Git blob ID 校验实际发货的 JS，离线构建也可以在没有 .git 的目录中执行。
const upstreamBlobs = {
 // 桌面 1.5.5 增加手动验证码登录，见 SmsLoginTests.cjs。
 // 1.6.0 仅向桥接层透传既有结果，下面同时比对去掉这几个观察字段后的上游基线。
 'bridge.js': 'dd1216385baf4cbfcf63ee676da04365639aa94d',
 'index.js': '94496a9a552c2c4a13d325afee8a569b46268d77',
 'lib/api.js': 'fe1c89fef29171046e9b85c5cb6f3442aa4d1358',
 'lib/auth-chain.js': 'bf02a5eb50f10f52bc5b649c0321eb3b668538fc',
 'lib/encrypt.js': 'ea38786ab01b3943e58605c65cd2b29129d2a73c',
 'lib/geo.js': 'cd2c6a1e5f1652281b9c89d2a7b5669f94bdfe80',
 'lib/notify.js': 'd60177a95822b3a74e8b6ca2dba331b28583bb40',
 'lib/sso.js': '7b87405fd0b69f34953629556a04b35ef740badf',
 'lib/store.js': '5599b9ce55b6291a72cf6043d66f9ce0cb37981f',
 'lib/util.js': '48cc1c11e3f77e9bb4a3438a8a566ff520ab0a4b'
};
for (const [name, expected] of Object.entries(upstreamBlobs)) {
 let bytes = fs.readFileSync(path.join(root, name));
 if (name === 'index.js') {
  assert.equal(crypto.createHash('sha1').update('blob ' + bytes.length + '\0').update(bytes).digest('hex'),'57b658223f465737c3d14bbe13edf3460a4f0115');
  bytes = Buffer.from(bytes.toString().replace(', seen: data.statusData.status, created: data.statusData.createTime','')
   .replace('      let verified;\n','').replace('        verified = v.statusData?.status;\n','')
   .replace("return { kind: 'success', verified };","return { kind: 'success' };"));
 }
 const actual = crypto.createHash('sha1').update('blob ' + bytes.length + '\0').update(bytes).digest('hex');
 assert.equal(actual, expected, name + ' 与上游基线不一致');
}
const dataDir=fs.mkdtempSync(path.join(os.tmpdir(),'fzu-bridge-'));
const today=new Date(Date.now()+8*3600000).toISOString().slice(0,10);
const callsFile=path.join(dataDir,'calls');
function invoke(scenario,options={},asyncMode=false) {
 const setup=`
 const path=require('node:path'), fs=require('node:fs');
 const root=${JSON.stringify(root)}, scenario=${JSON.stringify(scenario)};
 const today=${JSON.stringify(today)};
 const start=Date.parse(today+'T21:05:00+08:00');
 const midnight=Date.parse(today+'T00:00:00+08:00')+86400000;
 Date.now=()=>start;
 let ran=false;
 function countCall(name){fs.appendFileSync(${JSON.stringify(callsFile)}+(process.env.FZU_LOG_V1==='0'?'.baseline':''),name+'\\n');}
 const api={init:async()=>{
  countCall('status');
  if(scenario==='today'||(scenario==='submitted'&&ran))return {statusData:{status:'SUCCESS',createTime:today+' 21:05:00'}};
  if(scenario==='yesterday')return {statusData:{status:'SUCCESS',createTime:'2000-01-01 21:05:00'}};
  if(scenario==='pending'||(scenario==='accepted'&&ran))return {statusData:{status:'PROCESSING',createTime:today+' 21:05:00'}};
  if(scenario==='missing-date')return {statusData:{status:'SUCCESS'}};
  return {statusData:{status:'NONE'}};
 }};
 async function resolveApi(cfg,store,interactive){
  countCall('auth');
  console.log('[21:05:00]', '[API] POST /init.action -> 500');
  console.log('[21:05:00]', '[API] POST /init.action -> 200 secret password');
  console.log('[21:05:00]', '[init] secret account 119.195,26.0602');
  if(scenario==='auth-error')throw new Error('secret password');
  if(scenario==='sms'){
   if(!interactive&&global.fzuSmsInput)throw new Error('background sms');
   if(interactive)await global.fzuSmsInput();
  }
  return api;
 }
 async function runOnce(cfg,store,options){
  countCall('run');
  await resolveApi(cfg,store,options.interactive);
  if(scenario==='auth-retry')return {kind:'retry',auth:true,msg:'secret password'};
  const initial=await api.init();
  if(['SUCCESS','PROCESSING'].includes(initial.statusData.status))return {kind:'success',already:true,seen:initial.statusData.status,created:initial.statusData.createTime};
  if(['no-plan','not-open','window-ended','fence-error'].includes(scenario))return {kind:scenario};
  if(scenario==='no-fence')return {kind:'retry',msg:'服务端未下发签到围栏（可能未到开窗时间）'};
  if(scenario==='unknown-result')return {kind:'unexpected'};
  ran=true;
  countCall('submit');
  console.log('[21:05:00]', '[geo] 服务端围栏校验: 未通过');
  console.log('[21:05:00]', '[API] GET /clockIn.action -> 200');
  if(scenario==='throw-submit')throw new Error('secret password');
  if(scenario==='retry-submit')return {kind:'retry',msg:'签到提交失败: secret password'};
  if(scenario==='crossed-during-run')Date.now=()=>midnight;
  if(scenario==='duplicate')return {kind:'success',already:true};
  if(scenario==='no-verify')return {kind:'success'};
  const verified=await api.init();
  return {kind:'success',verified:scenario==='verify-failed'?undefined:verified.statusData.status};
 }
 require.cache[path.join(root,'index.js')]={exports:{resolveApi,runOnce}};
 require.cache[path.join(root,'lib/store.js')]={exports:{Store:class{constructor(dir,account){fs.appendFileSync(${JSON.stringify(path.join(dataDir,'caches'))},JSON.stringify({dir,account})+'\\n');}}}};
 require.cache[path.join(root,'lib/api.js')]={exports:{createClient:()=>{throw new Error('unexpected API client');}}};
 require(${JSON.stringify(bridge)});`;
 const input=JSON.stringify({account:'test-'+scenario,accountId:scenario,password:'secret',lng:119.195,lat:26.0602,dry:false,interactive:false,dataDir:path.join(dataDir,scenario),...options})+'\n'+JSON.stringify({code:'123456'})+'\n';
 if(asyncMode)return new Promise((resolve,reject)=>{const child=cp.execFile(process.execPath,['-e',setup],{encoding:'utf8'},(error,out)=>error?reject(error):resolve(out.trim().split('\n').map(line=>JSON.parse(line))));child.stdin.end(input);});
 const before=calls().length;
 function execute(enabled) {
  const child=cp.spawnSync(process.execPath,['-e',setup],{
   input,encoding:'utf8',env:{...process.env,FZU_LOG_V1:enabled?'1':'0'}
  });
  assert.equal(child.status,0,scenario);
  return child;
 }
 fs.writeFileSync(callsFile+'.baseline','');
 const baseline=execute(false);
 const expected=fs.readFileSync(callsFile+'.baseline','utf8').trim().split('\n');
 const actual=execute(true);
 assert.equal(actual.stdout,baseline.stdout,scenario+' 诊断不能改变标准输出');
 assert.deepEqual(calls().slice(before),expected,scenario+' 诊断不能改变调用顺序');
 assert.equal(baseline.stderr,'');
 assert.match(actual.stderr,/^FZU1 [A-Z_]+( [a-z]+=[A-Z0-9]+)*\n$/);
 assert.doesNotMatch(actual.stderr,/secret|119\.195|password|123456|test-/i);
 assert.match(actual.stderr,/init=500/);
 assert.doesNotMatch(actual.stderr,/init=200/);
 if(!options.dry) {
  const codes={'no-plan':'NO_PLAN','not-open':'NOT_OPEN','window-ended':'ENDED','fence-error':'OUTSIDE',
   'no-fence':'NO_FENCE','retry-submit':'SUBMIT_FAILED','auth-retry':'AUTH_REQUIRED','auth-error':'AUTH_ERROR',
   'today':'ALREADY_TODAY','pending':'PROCESSING','missing-date':'ALREADY','yesterday':'ALREADY','duplicate':'AMBIGUOUS',
   'accepted':'SUBMIT_PENDING','submitted':'SUBMITTED','unknown-result':'UNKNOWN',
   'crossed-during-run':'SUBMIT_UNCONFIRMED','verify-failed':'SUBMIT_UNCONFIRMED'};
  if(codes[scenario])assert.ok(actual.stderr.startsWith('FZU1 '+codes[scenario]+' '),scenario+' '+actual.stderr);
  if(scenario==='submitted')assert.match(actual.stderr,/geo=MISS submit=200/);
 } else assert.match(actual.stderr,scenario==='auth-error'?/^FZU1 AUTH_ERROR /:/^FZU1 PROBE/);
 return actual.stdout.trim().split('\n').map(line=>JSON.parse(line));
}
function calls(){return fs.existsSync(callsFile)?fs.readFileSync(callsFile,'utf8').trim().split('\n'):[];}
function count(){return calls().filter(call=>call==='submit').length;}
function expectCalls(scenario,options,expected){
 const before=calls().length,response=invoke(scenario,options);
 assert.deepEqual(calls().slice(before),expected,scenario);
 return response;
}
const stateModule=path.join(root,'bridge-state.js');
const stable=account=>path.join(dataDir,'api-intents',crypto.createHash('sha256').update(account.trim().toLowerCase()).digest('hex'));
const children=new Set();
function holder(account) {
 const setup=`const state=require(${JSON.stringify(stateModule)});state.acquire({account:${JSON.stringify(account)},dataDir:${JSON.stringify(path.join(dataDir,'session'))}}).then(release=>{console.log(release?'held':'blocked');if(release)process.stdin.once('data',async()=>{await release();process.exit(0);});});`;
 const child=cp.spawn(process.execPath,['-e',setup],{stdio:['pipe','pipe','pipe']});children.add(child);child.once('exit',()=>children.delete(child));
 child.first=new Promise((resolve,reject)=>{let output='';const timer=setTimeout(()=>reject(new Error('锁测试子进程未响应')),10000);child.stdout.on('data',chunk=>{output+=chunk;if(output.includes('\n')){clearTimeout(timer);resolve(output.trim());}});child.once('error',reject);});
 return child;
}
async function terminate(child) {const exited=new Promise(resolve=>child.once('exit',resolve));child.kill();await exited;}
(async()=>{try {
 const noSubmit=['auth','run','auth','status'];
 const submitted=[...noSubmit,'submit','status'];
 const success={success:true,message:'本次提交签到成功。'};
 const processing={success:true,message:'服务器正在处理签到，本次未重复提交。'};
 const unknownDate={success:true,message:'服务器已有签到记录，日期未确认为今天。本次未提交。'};
 const failed={success:false,message:'接口尚未完成签到，请检查服务器时段、位置与登录状态。'};
 const authFailed={success:false,message:'接口登录或请求失败。请检查账号、密码、网络，必要时点击检查连接完成短信验证。'};
 const probe={success:false,message:'接口连接成功，已读取服务器签到状态。'};
 for(const [scenario,result] of Object.entries({today:{success:true,message:'今天已签到，本次未重复提交。'},pending:processing,yesterday:unknownDate,'missing-date':unknownDate})) {
  assert.deepEqual(expectCalls(scenario,{},noSubmit),[result],scenario+' 沿用上游已签到语义');
  assert.deepEqual(expectCalls(scenario,{dry:true},['auth','status']),[{success:false,message:'连接正常。'+result.message}]);
 }
 assert.deepEqual(expectCalls('duplicate',{},[...noSubmit,'submit']),[{success:true,message:'接口按成功处理，无法确认本次是否新增签到。'}]);
 assert.deepEqual(expectCalls('accepted',{},submitted),[{success:true,message:'本次签到已提交，服务器仍在处理。'}]);
 assert.deepEqual(expectCalls('submitted',{},submitted),[success]);
 assert.deepEqual(expectCalls('no-verify',{},[...noSubmit,'submit']),[{success:true,message:'本次提交接口返回成功。'}]);
 for(const scenario of ['crossed-during-run','verify-failed'])
  assert.deepEqual(expectCalls(scenario,{},submitted),[{success:true,message:'提交接口返回成功，复查未确认签到结果。'}]);
 for(const scenario of ['no-plan','window-ended','fence-error','no-fence','unknown-result']) {
  assert.deepEqual(expectCalls(scenario,{},noSubmit),[failed],scenario);
 }
 assert.deepEqual(expectCalls('not-open',{},noSubmit),[{success:false,message:'未到服务器签到时间。'}]);
 assert.deepEqual(expectCalls('auth-retry',{},['auth','run','auth']),[failed]);
 assert.deepEqual(expectCalls('auth-error',{},['auth']),[authFailed]);
 assert.deepEqual(expectCalls('retry-submit',{},[...noSubmit,'submit']),[failed]);
 assert.deepEqual(expectCalls('throw-submit',{},[...noSubmit,'submit']),[authFailed]);
 assert.deepEqual(expectCalls('dry',{dry:true},['auth','status']),[probe]);
 assert.deepEqual(expectCalls('auth-error',{dry:true},['auth']),[authFailed]);
 assert.deepEqual(expectCalls('sms',{dry:true},['auth','status']),[probe],'后台检查不请求短信');
 const sms=expectCalls('sms',{dry:true,interactive:true},['auth','status']);
 assert.deepEqual(sms,[{sms:true},probe]);
 assert(!JSON.stringify(sms).includes('secret'),'输出不泄露凭据');
 const oldAccount='legacy-ledger-identity',oldSession=path.join(dataDir,oldAccount);
 const oldLedger=stable(oldAccount),oldRecord=JSON.stringify({date:today,status:'pending'});
 fs.mkdirSync(oldSession,{recursive:true});fs.mkdirSync(oldLedger,{recursive:true});
 const oldFiles=[path.join(oldSession,'submission.json'),path.join(oldLedger,today+'.json')];
 for(const file of oldFiles)fs.writeFileSync(file,oldRecord);
 for(const interactive of [false,true]) {
  assert.deepEqual(expectCalls('submitted',{account:oldAccount,dataDir:oldSession,interactive},submitted),[success],'遗留本地账本不改变任何签到调用');
 }
 for(const file of oldFiles)assert.equal(fs.readFileSync(file,'utf8'),oldRecord);
 const inactive=stable('inactive-removed'),old=new Date('2000-01-01');fs.mkdirSync(inactive,{recursive:true});
 for(const name of ['2000-01-01.json','2000-01-01.json.tmp','legacy-'+'b'.repeat(32)+'.json','damaged-copy']){const file=path.join(inactive,name);fs.writeFileSync(file,'{}');fs.utimesSync(file,old,old);}
 invoke('dry',{account:'cleanup-other',dry:true});assert(fs.existsSync(inactive),'检查连接不触发独立账本清理');
 const preload=path.join(dataDir,'prune-failure.cjs');
 const lockedPath=path.join(inactive,'2000-01-01.json');
 const nightClock=path.join(dataDir,'night-clock.cjs');
 fs.writeFileSync(nightClock,"Date.now=()=>Date.parse('2026-12-07T23:59:50+08:00');");
 const nightSweep=cp.spawnSync(process.execPath,['--require',nightClock,stateModule,'--scheduled-prune',path.join(dataDir,'api-intents')]);
 assert.equal(nightSweep.status,2,'a delayed scheduled process yields the check-in window');
 assert(fs.existsSync(lockedPath));
 fs.writeFileSync(preload,"const fs=require('node:fs');const remove=fs.unlinkSync;fs.unlinkSync=function(file){if(file==="+JSON.stringify(lockedPath)+"){const error=new Error('fixture');error.code='EACCES';throw error;}return remove(file);};");
 const failedPrune=cp.spawnSync(process.execPath,['--require',preload,stateModule,'--prune',path.join(dataDir,'api-intents')]);
 assert.equal(failedPrune.status,1,'CLI must signal a recoverable cleanup failure');
 assert(fs.existsSync(lockedPath));
 const crossingFault=path.join(dataDir,'crossing-fault.cjs');
 fs.writeFileSync(crossingFault,"const fs=require('node:fs');let clock='20:58:58';Date.now=()=>Date.parse('2026-12-07T'+clock+'+08:00');const unlink=fs.unlinkSync;fs.unlinkSync=function(file){if(file==="+JSON.stringify(lockedPath)+"){clock='20:59:00';throw Object.assign(new Error('fixture'),{code:'EACCES'});}return unlink(file);};");
 const partial=cp.spawnSync(process.execPath,['--require',crossingFault,stateModule,'--scheduled-prune',path.join(dataDir,'api-intents')]);
 assert.equal(partial.status,1,'an earlier I/O failure takes precedence over deferring the remaining work');
 cp.execFileSync(process.execPath,[stateModule,'--prune',path.join(dataDir,'api-intents')]);assert(!fs.existsSync(inactive),'独立维护清理过期散列身份、损坏副本和临时文件');
 const absentPrune=path.join(dataDir,'no-accounts','api-intents');cp.execFileSync(process.execPath,[stateModule,'--prune',absentPrune]);assert(!fs.existsSync(absentPrune),'无账号的维护不创建空账本根');
 const lastRemoved=stable('last-account-removed');fs.mkdirSync(lastRemoved,{recursive:true});fs.writeFileSync(path.join(lastRemoved,'2000-01-01.json'),JSON.stringify({date:'2000-01-01',status:'pending'}));
 cp.execFileSync(process.execPath,[stateModule,'--prune',path.join(dataDir,'api-intents')]);assert(!fs.existsSync(lastRemoved),'删除最后账号后仅本地CLI也清理过期身份');
 const inaccessible=stable('unrelated-corrupt');fs.writeFileSync(inaccessible,'not a directory');
 assert.deepEqual(expectCalls('submitted',{account:'isolated-healthy',dataDir:path.join(dataDir,'isolated-healthy')},submitted),[success],'其他身份路径损坏不影响本次请求');
 const parallelAccounts=['normal-parallel-a','normal-parallel-b'],parallelBefore=count();
 const parallelResults=await Promise.all(parallelAccounts.map(account=>invoke('submitted',{account,dataDir:path.join(dataDir,account)},true)));
 assert.deepEqual(parallelResults,[[success],[success]],'正常桥接入口不同身份同时执行互不阻塞');
 assert.equal(count(),parallelBefore+2);
 const competitors=Array.from({length:8},()=>holder('parallel-identity'));
 const results=await Promise.all(competitors.map(child=>child.first));assert.equal(results.filter(result=>result==='held').length,1,'同时竞争仅一个内核拥有者');
 const owner=competitors[results.indexOf('held')];
 const activePrune=stable('parallel-identity'),activeFile=path.join(activePrune,'2000-01-01.json');fs.mkdirSync(activePrune,{recursive:true});fs.writeFileSync(activeFile,'{}');
 cp.execFileSync(process.execPath,[stateModule,'--prune',path.join(dataDir,'api-intents')]);assert(fs.existsSync(activeFile),'维护跳过同一管道锁仍被请求占用的身份');
 const other=holder('independent-identity');assert.equal(await other.first,'held','不同身份独立执行');await terminate(other);
 const blocked=holder('PARALLEL-IDENTITY');assert.equal(await blocked.first,'blocked','同身份大小写与会话编号不绕过锁');
 await terminate(owner);
 cp.execFileSync(process.execPath,[stateModule,'--prune',path.join(dataDir,'api-intents')]);assert(!fs.existsSync(activePrune),'请求释放锁后下轮本地维护恢复清理');
 const restored=holder('parallel-identity');assert.equal(await restored.first,'held','强杀拥有者后内核立即释放，不需删锁');
 const stillBlocked=holder('parallel-identity');assert.equal(await stillBlocked.first,'blocked','旧竞争者不能删除新拥有者锁');await terminate(restored);
 const caches=fs.readFileSync(path.join(dataDir,'caches'),'utf8').trim().split('\n').map(JSON.parse);
 for(const account of parallelAccounts)assert.deepEqual(caches.filter(cache=>cache.account===account),[{dir:path.join(dataDir,account),account}],'账号缓存分离');
 console.log('通过：上游调用与回包、遗留账本隔离、账号目录分离、独立七天清理、八进程竞争与强杀恢复（均为离线替身）。');
}finally{for(const child of children)child.kill();fs.rmSync(dataDir,{recursive:true,force:true});}})().catch(error=>{console.error(error);process.exitCode=1;});
