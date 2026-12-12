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
  const DB = {prepare(sql) {
    const stmt = db.prepare(sql);
    let args = [];
    return {
      bind(...values) { args = values; return this; },
      async first() { return stmt.get(...args) ?? null; },
      async all() { return {results:stmt.all(...args)}; }
    };
  }};
  const env = {DB, ADMIN_SHA256: hash(key)};
  async function request(path, data, token = key, extra = {}) {
    const headers = {Authorization:"Bearer " + token, Origin:origin, "Content-Type":"application/json", ...extra};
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
  return {db,env,request,call,row};
}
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
