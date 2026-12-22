'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const path = require('node:path');
const fs = require('node:fs');
const os = require('node:os');
const cwd = path.resolve(__dirname,'../api');
test('账号设置提供独立入口，只能发起手动登录，允许无密码保存',()=>{
  const read=name=>fs.readFileSync(path.resolve(__dirname,'../src',name),'utf8');
  assert.match(read('Ui.xaml'),/x:Name="SmsLogin" Content="验证码登录"/);
  assert.match(read('Dashboard.cs'),/Hook\("SmsLogin"/);
  assert.match(read('Dashboard.cs'),/SmsOnly/);
  assert.match(read('Assistant.cs'),/engine\.SmsLogin\(account\)/);
  assert.match(read('ApiBackend.cs'),/smsLogin=true,dry=true,interactive=true/);
});
function login(t, options={}, code='456321', scenario='ok') {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(),'sms-login-'));
  t.after(()=>fs.rmSync(dataDir,{recursive:true,force:true}));
  const account='13800000000';
  const before={account,token:'cached',tgc:'previous'};
  const file=path.join(dataDir,'.credential.json');
  fs.writeFileSync(file,JSON.stringify(before));
  const setup = `
    const assert=require('node:assert/strict');
    const mock=(name,exports)=>{require.cache[require.resolve(name)]={exports};};
    const scenario=process.argv[1];
    const util=require('./lib/util');
    const event=step=>process.stdout.write(JSON.stringify({step})+'\\n');
    mock('./lib/util',{...util,sleep:async()=>{},request:async(url,opts)=>{
      const response=(value,cookie='')=>({json:()=>value,text:()=>value,headers:{getSetCookie:()=>[cookie]}});
      if(!opts.method){event('page');return response('<p id="login-croypto">MDEyMzQ1Njc4OWFiY2RlZg==</p><p id="login-page-flowkey">flow</p>','SESSION=temp;');}
      assert.equal(opts.headers.Cookie,'SESSION=temp');
      if(url.endsWith('/login')){
        const form=new URLSearchParams(opts.body);
        if(form.get('type')==='UsernamePassword'){
          event('password');return response('<p id="current-login-type">smsLogin</p><p id="phone-number">13800000000</p>');
        }
        assert.equal(form.get('type'),'smsLogin');
        assert.equal(form.get('username'),'13800000000');
        assert.equal(form.get('password'),'456321');
        event('login');return response('','SOURCEID_TGC=fresh;');
      }
      const body=JSON.parse(opts.body);
      assert.equal(body.phone,'13800000000');
      if(url.endsWith('/sendSmsCode')){
        assert.deepEqual(body,{businessNo:'0008',phone:'13800000000'});event('send');
        if(scenario==='limit')return response({code:412,data:{errorCode:8000068,errorMessage:'{"remaining":47}'}});
        if(scenario==='unknownWait')return response({code:412,data:{errorCode:8000068,errorMessage:'not-json'}});
        if(scenario==='denied')return response({code:412,data:{errorCode:9743210,errorMessage:'13800000000 secret 456321'}});
        if(scenario==='bare')return response({code:412});
        if(scenario==='binding')return response({code:412,data:{errorCode:4111001,errorMessage:'手机号未绑定 13800000000'}});
        return response({code:200});
      }
      if(scenario==='passive'){
        assert.ok(url.endsWith('/checkToken'));
        assert.deepEqual(body,{phone:'13800000000',token:'456321',delete:'false',trustDevice:'false'});
        event('original-verify');return response({code:200});
      }
      assert.ok(url.endsWith('/checkTokenResult'));
      assert.deepEqual(body,{phone:'13800000000',token:'456321',delete:false});
      event('verify');return response({code:scenario==='bad'?400:200});
    }});
    mock('./lib/auth-chain',{getAttnToken:async tgc=>{
      assert.equal(tgc,'fresh');event('exchange');
      if(scenario==='fail')throw Error('456321');return {token:'new'};
    }});
    mock('./lib/api',{createClient:()=>({init:async()=>{event('cached');return {};}})});
    mock('./index',{resolveApi:async()=>{event('ordinary');throw Error('unexpected cache');},
      runOnce:async()=>{event('unexpected submission');throw Error();}});
    if(scenario==='passive'){
      const {SSOLogin}=require('./lib/sso');
      new SSOLogin({log:()=>{}}).login('13800000000','demo',{smsInput:async()=>{event('prompt');return '456321';}})
        .then(()=>event('done'));
    }else require('./bridge');`;
  const input=JSON.stringify({account,dataDir,dry:true,interactive:true,smsLogin:true,...options})+'\n'+
    JSON.stringify({code})+'\n';
  const output=execFileSync(process.execPath,['-e',setup,scenario],{cwd,input,encoding:'utf8',timeout:8000});
  assert.doesNotMatch(output,/13800000000|456321|previous|fresh/);
  const messages=output.trim().split('\n').map(line=>JSON.parse(line));
  const saved=JSON.parse(fs.readFileSync(file,'utf8'));
  return {steps:messages.slice(0,-1).map(v=>v.step||v.sms),prompt:messages.find(v=>v.sms),result:messages.at(-1),saved,before};
}
test('主动登录不读旧会话，先发一次短信，再弹窗验证，只更新当前账号会话',t=>{
  const r=login(t);
  assert.deepEqual(r.steps,['page','send',true,'verify','login','exchange']);
  assert.match(r.result.message,/登录成功/);
  assert.deepEqual(r.saved,{account:r.before.account,tgc:'fresh',token:'new'});
});
test('取消、验证码错误、换取会话失败均保留原会话',t=>{
  for(const scenario of ['cancel','bad','fail']){
    const r=login(t,{},scenario==='cancel'?'':'456321',scenario);
    assert.deepEqual(r.saved,r.before);
    assert.equal(r.steps.filter(s=>s==='send').length,1);
    assert.equal(r.steps.filter(s=>s===true).length,1);
    assert.doesNotMatch(r.result.message,/成功/);
  }
});
test('非交互或签到请求不能主动发码',t=>{
  for(const options of [{dry:false},{interactive:false}]){
    const r=login(t,options);
    assert.deepEqual(r.steps,[]);
    assert.deepEqual(r.saved,r.before);
  }
});
test('密码登录仍按原顺序获取手机、发送一次、输入并走原二次验证',t=>{
  const r=login(t,{},'456321','passive');
  assert.deepEqual(r.steps,['page','password','send','prompt','original-verify','login']);
  assert.equal(r.result.step,'done');
});
test('仅明确限流时可输入已收到的验证码，采用服务端剩余时间，不自动重发',t=>{
  const r=login(t,{},'456321','limit');
  assert.deepEqual(r.steps,['page','send',true,'verify','login','exchange']);
  assert.equal(r.prompt.remaining,47);
  assert.match(r.result.message,/登录成功/);
  const cancelled=login(t,{},'','limit');
  assert.deepEqual(cancelled.steps,['page','send',true]);
  assert.match(cancelled.result.message,/47 秒/);
  assert.deepEqual(cancelled.saved,cancelled.before);
  const missing=login(t,{},'','unknownWait');
  assert.deepEqual(missing.steps,['page','send',true]);
  assert.doesNotMatch(missing.result.message,/120|NaN/);
});
test('其余 412 不弹窗、不显示虚假倒计时，保留错误代码，不回显个人信息',t=>{
  for(const scenario of ['bare','denied','binding']){
    const r=login(t,{},'456321',scenario);
    assert.deepEqual(r.steps,['page','send']);
    assert.match(r.result.message,/412/);
    assert.doesNotMatch(r.result.message,/过快|限流|120|secret/);
    if(scenario==='denied')assert.match(r.result.message,/9743210/);
    if(scenario==='binding')assert.match(r.result.message,/绑定/);
    assert.deepEqual(r.before,r.saved);
  }
});
