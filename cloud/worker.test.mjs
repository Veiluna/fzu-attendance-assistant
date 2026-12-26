import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import test from "node:test";

const hash = (s) => createHash("sha256").update(s).digest("hex");
const agent = "a".repeat(64), device = "b".repeat(64);
function setup(t) {
  const db = new DatabaseSync(":memory:");
  t.after(() => db.close());
  db.exec(readFileSync(new URL("./schema.sql", import.meta.url), "utf8"));
  db.prepare("INSERT INTO devices(id,agent_hash,device_hash) VALUES(?,?,?)")
    .run("test-pc", hash(agent), hash(device));
  return db;
}

test("新设备只有独立的两枚令牌摘要，未初始化且无确认", t => {
  const db = setup(t);
  const row = db.prepare("SELECT * FROM devices").get();
  assert.deepEqual([row.revision, row.applied_revision, row.last_seen, row.plan], [0, 0, null, null]);
  assert.throws(() => db.prepare("UPDATE devices SET device_hash=agent_hash").run());
  assert.throws(() => db.prepare("UPDATE devices SET applied_revision=1").run());
  assert.throws(() => db.prepare("UPDATE devices SET agent_hash='plaintext'").run());
});

import worker from "./worker.mjs";

const aid = "0a".repeat(16);
const account = "/accounts/" + aid;
const day = account + "/plans/2028-02-29";
const base = "/v1/devices/test-pc";
const sample = (plans = {}) => ({
  enabled: true, accounts: [{ id: aid, enabled: true, time: "21:05", plans }],
});

// 只适配 D1 接口，所有读、写、约束和并发版本检查由内存 SQLite 执行。
function api(t) {
  const db = setup(t);
  t.mock.timers.enable({ apis: ["Date"], now: Date.parse("2028-02-28T15:59:59Z") });
  const DB = {
    prepare(sql) {
      const stmt = db.prepare(sql);
      let args = [];
      return {
        bind(...values) { args = values; return this; },
        async first() {
          if (/^UPDATE\b/i.test(sql)) {
            const pending = DB.beforeWrite;
            DB.beforeWrite = null;
            if (pending) await pending();
          }
          return stmt.get(...args) ?? null;
        },
      };
    },
  };
  async function call(path, { token = agent, method = "GET", body, match, headers = {}, http = false } = {}) {
    if (token) headers.Authorization = "Bearer " + token;
    if (match != null) headers["If-Match"] = typeof match === "number" ? JSON.stringify(String(match)) : match;
    if (body !== undefined) headers["Content-Type"] ??= "application/json; charset=utf-8";
    const request = new Request((http ? "http" : "https") + "://test.invalid" + path, {
      method, headers, body: typeof body === "string" ? body : JSON.stringify(body),
    });
    const response = await worker.fetch(request, { DB });
    assert.equal(response.headers.get("Cache-Control"), "no-store");
    const result = await response.json();
    if (response.ok && result.appliedRevision != null)
      assert.equal(response.headers.get("ETag"), JSON.stringify(String(result.revision)));
    return { status: response.status, result };
  }
  const get = () => call(base + "/plan");
  const sync = (revision = 0, dirty = false, plan = sample(), labels) =>
    call(base + "/sync", { method: "POST", token: device, body: { revision, dirty, plan, labels } });
  const write = (path, match, body, method = "PUT") => call(base + path, { method, body, match });
  return { call, get, sync, write, db, DB };
}

const fresh = "/v1/devices/new-pc";
const code = "c".repeat(64), nextDevice = "d".repeat(64), nextAgent = "e".repeat(64);
const pair = { deviceHash: hash(nextDevice), agentHash: hash(nextAgent) };
const post = (token, body) => ({ method: "POST", token, body });
const ok = { status: 200, result: { ok: true } };
const denied = { status: 401, result: { error: "unauthorized" } };
const invalid = { status: 400, result: { error: "invalid_request" } };

function issue(db, token = code, id = "new-pc", seconds = 600) {
  db.prepare("INSERT INTO enrollment_codes(code_hash,device_id,expires_at) VALUES(?,?,unixepoch()+?)")
    .run(hash(token), id, seconds);
}

test("增量建表可以重复执行，已有设备可在初始化前校验，校验不写入或返回设备数据", async t => {
  const { db, call } = api(t);
  const before = db.prepare("SELECT * FROM devices").get();
  db.exec(readFileSync(new URL("./schema.sql", import.meta.url), "utf8"));
  const verify = base + "/verify";
  assert.deepEqual(await call(verify, post(device, {})), ok);
  assert.deepEqual(await call(verify, post(device, { agentHash: hash(agent) })), ok);
  assert.deepEqual(await call(verify, post(device, { agentHash: hash(nextAgent) })), denied);
  assert.deepEqual(await call(verify, post(agent, {})), denied);
  assert.deepEqual(await call(fresh + "/verify", post(device, {})), denied);
  assert.deepEqual(db.prepare("SELECT * FROM devices").get(), before);
});

test("授权码限定设备和有效期，拒绝已有设备和错误令牌，失败不改变记录", async t => {
  const { db, call } = api(t);
  const expired = "1".repeat(64), other = "2".repeat(64);
  issue(db);
  issue(db, expired, "new-pc", 0);
  issue(db, other, "test-pc");
  const before = db.prepare("SELECT * FROM devices").all();
  const codes = db.prepare("SELECT * FROM enrollment_codes").all();
  for (const [id, token] of [[base, code], [base, other], [fresh, expired], [fresh, other],
    [fresh, hash(code)], [fresh, null], [fresh, device]])
    assert.deepEqual(await call(id + "/register", post(token, pair)), denied);
  assert.deepEqual(await call(base + "/register", post(other, {
    deviceHash: hash(device), agentHash: hash(agent),
  })), denied);
  assert.deepEqual(db.prepare("SELECT * FROM devices").all(), before);
  assert.deepEqual(db.prepare("SELECT * FROM enrollment_codes").all(), codes);
});

test("并发注册只有一次成功，响应丢失后可核验双钥，删除设备也不能重放旧码", async t => {
  const { db, call } = api(t);
  issue(db);
  issue(db, "1".repeat(64));
  issue(db, "2".repeat(64), "other-pc");
  const register = () => call(fresh + "/register", post(code, pair));
  const outcomes = await Promise.all([register(), register()]);
  assert.deepEqual(outcomes.sort((a, b) => a.status - b.status), [ok, denied]);
  assert.deepEqual(await register(), denied);
  assert.deepEqual(await call(fresh + "/verify", post(nextDevice, { agentHash: pair.agentHash })), ok);
  assert.deepEqual(await call(fresh + "/verify", post(code, {})), denied);
  assert.deepEqual({ ...db.prepare("SELECT * FROM devices WHERE id='new-pc'").get() }, {
    id: "new-pc", device_hash: pair.deviceHash, agent_hash: pair.agentHash,
    revision: 0, applied_revision: 0, plan: null, last_seen: null,
  });
  assert.equal((await call(fresh + "/plan", { token: nextAgent })).status, 404);
  assert.equal((await call(fresh + "/sync", post(nextDevice, { revision: 0, dirty: false, plan: sample() }))).status, 200);
  assert.deepEqual((await call(fresh + "/plan", { token: nextAgent })).result.plan, sample());
  assert.equal(db.prepare("SELECT COUNT(*) AS n FROM enrollment_codes WHERE expires_at=0").get().n, 2);
  db.exec("DELETE FROM devices WHERE id='new-pc'");
  assert.deepEqual(await register(), denied);
  assert.deepEqual(await call(fresh + "/register", post("1".repeat(64), pair)), denied);
});

test("授权码失效操作出错时回滚设备创建，隐藏数据库错误，允许重试", async t => {
  const { db, call } = api(t);
  issue(db);
  db.exec("CREATE TRIGGER stop BEFORE UPDATE ON enrollment_codes BEGIN SELECT RAISE(ABORT,'secret'); END");
  const register = () => call(fresh + "/register", post(code, pair));
  assert.deepEqual(await register(), { status: 503, result: { error: "unavailable" } });
  assert.deepEqual(await call(fresh + "/verify", post(nextDevice, {})), denied);
  db.exec("DROP TRIGGER stop");
  assert.deepEqual(await register(), ok);
});

test("部署遗漏消费触发器时不能创建可重放的设备，补全增量迁移后可以重试", async t => {
  const { db, call } = api(t);
  issue(db);
  db.exec("DROP TRIGGER consume_enrollment");
  const register = () => call(fresh + "/register", post(code, pair));
  assert.deepEqual(await register(), denied);
  assert.deepEqual(await call(fresh + "/verify", post(nextDevice, {})), denied);
  db.exec(readFileSync(new URL("./schema.sql", import.meta.url), "utf8"));
  assert.deepEqual(await register(), ok);
});

test("新接口严格限制方法、协议、媒体类型、字段和密钥格式，拒绝复用密钥和授权码", async t => {
  const { db, call } = api(t);
  issue(db);
  for (const [path, token, body] of [[fresh + "/register", code, pair], [base + "/verify", device, {}],
    [base + "/rotate", device, { ...pair, agentToken: agent }]]) {
    assert.equal((await call(path, { token })).status, 405);
    assert.deepEqual(await call(path, { ...post(token, body), http: true }), invalid);
    assert.deepEqual(await call(path + "?x=1", post(token, body)), invalid);
    assert.equal((await call(path, { ...post(token, body), headers: { "Content-Type": "text/plain" } })).status, 415);
    for (const value of [null, [], { ...body, extra: true }, { ...body, agentHash: null },
      { ...body, agentHash: [pair.agentHash] }, { ...body, agentHash: pair.agentHash.toUpperCase() },
      '{"agentHash":"x","agentHash":"' + pair.agentHash + '"}'])
      assert.deepEqual(await call(path, post(token, value)), invalid);
  }
  for (const value of [{}, { ...pair, deviceHash: pair.agentHash }, { ...pair, deviceHash: hash(code) },
    { ...pair, agentHash: hash(code) }, { ...pair, deviceHash: device.slice(1) }])
    assert.deepEqual(await call(fresh + "/register", post(code, value)), invalid);
  for (const value of [{ deviceHash: hash(device) }, { deviceHash: hash(agent) }, { agentHash: hash(agent) },
    { agentHash: hash(device) }, { agentHash: pair.deviceHash }, { agentToken: [agent] }])
    assert.deepEqual(await call(base + "/rotate", post(device, { ...pair, agentToken: agent, ...value })), invalid);
  assert.deepEqual(await call(fresh + "/register", post(code, pair)), ok);
  assert.deepEqual(await call(fresh + "/rotate", post(nextDevice, {
    agentToken: nextAgent, deviceHash: hash(code), agentHash: hash("f".repeat(64)),
  })), denied);
});

test("双钥同时匹配才能原子轮换，旧凭据立刻失效，保留完整计划、版本、确认与心跳", async t => {
  const { call, get, sync, write } = api(t);
  await sync();
  await sync(1);
  await write(day, 1, { skip: true });
  const before = await get();
  const rotate = (token, agentToken) => call(base + "/rotate", post(token, { ...pair, agentToken }));
  for (const [d, a] of [[device, code], [code, agent], [agent, device], [device, hash(agent)]])
    assert.deepEqual(await rotate(d, a), denied);
  const results = await Promise.all([rotate(device, agent), rotate(device, agent)]);
  assert.deepEqual(results.sort((a, b) => a.status - b.status), [ok, denied]);
  assert.deepEqual(await rotate(device, agent), denied);
  assert.deepEqual(await call(base + "/verify", post(device, {})), denied);
  assert.deepEqual(await call(base + "/verify", post(nextDevice, { agentHash: pair.agentHash })), ok);
  assert.deepEqual(await sync(), denied);
  assert.deepEqual(await get(), denied);
  assert.deepEqual(await write(day, 2, { time: "22:30" }), denied);
  assert.deepEqual(await call(base + "/plan", { token: nextAgent }), before);
  assert.deepEqual(await call(base + "/sync", post(nextDevice, { revision: 1, dirty: false, plan: sample() })),
    { status: 200, result: { revision: 2, plan: before.result.plan } });
});

test("公开健康检查验证表存在，内部错误不回显", async t => {
  const { call, db, get } = api(t);
  assert.deepEqual(await call("/health", { token: null }), { status: 200, result: { ok: true } });
  db.exec("DROP TABLE devices");
  for (const r of [await call("/health"), await get()])
    assert.deepEqual(r, { status: 503, result: { error: "unavailable" } });
});

test("强制 HTTPS，隔离设备和令牌权限，拒绝通过查询参数传递令牌", async t => {
  const { call, db, sync } = api(t);
  db.prepare("INSERT INTO devices(id,agent_hash,device_hash) VALUES(?,?,?)")
    .run("other-pc", hash("c".repeat(64)), hash("d".repeat(64)));
  await sync();
  for (const token of [null, "garbage", device, "c".repeat(64), "d".repeat(64), hash(agent)]) {
    const r = await call(base + "/plan", { token });
    assert.deepEqual(r, { status: 401, result: { error: "unauthorized" } });
  }
  assert.equal((await call(base + "/sync", { method: "POST", body: {} })).status, 401);
  assert.equal((await call("/v1/devices/missing/plan")).status, 401);
  assert.equal((await call(base + "/plan", { http: true })).status, 400);
  assert.notEqual((await call(base + "/plan?token=" + agent, { token: null })).status, 200);
  assert.equal((await call(base + "/automation", { method: "PUT", token: device, match: 1,
    body: { enabled: false } })).status, 401);
  assert.equal((await call(base + "/accounts/" + aid + "/run", { method: "POST" })).status, 404);
});

test("首次同步、丢失响应重试和确认回执互相独立，支持空账号列表", async t => {
  const { get, sync } = api(t);
  assert.deepEqual(await get(), { status: 404, result: { error: "not_initialized" } });
  const plan = { enabled: false, accounts: [] };
  const expected = { status: 200, result: { revision: 1, plan } };
  assert.deepEqual(await sync(0, false, plan), expected);
  assert.deepEqual(await sync(0, true, plan), expected);
  assert.deepEqual((await get()).result, {
    revision: 1, appliedRevision: 0, lastSeen: "2028-02-28T15:59:59.000Z", plan,
  });
  assert.deepEqual(await sync(1, false, plan), expected);
  assert.equal((await get()).result.appliedRevision, 1);
});

test("Agent 读写使用强版本前提，单次修改只增加一个版本，不接受过期重放", async t => {
  const { get, sync, write } = api(t);
  await sync();
  await sync(1);
  assert.equal((await write(day, undefined, { skip: true })).status, 428);
  for (const tag of ["*", "1", 'W/"1"', '"01"', '"1","2"'])
    assert.equal((await write(day, tag, { skip: true })).status, 400);
  const first = await write(day, 1, { skip: true });
  assert.equal(first.status, 200);
  assert.deepEqual(first, await get());
  assert.equal(first.result.appliedRevision, 1);
  assert.deepEqual(first.result.plan, sample({ "2028-02-29": "skip" }));
  assert.deepEqual(await write(day, 1, { time: "22:30" }), {
    status: 409, result: { error: "conflict", revision: 2 },
  });
  assert.equal((await write(day, 2, { skip: true })).result.revision, 2);
  assert.deepEqual((await write(day, 2, { time: "22:30" })).result.plan, sample({ "2028-02-29": "22:30" }));
  assert.deepEqual((await write(day, 3, undefined, "DELETE")).result.plan, sample());
  assert.equal((await write(account + "/automation", 4, { enabled: false })).result.plan.accounts[0].enabled, false);
  assert.equal((await write("/automation", 5, { enabled: false })).result.plan.enabled, false);
  assert.equal((await get()).result.revision, 6);
});

test("本地编辑与云端变更冲突时必须明确选择，同版本不同计划不确认", async t => {
  const { get, sync, write } = api(t);
  await sync();
  await write(day, 1, { skip: true });
  const cloud = sample({ "2028-02-29": "skip" });
  const local = sample({ "2028-02-29": "21:00" });
  for (const [rev, dirty] of [[0,false], [0,true], [1,true], [3,false], [3,true]])
    assert.deepEqual(await sync(rev, dirty, local), { status: 409, result: { error: "conflict", revision: 2 } });
  for (const [rev, dirty, plan] of [[1,false,local], [2,false,local], [1,true,cloud]])
    assert.deepEqual((await sync(rev, dirty, plan)).result, { revision: 2, plan: cloud });
  assert.equal((await get()).result.appliedRevision, 0);
  await sync(2, false, cloud);
  assert.equal((await get()).result.appliedRevision, 2);
  const applied = await sync(2, true, local);
  assert.deepEqual(applied.result, { revision: 3, plan: local });
  assert.deepEqual(await sync(2, true, local), applied);
  assert.equal((await get()).result.appliedRevision, 2);
  await sync(3, false, local);
  assert.equal((await get()).result.appliedRevision, 3);
});

test("SQL 条件更新阻止读取后发生的并发写入被覆盖", async t => {
  const { get, sync, write, DB } = api(t);
  await sync();
  for (const concurrent of [
    () => write("/automation", 1, { enabled: false }),
    () => sync(2, true, { enabled: false, accounts: [] }),
  ]) {
    const rev = (await get()).result.revision;
    let winner;
    DB.beforeWrite = async () => { winner = await write(day, rev, rev === 1 ? { skip: true } : { time: "22:00" }); };
    assert.deepEqual(await concurrent(), { status: 409, result: { error: "conflict", revision: rev + 1 } });
    assert.deepEqual(await get(), winner);
  }
});

test("北京午夜自动过滤，干净请求的日期排序与已过期项不制造新版本", async t => {
  const { get, sync, write, db } = api(t);
  const current = { "2028-02-29": "23:59", "2028-02-28": "21:00" };
  const original = sample({ ...current, "2028-02-27": "skip" });
  assert.deepEqual((await sync(0, false, original)).result.plan, sample(current));
  assert.equal((await sync(1, false, sample(Object.fromEntries(Object.entries(current).reverse())))).result.revision, 1);
  t.mock.timers.tick(1000);
  assert.deepEqual((await get()).result.plan, sample({ "2028-02-29": "23:59" }));
  assert.equal((await sync(1, false, original)).result.revision, 1);
  assert.doesNotMatch(db.prepare("SELECT plan FROM devices").get().plan, /2028-02-28/);
  for (const invalid of ["2028-02-28", "2028-02-30", "2029-02-29", "2028-13-01"])
    assert.equal((await write(account + "/plans/" + invalid, 1, { skip: true })).status, 400);
});

test("严格校验同步字段、账号、时段和日期，敏感数据不落库", async t => {
  const { sync, get, db } = api(t);
  const a = sample().accounts[0];
  for (const invalid of [
    { ...sample(), password: "sensitive" }, { enabled: "true", accounts: [] },
    { accounts: [a, { ...a, id: aid.toUpperCase() }], enabled: true },
    ...[{ id: "invalid" }, { id: "0".repeat(32) }, { enabled: 1 }, { time: "20:59" }, { time: "24:00" },
      { plans: [] }, { plans: { "2028-02-30": "skip" } }, { plans: { "2028-02-29": "22:60" } },
      { position: "sensitive" }].map(x => ({ enabled: true, accounts: [{ ...a, ...x }] })),
  ]) assert.equal((await sync(0, false, invalid)).status, 400);
  for (const rev of [null, "0", -1, 0.5, 2 ** 53]) assert.equal((await sync(rev)).status, 400);
  assert.equal((await sync(0, "true")).status, 400);
  assert.equal((await get()).status, 404);
  assert.equal(db.prepare("SELECT plan FROM devices").get().plan, null);
});

test("拒绝多余字段、重复键、错误媒体类型、无效和超限请求体", async t => {
  const { call, sync, write, get } = api(t);
  await sync();
  for (const body of [{ skip: false }, { skip: true, time: "21:00" }, { time: "20:59" }, { time: "23:60" },
    { skip: true, identity: "sensitive" }, '{"skip":false,"skip":true}', "{"])
    assert.equal((await write(day, 1, body)).status, 400);
  assert.equal((await write(day, 1, {}, "DELETE")).status, 400);
  assert.equal((await write("/automation", 1, '{"enabled":false,"enabled":true}')).status, 400);
  assert.equal((await call(base + day, { method: "PUT", match: 1, headers: { "Content-Type": "text/plain" },
    body: { skip: true } })).status, 415);
  assert.equal((await write(day, 1, " ".repeat(128 * 1024) + '{"skip":true}')).status, 413);
  const tooMany = Array.from({ length: 1200 }, (_, i) => ({
    ...sample().accounts[0], id: (i + 1).toString(16).padStart(32, "0"),
  }));
  const plan = { enabled: true, accounts: tooMany };
  const size = Buffer.byteLength(JSON.stringify(plan));
  assert.ok(size > 96 * 1024 && size < 128 * 1024 - 100);
  assert.equal((await sync(1, true, plan)).status, 413);
  assert.equal((await get()).result.revision, 1);
});

test("设备竞争首次初始化及丢失的确认不能覆盖更晚的 Agent 编辑", async t => {
  const { sync, write, get, DB } = api(t);
  const winner = sample({ "2028-02-29": "skip" });
  DB.beforeWrite = () => sync(0, false, winner);
  assert.deepEqual(await sync(), { status: 409, result: { error: "conflict", revision: 1 } });
  assert.deepEqual((await get()).result.plan, winner);
  DB.beforeWrite = () => write(day, 1, { time: "21:55" });
  const result = await sync(1, false, winner);
  assert.deepEqual(result.result, { revision: 2, plan: sample({ "2028-02-29": "21:55" }) });
  assert.equal((await get()).result.appliedRevision, 0);
  await sync(2, false, result.result.plan);
  await sync(1, false, winner);
  assert.equal((await get()).result.appliedRevision, 2);
});

test("读写间轮换令牌后，已经失效的令牌不能修改计划", async t => {
  const { sync, write, DB, db } = api(t);
  await sync();
  DB.beforeWrite = () => db.prepare("UPDATE devices SET agent_hash=?").run(hash("f".repeat(64)));
  assert.equal((await write(day, 1, { skip: true })).status, 401);
  DB.beforeWrite = () => db.prepare("UPDATE devices SET device_hash=?").run(hash("e".repeat(64)));
  assert.equal((await sync(1, true, { enabled: false, accounts: [] })).status, 401);
  assert.equal(db.prepare("SELECT revision FROM devices").get().revision, 1);
});

test("数据库中出现未声明字段时停止返回，错误中不含原值", async t => {
  const { sync, get, db } = api(t);
  await sync();
  db.prepare("UPDATE devices SET plan=?").run(JSON.stringify({ ...sample(), password: "sensitive" }));
  for (const response of [await get(), await sync(1)])
    assert.deepEqual(response, { status: 503, result: { error: "unavailable" } });
});

test("已绑定的设备不能把旧计划写回新建的空行，明确重绑后可初始化", async t => {
  const { sync, db, get } = api(t);
  const initial = db.prepare("SELECT * FROM devices").get();
  for (const dirty of [true, false]) {
    assert.deepEqual(await sync(9, dirty), { status: 409, result: { error: "rebind_required" } });
    assert.deepEqual(db.prepare("SELECT * FROM devices").get(), initial);
  }
  assert.equal((await get()).status, 404);
  assert.deepEqual((await sync(0, false)).result, { revision: 1, plan: sample() });
});

test("设备读写期间被重置为空行时，条件写重试也不能初始化", async t => {
  const { sync, db, DB } = api(t);
  await sync();
  DB.beforeWrite = () => db.exec("UPDATE devices SET revision=0, applied_revision=0, last_seen=NULL, plan=NULL");
  assert.deepEqual(await sync(1, true, { enabled: false, accounts: [] }),
    { status: 409, result: { error: "rebind_required" } });
  assert.equal(db.prepare("SELECT plan FROM devices").get().plan, null);
});

test("无变化的 PUT 和 DELETE 也要按请求版本执行条件更新，重复执行不增加版本", async t => {
  const { sync, write, get, DB } = api(t);
  await sync();
  for (const [path, body, method] of [["/automation", { enabled: true }, "PUT"], [day, undefined, "DELETE"]]) {
    const snapshot = await get();
    const rev = snapshot.result.revision;
    assert.deepEqual(await write(path, rev, body, method), snapshot);
    let winner;
    DB.beforeWrite = async () => {
      winner = method === "PUT" ? await write(path, rev, { enabled: false }) : await write(path, rev, { skip: true });
    };
    assert.deepEqual(await write(path, rev, body, method), {
      status: 409, result: { error: "conflict", revision: rev + 1 },
    });
    assert.deepEqual(await get(), winner);
  }
});

test("Agent 修改或幂等操作返回写入时最新的设备回执", async t => {
  const { sync, write, get, DB } = api(t);
  await sync();
  for (const enabled of [true, false]) {
    t.mock.timers.tick(100);
    DB.beforeWrite = () => sync(1);
    const response = await write("/automation", 1, { enabled });
    assert.deepEqual(response, await get());
    assert.equal(response.result.appliedRevision, 1);
    assert.equal(response.result.lastSeen, new Date().toISOString());
  }
});

test("最后一次条件写失败后若发现设备已重置，不能返回版本号 0 的冲突", async t => {
  const { sync, db, DB } = api(t);
  await sync();
  let attempts = 0;
  function race() {
    if (++attempts === 3) db.exec("UPDATE devices SET revision=0, applied_revision=0, last_seen=NULL, plan=NULL");
    else {
      db.exec("UPDATE devices SET revision=revision+1");
      DB.beforeWrite = race;
    }
  }
  DB.beforeWrite = race;
  assert.deepEqual(await sync(1), { status: 409, result: { error: "rebind_required" } });
  assert.equal(db.prepare("SELECT plan FROM devices").get().plan, null);
});

test("用户撤销后即使内容相同也要推进版本，阻止超时的旧编辑晚到覆盖", async t => {
  const { sync, get, DB } = api(t);
  const paused = { ...sample(), enabled: false };
  await sync(0, false, paused);
  await sync(1, true, sample());
  await sync(2, true, paused);
  await sync(3, false, paused);
  assert.equal((await get()).result.appliedRevision, 3);
  let undo;
  DB.beforeWrite = async () => { undo = await sync(3, true, paused); };
  const late = await sync(3, true, sample());
  assert.deepEqual(undo, { status: 200, result: { revision: 4, plan: paused } });
  assert.deepEqual(late, { status: 409, result: { error: "conflict", revision: 4 } });
  assert.deepEqual(await sync(3, true, paused), undo);
  assert.equal((await get()).result.appliedRevision, 3);
  assert.deepEqual(await sync(4, false, paused), undo);
  const view = (await get()).result;
  assert.equal(view.appliedRevision, 4);
  assert.equal(view.revision, 4);
  assert.deepEqual(view.plan, paused);
});

test("备注仅在云端视图展示，改名推进版本、重试幂等，旧版本不能写入或回滚名称", async t => {
  const { sync, get, write } = api(t);
  const name = '甲 "名":\\": 😀';
  const old = { [aid]: "  " + name + " " }, renamed = { [aid]: "😀".repeat(40) };
  const plan = sample();
  assert.deepEqual((await sync(0, false, plan, old)).result, { revision: 1, plan });
  assert.deepEqual((await get()).result.plan.accounts[0], { ...plan.accounts[0], label: name });
  const changed = { status: 200, result: { revision: 2, plan } };
  assert.deepEqual(await sync(1, false, plan, renamed), changed);
  assert.deepEqual(await sync(1, false, plan, renamed), changed);
  assert.deepEqual(await sync(0, true, plan, old), changed);
  assert.deepEqual(await sync(1, false, plan, {}), changed);
  assert.equal((await get()).result.appliedRevision, 1);
  assert.deepEqual(await write(day, 1, { skip: true }), {
    status: 409, result: { error: "conflict", revision: 2 },
  });
  assert.deepEqual(await sync(2, false, plan, renamed), changed);
  assert.equal((await get()).result.appliedRevision, 2);
  const updated = await write(day, 2, { skip: true });
  assert.equal(updated.result.plan.accounts[0].label, renamed[aid]);
  assert.deepEqual(await get(), updated);
  assert.equal((await write(day, 3, { skip: true })).result.revision, 3);
  const cloud = sample({ "2028-02-29": "skip" });
  assert.deepEqual((await sync(2, false, plan, old)).result, { revision: 3, plan: cloud });
  assert.equal((await get()).result.plan.accounts[0].label, renamed[aid]);
  assert.equal((await sync(3, false, cloud, {})).result.revision, 4);
  assert.deepEqual((await get()).result.plan, cloud);
});

test("取消分享即使恢复原值也推进版本，迟到请求不能重新上传备注", async t => {
  const { sync, get, call } = api(t);
  await sync();
  const save = fields => call(base + "/sync", post(device, { revision: 1, dirty: false, plan: sample(), ...fields }));
  assert.deepEqual(await save({ labelsDirty: true }), invalid);
  assert.deepEqual(await save({ labels: {}, labelsDirty: 1 }), invalid);
  assert.deepEqual((await save({ labels: {}, labelsDirty: true })).result, { revision: 2, plan: sample() });
  assert.equal((await save({ labels: { [aid]: "迟到" }, labelsDirty: true })).result.revision, 2);
  assert.equal((await get()).result.plan.accounts[0].label, undefined);
});

test("旧设备按 ID 保留备注，删除后重新加入不会恢复旧名，显式映射全量替换", async t => {
  const { sync, get } = api(t);
  const a = sample().accounts[0], b = { ...a, id: "b".repeat(32) }, c = { ...a, id: "c".repeat(32) };
  const pair = { enabled: true, accounts: [a, b] };
  const labels = { [a.id]: "甲", [b.id]: "乙" };
  assert.equal((await sync(0, true, pair, labels)).status, 200);
  const replacement = { enabled: true, accounts: [b, c] };
  assert.deepEqual((await sync(1, true, replacement)).result, { revision: 2, plan: replacement });
  assert.deepEqual((await get()).result.plan.accounts, [{ ...b, label: "乙" }, c]);
  assert.equal((await sync(2, true, pair)).result.revision, 3);
  assert.deepEqual((await get()).result.plan.accounts, [a, { ...b, label: "乙" }]);
  assert.equal((await sync(3, false, pair, { [aid]: "新甲" })).result.revision, 4);
  assert.deepEqual((await get()).result.plan.accounts, [{ ...a, label: "新甲" }, b]);
});

test("改名与计划并发时拉取最新计划，下一心跳补发备注，失败的条件写不能覆盖新名称", async t => {
  const { sync, get, write, DB } = api(t);
  const labels = { [aid]: "甲" }, renamed = { [aid]: "乙" };
  await sync(0, false, sample(), labels);
  DB.beforeWrite = () => write(day, 1, { skip: true });
  const cloud = sample({ "2028-02-29": "skip" });
  assert.deepEqual((await sync(1, false, sample(), renamed)).result, { revision: 2, plan: cloud });
  assert.deepEqual((await sync(2, false, cloud, renamed)).result, { revision: 3, plan: cloud });
  DB.beforeWrite = () => sync(3, false, cloud, labels);
  assert.equal((await write(day, 3, undefined, "DELETE")).status, 409);
  DB.beforeWrite = () => sync(4, false, cloud, renamed);
  assert.deepEqual((await sync(4, false, cloud, {})).result, { revision: 5, plan: cloud });
  assert.equal((await sync(4, true, sample(), {})).status, 409);
  assert.equal((await sync(6, false, cloud, {})).status, 409);
  assert.deepEqual((await get()).result.plan.accounts, [{ ...cloud.accounts[0], label: "乙" }]);
});

test("拒绝无效备注、重复键、内嵌备注和非计划 ID，Agent 无权写备注", async t => {
  const { sync, get, call, write, db } = api(t);
  for (const labels of [null, [], "x", { [aid.toUpperCase()]: "x" }, { ["b".repeat(32)]: "x" },
    { ["__proto__"]: "x" }, ...[null, [], {}, false, 1, " ", "\t甲", "甲\n", "a\0b", "甲\x7f", "a\u0080",
      "\u061c甲", "\u200e甲", "\u202e甲", "\u2069甲", "\ud800", "甲\udfff", "😀".repeat(40) + "a"]
      .map(value => ({ [aid]: value }))])
    assert.deepEqual(await sync(0, false, sample(), labels), invalid);
  const plan = sample();
  const json = JSON.stringify({ revision: 0, dirty: false, plan, labels: { [aid]: "乙" } });
  for (const malformed of [json.replace('"labels"', '"labels":{},"l\\u0061bels"'),
    json.replace('"乙"', '"甲","' + aid + '":"乙"'), json.replace('"labels"', '"extra":0,"labels"')])
    assert.deepEqual(await call(base + "/sync", post(device, malformed)), invalid);
  plan.accounts[0].label = "甲";
  assert.deepEqual(await sync(0, false, plan, {}), invalid);
  assert.equal((await get()).status, 404);
  await sync();
  assert.deepEqual(await write(account + "/automation", 1, { enabled: true, label: "乙" }), invalid);
  plan.accounts[0].label = "\u202e甲";
  db.prepare("UPDATE devices SET plan=?").run(JSON.stringify(plan));
  assert.deepEqual(await get(), { status: 503, result: { error: "unavailable" } });
});

test("备注映射单独按 UTF-8 限 30 KiB，不占原计划 96 KiB 配额", async t => {
  const { sync, get } = api(t);
  const accounts = Array.from({ length: 1000 }, (_, i) => ({
    ...sample().accounts[0], id: (i + 1).toString(16).padStart(32, "0"),
  }));
  const plan = { enabled: true, accounts };
  const labels = Object.fromEntries(accounts.slice(0, 110).map(a => [a.id, "甲".repeat(80)]));
  labels[accounts[110].id] = "乙".repeat(33) + "xx";
  assert.equal(Buffer.byteLength(JSON.stringify(labels)), 30 * 1024);
  assert.deepEqual((await sync(0, false, plan, labels)).result, { revision: 1, plan });
  const stored = (await get()).result.plan;
  assert.ok(Buffer.byteLength(JSON.stringify(stored)) > 96 * 1024);
  assert.equal(stored.accounts[0].label, "甲".repeat(80));
  labels[accounts[110].id] += "x";
  assert.equal((await sync(1, false, plan, labels)).status, 413);
  assert.equal((await get()).result.revision, 1);
});

const schedule = {time:"21:05", activate:true};
function paused() {
  const p = sample();
  p.accounts[0].enabled = false;
  return p;
}

test("1.5.2 关闭的账号只上传一次，跨日全靠设备同步启停，非指定日保持关闭", async t => {
  const {sync,write,get} = api(t);
  const initial = paused();
  initial.accounts.push({...initial.accounts[0],id:"f".repeat(32),plans:{}});
  await sync(0,false,initial,{[aid]:"测试"});
  let reply = await write(day,1,schedule);
  assert.equal(reply.status,200);
  assert.deepEqual(reply.result.plan.accounts[0].scheduledDates,["2028-02-29"]);
  assert.equal(reply.result.plan.accounts[0].enabled,false);
  assert.equal((await write(day,2,schedule)).result.revision,2);
  const second = account + "/plans/2028-03-01";
  assert.equal((await write(second,2,{...schedule,time:"22:15"})).result.revision,3);
  let v = (await sync(1,false,initial)).result;
  assert.deepEqual(Object.keys(v.plan.accounts[0]),["id","enabled","time","plans"]);
  assert.equal(v.plan.accounts[0].enabled,false);
  assert.equal((await sync(3,false,v.plan)).result.revision,3);
  assert.equal((await get()).result.appliedRevision,3);
  // 无 Agent/QQ 请求，完全模拟现有设备的 POST /sync。
  for (const [i,expected] of [true,true,false,false].entries()) {
    t.mock.timers.tick(i ? 86400000 : 1000);
    const prev = v.revision;
    v = (await sync(prev,false,v.plan)).result;
    assert.equal(v.plan.accounts[0].enabled,expected);
    assert.equal(v.plan.accounts[1].enabled,false);
    assert.equal(v.revision,prev + (i===0 || i===2 ? 1 : 0));
    assert.deepEqual((await sync(v.revision,false,v.plan)).result,v);
  }
  const final = (await get()).result;
  assert.equal(final.appliedRevision,final.revision);
  assert.deepEqual(final.plan.accounts[0],{...initial.accounts[0],label:"测试"});
});

test("当天上传立即启用，取消最后一个日期立即停用，旧协议不改变暂停状态",async t=>{
  const {sync,write,get}=api(t);
  const today=account+"/plans/2028-02-28";
  await sync(0,false,paused());
  await write(today,1,{time:"21:05"});
  assert.equal((await get()).result.plan.accounts[0].enabled,false);
  assert.equal((await write(today,2,schedule)).result.plan.accounts[0].enabled,true);
  assert.equal((await write(today,3,{skip:true})).result.plan.accounts[0].enabled,false);
  await write(today,4,schedule);
  assert.deepEqual((await write(today,5,undefined,"DELETE")).result.plan,paused());
  assert.equal((await write(day,6,{time:"21:00",activate:false})).status,400);
  assert.equal((await write(day,6,{skip:true,activate:true})).status,400);
  assert.equal((await write(day,5,schedule)).status,409);
});
test("日常开启、总暂停、账号明确停止与单日请求互不混淆",async t=>{
  const {sync,write}=api(t);
  await sync();
  const daily=(await write(day,1,schedule)).result;
  assert.deepEqual(daily.plan,sample({"2028-02-29":"21:05"}));
  await write(account+"/automation",2,{enabled:false});
  await write(day,3,schedule);
  await write("/automation",4,{enabled:false});
  t.mock.timers.tick(1000);
  const pulled=(await sync(1,false,sample())).result;
  assert.equal(pulled.plan.enabled,false);
  const v=(await sync(pulled.revision,false,pulled.plan)).result;
  assert.equal(v.plan.enabled,false);
  assert.equal(v.plan.accounts[0].enabled,true);
  const stop=(await write(account+"/automation",v.revision,{enabled:false})).result;
  assert.equal(stop.plan.accounts[0].scheduledDates,undefined);
  assert.equal(stop.plan.accounts[0].enabled,false);
  assert.equal((await sync(v.revision,false,v.plan)).result.plan.accounts[0].enabled,false);
});
test("客户端改名保留日期授权，手动暂停优先，旧版设备不能自行伪造授权",async t=>{
  const {sync,write,get}=api(t);
  await sync(0,false,paused());
  await write(day,1,schedule);
  let v=(await sync(1,false,paused())).result;
  v=(await sync(v.revision,false,v.plan,{[aid]:"新名字"})).result;
  assert.deepEqual((await get()).result.plan.accounts[0].scheduledDates,["2028-02-29"]);
  t.mock.timers.tick(1000);
  v=(await sync(v.revision,false,v.plan)).result;
  assert.equal(v.plan.accounts[0].enabled,true);
  v.plan.accounts[0].enabled=false;
  v=(await sync(v.revision,true,v.plan)).result;
  assert.equal(v.plan.accounts[0].enabled,false);
  assert.equal((await get()).result.plan.accounts[0].scheduledDates,undefined);
  v.plan.accounts[0].scheduledDates=["2028-02-29"];
  assert.equal((await sync(v.revision,true,v.plan)).status,400);
});

test("设备离线跨日，读计划不留无效的过期授权，不伪造设备收到新开关",async t=>{
  const {sync,write,get}=api(t);
  await sync(0,false,paused());
  const old=(await write(account+"/plans/2028-02-28",1,schedule)).result;
  assert.equal(old.plan.accounts[0].enabled,true);
  const deviceView=(await sync(1,false,paused())).result;
  await sync(deviceView.revision,false,deviceView.plan);
  t.mock.timers.tick(1000);
  const now=(await get()).result;
  assert.deepEqual(now.plan,paused());
  assert.equal(now.awaitingSync,true);
  const updated=(await sync(2,false,deviceView.plan)).result;
  assert.equal(updated.revision,3);
  assert.deepEqual(updated.plan,paused());
  assert.equal((await get()).result.appliedRevision,2);
});
test("仅改时不隐式授权其他日期，跨日同步与暂停竞争不复活授权",async t=>{
  const {sync,write,get,DB}=api(t);
  await sync(0,false,paused());
  await write(day,1,schedule);
  await write(account+"/plans/2028-03-01",2,{time:"22:15"});
  const local=(await sync(1,false,paused())).result;
  t.mock.timers.tick(1000);
  DB.beforeWrite=async()=>{assert.equal((await write(account+"/automation",3,{enabled:false})).status,200);};
  const v=(await sync(3,false,local.plan)).result;
  assert.equal(v.plan.accounts[0].enabled,false);
  assert.equal((await get()).result.plan.accounts[0].scheduledDates,undefined);
  t.mock.timers.tick(86400000);
  assert.equal((await sync(v.revision,false,v.plan)).result.plan.accounts[0].enabled,false);
});

test("设备跨日同时编辑默认时间时，先确认本地编辑再下发当天开关，允许丢响应重试",async t=>{
  const {sync,write,get}=api(t);
  await sync(0,false,paused());
  await write(day,1,schedule);
  let v=(await sync(1,false,paused())).result;
  for(const active of [true,false]){
    t.mock.timers.tick(active?1000:86400000);
    // Windows 1.5.2 只上报当天及未来的计划。
    if (!active) v.plan.accounts[0].plans={};
    v.plan.accounts[0].time=active?"21:35":"22:55";
    const pushed=await sync(v.revision,true,v.plan);
    assert.deepEqual(pushed.result.plan,v.plan);
    assert.deepEqual(await sync(v.revision,true,v.plan),pushed);
    assert.equal((await get()).result.awaitingSync,true);
    v=(await sync(pushed.result.revision,false,pushed.result.plan)).result;
    assert.equal(v.plan.accounts[0].enabled,active);
    assert.equal(v.revision,pushed.result.revision+1);
    assert.deepEqual((await sync(v.revision,false,v.plan)).result,v);
  }
});
test("设备在临时启用期间手工删掉最后一个日期，下一轮关闭而非变成每日签到",async t=>{
  const {sync,write,get}=api(t);
  await sync(0,false,paused());
  await write(account+"/plans/2028-02-28",1,schedule);
  const v=(await sync(1,false,paused())).result;
  v.plan.accounts[0].plans={};
  const changed=await sync(v.revision,true,v.plan);
  assert.deepEqual(changed.result.plan,v.plan);
  assert.deepEqual((await get()).result.plan,paused());
  assert.deepEqual((await sync(changed.result.revision,false,v.plan)).result.plan,paused());
});

test("账号 ID 仅变更大小写不能将临时开启改成永久开启",async t=>{
  const {sync,write}=api(t);
  await sync(0,false,paused());
  await write(account+"/plans/2028-02-28",1,schedule);
  const v=(await sync(1,false,paused())).result;
  v.plan.accounts[0].id=aid.toUpperCase();
  const changed=await sync(v.revision,true,v.plan);
  t.mock.timers.tick(1000);
  assert.equal((await sync(changed.result.revision,false,v.plan)).result.plan.accounts[0].enabled,false);
});
test("午夜前的旧同步不能在条件写重试时回滚新一天的开关",async t=>{
  const {sync,write,get,DB}=api(t);
  await sync(0,false,paused());
  await write(day,1,schedule);
  const v=(await sync(1,false,paused())).result;
  DB.beforeWrite=async()=>{
    t.mock.timers.tick(1000);
    assert.equal((await sync(v.revision,false,v.plan)).result.revision,3);
  };
  await sync(v.revision,false,v.plan);
  assert.equal((await get()).result.revision,3);
  assert.equal((await get()).result.plan.accounts[0].enabled,true);
});

test("跨日编辑响应丢失后，迟到的旧同步不能抢先切换账号开关",async t=>{
  const {sync,write,DB}=api(t);
  await sync(0,false,paused());
  await write(day,1,schedule);
  const v=(await sync(1,false,paused())).result;
  const edited=structuredClone(v.plan);
  edited.accounts[0].time="22:10";
  t.mock.timers.tick(1000);
  DB.beforeWrite=async()=>{assert.equal((await sync(2,true,edited)).result.revision,3);};
  const stale=await sync(2,false,v.plan);
  assert.equal(stale.status,503);
  assert.equal(stale.result.error,"retry_sync");
  const recovered=await sync(2,true,edited);
  assert.deepEqual(recovered.result,{revision:3,plan:edited});
  assert.equal((await sync(3,false,edited)).result.plan.accounts[0].enabled,true);
});
test("临时开关必须为随后关闭预留 96 KiB 设备计划容量",async t=>{
  const {sync,write,get}=api(t);
  await sync(0,false,paused());
  await write(account+"/plans/2028-02-28",1,schedule);
  const v=(await sync(1,false,paused())).result;
  const a=v.plan.accounts[0];
  a.plans={};
  const size=96*1024;
  const n=size-JSON.stringify(v.plan).length+1;
  const skips=(21-n%21)%21;
  const count=(n+skips)/21;
  for(let i=0;i<count;i++) a.plans[new Date(Date.UTC(2029,0,i+1)).toISOString().slice(0,10)]=i<skips?"skip":"21:45";
  assert.equal(JSON.stringify(v.plan).length,size);
  assert.equal((await sync(v.revision,true,v.plan)).status,413);
  assert.equal((await get()).status,200);
});

test("设备错过整个临时日期，首次上线必须直接得到关闭状态",async t=>{
  const {sync,write}=api(t);
  const local=paused();
  await sync(0,false,local);
  const date=account+"/plans/2028-02-28";
  assert.equal((await write(date,1,schedule)).result.plan.accounts[0].enabled,true);
  t.mock.timers.tick(22*3600000);
  const first=await sync(1,false,local);
  assert.equal(first.status,200);
  assert.deepEqual(first.result.plan,paused());
  assert.equal(first.result.revision,3);
});

test("设备编辑未确认时，过期冲突和 Agent 请求不提前切换指定日期",async t=>{
  const {sync,write,get,db}=api(t);
  await sync(0,false,paused());
  await write(day,1,schedule);
  const v=(await sync(1,false,paused())).result;
  const edited=structuredClone(v.plan);
  edited.accounts[0].time="22:10";
  t.mock.timers.tick(1000);
  await sync(2,true,edited);
  const snapshot=()=>db.prepare("SELECT revision,plan FROM devices").get();
  const awaited=snapshot();
  assert.equal(JSON.parse(awaited.plan).confirmEdit,true);
  assert.equal((await sync(2,true,v.plan)).status,409);
  assert.deepEqual(snapshot(),awaited);
  assert.equal((await get()).result.awaitingSync,true);
  assert.equal((await write("/automation",3,{enabled:false})).status,409);
  assert.equal((await write(day,3,undefined,"DELETE")).status,409);
  assert.deepEqual(snapshot(),awaited);
  assert.deepEqual((await sync(2,true,edited)).result,{revision:3,plan:edited});
  assert.equal((await sync(3,false,edited)).result.plan.accounts[0].enabled,true);
});
