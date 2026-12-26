import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import test from "node:test";
import worker from "./worker.mjs";

const hash = s => createHash("sha256").update(s).digest("hex");
const key = "1".repeat(64), client = "2".repeat(64), agent = "3".repeat(64);
const base = "/admin/api/devices", pc = base + "/pc", codes = "/admin/api/codes";
const device = "/v1/devices/pc", origin = "https://test.invalid";
const session = "/admin/api/session", logout = "/admin/api/logout";
const marker = {"X-Admin-Session":"1"};
const plan = {enabled: true, accounts: [{id: "a".repeat(32), time: "22:30", enabled: false, plans: {}}]};
const initial = {revision: 0, dirty: false, plan};
function setup(t) {
  const db = new DatabaseSync(":memory:");
  t.after(() => db.close());
  const schema = readFileSync(new URL("./schema.sql", import.meta.url), "utf8");
  const split = schema.indexOf("-- Device administration");
  assert.ok(split > 0);
  db.exec(schema.slice(0, split));
  db.prepare("INSERT INTO devices(id,device_hash,agent_hash) VALUES(?,?,?)").run("pc",hash(client),hash(agent));
  db.exec(schema);
  db.exec(schema);
  const DB = {async batch(statements) {
    db.exec("BEGIN");
    try {
      for (const stmt of statements) await stmt.run();
      db.exec("COMMIT");
    } catch (error) {
      db.exec("ROLLBACK");
      throw error;
    }
  }, prepare(sql) {
    const stmt = db.prepare(sql);
    let args = [];
    return {
      bind(...values) { args = values; return this; },
      async run() { return stmt.run(...args); },
      async first() { return stmt.get(...args) ?? null; },
      async all() { return {results:stmt.all(...args)}; }
    };
  }};
  const env = {DB, ADMIN_SHA256: hash(key)};
  async function request(path, data, token = key, extra = {}) {
    const headers = {Authorization:"Bearer " + token, Origin:origin, "Content-Type":"application/json", ...extra};
    if (token === null) delete headers.Authorization;
    for (const name of Object.keys(headers)) if (headers[name] === null) delete headers[name];
    const res = await worker.fetch(new Request(origin + path, {
      method:data === undefined ? "GET" : "POST", headers, body:JSON.stringify(data)
    }), env);
    assert.equal(res.headers.get("Cache-Control"), "no-store");
    return res;
  }
  async function call(path, data, token, status = 200, extra) {
    const res = await request(path, data, token, extra);
    const text = await res.text();
    assert.equal(res.status,status,path + " " + text);
    for (const secret of [key,client,agent,hash(key),hash(client),hash(agent)]) assert.ok(!text.includes(secret));
    return JSON.parse(text);
  }
  const row = async () => (await call(base)).devices[0];
  async function login(extra = {}) {
    const res = await request(session,{},key,{...marker,...extra});
    assert.equal(res.status,200);
    assert.deepEqual(await res.json(),{ok:true});
    const header = res.headers.get("Set-Cookie");
    assert.match(header,/^__Host-admin_session=[0-9a-f]{64};/);
    for (const flag of ["Path=/","Max-Age=2592000","HttpOnly","Secure","SameSite=Strict"])
      assert.ok(header.split("; ").includes(flag));
    assert.doesNotMatch(header,/Domain=/i);
    return {...marker,Cookie:header.split(";")[0]};
  }
  return {db,env,request,call,row,login};
}

test("后台会话只存摘要，30 天固定期限，设备和 Agent 接口不接受会话",async t=>{
  const {call,login,db} = setup(t);
  assert.deepEqual(await call(session,undefined,null,200,{...marker,Origin:null}),{authenticated:false});
  const auth = await login();
  const secret = auth.Cookie.split("=")[1];
  const row = db.prepare("SELECT *, expires_at-unixepoch() AS ttl FROM admin_sessions").get();
  assert.equal(row.session_hash,hash(secret));
  assert.ok(row.ttl<=2592000 && row.ttl>=2591995);
  for (const value of [key,hash(key),secret]) assert.ok(!JSON.stringify(row).includes(value));
  const get = {...auth,Origin:null,"Sec-Fetch-Site":"same-origin",Cookie:"x=y; "+auth.Cookie+"; z=1"};
  assert.deepEqual(await call(session,undefined,null,200,get),{authenticated:true});
  const list = await call(base,undefined,null,200,get);
  assert.equal(list.devices[0].id,"pc");
  for (const value of [secret,hash(secret)]) assert.ok(!JSON.stringify(list).includes(value));
  const edit = {stamp:list.devices[0].stamp,note:"书房"};
  await call(pc+"/note",edit,null,200,auth);
  await call(pc+"/note",edit,null,409,auth);
  assert.equal((await call(pc,undefined,null,200,get)).device.note,"书房");
  await call(codes,{id:"new"},null,200,auth);
  const {stamp} = (await call(base,undefined,null,200,get)).codes[0];
  await call(codes+"/new/revoke",{stamp},null,200,auth);
  assert.equal(db.prepare("SELECT expires_at FROM admin_sessions").get().expires_at,row.expires_at);
  await call(device+"/verify",{},null,401,auth);
  await call(device+"/plan",undefined,null,401,auth);
  await call(base,undefined,secret,401,auth);
  await call(base,undefined,null,401,{...auth,Cookie:auth.Cookie.replace(secret,hash(secret))});
  await call(base,undefined,null,401,{...auth,Cookie:auth.Cookie+"; "+auth.Cookie});
});

test("会话必须同源并带标记，签发须独立验证管理员，错误的 Bearer 不回退",async t=>{
  const {call,login,db} = setup(t);
  const auth = await login();
  for (const bad of [null,"",client,agent,hash(key)]) await call(session,{},bad,401,auth);
  for (const bad of ["",client,agent]) await call(base,undefined,bad,401,auth);
  for (const headers of [{"X-Admin-Session":null},{"X-Admin-Session":"0"},{Origin:"null"},
    {Origin:"https://other.test.invalid"},{"Sec-Fetch-Site":"same-site"},{"Sec-Fetch-Site":"cross-site"},
    {"Sec-Fetch-Site":"none"}]) {
    const extra = {...auth,...headers};
    await call(base,undefined,null,403,extra);
    await call(session,undefined,null,403,extra);
    await call(session,{},key,403,extra);
    await call(logout,{},null,403,extra);
    await call(codes,{id:"new"},null,403,extra);
  }
  for (const [path,token] of [[session,key],[logout,null]]) {
    await call(path,{},token,403,{...auth,Origin:null});
    await call(path,{token:"x"},token,400,auth);
    await call(path,[],token,400,auth);
    await call(path,{},token,415,{...auth,"Content-Type":"text/plain"});
  }
  await call(codes,{id:"new"},null,403,{...auth,Origin:null});
  assert.deepEqual(await call(session,undefined,null,200,auth),{authenticated:true});
  assert.equal(db.prepare("SELECT COUNT(*) n FROM admin_sessions").get().n,1);
  await call(codes,{id:"new"},key,200,{Origin:null});
});

test("不同浏览器独立，重新签发或退出后旧 Cookie 无法回放，重复退出仍清 Cookie",async t=>{
  const {call,request,login} = setup(t);
  const first = await login(), other = await login(), next = await login(first);
  assert.notEqual(first.Cookie,next.Cookie);
  await call(base,undefined,null,401,first);
  for (const extra of [next,next,marker]) {
    const res = await request(logout,{},null,extra);
    assert.equal(res.status,200);
    assert.deepEqual(await res.json(),{ok:true});
    assert.match(res.headers.get("Set-Cookie"),/^__Host-admin_session=;.*Max-Age=0/);
  }
  await call(base,undefined,null,401,next);
  assert.deepEqual(await call(session,undefined,null,200,next),{authenticated:false});
  await call(base,undefined,null,200,other);
});

test("会话随管理员轮换或到期失效，签发时清理旧记录，数据库故障不伪报退出",async t=>{
  const {call,db,login,env,request} = setup(t);
  const old = await login();
  for (const config of [undefined,hash("changed")]) {
    env.ADMIN_SHA256 = config;
    assert.deepEqual(await call(session,undefined,null,200,old),{authenticated:false});
    await call(base,undefined,null,401,old);
  }
  env.ADMIN_SHA256 = hash(key);
  db.exec("UPDATE admin_sessions SET expires_at=unixepoch()");
  await call(base,undefined,null,401,old);
  assert.deepEqual(await call(session,undefined,null,200,old),{authenticated:false});
  const current = await login();
  assert.equal(db.prepare("SELECT COUNT(*) n FROM admin_sessions").get().n,1);
  db.exec("UPDATE admin_sessions SET expires_at=unixepoch()");
  assert.deepEqual(await call(logout,{},null,200,current),{ok:true});
  assert.equal(db.prepare("SELECT COUNT(*) n FROM admin_sessions").get().n,0);
  const valid = await login();
  db.exec("DROP TABLE admin_sessions");
  for (const [path,token] of [[session,key],[logout,null]]) {
    const res = await request(path,{},token,valid);
    assert.equal(res.status,503);
    assert.equal(res.headers.get("Set-Cookie"),null);
    assert.deepEqual(await res.json(),{error:"unavailable"});
  }
  await call(base,undefined,key);
});

test("撤销会话后，在途写请求也无法提交",async t=>{
  const {call,db,login,env} = setup(t);
  const auth = await login();
  const prepare = env.DB.prepare;
  env.DB.prepare = sql => {
    if (sql.includes("INSERT INTO enrollment_codes")) db.exec("DELETE FROM admin_sessions");
    return prepare(sql);
  };
  await call(codes,{id:"new"},null,409,auth);
  assert.equal(db.prepare("SELECT COUNT(*) n FROM enrollment_codes").get().n,0);
});

test("会话可独立增量建表，重新登录写入失败时保留原会话",async t=>{
  const {call,db,login,request} = setup(t);
  const schema = readFileSync(new URL("./schema.sql", import.meta.url),"utf8");
  const start = schema.indexOf("-- Admin sessions");
  assert.ok(start > schema.indexOf("-- Device administration"));
  const migration = schema.slice(start);
  db.exec("DROP TABLE admin_sessions");
  const before = await call(base);
  db.exec(migration);
  const auth = await login();
  db.exec(migration);
  db.exec(`CREATE TRIGGER fail_login BEFORE INSERT ON admin_sessions
    BEGIN SELECT RAISE(ABORT, 'sensitive database error'); END;`);
  const res = await request(session,{},key,auth);
  assert.equal(res.status,503);
  assert.equal(res.headers.get("Set-Cookie"),null);
  assert.deepEqual(await res.json(),{error:"unavailable"});
  assert.deepEqual(await call(base,undefined,null,200,auth),before);
});

test("会话管理设备时保留版本检查，支持禁用、恢复、重置和删除",async t=>{
  const {call,login} = setup(t);
  const auth = await login();
  const current = async () => (await call(pc,undefined,null,200,auth)).device;
  const first = await current();
  await call(pc+"/disable",{stamp:first.stamp},null,200,auth);
  assert.equal((await current()).disabled,true);
  await call(pc+"/enable",{stamp:first.stamp},null,409,auth);
  await call(pc+"/enable",{stamp:(await current()).stamp},null,200,auth);
  const previous = await current();
  assert.equal(previous.disabled,false);
  await call(pc+"/reset",{stamp:previous.stamp,confirm:"pc",deviceHash:hash("4".repeat(64)),
    agentHash:hash("5".repeat(64))},null,200,auth);
  await call(pc+"/delete",{stamp:previous.stamp,confirm:"pc"},null,409,auth);
  await call(pc+"/delete",{stamp:(await current()).stamp,confirm:"pc"},null,200,auth);
  assert.deepEqual(await call(base,undefined,null,200,auth),{devices:[],codes:[]});
});
test("后台无公开设备数据，拒绝跨站、设备、Agent、错误或缺失的管理员认证", async t => {
  const {request,call,env} = setup(t);
  for (const path of ["/admin","/admin/","/admin/app.js","/admin/style.css"]) {
    const res = await request(path,undefined,"");
    assert.equal(res.status,200);
    assert.match(res.headers.get("Content-Security-Policy"), /frame-ancestors 'none'/);
    assert.doesNotMatch(await res.text(),/school-pc|agent_hash|device_hash/);
  }
  for (const bad of [client,agent,"",hash(key)]) {
    await call(base,undefined,bad,401);
    await call(codes,{id:"other"},bad,401);
  }
  await call(base,undefined,key,403,{Origin:"https://bad.invalid"});
  await call(base+"?token=abc",undefined,key,400);
  delete env.ADMIN_SHA256;
  await call(base,undefined,key,401);
  await call(device+"/verify",{},client);
});
test("备注、禁用、恢复及轮换都检查设备版本；禁用阻止两种角色和换钥", async t => {
  const {call,row} = setup(t);
  const first = await row();
  assert.equal(first.id,"pc"); assert.equal(first.lastSeen,null);
  await call(pc+"/note",{stamp:first.stamp,note:"测试电脑"});
  await call(pc+"/disable",{stamp:first.stamp},key,409);
  const next = await row(); assert.equal(next.note,"测试电脑");
  await call(pc+"/disable",{stamp:next.stamp});
  const locked = await row(); assert.equal(locked.disabled,true);
  await call(device+"/verify",{},client,401);
  await call(device+"/sync",initial,client,401);
  await call(device+"/plan",undefined,agent,401);
  await call(device+"/rotate",{agentToken:agent,deviceHash:hash("x"),agentHash:hash("y")},client,401);
  await call(pc+"/enable",{stamp:locked.stamp});
  await call(device+"/sync",initial,client);
  await call(device+"/plan",undefined,agent);
  assert.deepEqual((await call(pc)).plan,plan);
  await call(pc+"/delete",{stamp:locked.stamp,confirm:"pc"},key,409);
});
test("管理恢复双钥保留已确认的计划，拒绝旧钥与过时的删除意图",async t=>{
  const {call,row} = setup(t);
  const early = await row();
  await call(device+"/sync",initial,client);
  await call(device+"/sync",{...initial,revision:1},client);
  await call(pc+"/delete",{stamp:early.stamp,confirm:"pc"},key,409);
  const prev = await row();
  const next = "4".repeat(64), nextAgent = "5".repeat(64);
  const reset = {confirm:"pc",stamp:prev.stamp,deviceHash:hash(next),agentHash:hash(nextAgent)};
  await call(pc+"/reset",{...reset,confirm:"other"},key,400);
  await call(pc+"/reset",{...reset,deviceHash:hash(agent)},key,400);
  await call(pc+"/reset",reset);
  await call(device+"/verify",{},client,401);
  await call(device+"/plan",undefined,agent,401);
  await call(device+"/verify",{agentHash:hash(nextAgent)},next);
  assert.deepEqual((await call(device+"/plan",undefined,nextAgent)).plan,plan);
  assert.equal((await row()).appliedRevision,1);
  await call(pc+"/delete",{stamp:prev.stamp,confirm:"pc"},key,409);
  const current = await row();
  await call(device+"/rotate",{agentToken:nextAgent,deviceHash:hash(client),agentHash:hash(agent)},next);
  await call(pc+"/delete",{stamp:current.stamp,confirm:"pc"},key,409);
});
test("授权码单次显示、撤销和删除后重新注册不会复活旧凭据及旧操作",async t=>{
  const {call,row,db} = setup(t);
  const first = await row();
  await call(codes,{id:"pc"},key,409);
  await call(pc+"/delete",{stamp:first.stamp,confirm:"wrong"},key,400);
  await call(pc+"/delete",{stamp:first.stamp,confirm:"pc"});
  await call(pc,undefined,key,404);
  await call(device+"/verify",{},client,401);
  const code1 = (await call(codes,{id:"pc"})).code;
  await call(codes,{id:"pc"},key,409);
  const listed = (await call(base)).codes[0];
  assert.equal(listed.id,"pc");
  assert.ok(!JSON.stringify(listed).includes(code1)&&!JSON.stringify(listed).includes(hash(code1)));
  await call(codes+"/pc/revoke",{stamp:listed.stamp});
  const {code} = await call(codes,{id:"pc"});
  assert.match(code,/^[0-9a-f]{64}$/);
  await call(codes+"/pc/revoke",{stamp:listed.stamp},key,409);
  const creds = {deviceHash:hash("6".repeat(64)),agentHash:hash("7".repeat(64))};
  await call(device+"/register",creds,code1,401);
  await call(device+"/register",creds,code);
  assert.equal((await call(base)).codes.length,0);
  await call(pc+"/delete",{stamp:first.stamp,confirm:"pc"},key,409);
  assert.equal(db.prepare("SELECT COUNT(*) n FROM devices").get().n,1);
});
test("删除只影响指定设备，列表和待用码来自同一次查询",async t=>{
  const {call,db,env} = setup(t);
  db.prepare("INSERT INTO devices(id,device_hash,agent_hash) VALUES(?,?,?)").run("other",hash("d"),hash("a"));
  await call(codes,{id:"third"});
  const other = () => db.prepare("SELECT * FROM devices JOIN device_admin ON id=device_id WHERE id='other'").get();
  const before = other();
  const prepare = env.DB.prepare;
  let reads=0;
  env.DB.prepare = sql => { reads++; return prepare(sql); };
  const list = await call(base);
  assert.equal(reads,1);
  await call(pc+"/delete",{stamp:list.devices.find(d=>d.id==="pc").stamp,confirm:"pc"});
  assert.deepEqual(other(),before);
  assert.deepEqual((await call(base)).codes,list.codes);
});

test("后台只返回允许的字段，旧数据异常时禁止泄漏",async t=>{
  const {call,db,row} = setup(t);
  await call(codes,{id:"bad/id"},key,400);
  await call(pc+"/note",{stamp:(await row()).stamp,note:"a".repeat(61)},key,400);
  db.prepare("UPDATE devices SET revision=1,plan=?").run(JSON.stringify({...plan,secret:client}));
  await call(pc,undefined,key,503);
  assert.equal((await row()).revision,1);
});

const editPlan = pc+"/plan";
function draft(detail, changes={}) {
  const a = detail.plan.accounts[0];
  return {stamp:detail.device.stamp,today:detail.today,accountId:a.id,mode:"dates",time:a.time,
    plans:a.plans,scheduledDates:a.scheduledDates ?? [],...changes};
}
test("后台将每日改成仅指定日期，四天原子提交，设备回执与跨日关闭分开显示",async t=>{
  const {call,login,db} = setup(t);
  let now = Date.parse("2026-12-17T11:00Z");
  db.function("date",(source,offset)=>{
    assert.equal(source,"now");
    assert.equal(offset,"+8 hours");
    return new Date(now+28800000).toISOString().slice(0,10);
  });
  t.mock.method(Date,"now",()=>now);
  const auth = await login();
  const second = {...plan.accounts[0],id:"b".repeat(32)};
  const local = {enabled:true,accounts:[{...plan.accounts[0],enabled:true},second]};
  await call(device+"/sync",{...initial,plan:local,labels:{[second.id]:"备用",[local.accounts[0].id]:"示例"}},client);
  const detail = await call(pc);
  assert.equal(detail.today,"2026-12-17");
  const dates = [17,18,19,20].map(d=>"2026-12-"+d);
  const body = draft(detail,{plans:Object.fromEntries(dates.map(d=>[d,"21:05"])),scheduledDates:dates});
  await call(editPlan,body,null,200,auth);
  await call(editPlan,body,key,409);
  const saved = await call(pc);
  assert.equal(saved.device.revision,2);
  assert.equal(saved.plan.accounts[0].label,"示例");
  assert.deepEqual(saved.plan.accounts[0].scheduledDates,dates);
  assert.deepEqual(saved.plan.accounts[1],{...second,label:"备用"});
  const pulled = await call(device+"/sync",{revision:1,dirty:false,plan:local},client);
  assert.deepEqual(pulled.plan.accounts[0],{...local.accounts[0],plans:body.plans});
  assert.notEqual((await call(pc)).device.appliedRevision,2);
  await call(device+"/sync",{...pulled,dirty:false},client);
  assert.equal((await call(pc)).device.appliedRevision,2);
  now = Date.parse("2026-12-20T16:00Z");
  const expired = await call(pc);
  assert.equal(expired.awaitingSync,true);
  assert.equal(expired.plan.accounts[0].enabled,false);
  await call(editPlan,draft(saved,{mode:"daily",scheduledDates:[]}),key,409);
  const off = await call(device+"/sync",{...pulled,dirty:false},client);
  assert.equal(off.plan.accounts[0].enabled,false);
  assert.equal(off.revision,3);
});
const planTime = {"X-Fzu-Plan-Time":"1"};
test("只有新版电脑完成同步后才能改默认时间，旧版可改其他排期，降级后旧编辑失效",async t=>{
  const {call}=setup(t);
  const synced=await call(device+"/sync",initial,client);
  const legacy=await call(pc);
  const change={mode:"daily",time:"21:01"};
  assert.ok(!legacy.canEditTime);
  await call(editPlan,draft(legacy,change),key,409);
  await call(editPlan,draft(legacy,{mode:"daily"}));
  const poll={...synced,dirty:false};
  await call(device+"/sync",poll,agent,401,planTime);
  assert.ok(!(await call(pc)).canEditTime);
  const updated=await call(device+"/sync",poll,client,200,planTime);
  const current=await call(pc);
  assert.equal(current.canEditTime,true);
  assert.equal(current.plan.accounts[0].time,"22:30");
  const next={...updated,dirty:false};
  await call(device+"/sync",next,client,200,planTime);
  assert.equal((await call(pc)).device.stamp,current.device.stamp);
  await call(device+"/sync",next,client);
  const downgraded=await call(pc);
  assert.ok(!downgraded.canEditTime);
  assert.notEqual(downgraded.device.stamp,current.device.stamp);
  await call(editPlan,draft(current,change),key,409);
  await call(editPlan,draft(downgraded,change),key,409);
  assert.deepEqual((await call(pc)).plan,current.plan);
});
test("单日改时、取消、暂停与每日切换不改总开关，不把时间覆盖误当授权",async t=>{
  const {call}=setup(t);
  await call(device+"/sync",{...initial,plan:{...plan,enabled:false}},client,200,planTime);
  const d="2099-01-02", other="2099-01-03";
  const edit=async values=>{await call(editPlan,draft(await call(pc),values));return call(pc);};
  let result=await edit({plans:{[d]:"22:03",[other]:"21:35"},scheduledDates:[d]});
  assert.equal(result.plan.enabled,false);
  result=await edit({plans:{[d]:"23:59"}});
  assert.deepEqual(result.plan.accounts[0].scheduledDates,[d]);
  assert.deepEqual(result.plan.accounts[0].plans,{[d]:"23:59"});
  result=await edit({mode:"paused",scheduledDates:[]});
  assert.equal(result.plan.accounts[0].enabled,false);
  assert.equal(result.plan.accounts[0].scheduledDates,undefined);
  result=await edit({mode:"daily",time:"21:01",plans:{[d]:"skip"}});
  assert.deepEqual(result.plan.accounts[0],{...plan.accounts[0],enabled:true,time:"21:01",plans:{[d]:"skip"}});
  assert.equal((await edit({mode:"daily"})).device.revision,result.device.revision);
});
test("后台排期拒绝错误角色、非法日期、越权字段、过期版本和停用设备",async t=>{
  const {call,row}=setup(t);
  await call(device+"/sync",initial,client);
  const detail=await call(pc);
  const body=draft(detail,{mode:"daily"});
  for(const role of [null,agent,client]) await call(editPlan,body,role,401);
  for(const patch of [{mode:"dates"},{mode:"on"},{time:"20:59"},{enabled:true},{plans:[]},
    {plans:{"2099-02-29":"21:05"}},{plans:{"2000-01-01":"skip"}},{plans:{"2099-01-01":"24:00"}},
    {scheduledDates:["2099-01-01"]},{mode:"dates",scheduledDates:["2099-01-01"],plans:{"2099-01-01":"skip"}}])
    await call(editPlan,{...body,...patch},key,400);
  await call(editPlan,{...body,accountId:"b".repeat(32)},key,409);
  await call(pc+"/disable",{stamp:body.stamp});
  await call(editPlan,{...body,stamp:(await row()).stamp},key,409);
  await call(pc+"/enable",{stamp:(await row()).stamp});
  await call(editPlan,body,key,409);
  assert.deepEqual((await call(pc)).plan,plan);
});

test("编辑确认期间、会话撤销或 Agent 抢先改动时，后台不会覆盖在途计划",async t=>{
  const {env,db,call,login}=setup(t);
  await call(device+"/sync",initial,client);
  const body=draft(await call(pc),{mode:"daily"});
  db.prepare("UPDATE devices SET plan=?").run(JSON.stringify({...plan,confirmEdit:true}));
  assert.equal((await call(pc)).confirming,true);
  await call(editPlan,body,key,409);
  db.prepare("UPDATE devices SET plan=?").run(JSON.stringify(plan));
  const auth=await login(), prepare=env.DB.prepare;
  let race="DELETE FROM admin_sessions";
  env.DB.prepare=sql=>{
    if (sql.includes("UPDATE devices SET plan=")) db.exec(race);
    return prepare(sql);
  };
  await call(editPlan,body,null,409,auth);
  race="UPDATE devices SET revision=revision+1";
  await call(editPlan,body,key,409);
  assert.deepEqual((await call(pc)).plan,plan);
});

import {sealAccount} from "./delivery.mjs";
import {generateKeyPairSync, privateDecrypt, createHmac, createDecipheriv} from "node:crypto";

const pair = generateKeyPairSync("rsa", {modulusLength:3072});
const {n,e} = pair.publicKey.export({format:"jwk"});
const pub = {n,e,kid:hash(n)};
const sampleAccount = {label:"示例昵称",account:"sample-9012",password:"凭据/only-in-test",time:"21:55"};
const mail = device+"/delivery";

test("Web Crypto 生成的 JWE 可由另一套实现校验并解密，不向 Worker 提交明文",async()=>{
  const {id,kid,envelope} = await sealAccount(pub,"pc",sampleAccount);
  assert.equal(kid,pub.kid);
  assert.match(id,/^[0-9a-f]{32}$/);
  const parts=envelope.split(".");
  const [header,cek,iv,cipher,tag] = parts.map(s=>Buffer.from(s,"base64url"));
  assert.deepEqual(JSON.parse(header),{alg:"RSA-OAEP-256",enc:"A256CBC-HS512",kid});
  const secret=privateDecrypt({key:pair.privateKey,oaepHash:"sha256"},cek);
  const size=Buffer.alloc(8);
  size.writeBigUInt64BE(BigInt(parts[0].length*8));
  const mac=createHmac("sha512",secret.subarray(0,32)).update(parts[0]).update(iv).update(cipher).update(size).digest();
  assert.deepEqual(tag,mac.subarray(0,32));
  const aes=createDecipheriv("aes-256-cbc",secret.subarray(32),iv);
  const data=JSON.parse(Buffer.concat([aes.update(cipher),aes.final()]));
  assert.ok(Math.abs(Date.now()-data.issued)<60000);
  assert.deepEqual(data,{...sampleAccount,device:"pc",id,issued:data.issued});
  await assert.rejects(()=>sealAccount({...pub,kid:"a".repeat(64)},"pc",sampleAccount));
});

test("管理员加密投递，仅匹配的设备可收取，核对回执后清除密文且不改计划",async t=>{
  const {db,call,row}=setup(t);
  await call(device+"/sync",initial,client);
  await call(mail,{},agent,401);
  await call(mail,{},key,401);
  const before=await call(mail,{},client);
  const suffixes={[plan.accounts[0].id]:"9012"};
  const register={stamp:before.stamp,n,suffixes,ack:null};
  await call(mail,register,client);
  await call(mail,register,client,409);
  const info=await call(pc);
  assert.deepEqual(info.deliveryKey,pub);
  assert.equal(info.plan.accounts[0].suffix,"9012");
  assert.deepEqual((await call(device+"/plan",undefined,agent)).plan,plan);
  const sealed=await sealAccount(pub,"pc",sampleAccount);
  const add={stamp:info.device.stamp,...sealed};
  await call(pc+"/accounts",add,agent,401);
  await call(pc+"/accounts",{...add,password:"unsafe"},key,400);
  await call(pc+"/accounts",add);
  await call(pc+"/accounts",add,key,409);
  const sent=await call(pc);
  assert.equal(sent.pending[0].id,sealed.id);
  assert.ok(!JSON.stringify(sent).includes(sealed.envelope));
  const incoming=await call(mail,{},client);
  assert.equal(incoming.item.envelope,sealed.envelope);
  assert.ok(!JSON.stringify(db.prepare("SELECT * FROM device_delivery").get()).includes("only-in-test"));
  const ack={stamp:incoming.stamp,n,suffixes:{},ack:{id:sealed.id,result:"added"}};
  await call(mail,ack,client);
  await call(mail,ack,client,409);
  const done=await call(pc);
  assert.equal(done.pending.length,0);
  assert.equal(done.receipts[0].result,"added");
  assert.deepEqual(done.plan,plan);
  assert.equal((await row()).revision,1);
  assert.ok(!JSON.stringify(db.prepare("SELECT * FROM device_delivery").get()).includes(sealed.envelope));
  await call(pc+"/accounts",{...add,stamp:done.device.stamp},key,409);
});

test("待收账号可撤销，禁用或换钥后拒收，禁止上传多余身份信息",async t=>{
  const {call,row}=setup(t);
  await call(device+"/sync",initial,client);
  const register={stamp:(await call(mail,{},client)).stamp,n,suffixes:{},ack:null};
  for(const suffixes of [{bad:"2345"},{[plan.accounts[0].id]:"123456"},{["f".repeat(32)]:"9012"}])
    await call(mail,{...register,suffixes},client,400);
  await call(mail,register,client);
  const data=await sealAccount(pub,"pc",sampleAccount);
  const add={...data,stamp:(await row()).stamp};
  await call(pc+"/accounts",{...add,envelope:"bad"},key,400);
  await call(pc+"/accounts",add);
  await call(pc+"/disable",{stamp:(await row()).stamp});
  await call(mail,{},client,401);
  await call(pc+"/accounts",{...add,stamp:(await row()).stamp},key,409);
  await call(pc+"/cancel-account",{id:data.id,stamp:(await row()).stamp});
  await call(pc+"/enable",{stamp:(await row()).stamp});
  assert.equal((await call(mail,{},client)).item,null);
  const next=await sealAccount(pub,"pc",sampleAccount);
  await call(pc+"/accounts",{...next,stamp:(await row()).stamp});
  await call(pc+"/reset",{stamp:(await row()).stamp,confirm:"pc",agentHash:hash("4".repeat(64)),deviceHash:hash("5".repeat(64))});
  assert.equal((await call(pc)).deliveryKey,undefined);
  assert.equal((await call(mail,{},"5".repeat(64))).item,null);
});
