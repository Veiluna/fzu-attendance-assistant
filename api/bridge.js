'use strict';
const readline = require('node:readline');
const path = require('node:path');
const fs = require('node:fs');
const input = readline.createInterface({input:process.stdin});
const lines = input[Symbol.asyncIterator]();
// stdout 始终只承载原有业务协议。诊断单独输出，禁止转发上游文本、身份或位置。
const diagnostics = process.env.FZU_LOG_V1 === '1';
const observations = [];
const endpoints = new Map([['init','init'],['currentTimestamp','time'],['check','check'],['clockIn','submit']]);
let failure = 'BRIDGE_ERROR';
console.log = (_stamp, text) => {
  if (!diagnostics || observations.length >= 12 || typeof text !== 'string') return;
  try {
    const match = /^\[API\] (?:POST|GET) \/(init|currentTimestamp|check|clockIn)\.action -> ([1-5][0-9]{2})$/.exec(text);
    if (match) observations.push(endpoints.get(match[1])+'='+match[2]);
    else if (text === '[geo] 服务端围栏校验: 通过') observations.push('geo=OK');
    else if (text === '[geo] 服务端围栏校验: 未通过') observations.push('geo=MISS');
    else if (text.startsWith('[geo] 服务端校验异常（')) observations.push('geo=ERROR');
    else if (text.startsWith('[geo] 当前不在签到时间窗')) observations.push('geo=SKIP');
  } catch { /* 诊断不可影响接口 */ }
};
function outcome(result) {
  switch (result.kind) {
    case 'success': return result.already ? 'ALREADY' : 'SUBMITTED';
    case 'no-plan': return 'NO_PLAN';
    case 'not-open': return 'NOT_OPEN';
    case 'window-ended': return 'ENDED';
    case 'fence-error': return 'OUTSIDE';
    case 'retry':
      if (result.auth) return 'AUTH_REQUIRED';
      if (typeof result.msg === 'string') {
        if (result.msg.startsWith('服务端未下发签到围栏')) return 'NO_FENCE';
        if (result.msg.startsWith('签到提交失败:')) return 'SUBMIT_FAILED';
      }
      return 'INCOMPLETE';
    default: return 'UNKNOWN';
  }
}
function emit(data, diagnostic) {
  const written = process.stdout.write(JSON.stringify(data)+'\n');
  if (diagnostics && !data.sms) {
    try {
      const code = typeof diagnostic === 'object' ? outcome(diagnostic) : diagnostic || failure;
      fs.writeSync(2, ['FZU1',code,...observations].join(' ')+'\n');
    } catch { /* 诊断通道关闭时仍返回原结果 */ }
  }
  return written;
}
console.error = () => {};
global.fzuSmsInput = async notice => {
  emit(notice?.limited === true ? {sms:true,limited:true,remaining:notice.remaining} : {sms:true});
  const next = await lines.next();
  return next.done ? '' : JSON.parse(next.value).code;
};
global.fzuSmsInput.close = () => {};
(async () => {
  const first = await lines.next();
  const request = JSON.parse(first.value);
  if (request.smsLogin === true) {
    failure = 'SMS_ERROR';
    if (request.dry !== true || request.interactive !== true || !request.account) {
      emit({success:false,message:'请从账号设置手动发起验证码登录。'});
      return;
    }
    try {
      const {SSOLogin} = require('./lib/sso');
      const {getAttnToken} = require('./lib/auth-chain');
      const {Store} = require('./lib/store');
      const {tgc,error} = await new SSOLogin({log:()=>{}}).loginBySms(request.account,global.fzuSmsInput);
      if (error) return emit({success:false,message:error}, error === '已取消验证码登录。' ? 'CANCELLED' : 'SMS_REJECTED');
      if (!tgc) throw new Error();
      failure = 'EXCHANGE_ERROR';
      const {token} = await getAttnToken(tgc);
      if (!token) throw new Error();
      failure = 'CACHE_ERROR';
      const store = new Store(request.dataDir,request.account);
      store.save({tgc,token});
      const saved = new Store(request.dataDir,request.account);
      if (saved.tgc !== tgc || saved.token !== token) {
        return emit({success:false,message:'短信验证通过，但未能保存登录状态，请检查本机存储权限。'});
      }
      emit({success:true,message:'验证码登录成功，已保存当前账号的登录状态。'},'SMS_OK');
    } catch {
      emit({success:false,message:'验证码登录未完成，请检查账号、手机绑定和网络后重试。'});
    }
    return;
  }
  const {resolveApi,runOnce} = require('./index');
  const {Store} = require('./lib/store');
  const {createClient} = require('./lib/api');
  fs.mkdirSync(request.dataDir,{recursive:true});
  const store = new Store(request.dataDir,request.account);
  const cfg = {...request,wait:false,retry:0,jitterSeconds:0,restKey:'',caIsNo:'0'};
  if (!request.interactive) delete global.fzuSmsInput;
  if (!request.password && !store.token && !store.tgc) {
    return emit({success:false,message:'请先在账号设置中点击「验证码登录」。'},'NO_SESSION');
  }
  failure = 'AUTH_ERROR';
  const api = await resolveApi(cfg,store,request.interactive).catch(error=>{
    if (request.password) throw error;
    emit({success:false,message:'登录状态无法续期，请检查网络或重新点击「验证码登录」。'},'SESSION_ERROR');
    return null;
  });
  if (!api) return;
  if (request.dry) {
    failure = 'PROBE_ERROR';
    const status=await api.init();
    const confirmed=['SUCCESS','PROCESSING'].includes(status.statusData?.status);
    emit({success:false,message:confirmed?'接口连接成功，服务器返回已签到或处理中。':'接口连接成功，已读取服务器签到状态。'},confirmed?'PROBE_CONFIRMED':'PROBE_OK');
    return;
  }
  // 保留原项目 runOnce 对 SUCCESS、PROCESSING、提交响应和复查的判断。
  failure = 'RUN_ERROR';
  const result=await runOnce(cfg,store,{interactive:request.interactive,lng:request.lng,lat:request.lat});
  const success=result.kind==='success';
  emit({success,message:success?'原项目接口流程返回签到成功。':result.kind==='not-open'?'未到服务器签到时间。':'接口尚未完成签到，请检查服务器时段、位置与登录状态。'},result);
})().catch(()=>emit({success:false,message:'接口登录或请求失败。请检查账号、密码、网络，必要时点击检查连接完成短信验证。'})).finally(()=>{input.close();process.exit(0);});
