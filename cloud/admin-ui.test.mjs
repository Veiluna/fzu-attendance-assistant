import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import { createHash, webcrypto } from "node:crypto";
import { html, css, js } from "./admin-ui.mjs";

test("页面只引入同源静态资源，不写入持久存储或解析动态 HTML", () => {
  assert.deepEqual(Array.from(html.matchAll(/(?:src|href)="([^"]*)"/g), m => m[1]), ["/admin/style.css", "/admin/app.js"]);
  assert.doesNotMatch(html, /<style|\s(?:style|on\w+)=|<script(?![^>]+src=)/i);
  assert.doesNotMatch(js, /innerHTML|insertAdjacentHTML|localStorage|sessionStorage|indexedDB|document\.cookie|console\./);
  assert.doesNotMatch(css, /url\(|@import/);
  assert.match(css, /@media/);
});

const key = "ab".repeat(32);
const id = "demo-01";
const device = { id, note: "<img onerror=alert(1)>", revision: 5, appliedRevision: 2, disabled: false, lastSeen: null, stamp: "opaque" };
const list = {devices:[device], codes:[]};

// 在隔离上下文执行浏览器收到的原脚本，只提供页面使用的 DOM 操作。
function mount(reply = () => list, revoke = () => ({ok:true})) {
  class Element {
    value = "";
    textContent = "";
    children = [];
    addEventListener(event, handler) { this["on" + event] = handler; }
    append(...items) { this.children.push(...items); }
    replaceChildren(...items) { this.children = items; this.textContent = ""; }
    showModal() { this.open = true; }
    close() { this.open = false; }
    focus() {}
    setAttribute(name, value) { this[name] = value; }
  }
  const ids = new Map(Array.from(html.matchAll(/\bid="([^"]+)"/g), m => [m[1], new Element()]));
  const el = name => { assert.ok(ids.has(name), name); return ids.get(name); };
  const logouts = [], calls = [], timers = new Map(), events = new Element();
  let now = Date.now();
  const context = {
    document: Object.assign(new Element(), { getElementById: el, createElement: () => new Element() }),
    window: events, location: {origin: "https://demo.invalid"}, crypto: webcrypto,
    TextEncoder, AbortController, Date: class extends Date { static now() {return now;} },
    clearTimeout: handle => timers.delete(handle), setTimeout(fn, ms) {timers.set(fn, ms); return fn;},
    async fetch(path, options) {
      if (path.endsWith("/logout")) {
        logouts.push(options);
        const result = await revoke();
        return {ok:true,json:async()=>result};
      } else calls.push({path, options});
      const result = await reply(path, options);
      return { ok:true, status:200, json: async () => result };
    }
  };
  vm.runInNewContext(js, context);
  return {el, calls, logouts, events, async login(input = key) {el("token").value = input; await el("loginButton").onclick();},
    expire() { now += 900001; for (const [fn, ms] of [...timers]) if (ms === 900000) fn(); }};
}

test("拒绝非法管理密钥，清空输入，只通过请求头验证，闲置后退出", async () => {
  const page = mount();
  for (const bad of [key.toUpperCase(), key + "0", key.slice(1), key + " " + key]) await page.login(bad);
  assert.equal(page.calls.length, 0);
  await page.login("  " + key + "\n");
  assert.equal(page.el("token").value, "");
  assert.equal(page.calls.length, 1);
  const {path, options} = page.calls[0];
  assert.equal(path, "/admin/api/devices");
  assert.equal(options.headers.Authorization, "Bearer " + key);
  assert.equal(options.redirect, "error");
  assert.equal(page.el("panel").hidden, false);
  page.expire();
  assert.equal(page.el("panel").hidden, true);
  assert.equal(page.el("devices").children.length, 0);
});

test("登出后丢弃延迟返回的列表", async () => {
  let done;
  const page = mount(() => new Promise(resolve => {done = resolve;}));
  const request = page.login();
  page.events.onpagehide();
  done(list);
  await request;
  assert.equal(page.el("panel").hidden, true);
  assert.equal(page.el("devices").children.length, 0);
});

test("重置必须确认设备和保存两枚密钥，仅传摘要，断线后可复制原值", async () => {
  const {el, calls, login} = mount(path => {
    if (path.endsWith("/reset")) throw new Error("offline");
    return path.endsWith(id) ? { device, plan: null } : list;
  });
  await login();
  const find = node => node.textContent === "查看详情" ? node : node.children?.map(find).find(Boolean);
  await find(el("devices")).onclick();
  el("reset").onclick();
  const keys = ["deviceKey","agentKey"].map(name => el(name).value);
  for (const value of keys) assert.match(value, /^[a-f0-9]{64}$/);
  assert.notEqual(...keys);
  el("confirmId").value = id;
  await el("submitAction").onclick();
  assert.equal(calls.length, 2);
  el("saved").checked = true;
  el("confirmId").value = "other";
  await el("submitAction").onclick();
  assert.equal(calls.length, 2);
  el("confirmId").value = id;
  await el("submitAction").onclick();
  assert.equal(calls.length, 3);
  assert.equal(calls[2].path, "/admin/api/devices/" + id + "/reset");
  const [deviceHash, agentHash] = keys.map(value => createHash("sha256").update(value).digest("hex"));
  assert.deepEqual(JSON.parse(calls[2].options.body), {confirm:id, stamp:device.stamp, deviceHash, agentHash});
  assert.equal(el("action").open, true);
  assert.deepEqual([el("deviceKey").value, el("agentKey").value], keys);
  assert.match(el("actionMessage").textContent,/验证绑定/);
  el("logout").onclick();
  assert.equal(el("deviceKey").value + el("agentKey").value, "");
});

test("文件导入只接受 .key 和小写密钥，退出后不回填迟到的读取结果", async () => {
  const {el, calls, events} = mount();
  const pick = (name, text) => {
    el("file").files = [{name, text, size:65}];
    return el("file").onchange();
  };
  await pick("wrong.txt", async () => key);
  assert.equal(el("token").value, "");
  await pick("bad.key", async () => key.toUpperCase());
  assert.equal(el("token").value, "");
  await pick("valid.key", async () => " " + key + "\r\n");
  assert.equal(el("token").value, key);
  let done;
  const read = pick("delayed.key", () => new Promise(resolve => {done = resolve;}));
  events.onpagehide();
  done(key);
  await read;
  assert.equal(el("token").value, "");
  assert.equal(calls.length, 0);
});

test("授权码仅签发一次，关闭即清除，撤销须核对 ID 并带上最新版本", async () => {
  const code = "21".repeat(32), expiresAt = "2027-01-01T00:00:00Z";
  const record = {id,expiresAt,stamp:"opaque-code"};
  let issued = false;
  const {calls, el, login} = mount(path => {
    if (path.endsWith("/codes")) {issued=true; return {code,expiresAt};}
    if (path.endsWith("/revoke")) return {ok:true};
    return {devices:[],codes:issued ? [record] : []};
  });
  await login();
  el("issue").onclick();
  el("confirmId").value = "BAD_ID";
  await el("submitAction").onclick();
  assert.equal(calls.length, 1);
  el("confirmId").value = id;
  await Promise.all([el("submitAction").onclick(),el("submitAction").onclick()]);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(calls.filter(c => c.path.endsWith("/codes")).length, 1);
  assert.equal(el("code").value, code);
  el("cancel").onclick();
  assert.equal(el("code").value, "");
  el("codes").children[0].children.at(-1).onclick();
  await el("submitAction").onclick();
  assert.equal(calls.length, 3);
  el("confirmId").value = id;
  await el("submitAction").onclick();
  assert.equal(calls[3].path, "/admin/api/codes/" + id + "/revoke");
  assert.deepEqual(JSON.parse(calls[3].options.body), {stamp:record.stamp});
});

test("设备列表字段不完整时拒绝展示，避免把未知权限当成启用", async () => {
  const {login,el} = mount(() => ({...list, devices:[{...device,disabled:null}]}));
  await login();
  assert.ok(el("loginError").textContent);
  assert.notEqual(el("panel").hidden, false);
});

test("重置时管理员认证失效，先保留密钥，关闭即退出", async () => {
  const {el,login} = mount(path => {
    if (path.endsWith("/reset")) throw 401;
    return path.endsWith(id) ? {device,plan:null} : list;
  });
  await login();
  await el("devices").children[0].children.at(-1).onclick();
  el("reset").onclick();
  el("confirmId").value=id;
  el("saved").checked=true;
  await el("submitAction").onclick();
  assert.equal(el("deviceKey").value.length,64);
  el("cancel").onclick();
  assert.equal(el("panel").hidden,true);
  assert.equal(el("devices").children.length,0);
  assert.equal(el("deviceKey").value,"");
});

test("选择记住时只在登录传管理员密钥，之后用同源 Cookie，退出撤销", async () => {
  const {el,calls,login,logouts} = mount((path,options) => path.endsWith("/devices") ? list : {ok:true});
  el("remember").checked = true;
  await login();
  assert.equal(calls[0].path,"/admin/api/session");
  assert.equal(calls[0].options.headers.Authorization,"Bearer "+key);
  assert.equal(calls[1].options.headers.Authorization,undefined);
  assert.equal(calls[1].options.credentials,"same-origin");
  assert.equal(calls[1].options.headers["X-Admin-Session"],"1");
  assert.equal(el("panel").hidden,false);
  await el("logout").onclick();
  assert.equal(logouts.length,1);
  assert.equal(el("panel").hidden,true);
  assert.equal(el("devices").children.length,0);
});

test("重新打开时恢复会话，不回填密钥，关闭标签不会撤销会话", async () => {
  const {el,calls,events} = mount(path => path.endsWith("/session") ? {authenticated:true} : list);
  await events.onpageshow();
  assert.equal(el("panel").hidden,false);
  assert.equal(el("token").value,"");
  assert.ok(calls.every(c=>c.options.headers.Authorization === undefined));
  events.onpagehide();
  assert.equal(el("devices").children.length,0);
  assert.equal(calls.length,2);
});

test("未登录只探测会话，退出失败告知仍需撤销", async () => {
  const {el,calls,events,login} = mount(path => {
    if (path.endsWith("/devices")) return list;
    return calls.length===1 ? {authenticated:false} : {ok:true};
  },()=>{throw new Error("offline");});
  await events.onpageshow();
  assert.equal(calls.length,1);
  el("remember").checked = true;
  await login();
  await el("logout").onclick();
  assert.equal(el("panel").hidden,true);
  assert.match(el("loginError").textContent,/未确认/);
});

test("自动探测失败后临时登录和显式退出都清理旧 Cookie",async()=>{
  const {el,events,login,logouts}=mount(path=>{
    if(path.endsWith("/session")) throw new Error("offline");
    return list;
  });
  await events.onpageshow();
  await login();
  assert.equal(logouts.length,1);
  assert.equal(el("panel").hidden,false);
  await el("logout").onclick();
  assert.equal(logouts.length,2);
  assert.ok(logouts.every(o=>o.credentials==="same-origin"&&o.method==="POST"));
});
test("签发结果未知时提示撤销可能已持久化的会话",async()=>{
  const {el,login,logouts}=mount(()=>{throw new Error("lost");});
  el("remember").checked=true;
  await login();
  assert.equal(el("retryLogout").hidden,false);
  await el("retryLogout").onclick();
  assert.equal(logouts.length,1);
});
const account = {id:"a".repeat(32),enabled:true,time:"21:05",plans:{"2027-01-01":"skip"}};
const allText = item => item.textContent + item.children.map(allText).join("");
async function openPlan(accounts) {
  const plan = accounts && {enabled:true,accounts};
  const page = mount(path => path.endsWith(id) ? {device,plan} : list);
  await page.login();
  await page.el("devices").children[0].children.at(-1).onclick();
  return page;
}

test("备注按纯文本展示，旧计划沿用原序号，匿名 ID 仅在展开时写入页面", async () => {
  const label = "<img src=x onerror=alert(1)>";
  const {el} = await openPlan([account, {...account,id:"b".repeat(32),label}]);
  const [first,second] = el("accounts").children;
  assert.equal(first.children[0].children[0].textContent,"账号 1");
  assert.equal(second.children[0].children[0].textContent,label);
  assert.match(allText(second),/21:05.*2027-01-01.*跳过/);
  assert.match(html,/云端同步.*同步账号备注/);
  assert.doesNotMatch(allText(el("accounts")),/aaaaaa|bbbbbb|尾号/);
  const details = first.children.at(-1);
  details.open = true;
  details.ontoggle();
  assert.equal(details.children[1].textContent,account.id);
  details.open = false;
  details.ontoggle();
  assert.doesNotMatch(allText(first),/aaaaaa/);
});

test("同名备注及与默认账号名重名时独立标识，按备注或 ID 局部搜索不重排序号", async () => {
  const {el,calls} = await openPlan([account, {...account,id:"b".repeat(32),label:"账号 1"},
    {...account,id:"c".repeat(32),label:"Team甲"}, {...account,id:"d".repeat(32),label:"Team甲"}]);
  const headers = () => el("accounts").children.map(row => row.children[0].children.map(item => item.textContent));
  const search = query => { el("accountSearch").value = query; el("accountSearch").oninput(); };
  const expected = [["账号 1","无备注"],["账号 1","序号 2"],["Team甲","序号 3"],["Team甲","序号 4"]];
  assert.deepEqual(headers(),expected);
  el("search").value = id;
  el("search").oninput();
  search(" TEAM ");
  assert.deepEqual(headers(),expected.slice(2));
  search("DDDDDD");
  assert.deepEqual(headers(),expected.slice(3));
  assert.doesNotMatch(allText(el("accounts")),/dddddd/);
  search("不存在的备注");
  assert.equal(el("accounts").children.length,0);
  assert.match(el("accountCount").textContent,/没有匹配/);
  el("clearAccountSearch").onclick();
  assert.equal(el("accountSearch").value,"");
  assert.deepEqual(headers(),expected);
  assert.equal(el("search").value,id);
  assert.equal(calls.length,2);
  search("Team");
  el("closeDetail").onclick();
  assert.equal(el("accountSearch").value + el("accountCount").textContent,"");
  assert.equal(el("accounts").children.length,0);
  search("");
  assert.equal(el("accounts").children.length,0);
});

test("无计划或空计划不提供账号筛选，非法备注不会作为账号名显示", async () => {
  for (const accounts of [null,[]]) {
    const {el} = await openPlan(accounts);
    assert.equal(el("detail").open,true);
    assert.equal(el("accountTools").hidden,true);
    assert.equal(el("accounts").children.length,0);
  }
  for (const label of [null,{}, "", "  ", "a\nb", "a\u0080", "a\u202e", "a\ud800", "😀".repeat(40)+"x"]) {
    const {el} = await openPlan([{...account,label}]);
    assert.notEqual(el("detail").open,true);
    assert.match(el("message").textContent,/未能读取/);
  }
  const {el} = await openPlan([{...account,label:"😀".repeat(40)}]);
  assert.equal(el("detail").open,true);
});

test("删除结果不确定时保留提示，阻止原地重复提交", async () => {
  const {el,calls,login} = mount(path => {
    if (path.endsWith("/delete")) throw new Error("lost");
    return path.endsWith(id) ? {device,plan:null} : list;
  });
  await login();
  await el("devices").children[0].children.at(-1).onclick();
  el("delete").onclick();
  el("confirmId").value = id;
  await el("submitAction").onclick();
  await el("submitAction").onclick();
  assert.match(el("actionMessage").textContent,/未能确认/);
  assert.equal(calls.length,3);
  assert.deepEqual(JSON.parse(calls[2].options.body),{stamp:device.stamp,confirm:id});
});
