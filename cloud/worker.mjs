import { report, scheduled } from "./platform.mjs";
import { admin } from "./admin.mjs";
import { delivery } from "./delivery.mjs";

const MAX_BODY = 128 * 1024;
const MAX_PLAN = 96 * 1024;
const MAX_LABELS = 30 * 1024;
const ROUTE = /^\/v1\/devices\/([a-z0-9-]{1,48})\/(register|verify|rotate|sync|snapshot|reports|plan|automation|accounts\/([a-fA-F0-9]{32})\/(automation|plans\/(\d{4}-\d{2}-\d{2})))$/;

function reply(data, status = 200, headers = {}) {
  return Response.json(data, { status, headers: { "Cache-Control": "no-store", ...headers } });
}

function fail(status = 400, error = "invalid_request") {
  throw reply({ error }, status);
}

function conflict(revision) {
  if (revision === 0) fail(409, "rebind_required");
  return reply({ error: "conflict", revision }, 409);
}

function check(valid) {
  if (!valid) fail();
}

function record(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

function fields(value, ...keys) {
  check(record(value) && Object.keys(value).length === keys.length && keys.every(k => Object.hasOwn(value, k)));
}

async function readBody(request) {
  if (Number(request.headers.get("Content-Length")) > MAX_BODY) fail(413, "too_large");
  if (!request.body) return "";
  const reader = request.body.getReader();
  const buffer = new Uint8Array(MAX_BODY);
  let size = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    if (size + value.byteLength > MAX_BODY) {
      await reader.cancel();
      fail(413, "too_large");
    }
    buffer.set(value, size);
    size += value.byteLength;
  }
  try {
    return new TextDecoder("utf-8", { fatal: true }).decode(buffer.subarray(0, size));
  } catch {
    fail();
  }
}

async function readJson(request) {
  if (request.headers.get("Content-Type")?.split(";")[0].trim().toLowerCase() !== "application/json")
    fail(415, "json_required");
  const source = await readBody(request);
  let parsed, keyCount = 0;
  try {
    parsed = JSON.parse(source, function (key, value) {
      if (record(value)) keyCount += Object.keys(value).length;
      return value;
    });
  } catch {
    fail();
  }
  // JSON.parse 会吞掉重复键。先屏蔽转义序列，避免把备注中的转义引号当成成员名结尾。
  check((source.replace(/\\./g, "_").match(/"\s*:/g) ?? []).length === keyCount);
  return parsed;
}

function validTime(time) {
  return typeof time === "string" && /^2[1-3]:[0-5]\d$/.test(time);
}

function validDate(day) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(day) || day.startsWith("0000")) return false;
  const date = new Date(day + "T00:00:00Z");
  return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 10) === day;
}

function normalize(plan, today) {
  fields(plan, "enabled", "accounts");
  check(typeof plan.enabled === "boolean" && Array.isArray(plan.accounts));
  const ids = new Set();
  const accounts = plan.accounts.map(account => {
    fields(account, "id", "enabled", "time", "plans");
    const { id, enabled, time, plans } = account;
    check(typeof id === "string" && /^[a-fA-F0-9]{32}$/.test(id) && id !== "0".repeat(32));
    check(!ids.has(id.toLowerCase()));
    ids.add(id.toLowerCase());
    check(typeof enabled === "boolean" && validTime(time) && record(plans));
    const current = {};
    for (const day of Object.keys(plans).sort()) {
      check(validDate(day) && (plans[day] === "skip" || validTime(plans[day])));
      if (day >= today) current[day] = plans[day];
    }
    return { id, enabled, time, plans: current };
  });
  const normalized = { enabled: plan.enabled, accounts };
  // 校验后的字段全为 ASCII，字节数等于字符串长度。
  if (JSON.stringify(normalized).length > MAX_PLAN) fail(413, "too_large");
  return normalized;
}

function normalizeLabels(labels, plan) {
  check(record(labels));
  if (new TextEncoder().encode(JSON.stringify(labels)).byteLength > MAX_LABELS) fail(413, "too_large");
  const ids = new Set(plan.accounts.map(a => a.id));
  const normalized = {};
  for (const [id, value] of Object.entries(labels)) {
    check(ids.has(id) && typeof value === "string");
    // u 模式下代理对作为完整码点处理，仅拒绝孤立代理。
    check(!/[\x00-\x1f\x7f-\x9f\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069\ud800-\udfff]/u.test(value));
    const label = value.trim();
    check(label.length > 0 && label.length <= 80);
    normalized[id] = label;
  }
  return normalized;
}

// 备注和临时日期分开传输。保持旧设备的严格计划结构。
function splitLabels(value) {
  const labels = Object.create(null);
  const accounts = value.accounts.map(({ label, ...account }) => {
    delete account.scheduledDates;
    if (label !== undefined) labels[account.id] = label;
    return account;
  });
  return { plan: { ...value, accounts }, labels };
}

function withLabels(plan, labels) {
  const accounts = plan.accounts.map(a => labels[a.id] ? { ...a, label: labels[a.id] } : a);
  return { ...plan, accounts };
}

function normalizeCloud(value, today) {
  const { plan, labels } = splitLabels(value);
  const schedule = normalize(plan, today);
  const result = withLabels(schedule, normalizeLabels(labels, schedule));
  result.accounts.forEach((a,i) => {
    const dates = value.accounts[i].scheduledDates;
    if (dates === undefined) return;
    check(Array.isArray(dates) && new Set(dates).size === dates.length);
    check(dates.every(d => typeof d === "string" && validDate(d) && validTime(value.accounts[i].plans[d])));
    a.scheduledDates = dates.slice().sort();
  });
  return result;
}

function checkSize(plan) {
  // 设备与本机上传工具都有限长，给版本及时间戳留出余量。
  if (new TextEncoder().encode(JSON.stringify(plan)).length > MAX_BODY - 512) fail(413, "too_large");
  const reserve = plan.accounts.filter(a => a.enabled && a.scheduledDates).length;
  if (JSON.stringify(splitLabels(plan).plan).length + reserve > MAX_PLAN) fail(413, "too_large");
}

// 保留上次下发的开关，直至算出新开关并与版本一起落库。不能先丢掉最后一个过期日期。
function project(plan, today, confirmLocal = false) {
  for (const a of plan.accounts) {
    if (!a.scheduledDates) continue;
    const dates = a.scheduledDates.filter(d => d >= today && validTime(a.plans[d]));
    // 1.5.2 不接受在确认本机编辑时同时更改内容。等下一次干净同步再切换开关。
    // 即便最后一天已移除，也保留空数组标志，避免临时开启被误认作每日开启。
    if (!confirmLocal) a.enabled = dates.includes(today);
    if (dates.length || (confirmLocal && a.enabled)) a.scheduledDates = dates;
    else delete a.scheduledDates;
  }
  return plan;
}

function mergeDevice(local, labels, cloud) {
  const next = withLabels(local, labels);
  const old = new Map(cloud?.accounts.map(a => [a.id.toLowerCase(), a]));
  for (const a of next.accounts) {
    const prior = old.get(a.id.toLowerCase());
    // 用户直接改动账号开关时，以人工选择为准。改备注、默认时间等操作保留日期授权。
    if (prior?.scheduledDates && prior.enabled === a.enabled) a.scheduledDates = prior.scheduledDates;
  }
  return next;
}

function hexKey(value) {
  return typeof value === "string" && /^[0-9a-f]{64}$/.test(value);
}

async function tokenHash(token) {
  const hash = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(token));
  return Array.from(new Uint8Array(hash), byte => byte.toString(16).padStart(2, "0")).join("");
}

function bearerHash(request) {
  const match = /^Bearer ([0-9a-f]{64})$/.exec(request.headers.get("Authorization") ?? "");
  if (!match) fail(401, "unauthorized");
  return tokenHash(match[1]);
}

// Check on both reads and conditional writes so an in-flight request cannot bypass a suspension.
const active = " AND EXISTS (SELECT 1 FROM device_admin WHERE device_id=devices.id AND disabled=0)";

async function credentials(request, db, id, action) {
  if (request.method !== "POST") fail(405, "method_not_allowed");
  const digest = await bearerHash(request);
  const body = await readJson(request);
  if (action === "verify") {
    const withAgent = record(body) && Object.hasOwn(body, "agentHash");
    if (withAgent) {
      fields(body, "agentHash");
      check(hexKey(body.agentHash));
    } else fields(body);
    // 即使还没发布首份计划，也能确认响应丢失的注册或换钥是否已提交。
    const row = await db.prepare("SELECT 1 AS ok FROM devices WHERE id = ? AND device_hash = ?" +
      (withAgent ? " AND agent_hash = ?" : "") + active)
      .bind(id, digest, ...(withAgent ? [body.agentHash] : [])).first();
    if (!row) fail(401, "unauthorized");
    return reply({ ok: true });
  }

  if (action === "register") fields(body, "deviceHash", "agentHash");
  else fields(body, "deviceHash", "agentHash", "agentToken");
  const { deviceHash, agentHash } = body;
  check(hexKey(deviceHash) && hexKey(agentHash) && deviceHash !== agentHash);
  check(deviceHash !== digest && agentHash !== digest);

  if (action === "register") {
    // 插入和消费由同一条语句完成。若数据库迁移遗漏消费触发器，禁止注册。
    const inserted = await db.prepare(`INSERT INTO devices (id, device_hash, agent_hash)
      SELECT device_id, ?, ? FROM enrollment_codes
      WHERE code_hash = ? AND device_id = ? AND expires_at > unixepoch()
        AND EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'trigger'
                    AND name = 'consume_enrollment' AND tbl_name = 'devices')
        AND NOT EXISTS (SELECT 1 FROM enrollment_codes WHERE code_hash IN (?, ?))
      ON CONFLICT(id) DO NOTHING RETURNING id`)
      .bind(deviceHash, agentHash, digest, id, deviceHash, agentHash).first();
    if (!inserted) fail(401, "unauthorized");
  } else {
    check(hexKey(body.agentToken));
    const oldAgent = await tokenHash(body.agentToken);
    check(deviceHash !== oldAgent && agentHash !== oldAgent);
    const updated = await db.prepare(`UPDATE devices SET device_hash = ?, agent_hash = ?
      WHERE id = ? AND device_hash = ? AND agent_hash = ? ${active}
        AND NOT EXISTS (SELECT 1 FROM enrollment_codes WHERE code_hash IN (?, ?))
      RETURNING id`)
      .bind(deviceHash, agentHash, id, digest, oldAgent, deviceHash, agentHash).first();
    if (!updated) fail(401, "unauthorized");
  }
  return reply({ ok: true });
}

// 以设备、角色和令牌摘要同时限定读写，避免令牌轮换后旧请求继续修改。
function storage(db, id, digest, device, timeEdit, features) {
  const where = (device ? "id = ? AND device_hash = ?" : "id = ? AND agent_hash = ?") + active;
  const generation = features ? ",(SELECT generation FROM device_admin WHERE device_id=devices.id) AS generation" : "";
  const capability = device ? ",(SELECT time_edit FROM device_delivery WHERE device_id=devices.id) AS time_edit" : "";
  return {
    features, timeEdit,
    async load() {
      const row = await db.prepare("SELECT revision, applied_revision, last_seen, plan" + capability + generation + " FROM devices WHERE " + where)
        .bind(id, digest).first();
      if (!row) fail(401, "unauthorized");
      return row;
    },
    async reportTimeEdit(row) {
      if (row.time_edit === timeEdit) return;
      // 只在能力变化时让旧管理页失效。降级、换钥及禁用时同样校验设备身份。
      const saved = await db.prepare("UPDATE device_delivery SET time_edit=? WHERE device_id=? AND time_edit<>?" +
        " AND EXISTS (SELECT 1 FROM devices WHERE " + where + " AND revision=?) RETURNING device_id")
        .bind(timeEdit,id,timeEdit,id,digest,row.revision).first();
      if (!saved) fail(503,"retry_sync");
    },
    async update(revision, columns, ...args) {
      return db.prepare("UPDATE devices SET " + columns + " WHERE " + where +
        " AND revision = ? RETURNING revision, applied_revision, last_seen" + generation)
        .bind(...args, id, digest, revision).first();
    },
  };
}

function storedPlan(row, today, state = {}) {
  try {
    const raw = JSON.parse(row.plan);
    // 只保留设备编辑待确认的标记，不进入设备协议或 Agent 回执。
    if (Object.hasOwn(raw, "confirmEdit")) {
      check(raw.confirmEdit === true);
      state.confirmEdit = true;
      delete raw.confirmEdit;
    }
    return normalizeCloud(raw, today);
  } catch {
    fail(503, "unavailable");
  }
}

function displayPlan(row, today) {
  const state = {};
  const plan = storedPlan(row, today, state);
  const old = plan.accounts.map(a => a.enabled);
  project(plan,today);
  return {plan, awaitingSync:!!state.confirmEdit || plan.accounts.some((a,i) => a.enabled !== old[i]),
    confirming:!!state.confirmEdit};
}

// 同批排期原子更新。备注、身份、总开关及其他账号均来自云端。
function editAccount(row, today, edits) {
  const state = {};
  const plan = storedPlan(row,today,state);
  if (state.confirmEdit) fail(409,"refresh_required");
  const before = JSON.stringify(plan);
  const targets = new Map(plan.accounts.map(a=>[a.id,a]));
  check(Array.isArray(edits) && edits.length>0);
  for (const body of edits) {
    fields(body,"accountId","mode","time","plans","scheduledDates");
    const target = targets.get(body.accountId);
    targets.delete(body.accountId);
    if (!target) fail(409,"refresh_required");
    const {mode,time,plans,scheduledDates} = body;
    check(["daily","dates","paused"].includes(mode) && validTime(time));
    if (time !== target.time && row.time_edit !== 1) fail(409,"refresh_required");
    check(record(plans) && Object.keys(plans).every(d => validDate(d) && d >= today));
    check(Array.isArray(scheduledDates) && (mode === "dates") === (scheduledDates.length > 0));
    target.enabled = mode === "daily";
    target.time = time;
    target.plans = plans;
    if (mode === "dates") target.scheduledDates = scheduledDates;
    else delete target.scheduledDates;
  }
  const updated = project(normalizeCloud(plan,today), today);
  checkSize(updated);
  const text = JSON.stringify(updated);
  return {text, changed:before !== text};
}

function scopeOf(plan) {
  return Object.fromEntries(plan.accounts.filter(a=>a.scheduledDates).map(a=>[a.id,a.scheduledDates]));
}

async function sync(store, row, body, today, seen) {
  const hasLabels = record(body) && Object.hasOwn(body, "labels");
  const labelWrite = hasLabels && Object.hasOwn(body, "labelsDirty");
  const ranges = store.features && record(body) && Object.hasOwn(body, "scope");
  fields(body, "revision", "dirty", "plan", ...(ranges ? ["scope"] : []), ...(hasLabels ? ["labels"] : []), ...(labelWrite ? ["labelsDirty"] : []));
  if (labelWrite) check(typeof body.labelsDirty === "boolean");
  const { revision, dirty } = body;
  check(Number.isSafeInteger(revision) && revision >= 0 && typeof dirty === "boolean");
  const local = normalize(body.plan, today);
  const labels = hasLabels ? normalizeLabels(body.labels, local) : null;
  const encoded = JSON.stringify(local);
  // Only an explicit, versioned device override can supply scopes. Validate
  // the same date projection as the dashboard, including disabled future days.
  if (ranges) {
    check(dirty && revision > 0 && record(body.scope));
    const accounts = new Map(local.accounts.map(a => [a.id,a]));
    for (const [id,dates] of Object.entries(body.scope)) {
      const a=accounts.get(id);
      check(a && Array.isArray(dates) && dates.length > 0 && dates.every((date,index) =>
        typeof date==="string" && validDate(date) && validTime(a.plans[date]) && (index===0 || dates[index-1]<date)));
      check(a.enabled===dates.includes(today));
    }
  }

  // 读写之间可能有 Agent 提交或设备重试。条件写落空后基于最新值重新判断。
  for (let attempt = 0; attempt < 3; attempt++) {
    if (beijingDay(Date.now()) !== today) fail(503, "retry_sync");
    const current = row.revision;
    // 重置后的空行只能由明确发起首次绑定的设备初始化，重试时也要重新判断。
    if (current === 0 && revision !== 0) return conflict(current);
    const state = {};
    const cloud = current ? storedPlan(row, today, state) : null;
    const previous = cloud ? splitLabels(cloud) : { plan: null, labels: {} };
    const equal = current > 0 && JSON.stringify(previous.plan) === encoded &&
      (!ranges || cloud.accounts.every(a => JSON.stringify(a.scheduledDates)===JSON.stringify(body.scope[a.id])));
    const mismatch = current > 0 && (revision > current ||
      (!equal && revision < current && (dirty || revision === 0)));
    // 撤销编辑可能恰好恢复云端原值，仍需推进版本，阻止更早发出的旧请求覆盖撤销。
    // 改名使旧 If-Match 失效。过期请求只拉取计划，设备会在下次同步带上最新备注。
    const renamed = equal && hasLabels && (body.labelsDirty === true || local.accounts.some(a => labels[a.id] !== previous.labels[a.id]));
    const publish = current === 0 || (revision === current && (dirty || renamed));
    const candidate = publish ? mergeDevice(local, labels ?? previous.labels, cloud) : cloud;
    if (ranges && publish) {
      for (const a of candidate.accounts) {
        if (Object.hasOwn(body.scope,a.id)) a.scheduledDates=body.scope[a.id];
        else delete a.scheduledDates;
      }
    }
    // 迟到的旧轮询不能越过编辑确认，也不能把过期的开启状态发给设备。
    // 普通 Agent 写入不设置此标记，离线跨日后第一轮即按今天计算。
    if (state.confirmEdit && mismatch) return conflict(current);
    if (state.confirmEdit && revision < current && !dirty) fail(503,"retry_sync");
    const confirm = dirty && (publish || equal);
    const projected = project(candidate, today, confirm);
    checkSize(projected);
    const plan = splitLabels(projected).plan;
    const changed = JSON.stringify(previous.plan) !== JSON.stringify(plan);
    const next = publish || changed ? current + 1 : current;
    const awaiting = confirm &&
      projected.accounts.some(a => a.scheduledDates && a.enabled !== a.scheduledDates.includes(today));
    const text = JSON.stringify(awaiting ? {...projected,confirmEdit:true} : projected);
    // 只有设备主动回报同版本、同内容时才确认。返回新计划不表示设备已应用。
    const ack = revision === current && equal ? current : 0;
    const heartbeat = "last_seen = MAX(COALESCE(last_seen, ''), ?), applied_revision = MAX(applied_revision, ?)";
    await store.reportTimeEdit(row);
    const unchanged = next === current && row.plan === text;
    const elapsed = Date.parse(seen)-Date.parse(row.last_seen);
    // Skip writes only for confirmed, identical v2 heartbeats. The authenticated
    // load is the snapshot for both the plan and inbox generation in that case.
    const quiet = store.features && unchanged && !dirty && equal && ack === current &&
      row.applied_revision === current && row.time_edit === store.timeEdit && elapsed >= 0 && elapsed < 60000;
    const saved = quiet ? row : unchanged
      ? await store.update(current, heartbeat, seen, ack)
      : await store.update(current, heartbeat + ", revision = ?, plan = ?", seen, ack, next, text);
    if (saved) return mismatch ? conflict(next) : reply({ revision: next, plan, ...(store.features ?
      {scope:scopeOf(projected),deliveryStamp:saved.generation+"."+next} : {}) });
    row = await store.load();
  }
  return conflict(row.revision);
}

function view(row, plan, awaitingSync = false) {
  return reply({
    revision: row.revision, appliedRevision: row.applied_revision, lastSeen: row.last_seen, plan,
    ...(awaitingSync ? {awaitingSync:true} : {}),
  }, 200, { ETag: '"' + row.revision + '"' });
}

async function agent(request, store, row, accountId, day, today) {
  if (row.revision === 0) fail(404, "not_initialized");
  const state = {};
  const plan = storedPlan(row, today, state);
  if (request.method === "GET") {
    const old = plan.accounts.map(a => a.enabled);
    project(plan,today);
    return view(row,plan,!!state.confirmEdit || plan.accounts.some((a,i) => a.enabled !== old[i]));
  }
  const match = request.headers.get("If-Match");
  if (match === null) fail(428, "if_match_required");
  check(/^"[1-9]\d*"$/.test(match));
  if (state.confirmEdit || match !== '"' + row.revision + '"') return conflict(row.revision);

  const target = accountId ? plan.accounts.find(a => a.id === accountId) : plan;
  if (!target) fail(404, "not_found");
  const before = JSON.stringify(plan);
  project(plan, today);
  if (day) {
    check(validDate(day) && day >= today);
    if (request.method === "DELETE") {
      check((await readBody(request)) === "");
      delete target.plans[day];
    } else {
      const body = await readJson(request);
      if (body?.skip === true) {
        fields(body, "skip");
        target.plans[day] = "skip";
      } else {
        const activate = body?.activate === true;
        fields(body, "time", ...(activate ? ["activate"] : []));
        check(validTime(body.time));
        target.plans[day] = body.time;
        if (activate && (!target.enabled || target.scheduledDates)) {
          target.scheduledDates ??= [];
          if (!target.scheduledDates.includes(day)) target.scheduledDates.push(day);
        }
      }
    }
  } else {
    const body = await readJson(request);
    fields(body, "enabled");
    check(typeof body.enabled === "boolean");
    target.enabled = body.enabled;
    if (accountId) delete target.scheduledDates;
  }
  const updated = normalizeCloud(project(plan, today), today);
  checkSize(updated);
  const text = JSON.stringify(updated);
  // 幂等请求仍须检查版本和令牌。用同一条语句取回写入时的回执，避免返回过时的状态。
  if (beijingDay(Date.now()) !== today) fail(503, "retry_plan");
  const saved = text === before
    ? await store.update(row.revision, "revision = revision")
    : await store.update(row.revision, "revision = revision + 1, plan = ?", text);
  if (saved) return view(saved, updated);
  const latest = await store.load();
  if (!latest.revision) fail(404, "not_initialized");
  return conflict(latest.revision);
}

function beijingDay(now) {
  return new Date(now + 8 * 3600000).toISOString().slice(0, 10);
}

async function handle(request, env) {
  const db = env.DB;
  const url = new URL(request.url);
  if (url.protocol !== "https:" || url.search) fail();
  if (url.pathname === "/admin" || url.pathname.startsWith("/admin/"))
    return admin(request, url, env, {reply, fail, check, fields, readJson, bearerHash, hexKey, tokenHash, displayPlan, editAccount, beijingDay});
  if (url.pathname === "/health" && request.method === "GET") {
    await db.prepare("SELECT 1 FROM devices LIMIT 1").first();
    return reply({ ok: true });
  }
  const inbox = /^\/v1\/devices\/([a-z0-9-]{1,48})\/delivery$/.exec(url.pathname);
  if (inbox) return delivery(request,db,inbox[1],{reply,fail,check,fields,readJson,bearerHash,tokenHash});
  const route = ROUTE.exec(url.pathname);
  if (!route) fail(404, "not_found");
  const [, id, action, accountId, , day] = route;
  if (action === "register" || action === "verify" || action === "rotate")
    return credentials(request, db, id, action);
  const device = ["sync","snapshot","reports"].includes(action);
  const digest = await bearerHash(request);
  const store = storage(db, id, digest, device, Number(request.headers.get("X-Fzu-Plan-Time") === "1"),
    action === "sync" && request.headers.get("X-Fzu-Features") === "2");
  const method = device ? "POST" : action === "plan" ? "GET" : "PUT";
  if (request.method !== method && !(day && request.method === "DELETE"))
    fail(405, "method_not_allowed");
  const body = device ? await readJson(request) : null;
  const row = await store.load();
  const now = Date.now();
  const today = beijingDay(now);
  if (action === "snapshot" || action === "reports") {
    if (!row.revision) fail(404,"not_initialized");
    if (action === "reports") return report(db,id,digest,row,body,today,{fields,check,fail,reply});
    fields(body);
    const {plan} = displayPlan(row,today);
    return reply({revision:row.revision,plan:splitLabels(plan).plan,scope:scopeOf(plan)});
  }
  if (device) return sync(store, row, body, today, new Date(now).toISOString());
  return agent(request, store, row, accountId, day, today);
}

export default {
  scheduled,
  async fetch(request, env) {
    try {
      return await handle(request, env);
    } catch (error) {
      if (error instanceof Response) return error;
      return reply({ error: "unavailable" }, 503);
    }
  },
};
