import { admin } from "./admin.mjs";

const MAX_BODY = 128 * 1024;
const MAX_PLAN = 96 * 1024;
const MAX_LABELS = 30 * 1024;
const ROUTE = /^\/v1\/devices\/([a-z0-9-]{1,48})\/(register|verify|rotate|sync|plan|automation|accounts\/([a-fA-F0-9]{32})\/(automation|plans\/(\d{4}-\d{2}-\d{2})))$/;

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

// 只有云端存储和读取视图允许内嵌 label。设备计划独立校验、比较和计量。
function splitLabels(value) {
  const labels = Object.create(null);
  const accounts = value.accounts.map(({ label, ...account }) => {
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
  return withLabels(schedule, normalizeLabels(labels, schedule));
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
function storage(db, id, digest, device) {
  const where = (device ? "id = ? AND device_hash = ?" : "id = ? AND agent_hash = ?") + active;
  return {
    async load() {
      const row = await db.prepare("SELECT revision, applied_revision, last_seen, plan FROM devices WHERE " + where)
        .bind(id, digest).first();
      if (!row) fail(401, "unauthorized");
      return row;
    },
    async update(revision, columns, ...args) {
      return db.prepare("UPDATE devices SET " + columns + " WHERE " + where +
        " AND revision = ? RETURNING revision, applied_revision, last_seen")
        .bind(...args, id, digest, revision).first();
    },
  };
}

function storedPlan(row, today) {
  try {
    return normalizeCloud(JSON.parse(row.plan), today);
  } catch {
    fail(503, "unavailable");
  }
}

async function sync(store, row, body, today, seen) {
  const hasLabels = record(body) && Object.hasOwn(body, "labels");
  const labelWrite = hasLabels && Object.hasOwn(body, "labelsDirty");
  fields(body, "revision", "dirty", "plan", ...(hasLabels ? ["labels"] : []), ...(labelWrite ? ["labelsDirty"] : []));
  if (labelWrite) check(typeof body.labelsDirty === "boolean");
  const { revision, dirty } = body;
  check(Number.isSafeInteger(revision) && revision >= 0 && typeof dirty === "boolean");
  const local = normalize(body.plan, today);
  const labels = hasLabels ? normalizeLabels(body.labels, local) : null;
  const encoded = JSON.stringify(local);

  // 读写之间可能有 Agent 提交或设备重试。条件写落空后基于最新值重新判断。
  for (let attempt = 0; attempt < 3; attempt++) {
    const current = row.revision;
    // 重置后的空行只能由明确发起首次绑定的设备初始化，重试时也要重新判断。
    if (current === 0 && revision !== 0) return conflict(current);
    const cloud = current ? storedPlan(row, today) : null;
    const previous = cloud ? splitLabels(cloud) : { plan: null, labels: {} };
    const equal = current > 0 && JSON.stringify(previous.plan) === encoded;
    const mismatch = current > 0 && (revision > current ||
      (!equal && revision < current && (dirty || revision === 0)));
    // 撤销编辑可能恰好恢复云端原值，仍需推进版本，阻止更早发出的旧请求覆盖撤销。
    // 改名使旧 If-Match 失效。过期请求只拉取计划，设备会在下次同步带上最新备注。
    const renamed = equal && hasLabels && (body.labelsDirty === true || local.accounts.some(a => labels[a.id] !== previous.labels[a.id]));
    const publish = current === 0 || (revision === current && (dirty || renamed));
    const next = publish ? current + 1 : current;
    const plan = publish ? local : previous.plan;
    const text = JSON.stringify(publish ? withLabels(local, labels ?? previous.labels) : cloud);
    // 只有设备主动回报同版本、同内容时才确认。返回新计划不表示设备已应用。
    const ack = revision === current && equal ? current : 0;
    const heartbeat = "last_seen = MAX(COALESCE(last_seen, ''), ?), applied_revision = MAX(applied_revision, ?)";
    const saved = !publish && row.plan === text
      ? await store.update(current, heartbeat, seen, ack)
      : await store.update(current, heartbeat + ", revision = ?, plan = ?", seen, ack, next, text);
    if (saved) return mismatch ? conflict(current) : reply({ revision: next, plan });
    row = await store.load();
  }
  return conflict(row.revision);
}

function view(row, plan) {
  return reply({
    revision: row.revision, appliedRevision: row.applied_revision, lastSeen: row.last_seen, plan,
  }, 200, { ETag: '"' + row.revision + '"' });
}

async function agent(request, store, row, accountId, day, today) {
  if (row.revision === 0) fail(404, "not_initialized");
  const plan = storedPlan(row, today);
  if (request.method === "GET") return view(row, plan);
  const match = request.headers.get("If-Match");
  if (match === null) fail(428, "if_match_required");
  check(/^"[1-9]\d*"$/.test(match));
  if (match !== '"' + row.revision + '"') return conflict(row.revision);

  const target = accountId ? plan.accounts.find(a => a.id === accountId) : plan;
  if (!target) fail(404, "not_found");
  const before = JSON.stringify(plan);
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
        fields(body, "time");
        check(validTime(body.time));
        target.plans[day] = body.time;
      }
    }
  } else {
    const body = await readJson(request);
    fields(body, "enabled");
    check(typeof body.enabled === "boolean");
    target.enabled = body.enabled;
  }
  const updated = normalizeCloud(plan, today);
  const text = JSON.stringify(updated);
  // 幂等请求仍须检查版本和令牌。用同一条语句取回写入时的回执，避免返回过时的状态。
  const saved = text === before
    ? await store.update(row.revision, "revision = revision")
    : await store.update(row.revision, "revision = revision + 1, plan = ?", text);
  if (saved) return view(saved, updated);
  const latest = await store.load();
  if (!latest.revision) fail(404, "not_initialized");
  return conflict(latest.revision);
}

async function handle(request, env) {
  const db = env.DB;
  const url = new URL(request.url);
  if (url.protocol !== "https:" || url.search) fail();
  if (url.pathname === "/admin" || url.pathname.startsWith("/admin/"))
    return admin(request, url, env, {reply, fail, check, fields, readJson, bearerHash, hexKey, tokenHash, storedPlan});
  if (url.pathname === "/health" && request.method === "GET") {
    await db.prepare("SELECT 1 FROM devices LIMIT 1").first();
    return reply({ ok: true });
  }
  const route = ROUTE.exec(url.pathname);
  if (!route) fail(404, "not_found");
  const [, id, action, accountId, , day] = route;
  if (action === "register" || action === "verify" || action === "rotate")
    return credentials(request, db, id, action);
  const device = action === "sync";
  const store = storage(db, id, await bearerHash(request), device);
  const row = await store.load();
  const method = device ? "POST" : action === "plan" ? "GET" : "PUT";
  if (request.method !== method && !(day && request.method === "DELETE"))
    fail(405, "method_not_allowed");
  const now = Date.now();
  const today = new Date(now + 8 * 3600000).toISOString().slice(0, 10);
  if (device) return sync(store, row, await readJson(request), today, new Date(now).toISOString());
  return agent(request, store, row, accountId, day, today);
}

export default {
  async fetch(request, env) {
    try {
      return await handle(request, env);
    } catch (error) {
      if (error instanceof Response) return error;
      return reply({ error: "unavailable" }, 503);
    }
  },
};
