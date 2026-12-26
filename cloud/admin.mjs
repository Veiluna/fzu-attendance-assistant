import { html, css, js } from "./admin-ui.mjs";
import { deliveryView, queueAccount } from "./delivery.mjs";

const resources = new Map([
  ["/admin", ["text/html", html]], ["/admin/", ["text/html", html]],
  ["/admin/app.js", ["text/javascript", js]], ["/admin/style.css", ["text/css", css]]
]);
const headers = {
  "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff",
  "Referrer-Policy": "no-referrer", "X-Frame-Options": "DENY",
  "Cross-Origin-Resource-Policy": "same-origin", "Cross-Origin-Opener-Policy": "same-origin",
  "Content-Security-Policy": "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; object-src 'none'"
};
const route = /^\/admin\/api\/devices\/([a-z0-9-]{1,48})(?:\/(note|disable|enable|reset|delete|plan|accounts|cancel-account))?$/;
const revoke = /^\/admin\/api\/codes\/([a-z0-9-]{1,48})\/revoke$/;
const columns = "d.id, d.revision, d.applied_revision, d.last_seen, a.note, a.disabled, a.generation";
const joined = " FROM devices d JOIN device_admin a ON d.id=a.device_id";
function describe(row) {
  return {
    id: row.id, note: row.note, disabled: !!row.disabled, revision: row.revision,
    appliedRevision: row.applied_revision, lastSeen: row.last_seen,
    stamp: row.generation + "." + row.revision
  };
}
function freshCode() {
  return Array.from(crypto.getRandomValues(new Uint8Array(32)), v => v.toString(16).padStart(2, "0")).join("");
}

const cookieName = "__Host-admin_session";
const lifetime = 30 * 24 * 60 * 60;
const validSession = "SELECT 1 FROM admin_sessions WHERE session_hash=? AND admin_binding=? AND expires_at>unixepoch()";
function sessionCookie(token = "") {
  return {"Set-Cookie": cookieName + "=" + token + "; Path=/; Max-Age=" + (token ? lifetime : 0) +
    "; HttpOnly; Secure; SameSite=Strict"};
}
function readSession(request) {
  const prefix = cookieName + "=";
  const values = (request.headers.get("Cookie") ?? "").split(";")
    .map(value => value.trim()).filter(value => value.startsWith(prefix));
  return values.length === 1 ? values[0].slice(prefix.length) : null;
}

export async function admin(request, url, env, tools) {
  const {reply, fail, check, fields, readJson, bearerHash, hexKey, tokenHash, displayPlan, editAccount, beijingDay} = tools;
  const path = url.pathname, get = request.method === "GET", db = env.DB;
  if (resources.has(path)) {
    if (!get) fail(405, "method_not_allowed");
    const [type, data] = resources.get(path);
    return new Response(data, {headers:{...headers, "Content-Type":type + "; charset=utf-8"}});
  }
  const origin = request.headers.get("Origin");
  const site = request.headers.get("Sec-Fetch-Site");
  const bearer = request.headers.has("Authorization");
  const session = path === "/admin/api/session", logout = path === "/admin/api/logout";
  const cookie = !bearer || session || logout ? readSession(request) : null;
  if ((origin !== null && origin !== url.origin) || site === "cross-site")
    fail(403, "forbidden");
  if (session || logout || cookie !== null) {
    if (request.headers.get("X-Admin-Session") !== "1" || (!get && origin !== url.origin) ||
        (site !== null && site !== "same-origin")) fail(403,"forbidden");
  }
  if (bearer && (!hexKey(env.ADMIN_SHA256) || await bearerHash(request) !== env.ADMIN_SHA256))
    fail(401, "unauthorized");
  const sessionHash = hexKey(cookie) ? await tokenHash(cookie) : null;
  if (logout) {
    if (request.method !== "POST") fail(405,"method_not_allowed");
    fields(await readJson(request));
    if (sessionHash) await db.prepare("DELETE FROM admin_sessions WHERE session_hash=?").bind(sessionHash).run();
    return reply({ok:true},200,sessionCookie());
  }
  const binding = (session || !bearer) && hexKey(env.ADMIN_SHA256)
    ? await tokenHash("admin-session:" + env.ADMIN_SHA256) : null;
  if (session && !get) {
    if (request.method !== "POST") fail(405,"method_not_allowed");
    if (!bearer) fail(401,"unauthorized");
    fields(await readJson(request));
    const token = freshCode();
    // 同一浏览器重新登录时原子替换旧会话，保留其他浏览器的有效会话。
    await db.batch([
      db.prepare("DELETE FROM admin_sessions WHERE expires_at<=unixepoch() OR admin_binding<>? OR session_hash=?")
        .bind(binding,sessionHash),
      db.prepare("INSERT INTO admin_sessions(session_hash,admin_binding,expires_at) VALUES(?,?,unixepoch()+?)")
        .bind(await tokenHash(token),binding,lifetime)
    ]);
    return reply({ok:true},200,sessionCookie(token));
  }
  if (session || !bearer) {
    const valid = sessionHash && binding && await db.prepare(validSession).bind(sessionHash,binding).first();
    if (session) return reply({authenticated:!!valid});
    if (!valid) fail(401,"unauthorized");
  }

  const stale = () => fail(409, "refresh_required");
  // 读取请求体期间可能退出登录。在每条条件写入中再次检查会话。
  function mutate(sql, returning, ...args) {
    if (!bearer) {
      sql += " AND EXISTS (" + validSession + ")";
      args.push(sessionHash,binding);
    }
    return db.prepare(sql + " RETURNING " + returning).bind(...args).first();
  }
  if (get && path === "/admin/api/devices") {
    // A single snapshot avoids missing a device that registers while the list is loading.
    const {results} = await db.prepare(`SELECT ${columns},NULL AS code_hash,NULL AS expires_at ${joined}
      UNION ALL SELECT device_id,NULL,NULL,NULL,NULL,NULL,NULL,code_hash,expires_at
      FROM enrollment_codes WHERE expires_at>unixepoch() ORDER BY expires_at,id`).all();
    const devices = results.filter(row => row.code_hash === null).map(describe);
    const codes = await Promise.all(results.filter(row => row.code_hash !== null).map(async row => ({
      id:row.id, expiresAt:new Date(row.expires_at*1000).toISOString(), stamp:await tokenHash(row.code_hash)
    })));
    return reply({devices,codes});
  }
  const match = route.exec(path);
  if (get && match && !match[2]) {
    const row = await db.prepare("SELECT " + columns + ",d.plan,m.*" + joined +
      " JOIN device_delivery m ON d.id=m.device_id WHERE d.id=?").bind(match[1]).first();
    if (!row) fail(404,"not_found");
    const today = beijingDay(Date.now());
    return reply(deliveryView(row,{device:describe(row), today, ...(row.time_edit === 1 ? {canEditTime:true} : {}),
      ...(row.revision ? displayPlan(row,today) : {plan:null})}));
  }
  if (request.method !== "POST") fail(405,"method_not_allowed");
  const body = await readJson(request);
  if (path === "/admin/api/codes") {
    fields(body,"id");
    check(typeof body.id === "string" && /^[a-z0-9-]{1,48}$/.test(body.id));
    const code = freshCode();
    const issued = await mutate(`INSERT INTO enrollment_codes(code_hash,device_id,expires_at)
      SELECT ?,?,unixepoch()+900 WHERE NOT EXISTS(SELECT 1 FROM devices WHERE id=?)
      AND NOT EXISTS(SELECT 1 FROM enrollment_codes WHERE device_id=? AND expires_at>unixepoch())`,
      "expires_at",await tokenHash(code),body.id,body.id,body.id);
    if (!issued) stale();
    return reply({code,expiresAt:new Date(issued.expires_at*1000).toISOString()});
  }
  const cancellation = revoke.exec(path);
  if (cancellation) {
    fields(body,"stamp");
    check(hexKey(body.stamp));
    const active = await db.prepare("SELECT code_hash FROM enrollment_codes WHERE device_id=? AND expires_at>unixepoch()")
      .bind(cancellation[1]).all();
    for (const item of active.results) {
      if (await tokenHash(item.code_hash) !== body.stamp) continue;
      const removed = await mutate(`UPDATE enrollment_codes SET expires_at=0
        WHERE device_id=? AND code_hash=? AND expires_at>unixepoch()`,
        "device_id",cancellation[1],item.code_hash);
      if (removed) return reply({ok:true});
    }
    stale();
  }
  if (!match || !match[2]) fail(404,"not_found");
  const [,id,action] = match;
  const args = {note:["note"], disable:[], enable:[], delete:["confirm"], reset:["confirm","deviceHash","agentHash"],
    accounts:["id","kid","envelope"], "cancel-account":["id"],
    plan:["today","accountId","mode","time","plans","scheduledDates"]};
  fields(body,"stamp",...args[action]);
  check(typeof body.stamp === "string" && /^[0-9a-f]{32}\.[0-9]{1,16}$/.test(body.stamp));
  const [generation, rev] = body.stamp.split(".");
  const revision = Number(rev);
  check(Number.isSafeInteger(revision));
  // The generation changes on admin edits, credential rotation and device recreation.
  // Check both generation and plan revision inside the mutation, never just on page load.
  let result;
  if (action === "accounts" || action === "cancel-account") {
    result = await queueAccount(db,mutate,action,id,revision,generation,body,tools);
  } else if (action === "plan") {
    const where = " WHERE id=? AND revision=? AND EXISTS(SELECT 1 FROM device_admin WHERE device_id=devices.id AND generation=? AND disabled=0)";
    const row = await db.prepare("SELECT plan,(SELECT time_edit FROM device_delivery WHERE device_id=devices.id) AS time_edit FROM devices" +
      where).bind(id,revision,generation).first();
    if (!row || !revision || body.today !== beijingDay(Date.now())) stale();
    const {text,changed} = editAccount(row,body.today,body);
    // 写入时再次核验会话、日期和版本，同一批日期只推进一次版本。
    result = await mutate("UPDATE devices SET plan=?, revision=revision+?" + where +
      " AND date('now','+8 hours')=?","revision",text,Number(changed),id,revision,generation,body.today);
  } else if (action === "delete" || action === "reset") {
    check(body.confirm === id);
    const where = " WHERE id=? AND revision=? AND EXISTS(SELECT 1 FROM device_admin WHERE device_id=devices.id AND generation=?)";
    if (action === "delete") {
      result = await mutate("DELETE FROM devices" + where,"id",id,revision,generation);
    } else {
      const {deviceHash,agentHash} = body;
      check(hexKey(deviceHash) && hexKey(agentHash) && deviceHash !== agentHash);
      check(deviceHash !== env.ADMIN_SHA256 && agentHash !== env.ADMIN_SHA256);
      const old = await db.prepare("SELECT device_hash,agent_hash FROM devices" + where)
        .bind(id,revision,generation).first();
      if (!old) stale();
      check(![old.device_hash,old.agent_hash].some(h=>h===deviceHash || h===agentHash));
      result = await mutate("UPDATE devices SET device_hash=?,agent_hash=?" + where +
        " AND NOT EXISTS(SELECT 1 FROM enrollment_codes WHERE code_hash IN (?,?))",
        "id",deviceHash,agentHash,id,revision,generation,deviceHash,agentHash);
    }
  } else {
    const note = action === "note";
    if (note) check(typeof body.note === "string" && body.note.length<=60 && !/[\x00-\x1f\x7f]/.test(body.note));
    const column = note ? "note" : "disabled";
    const value = note ? body.note.trim() : Number(action === "disable");
    result = await mutate("UPDATE device_admin SET " + column + `=?,generation=lower(hex(randomblob(16)))
      WHERE device_id=? AND generation=? AND EXISTS(SELECT 1 FROM devices WHERE id=device_admin.device_id AND revision=?)`,
      "device_id",value,id,generation,revision);
  }
  if (!result) stale();
  return reply({ok:true});
}
