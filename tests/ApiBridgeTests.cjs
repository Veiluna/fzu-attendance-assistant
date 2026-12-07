'use strict';
const assert=require('node:assert/strict');
const cp=require('node:child_process');
const path=require('node:path');
const fs=require('node:fs');
const os=require('node:os');
const crypto=require('node:crypto');
const bridge=path.resolve(__dirname,'../api/bridge.js');
const root=path.dirname(bridge);
const dataDir=fs.mkdtempSync(path.join(os.tmpdir(),'fzu-bridge-'));
function invoke(scenario,options={},fault=null,asyncMode=false) {
 const setup=`
 const path=require('node:path'), fs=require('node:fs');
 const root=${JSON.stringify(root)}, scenario=${JSON.stringify(scenario)};
 const today=new Date(Date.now()+8*3600000).toISOString().slice(0,10);
 let ran=false;
 const api={init:async()=>({statusData:scenario==='today'||(scenario==='submitted'&&ran)?{status:'SUCCESS',createTime:today+' 21:05:00'}:scenario==='yesterday'?{status:'SUCCESS',createTime:'2000-01-01 21:05:00'}:scenario==='pending'||(scenario==='accepted'&&ran)?{status:'PROCESSING',createTime:today+' 21:05:00'}:scenario==='missing-date'?{status:'SUCCESS'}:{status:'NONE'}})};
 require.cache[path.join(root,'index.js')]={exports:{resolveApi:async(cfg,store,interactive)=>{if(scenario==='auth-error')throw new Error('secret password');if(scenario==='sms'){if(!interactive&&global.fzuSmsInput)throw new Error('background sms');if(interactive)await global.fzuSmsInput();}return api;},runOnce:async()=>{ran=true;fs.appendFileSync(${JSON.stringify(path.join(dataDir,'submissions'))},'submit\\n');if(scenario==='throw-submit')throw new Error('secret password');return {kind:'success'};}}};
 require.cache[path.join(root,'lib/store.js')]={exports:{Store:class{constructor(dir,account){fs.appendFileSync(${JSON.stringify(path.join(dataDir,'caches'))},JSON.stringify({dir,account})+'\\n');}}}};
 const fault=${JSON.stringify(fault)};
 if(fault){const original=fs[fault.method];fs[fault.method]=function(...args){if(path.resolve(String(args[fault.argument||0]))===path.resolve(fault.file)){const error=new Error('synthetic ledger I/O failure');error.code=fault.code;throw error;}return original.apply(this,args);};}
 require(${JSON.stringify(bridge)});`;
 const input=JSON.stringify({account:'test-'+scenario,accountId:scenario,password:'secret',lng:119.195,lat:26.0602,dry:false,interactive:false,dataDir:path.join(dataDir,scenario),...options})+'\n'+JSON.stringify({code:'123456'})+'\n';
 if(asyncMode)return new Promise((resolve,reject)=>{const child=cp.execFile(process.execPath,['-e',setup],{encoding:'utf8'},(error,out)=>error?reject(error):resolve(out.trim().split('\n').map(line=>JSON.parse(line))));child.stdin.end(input);});
 const out=cp.execFileSync(process.execPath,['-e',setup],{input,encoding:'utf8'});
 return out.trim().split('\n').map(line=>JSON.parse(line));
}
function count(){return fs.existsSync(path.join(dataDir,'submissions'))?fs.readFileSync(path.join(dataDir,'submissions'),'utf8').trim().split('\n').length:0;}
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
 assert.equal(invoke('today')[0].status,'success','只有当天明确成功才记录成功');
 for(const scenario of ['yesterday','pending','missing-date']) {
  const before=count();const r=invoke(scenario)[0];
  assert.equal(r.success,false,scenario);assert.equal(r.status,'pending',scenario);assert.equal(count(),before,'未决状态禁止提交');
  assert.equal(fs.existsSync(path.join(dataDir,scenario,'submission.json')),false,'旧状态与处理中不是本地提交意图');
 }
 const stale=count();
 assert.equal(invoke('submitted',{account:'test-yesterday',accountId:'yesterday',dataDir:path.join(dataDir,'yesterday')})[0].status,'success');
 assert.equal(count(),stale+1,'旧状态恢复为未签后正常提交');
 const today=new Date(Date.now()+8*3600000).toISOString().slice(0,10);
 fs.mkdirSync(path.join(dataDir,'expired'),{recursive:true});
 fs.writeFileSync(path.join(dataDir,'expired','submission.json'),JSON.stringify({date:'2000-01-01',status:'pending'}));
 const expired=count();invoke('submitted',{account:'test-expired',dataDir:path.join(dataDir,'expired')});assert.equal(count(),expired+1,'昨日未决意图不阻塞新一天');
 const midnight=count();
 const crossed=invoke('submitted',{date:'2000-01-01',dataDir:path.join(dataDir,'midnight')})[0];
 assert.equal(crossed.date,'2000-01-01','回包日期绑定操作启动日期');assert.equal(crossed.status,'failed');assert.equal(count(),midnight,'跨午夜不新发起旧日提交');
 const before=count();assert.equal(invoke('submitted')[0].status,'success');assert.equal(count(),before+1);
 assert.equal(invoke('accepted')[0].status,'pending');
 const pending=count();assert.equal(invoke('accepted')[0].status,'pending');assert.equal(count(),pending,'未决意图跨进程恢复只查询');
 const confirmedBefore=count();invoke('accepted',{account:'test-submitted',dataDir:path.join(dataDir,'submitted')});assert.equal(count(),confirmedBefore,'已成功意图防服务器后续丢失状态后重复提交');
 assert.equal(invoke('throw-submit')[0].status,'pending');const unknown=count();invoke('throw-submit');assert.equal(count(),unknown,'提交异常禁止重复提交');
 const dry=count();assert.equal(invoke('dry',{dry:true})[0].success,false);assert.equal(count(),dry,'检查连接不提交');
 const verify=count();assert.equal(invoke('verify',{verifyOnly:true})[0].status,'pending');assert.equal(count(),verify,'恢复只查询');
 const auth=count();assert.equal(invoke('auth-error')[0].status,'failed');assert.equal(count(),auth);assert(!fs.existsSync(path.join(dataDir,'auth-error','submission.json')),'无副作用预检失败不制造意图');
 for(const [label,method,code,sourceKind,argument] of [['read-stable','readFileSync','EACCES','stable',0],['read-legacy','readFileSync','EIO','legacy',0],['migrate-rename','renameSync','EBUSY','legacy',1],['migrate-remove','unlinkSync','EACCES','legacy',0],['lost-migration-source','unlinkSync','ENOENT','legacy',0]]) {
  const account='io-'+label,dir=path.join(dataDir,account),targetDir=stable(account);fs.mkdirSync(dir,{recursive:true});fs.mkdirSync(targetDir,{recursive:true});
  const source=sourceKind==='stable'?path.join(targetDir,today+'.json'):path.join(dir,'submission.json'),original=JSON.stringify({date:today,status:'pending'});fs.writeFileSync(source,original);
  const faultFile=method==='renameSync'?path.join(targetDir,today+'.json'):source,ioBefore=count();
  const response=invoke('submitted',{account,dataDir:dir},{method,file:faultFile,code,argument})[0];
  assert.equal(response.status,'pending',label+'：本地账本I/O异常保持未决');assert.equal(response.success,false);assert.equal(count(),ioBefore,'账本I/O异常不提交');assert.equal(fs.readFileSync(source,'utf8'),original,'账本I/O异常保留源账本');
 }
 const dryIo='dry-io',dryIoDir=stable(dryIo);fs.mkdirSync(dryIoDir,{recursive:true});const dryIoFile=path.join(dryIoDir,today+'.json');fs.writeFileSync(dryIoFile,JSON.stringify({date:today,status:'pending'}));
 assert.equal(invoke('submitted',{account:dryIo,dry:true,dataDir:path.join(dataDir,dryIo)},{method:'readFileSync',file:dryIoFile,code:'EACCES'})[0].status,'unknown','dry 账本读取失败仍为检查未完成');
 const noSms=invoke('sms',{dry:true});assert.equal(noSms[0].status,'probe');assert.equal(noSms.length,1,'定时不请求短信');
 for(const [i,record] of [{},{date:today},{date:today,status:'unknown'},{date:'2026-02-30',status:'failed'},[],null,'{broken'].entries()) {
  const dir=path.join(dataDir,'invalid-'+i);fs.mkdirSync(dir,{recursive:true});
  fs.writeFileSync(path.join(dir,'submission.json'),typeof record==='string'?record:JSON.stringify(record));
  const beforeInvalid=count();assert.equal(invoke('submitted',{account:'invalid-'+i,dataDir:dir})[0].status,'pending','未知或损坏账本只查询');assert.equal(count(),beforeInvalid);
 }
 const removed=path.join(dataDir,'remove-readd');
 invoke('accepted',{account:'readded-identity',dataDir:removed});const afterRemove=count();
 fs.rmSync(removed,{recursive:true,force:true});
 assert.equal(invoke('submitted',{account:'READDED-IDENTITY',accountId:'new-id',dataDir:removed})[0].status,'pending');
 assert.equal(count(),afterRemove,'删除账号会话并重新添加同身份仍禁止重复提交');
 const shared=count();invoke('submitted',{account:'readded-identity',dataDir:path.join(dataDir,'different-session')});assert.equal(count(),shared,'同身份不同会话共享短期去重');
 for(const content of ['',JSON.stringify({pid:2147483647})]) {
  const dir=path.join(dataDir,'old-lock-'+content.length);fs.mkdirSync(dir,{recursive:true});fs.writeFileSync(path.join(dir,'.request.lock'),content);
  const beforeLock=count();invoke('submitted',{account:'old-lock-'+content.length,dataDir:dir});assert.equal(count(),beforeLock+1,'旧空锁与退出进程锁不阻塞内核锁');
 }
 for(const [i,content] of ['{}',JSON.stringify({date:today,status:'other'}),JSON.stringify({date:'2000-01-01',status:'failed'})].entries()) {
  const identity='stable-corrupt-'+i,dir=stable(identity);fs.mkdirSync(dir,{recursive:true});fs.writeFileSync(path.join(dir,today+'.json'),content);
  const beforeStable=count();assert.equal(invoke('submitted',{account:identity,dataDir:path.join(dataDir,identity)})[0].status,'pending');assert.equal(count(),beforeStable,'稳定账本也严格校验日期与状态');
 }
 const tempIdentity='current-temp',tempDir=stable(tempIdentity);fs.mkdirSync(tempDir,{recursive:true});fs.writeFileSync(path.join(tempDir,today+'.json.tmp'),'{}');
 const tempBefore=count();assert.equal(invoke('submitted',{account:tempIdentity,dataDir:path.join(dataDir,tempIdentity)})[0].status,'pending');assert.equal(count(),tempBefore,'当前日期临时账本保持未知');
 const interrupted='interrupted-migration',interruptedDir=stable(interrupted);fs.mkdirSync(interruptedDir,{recursive:true});fs.writeFileSync(path.join(interruptedDir,today+'.json.tmp'),'unknown intent');fs.writeFileSync(path.join(interruptedDir,'legacy-'+'c'.repeat(64)+'.json'),JSON.stringify({date:today,status:'failed'}));
 const interruptedBefore=count();assert.equal(invoke('submitted',{account:interrupted,dataDir:path.join(dataDir,interrupted)})[0].status,'pending');assert.equal(count(),interruptedBefore,'旧 failed 迁移不能覆盖临时账本的未知意图');
 const migrated='deleted-legacy',migratedDir=stable(migrated);fs.mkdirSync(migratedDir,{recursive:true});fs.writeFileSync(path.join(migratedDir,'legacy-'+'a'.repeat(64)+'.json'),JSON.stringify({date:today,status:'pending'}));
 const migrationBefore=count();assert.equal(invoke('submitted',{account:migrated,dataDir:path.join(dataDir,migrated)})[0].status,'pending');assert.equal(count(),migrationBefore,'删除前的旧账本迁移仍去重');
 assert(fs.existsSync(path.join(migratedDir,today+'.json')));assert(!fs.existsSync(path.join(migratedDir,'legacy-'+'a'.repeat(64)+'.json')),'先落盘再移除迁移源');
 const inactive=stable('inactive-removed'),old=new Date('2000-01-01');fs.mkdirSync(inactive,{recursive:true});
 for(const name of ['2000-01-01.json','2000-01-01.json.tmp','legacy-'+'b'.repeat(32)+'.json','damaged-copy']){const file=path.join(inactive,name);fs.writeFileSync(file,'{}');fs.utimesSync(file,old,old);}
 invoke('dry',{account:'cleanup-other',dry:true});assert(fs.existsSync(inactive),'正常请求只维护当前身份，不争用其他身份管道');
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
 const isolatedBefore=count();assert.equal(invoke('submitted',{account:'isolated-healthy',dataDir:path.join(dataDir,'isolated-healthy')})[0].status,'success');assert.equal(count(),isolatedBefore+1,'其他身份路径损坏不影响本次请求');
 const parallelBefore=count(),parallelResults=await Promise.all(['normal-parallel-a','normal-parallel-b'].map(account=>invoke('submitted',{account,dataDir:path.join(dataDir,account)},null,true)));
 assert(parallelResults.every(responses=>responses[0].status==='success'),'正常桥接入口不同身份同时提交互不阻塞');assert.equal(count(),parallelBefore+2);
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
 const sms=invoke('sms',{dry:true,interactive:true});assert.equal(sms[0].sms,true);
 const caches=fs.readFileSync(path.join(dataDir,'caches'),'utf8').trim().split('\n').map(JSON.parse);
 assert.notEqual(caches[0].dir,caches.find(x=>x.account==='test-pending').dir,'账号缓存分离');
 assert(!JSON.stringify(sms).includes('secret'),'输出不泄露凭据');
 console.log('通过：当天确认、短信、正常提交、严格账本、删除重加去重、七天清理、八进程竞争与强杀恢复（均为离线替身）。');
}finally{for(const child of children)child.kill();fs.rmSync(dataDir,{recursive:true,force:true});}})().catch(error=>{console.error(error);process.exitCode=1;});
