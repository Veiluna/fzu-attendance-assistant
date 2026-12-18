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
      if(!opts.method){event('page');return response('<p id="login-croypto">dummy</p><p id="login-page-flowkey">flow</p>','SESSION=temp;');}
      if(url.endsWith('/login')){
        const form=new URLSearchParams(opts.body);
        assert.equal(form.get('type'),'smsLogin');
        assert.equal(form.get('username'),'13800000000');
        assert.equal(form.get('password'),'456321');
        event('login');return response('','SOURCEID_TGC=fresh;');
      }
      const body=JSON.parse(opts.body);
      assert.equal(body.phone,'13800000000');
      if(url.endsWith('/sendSmsCode')){
        assert.equal(body.businessNo,'0008');event('send');return response({code:scenario==='limit'?412:200});
      }
      assert.ok(url.endsWith('/checkTokenResult'));
      assert.equal(body.token,'456321');
      event('verify');return response({code:scenario==='bad'?400:200});
    }});
    mock('./lib/auth-chain',{getAttnToken:async tgc=>{
      assert.equal(tgc,'fresh');event('exchange');
      if(scenario==='fail')throw Error('456321');return {token:'new'};
    }});
    mock('./lib/api',{createClient:()=>({init:async()=>{event('cached');return {};}})});
    mock('./index',{resolveApi:async()=>{event('ordinary');throw Error('unexpected cache');},
      runOnce:async()=>{event('unexpected submission');throw Error();}});
    require('./bridge');`;
  const input=JSON.stringify({account,dataDir,dry:true,interactive:true,smsLogin:true,...options})+'\n'+
    JSON.stringify({code})+'\n';
  const output=execFileSync(process.execPath,['-e',setup,scenario],{cwd,input,encoding:'utf8',timeout:8000});
  assert.doesNotMatch(output,/13800000000|456321|previous|fresh/);
  const messages=output.trim().split('\n').map(line=>JSON.parse(line));
  const saved=JSON.parse(fs.readFileSync(file,'utf8'));
  return {steps:messages.slice(0,-1).map(v=>v.step||v.sms),result:messages.at(-1),saved,before};
}
test('主动登录不读旧会话，先发一次短信，再弹窗验证，只更新当前账号会话',t=>{
  const r=login(t);
  assert.deepEqual(r.steps,['page','send',true,'verify','login','exchange']);
  assert.match(r.result.message,/登录成功/);
  assert.deepEqual(r.saved,{account:r.before.account,tgc:'fresh',token:'new'});
});
test('取消、验证码错误、发码限流、换取会话失败均保留原会话',t=>{
  for(const scenario of ['cancel','bad','limit','fail']){
    const r=login(t,{},scenario==='cancel'?'':'456321',scenario);
    assert.deepEqual(r.saved,r.before);
    assert.equal(r.steps.filter(s=>s==='send').length,1);
    assert.equal(r.steps.filter(s=>s===true).length,scenario==='limit'?0:1);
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
