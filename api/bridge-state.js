'use strict';
// Local state only. This module does not call the attendance service.
const fs=require('node:fs');
const path=require('node:path');
const crypto=require('node:crypto');
const net=require('node:net');
const hash=value=>crypto.createHash('sha256').update(value,'utf8').digest('hex');
function locations(request) {
 const root=path.join(path.dirname(path.resolve(request.legacyDataDir||request.dataDir)),'api-intents');
 const identity=hash(request.account.trim().toLowerCase());
 return {root,directory:path.join(root,identity),identity};
}
function validDate(value) {
 if(typeof value!=='string'||!/^\d{4}-\d{2}-\d{2}$/.test(value))return false;
 const parsed=new Date(value+'T00:00:00Z');
 return Number.isFinite(parsed.getTime())&&parsed.toISOString().slice(0,10)===value;
}
function record(file) {
 let raw;
 try{raw=fs.readFileSync(file,'utf8');}catch(error){if(error.code==='ENOENT')return null;throw error;}
 try {
  const value=JSON.parse(raw);
  if(!value||Array.isArray(value)||Object.keys(value).sort().join(',')!=='date,status'||!validDate(value.date)||!['pending','success','failed'].includes(value.status))return {unknown:true};
  return value;
 }catch{return {unknown:true};}
}
function atomic(file,value) {
 const temporary=file+'.tmp';
 const fd=fs.openSync(temporary,'w',0o600);
 try{fs.writeFileSync(fd,JSON.stringify(value));fs.fsyncSync(fd);}finally{fs.closeSync(fd);}
 fs.renameSync(temporary,file);
}
async function acquire(request) {
 return acquireState(locations(request));
}
async function acquireState(state) {
 // Windows named pipe handles are owned by this exact Node process. There is
 // no stale file/PID reclamation, and a killed/orphaned process keeps the lock
 // until its own kernel handles close. No credentials or data use this pipe.
 if(process.platform!=='win32')throw new Error('Windows IPC lock required');
 const name='\\\\.\\pipe\\fzu-attendance-'+hash(path.resolve(state.root).toLowerCase()+'\0'+state.identity);
 return new Promise((resolve,reject)=>{
  const server=net.createServer(socket=>socket.destroy());
  server.once('error',error=>{
   if(error.code==='EADDRINUSE'||error.code==='EACCES')resolve(null);else reject(error);
  });
  server.listen(name,()=>resolve(()=>new Promise(done=>server.close(done))));
 });
}
async function cleanup(root,today,current,defer) {
 if(defer&&defer())return false;
 const cutoff=new Date(new Date(today+'T00:00:00Z').getTime()-6*86400000).toISOString().slice(0,10);
 const cutoffTime=new Date(cutoff+'T00:00:00Z').getTime();
 // The daily sweep visits the other identities even if one deletion fails.
 // A request only does best-effort expiry before reading its own current ledger.
 let firstFailure;
 function remember(error) {
  if(!current&&error.code!=='ENOENT'&&!firstFailure)firstFailure=error;
 }
 let entries;
 try{entries=fs.readdirSync(root,{withFileTypes:true});}catch(error){if(error.code==='ENOENT')return;throw error;}
 let postponed=false;
 identities: for(const entry of entries) {
  if(!entry.isDirectory()||! /^[a-f0-9]{64}$/.test(entry.name))continue;
  if(defer&&defer()){postponed=true;break;}
  const directory=path.join(root,entry.name);let release;
  if(current&&directory!==current)continue;
  try {
   if(directory!==current){release=await acquireState({root,identity:entry.name});if(!release)continue;}
   for(const name of fs.readdirSync(directory)) {
    if(defer&&defer()){postponed=true;break identities;}
    const dated=/^(\d{4}-\d{2}-\d{2})\.json(?:\.tmp)?$/.exec(name);
    const file=path.join(directory,name);
    try {
     const knownDate=dated&&validDate(dated[1])&&dated[1]<=today;
     if(knownDate ? dated[1]>=cutoff : fs.statSync(file).mtimeMs>=cutoffTime)continue;
     fs.unlinkSync(file);
    }catch(error){remember(error);}
   }
   if(directory!==current&&fs.readdirSync(directory).length===0)fs.rmdirSync(directory);
  }catch(error){remember(error);}finally{if(release)await release();}
 }
 if(firstFailure)throw firstFailure;
 return !postponed;
}
function deferredSweep() {
 const beijing=new Date(Date.now()+8*3600000);
 return beijing.getUTCHours()*60+beijing.getUTCMinutes()>=20*60+59;
}
async function prune(root,scheduled=false) {
 const today=new Date(Date.now()+8*3600000).toISOString().slice(0,10);
 return await cleanup(path.resolve(root),today,null,scheduled?deferredSweep:null)!==false;
}
async function ledger(request,today) {
 const state=locations(request);
 fs.mkdirSync(state.directory,{recursive:true});
 await cleanup(state.root,today,state.directory);
 const file=path.join(state.directory,today+'.json');
 const rank={failed:0,pending:1,success:2};
 function merge(date,status) {
  const target=path.join(state.directory,date+'.json'),previous=record(target);
  let oldStatus=previous&&(!previous.unknown&&previous.date===date)?previous.status:previous?'pending':null;
  if(fs.existsSync(target+'.tmp')&&oldStatus!=='success')oldStatus='pending';
  atomic(target,{date,status:oldStatus&&rank[oldStatus]>rank[status]?oldStatus:status});
 }
 const sources=[path.join(request.dataDir,'submission.json'),...fs.readdirSync(state.directory).filter(name=>/^legacy-[a-f0-9]{32,64}\.json$/.test(name)).map(name=>path.join(state.directory,name))];
 for(const source of sources) {
  const previous=record(source);if(!previous)continue;
  // A malformed/future record cannot prove that today's request was not sent.
  if(previous.unknown||previous.date>today)merge(today,'pending');
  else if(previous.date===today)merge(today,previous.status);
  // Persist uncertainty before removing an old account-session ledger. Crashing
  // between these steps only repeats an idempotent conservative migration.
  fs.unlinkSync(source);
 }
 // Future dated or unrecognized records are also unknown; do not interpret a
 // parseable object, wrong date, or unfamiliar status as permission to submit.
 let previous=record(file),unknown=!!(previous&&(previous.unknown||previous.date!==today));
 for(const name of fs.readdirSync(state.directory)) {
  if(name===today+'.json')continue;
  const temporary=/^(\d{4}-\d{2}-\d{2})\.json\.tmp$/.exec(name);
  if(temporary){if(temporary[1]===today||!validDate(temporary[1])||temporary[1]>today)unknown=true;continue;}
  const dated=/^(\d{4}-\d{2}-\d{2})\.json$/.exec(name);
  if(!dated||!validDate(dated[1])||dated[1]>today)unknown=true;
 }
 return {pending:unknown||!!(previous&&['pending','success'].includes(previous.status)),save:status=>atomic(file,{date:today,status})};
}
module.exports={acquire,ledger,locations,validDate,prune};
if(require.main===module) {
 const mode=process.argv[2];
 if(process.argv.length!==4||!['--prune','--scheduled-prune'].includes(mode))process.exitCode=1;
 else prune(process.argv[3],mode==='--scheduled-prune').then(done=>{if(!done)process.exitCode=2;}).catch(()=>{process.exitCode=1;});
}
