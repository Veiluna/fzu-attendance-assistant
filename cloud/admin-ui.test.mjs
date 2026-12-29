import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import { createHash, webcrypto } from "node:crypto";
import { sealAccount } from "./delivery.mjs";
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
    get lastElementChild() { return this.children.at(-1); }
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
  const sealed = [];
  context.sealAccount = async (recipient,target,payload) => {
    sealed.push({recipient,target,payload:JSON.parse(JSON.stringify(payload))});
    if (events.encrypt) return events.encrypt();
    return {id:queued.id,kid:recipient.kid,envelope:"encrypted",privateField:"must-not-leak"};
  };
  vm.runInNewContext(js.replace(sealAccount.toString(),"sealAccount"), context);
  return {el, calls, sealed, setNow:value=>{now=value;}, poll:()=>[...timers].find(([,ms])=>ms===30000)[0](), doc:context.document, logouts, events, async login(input = key) {el("token").value = input; await el("loginButton").onclick();},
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
  const {el,calls,login,logouts} = mount(path => path.endsWith("/devices") ? list : {ok:true});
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
  assert.doesNotMatch(html,/同步账号备注|id="accountSearch"[^>]+placeholder/);
  assert.match(html,/for="accountSearch">昵称/);
  assert.doesNotMatch(allText(el("accounts")),/aaaaaa|bbbbbb|尾号/);
  const details = first.children.at(-1);
  details.open = true;
  details.ontoggle();
  assert.equal(details.children[1].textContent,account.id);
  details.open = false;
  details.ontoggle();
  assert.doesNotMatch(allText(first),/aaaaaa/);
});

test("按实际昵称筛选，重名时保留序号，忽略默认名、匿名 ID 和后四位", async () => {
  const {el,calls} = await openPlan([account, {...account,id:"b".repeat(32),label:"账号 1"},
    {...account,id:"c".repeat(32),label:"Team甲",suffix:"9X07"}, {...account,id:"d".repeat(32),label:"Team甲"}]);
  const headers = () => el("accounts").children.map(row => row.children[0].children.map(item => item.textContent));
  const search = query => { el("accountSearch").value = query; el("accountSearch").oninput(); };
  const expected = [["账号 1","无昵称"],["账号 1","序号 2"],["Team甲","序号 3"],["Team甲","序号 4"]];
  assert.deepEqual(headers(),expected);
  el("search").value = id;
  el("search").oninput();
  search(" TEAM ");
  assert.deepEqual(headers(),expected.slice(2));
  assert.match(allText(el("accounts")),/9X07/);
  search("账号 1");
  assert.deepEqual(headers(),expected.slice(1,2));
  for (const keyword of ["DDDDDD","9x07","无昵称","序号"]) {
    search(keyword);
    assert.equal(el("accounts").children.length,0);
  }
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

test("临时计划与每日开启区分展示，未授权日期不显示临时启用", async()=>{
  const {el}=await openPlan([{...account,enabled:false,scheduledDates:["2027-01-02"],
    plans:{"2027-01-02":"21:35","2027-01-03":"22:05"}}]);
  const text=allText(el("accounts"));
  assert.match(text,/仅指定日期/);
  assert.match(text,/2027-01-02.*21:35.*当日启用/);
  assert.doesNotMatch(text,/2027-01-03.*当日启用/);
});

async function editorPage(save=()=>({ok:true}),canEditTime=true) {
  const a={...account,label:"2号",plans:{"2026-12-17":"21:05"},scheduledDates:["2026-12-17"]};
  const detail={device,plan:{enabled:true,accounts:[a]},today:"2026-12-17",awaitingSync:true,canEditTime};
  const page=mount((path,options)=>path.endsWith("/plan") ? save(options) : path.endsWith(id) ? detail : list);
  await page.login();
  await page.el("devices").children[0].children.at(-1).onclick();
  page.el("accounts").children[0].children.find(e=>e.textContent==="编辑计划").onclick();
  return page;
}
test("旧版电脑只读默认时间，排期仍可用，保存失败后不解锁默认时间",async()=>{
  const {el}=await editorPage(()=>{throw 400;},false);
  assert.equal(el("defaultTime").disabled,true);
  assert.match(el("editContext").textContent,/升级.*同步/);
  assert.equal(el("batchTime").disabled,false);
  await el("savePlan").onclick();
  assert.equal(el("defaultTime").disabled,true);
  assert.equal(el("mode").disabled,false);
});
test("编辑器按北京时间选择多个日期，只保存目标账号，保留今日临时启用",async()=>{
  const {el,calls}=await editorPage();
  assert.match(allText(el("syncState")),/待同步/);
  assert.equal(el("mode").value,"dates");
  const day=d=>el("calendar").children.find(c=>c["aria-label"]?.startsWith(d));
  assert.equal(day("2026-12-16").disabled,true);
  day("2026-12-18").onclick();
  day("2026-12-19").onclick();
  el("nextMonth").onclick();
  day("2027-01-01").onclick();
  el("batchTime").value="22:08";
  el("applyTime").onclick();
  el("prevMonth").onclick();
  day("2026-12-19").onclick();
  el("removeDates").onclick();
  await el("savePlan").onclick();
  const sent=calls.filter(c=>c.path.endsWith("/plan"));
  assert.equal(sent.length,1);
  assert.deepEqual(JSON.parse(sent[0].options.body),{stamp:device.stamp,today:"2026-12-17",accountId:account.id,
    mode:"dates",time:"21:05",plans:{"2026-12-17":"21:05","2026-12-18":"22:08","2027-01-01":"22:08"},
    scheduledDates:["2026-12-17","2026-12-18","2027-01-01"]});
  assert.equal(el("editor").open,false);
});
test("未应用的选日与未知回执不能误提交，退出时清空草稿",async()=>{
  const {el,calls,events}=await editorPage(()=>{throw new Error("lost");});
  el("calendar").children.find(c=>c["aria-label"]?.startsWith("2026-12-17")).onclick();
  await el("savePlan").onclick();
  assert.equal(calls.length,2);
  el("removeDates").onclick();
  assert.equal(el("mode").value,"paused");
  await el("savePlan").onclick();
  assert.match(el("editorMessage").textContent,/未能确认/);
  await el("savePlan").onclick();
  assert.equal(calls.length,3);
  events.onpagehide();
  assert.equal(el("editor").open,false);
  assert.equal(el("calendar").children.length,0);
  assert.equal(el("editName").textContent,"");
});

test("每日模式支持跳过与恢复默认，取消草稿无请求",async()=>{
  const {el,calls,events}=await editorPage();
  events.confirm = () => true;
  el("mode").value="daily";
  el("mode").onchange();
  const day=()=>el("calendar").children.find(c=>c["aria-label"]?.startsWith("2026-12-19"));
  day().onclick();
  el("removeDates").onclick();
  assert.match(day()["aria-label"],/跳过/);
  day().onclick();
  el("resetDates").onclick();
  assert.match(day()["aria-label"],/21:05/);
  el("discard").onclick();
  assert.equal(calls.length,2);
});

test("混选取消时保留未授权日期原有的跳过与时间，切回每日仍生效",async()=>{
  const a={...account,scheduledDates:["2026-12-17"],plans:{"2026-12-17":"21:05","2026-12-18":"skip","2026-12-19":"22:15"}};
  const {el,login,calls}=mount(path=>path.endsWith(id)?{device,plan:{enabled:true,accounts:[a]},today:"2026-12-17"}:
    path.endsWith("/plan")?{ok:true}:list);
  await login();
  await el("devices").children[0].children.at(-1).onclick();
  el("accounts").children[0].children.find(e=>e.textContent==="编辑计划").onclick();
  for (const d of [17,18,19]) el("calendar").children.find(c=>c["aria-label"]?.startsWith("2026-12-"+d)).onclick();
  el("removeDates").onclick();
  el("mode").value="daily";
  el("mode").onchange();
  await el("savePlan").onclick();
  assert.deepEqual(JSON.parse(calls[2].options.body).plans,{"2026-12-18":"skip","2026-12-19":"22:15"});
});
test("保存后读回失败不沿用原设备回执或旧计划，重读成功保留设备备注草稿",async()=>{
  let reads=0;
  const {el,login}=mount(path=>{
    if (path.endsWith("/plan")) return {ok:true};
    if (!path.endsWith(id)) return list;
    reads++;
    if(reads===2) throw new Error("offline");
    const current={...device,stamp:String(reads),revision:reads,appliedRevision:1};
    return {device:current,plan:{enabled:true,accounts:[account]},today:"2026-12-17"};
  });
  await login();
  await el("devices").children[0].children.at(-1).onclick();
  el("note").value="未保存草稿";
  el("accounts").children[0].children.find(e=>e.textContent==="编辑计划").onclick();
  await el("savePlan").onclick();
  await new Promise(resolve=>setImmediate(resolve));
  assert.match(el("syncState").textContent,/待核实/);
  assert.equal(el("accounts").children.length,0);
  await el("refreshPlan").onclick();
  assert.equal(el("note").value,"未保存草稿");
  assert.match(el("syncState").textContent,/待设备同步/);
});

test("提交期间锁定表单，拒绝后允许改正时间并重新提交",async()=>{
  let reject;
  const {el}=await editorPage(()=>new Promise((_,fail)=>{reject=fail;}));
  const saving=el("savePlan").onclick();
  for (const field of ["mode","defaultTime","batchTime","savePlan"]) assert.equal(el(field).disabled,true);
  reject(400);
  await saving;
  for (const field of ["mode","defaultTime","batchTime","savePlan"]) assert.equal(el(field).disabled,false);
});

const queued = {id:"c".repeat(32),expiresAt:"2027-01-01T00:00:00Z"};
const deliveryKey = {n:"Z".repeat(512),e:"AQAB",kid:"d".repeat(64)};
const detail = {device,deliveryKey,plan:{enabled:true,accounts:[account]},pending:[]};
const findButton = (el, label) => el.textContent === label ? el : el.children.map(child => findButton(child,label)).find(Boolean);
async function withDetail(reply = () => detail) {
  const page = mount((path,opt) => path.endsWith("/devices") ? list : reply(path,opt));
  await page.login();
  await findButton(page.el("devices"),"查看详情").onclick();
  return page;
}
function draft(el,label = "小王") {
  el("addAccount").onclick();
  el("newLabel").value = label;
  el("newAccount").value = " user990 ";
  el("newPassword").value = " demo-password ";
  el("verified").checked = true;
}

test("设备状态筛选和关键词共同生效，退出清空筛选，未知版本不推断为已同步", async () => {
  const {el,login} = mount(() => ({devices:[device,{...device,id:"other",note:"",disabled:true,revision:null}],codes:[]}));
  await login();
  el("filterDisabled").onclick();
  assert.equal(el("devices").children.length,1);
  assert.match(allText(el("devices")),/other.*未知/);
  el("search").value = id;
  el("search").oninput();
  assert.match(allText(el("devices")),/没有匹配/);
  el("filterAll").onclick();
  assert.match(allText(el("devices")),/demo-01/);
  el("filterActive").onclick();
  await el("logout").onclick();
  await login();
  assert.equal(el("devices").children.length,2);
});

test("新增只提交密文并拦截重复写入，待接收项可撤销，账号筛选独立",async()=>{
  let pending = [], stamp = "v1";
  const {el,calls,events,sealed} = await withDetail((path,opt)=>{
    if (opt.method==="POST") {
      pending = path.endsWith("/accounts") ? [queued] : [];
      stamp = "v2";
      return {ok:true};
    }
    return {...detail,device:{...device,stamp},pending};
  });
  events.confirm = () => true;
  draft(el," 小王 ");
  assert.equal(el("newTime").value,"21:05");
  assert.equal(el("newCampus").value,"qishan");
  el("newCampus").value="tongpan";
  assert.match(el("fingerprint").textContent,/d{16}/);
  el("verified").checked = false;
  await el("saveAccount").onclick();
  assert.equal(sealed.length,0);
  el("verified").checked = true;
  const save = el("saveAccount").onclick();
  assert.equal(el("newAccount").value+el("newPassword").value,"");
  assert.equal(el("saveAccount").disabled,true);
  await el("saveAccount").onclick();
  el("closeDetail").onclick();
  assert.equal(el("detail").open,true);
  await save;
  const posts = () => calls.filter(c=>c.options.method==="POST");
  assert.equal(posts().length,1);
  assert.equal(posts()[0].path,"/admin/api/devices/"+id+"/accounts");
  assert.deepEqual(JSON.parse(posts()[0].options.body),{stamp:"v1",id:queued.id,kid:deliveryKey.kid,envelope:"encrypted",format:2});
  assert.deepEqual(sealed,[{recipient:deliveryKey,target:id,payload:{label:"小王",account:"user990",password:" demo-password ",time:"21:05",campus:"tongpan"}}]);
  assert.equal(el("newCampus").value,"qishan");
  assert.equal(el("newLabel").value+el("newPassword").value+el("newAccount").value,"");
  assert.equal(el("detail").open,true);
  el("accountSearch").value="小王";
  el("accountSearch").oninput();
  assert.equal(el("accounts").children.length,0);
  assert.match(allText(el("queue")),/cccccccc/);
  assert.doesNotMatch(allText(el("queue")),/小王|user990|demo-password/);
  const cancel = findButton(el("queue"),"撤销");
  events.confirm = () => false;
  await cancel.onclick();
  assert.equal(posts().length,1);
  events.confirm = () => true;
  await cancel.onclick();
  assert.equal(posts()[1].path,"/admin/api/devices/"+id+"/cancel-account");
  assert.deepEqual(JSON.parse(posts()[1].options.body),{stamp:"v2",id:queued.id});
  assert.equal(el("accounts").children.length,0);
  assert.equal(el("accountSearch").value,"小王");
  await cancel.onclick();
  assert.equal(posts().length,2);
});

test("昵称、登录凭据和北京时间需先校验，拒绝把账号或密码写入昵称",async()=>{
  const {el,calls,sealed} = await withDetail((_,opt)=>opt.method==="POST" ? {ok:true} : detail);
  draft(el);
  for (const [field,value] of [["newLabel"," "],["newLabel","a".repeat(81)],["newLabel","a\n"],["newLabel","12\u202e3"],
    ["newLabel","12345678"],["newLabel",key],["newLabel","测试user990"],["newLabel","a demo-password b"],
    ["newAccount"," "],["newAccount","a".repeat(121)],["newPassword",""],["newPassword","a".repeat(257)],["newPassword","abc\r"],["newTime","20:59"],["newTime","23:60"],["newCampus","other"]]) {
    const before = el(field).value;
    el(field).value = value;
    await el("saveAccount").onclick();
    assert.equal(calls.length,2);
    assert.ok(el("detailMessage").textContent);
    el(field).value = before;
  }
  el("newTime").value = "23:59";
  await el("saveAccount").onclick();
  assert.equal(sealed[0].payload.time,"23:59");
  assert.equal(sealed[0].payload.campus,"qishan");
});

test("只切换校区也保护草稿，取消后重置为旗山", async()=>{
  const {el,events}=await withDetail();
  el("addAccount").onclick();
  el("newCampus").value="tongpan";
  events.confirm=()=>false;
  el("cancelAccount").onclick();
  assert.equal(el("accountForm").hidden,false);
  await el("refreshPlan").onclick();
  assert.equal(el("newCampus").value,"tongpan");
  events.confirm=()=>true;
  el("cancelAccount").onclick();
  assert.equal(el("newCampus").value,"qishan");
});

test("非法后四位和待接收项不展示，未初始化、禁用或队列已满时不可新增",async()=>{
  for (const result of [{...detail,plan:{enabled:true,accounts:[{...account,suffix:"123456"}]}},
    {...detail,pending:[{...queued,id:"/bad"}]}, {...detail,pending:[{...queued,expiresAt:"invalid"}]}, {...detail,pending:null}]) {
    const {el} = await withDetail(()=>result);
    assert.notEqual(el("detail").open,true);
  }
  for (const result of [{...detail,deliveryKey:undefined},{...detail,plan:null},{...detail,device:{...device,disabled:true},pending:[queued]},
    {...detail,pending:Array.from({length:20},(_,i)=>({...queued,id:(i+1).toString(16).padStart(32,"0")}))}]) {
    const {el,calls} = await withDetail(()=>result);
    assert.equal(el("detail").open,true);
    assert.equal(el("addAccount").disabled,true);
    draft(el);
    await el("saveAccount").onclick();
    assert.equal(calls.length,2);
  }
});

test("取消关闭保护草稿，保存备注保留新增内容，新增成功保留未保存备注",async()=>{
  let current = detail;
  const {el,events} = await withDetail((path,opt)=>{
    if (path.endsWith("/note")) current = {...detail,device:{...device,note:JSON.parse(opt.body).note}};
    return opt.method==="POST" ? {ok:true} : current;
  });
  events.confirm = () => false;
  draft(el);
  el("note").value="修改";
  el("detail").oncancel({preventDefault(){}});
  el("delete").onclick();
  assert.notEqual(el("action").open,true);
  assert.equal(el("detail").open,true);
  await el("saveNote").onclick();
  assert.equal(el("newLabel").value,"小王");
  el("note").value="再次修改";
  await el("saveAccount").onclick();
  assert.equal(el("note").value,"再次修改");
  events.confirm = () => true;
  el("closeDetail").onclick();
  assert.equal(el("detail").open,false);
  assert.equal(el("note").value,"");
});

test("冲突、断线或保存后刷新失败均锁定旧版本，刷新保留未确认草稿且不自动重发",async()=>{
  for (const mode of [409,503,"saved"]) {
    let reads=0;
    const {el,calls} = await withDetail((_,opt)=>{
      if (opt.method==="POST") {
        if (mode==="saved") return {ok:true};
        throw mode;
      }
      if (++reads===2 && mode==="saved") throw 503;
      return {...detail,device:{...device,stamp:"v"+reads}};
    });
    draft(el);
    await el("saveAccount").onclick();
    assert.match(el("detailMessage").textContent,/刷新/);
    assert.equal(el("addAccount").disabled,true);
    await el("saveAccount").onclick();
    await el("refreshPlan").onclick();
    assert.equal(el("saveAccount").disabled,false);
    assert.equal(el("newLabel").value,mode==="saved"?"":"小王");
    assert.equal(calls.filter(c=>c.options.method==="POST").length,1);
  }
});

test("账号提交后离开页面或认证过期，迟到响应不会重开详情，输入清空",async()=>{
  for (const lost of [true,false]) {
    let done;
    const {el,events,calls} = await withDetail((_,opt)=>{
      if(opt.method!=="POST") return detail;
      if(lost) throw 401;
      return new Promise(resolve=>{done=resolve;});
    });
    draft(el);
    const save = el("saveAccount").onclick();
    if(!lost) { await new Promise(resolve=>setImmediate(resolve)); events.onpagehide(); done({ok:true}); }
    await save;
    assert.equal(el("detail").open,false);
    assert.equal(el("panel").hidden,true);
    assert.equal(el("newLabel").value+el("newPassword").value+el("newAccount").value,"");
    assert.equal(calls.length,3);
  }
});

test("隐藏页面、取消和更换公钥均清理敏感输入，公钥变更后重新核对",async()=>{
  let current = detail;
  const {el,doc,events,sealed} = await withDetail(()=>current);
  events.confirm = () => true;
  draft(el);
  el("showPassword").onclick();
  assert.equal(el("newPassword").type,"text");
  doc.hidden = true;
  doc.onvisibilitychange();
  assert.equal(el("newAccount").value+el("newPassword").value,"");
  assert.equal(el("newPassword").type,"password");
  doc.hidden = false;
  el("cancelAccount").onclick();
  assert.equal(el("newLabel").value,"");
  draft(el);
  current = {...detail,deliveryKey:{...deliveryKey,kid:"e".repeat(64)}};
  await el("refreshPlan").onclick();
  assert.equal(el("newPassword").value+el("newAccount").value,"");
  assert.equal(el("verified").checked,false);
  await el("saveAccount").onclick();
  assert.equal(sealed.length,0);
});

test("接收回执区分成功、重复、失败和未知，不展示额外明文",async()=>{
  const receipts = ["added","duplicate","rejected","other"].map((result,i)=>({
    ...queued,result,id:String(i).repeat(32),account:"secret-account",label:"secret-name"
  }));
  const {el,events} = await withDetail(()=>({...detail,receipts}));
  assert.match(allText(el("receipts")),/已添加.*重复未覆盖.*接收失败.*结果未知/);
  assert.doesNotMatch(allText(el("receipts")),/secret/);
  events.onpagehide();
  assert.equal(el("receipts").children.length,0);
});

test("计划编辑通过关闭或 Escape 退出时，确认放弃修改后才清理",async()=>{
  const {el,events} = await editorPage();
  events.confirm = () => false;
  el("defaultTime").value="22:00";
  el("defaultTime").onchange();
  el("editor").oncancel({preventDefault(){}});
  assert.equal(el("editor").open,true);
  assert.equal(el("defaultTime").value,"22:00");
  el("discard").onclick();
  assert.equal(el("editor").open,true);
  events.confirm = () => true;
  el("closeEditor").onclick();
  assert.equal(el("editor").open,false);
});

test("加密失败、加密时退出均不会向服务发送账号，失效回调不更新界面",async()=>{
  for (const logout of [true,false]) {
    const {el,events,calls} = await withDetail();
    let done;
    events.encrypt = () => {
      if (!logout) throw new Error("demo-password");
      return new Promise(resolve=>{done=resolve;});
    };
    draft(el);
    const saving=el("saveAccount").onclick();
    if (logout) {
      events.onpagehide();
      done({id:queued.id,kid:deliveryKey.kid,envelope:"sealed"});
    }
    await saving;
    assert.equal(calls.length,2);
    assert.equal(el("detail").open,!logout);
    assert.equal(el("newPassword").value+el("newAccount").value,"");
    assert.doesNotMatch(el("detailMessage").textContent,/demo-password/);
    if (!logout) assert.match(el("detailMessage").textContent,/未能加密/);
  }
});

test("加密发送回执未知时给出本地生成的编号用来核对，不自动重发",async()=>{
  const {el,calls} = await withDetail((_,opt)=>{
    if(opt.method==="POST") throw 503;
    return detail;
  });
  draft(el);
  await el("saveAccount").onclick();
  assert.match(el("detailMessage").textContent,/cccccccc/);
  await el("refreshPlan").onclick();
  assert.match(el("detailMessage").textContent,/cccccccc/);
  assert.equal(calls.filter(c=>c.options.method==="POST").length,1);
});

test("跨日时版本一致不等于已应用今天的开关",async()=>{
  const current={...device,appliedRevision:device.revision};
  const page=mount(path=>path.endsWith(id)?{device:current,plan:{enabled:true,accounts:[account]},today:"2026-12-17",awaitingSync:true}:{devices:[current],codes:[]});
  await page.login();
  assert.match(allText(page.el("devices")),/版本一致/);
  await page.el("devices").children[0].children.at(-1).onclick();
  assert.match(allText(page.el("syncState")),/待同步/);
});

test("受限角色隐藏管理操作，只读不可编辑；当日状态不混淆未确认与成功",async()=>{
  for (const role of ["viewer","planner"]) {
    const page=mount(path=>path.endsWith("/devices")?{...list,role}:{...detail,role,today:"2027-01-01"});
    await page.login();
    const {el}=page;
    await findButton(el("devices"),"查看详情").onclick();
    for(const id of ["issue","manageAccess","addAccount","notePanel","deviceActions","historyButton"])
      assert.equal(el(id).hidden,true);
    assert.equal(!!findButton(el("accounts"),"编辑计划"),role==="planner");
  }
  const {el}=await withDetail(()=>({...detail,report:{day:"2027-01-01",items:[{id:account.id,at:"21:01:22",code:"SUBMIT_UNCONFIRMED"}]},
    today:"2027-01-01",receipts:[{...queued,result:"expired"}]}));
  assert.match(allText(el("accounts")),/21:01:22.*未确认/);
  assert.match(allText(el("receipts")),/已过期/);
});

test("定时刷新遇到草稿、编辑、页面隐藏和途中输入均不覆盖，退出不恢复",async()=>{
  let resolve;
  const page=await withDetail(()=>({...detail,today:"2027-01-01"}));
  const {el,calls,doc,poll}=page;
  el("note").value="在改";
  await poll();
  el("note").value=device.note;
  findButton(el("accounts"),"编辑计划").onclick();
  await poll();
  el("discard").onclick();
  doc.hidden=true;
  await poll();
  assert.equal(calls.length,2);
  doc.hidden=false;
  await poll();
  assert.equal(calls.length,3);
  let first=true;
  const delayed=await withDetail(()=>first?(first=false,detail):new Promise(r=>{resolve=r;}));
  const flight=delayed.poll();
  delayed.el("note").value="在途";
  resolve({...detail,device:{...device,note:"云端修改"}});
  await flight;
  assert.equal(delayed.el("note").value,"在途");
  delayed.events.onpagehide();
  assert.equal(delayed.el("panel").hidden,true);
});

test("多账号重复计划仅提交预览中的日期，保留其他记录，旧设备不改默认时间",async()=>{
  const data={...detail,today:"2027-01-01",plan:{enabled:true,accounts:[account,
    {...account,id:"b".repeat(32),time:"21:45",enabled:false,plans:{"2027-01-08":"22:05"},scheduledDates:["2027-01-08"]}]}};
  const {el,calls,events}=await withDetail(path=>path.endsWith("/templates")?{templates:[]}:path.endsWith("/batch")?{ok:true}:data);
  events.confirm=()=>true;
  await el("openBatch").onclick();
  el("pickAll").onclick();
  el("until").value="2027-01-07";
  el("repeatTime").value="22:12";
  el("weekend").onclick();
  assert.match(el("repeatPreview").textContent,/2 个账号.*2 天/);
  await el("commitBatch").onclick();
  const posted=JSON.parse(calls.find(c=>c.path.endsWith("/batch")).options.body);
  assert.equal(posted.stamp,device.stamp);
  const [a,b]=posted.edits;
  assert.deepEqual(a.scheduledDates,["2027-01-02","2027-01-03"]);
  assert.deepEqual(b.scheduledDates,["2027-01-02","2027-01-03","2027-01-08"]);
  assert.equal(a.plans["2027-01-01"],"skip");
  assert.equal(a.plans["2027-01-02"],"22:12");
  assert.equal(b.time,"21:45");
});

test("协作密钥仅显示一次，撤销后刷新授权列表并清空密钥",async()=>{
  const grant={id:"d".repeat(32),role:"viewer",expiresAt:queued.expiresAt};
  let grants=[];
  const {el,events,login}=mount((path,opt)=>{
    if (path.endsWith("/devices")) return list;
    if (path.endsWith("/revoke")) {grants=[];return {ok:true};}
    if (opt.method==="POST") {grants=[grant];return {...grant,key};}
    return {grants};
  });
  events.confirm=()=>true;
  await login();
  await el("manageAccess").onclick();
  await el("issueGrant").onclick();
  assert.equal(el("grantKey").value,key);
  await findButton(el("grantList"),"撤销").onclick();
  assert.equal(el("grantKey").value,"");
  assert.match(allText(el("grantList")),/暂无/);
});

test("跨北京时间午夜含离线和草稿，只显示真实日期与过时提示，草稿不被刷新",async()=>{
  let offline=false;
  const page=mount(path=>{
    if (path.endsWith("/devices")) return list;
    if (offline) throw 503;
    return {...detail,today:"2027-01-01",report:{day:"2027-01-01",items:[{id:account.id,at:"23:50:22",code:"ALREADY_TODAY"}]}};
  });
  const {el,poll,setNow,doc}=page;
  setNow(Date.parse("2027-01-01T15:59:55Z"));
  await page.login();
  await findButton(el("devices"),"查看详情").onclick();
  await poll();
  assert.match(allText(el("accounts")),/2027-01-01 23:50:22/);
  el("note").value="草稿";
  setNow(Date.parse("2027-01-01T16:00:01Z"));
  doc.onvisibilitychange();
  assert.match(allText(el("accounts")),/2027-01-01 23:50:22.*已过时/);
  assert.doesNotMatch(allText(el("accounts")),/今日 23:50:22|今日已签到/);
  await poll();
  assert.equal(el("note").value,"草稿");
  el("note").value=device.note;
  offline=true;
  await poll();
  assert.match(allText(el("accounts")),/已过时/);
});

async function batchPage() {
  const b={...account,id:"b".repeat(32),time:"22:40",plans:{"2027-01-01":"skip","2027-01-04":"21:12"}};
  const data={...detail,today:"2027-01-01",canEditTime:true,plan:{enabled:true,accounts:[account,b]}};
  const page=await withDetail(path=>path.endsWith("/templates")?{templates:[]}:path.endsWith("/batch")?{ok:true}:data);
  page.events.confirm=()=>true;
  const {el}=page;
  await el("openBatch").onclick();
  const checkbox=el("batchTargets").children[1].children[0];
  checkbox.checked=true;
  checkbox.onchange();
  return {...page,posted:()=>JSON.parse(page.calls.find(c=>c.path.endsWith("/batch")).options.body).edits[0]};
}

test("工作日排期默认保留跳过，显式覆盖时显示账号、例外日期及被覆盖的时间",async()=>{
  for (const overwrite of [false,true]) {
    const {el,posted}=await batchPage();
    assert.notEqual(el("repeatTime").value,account.time);
    el("until").value="2027-01-04";
    el("repeatTime").value="22:15";
    el("workdays").onclick();
    assert.match(allText(el("batchImpact")),/2027-01-01.*跳过.*2027-01-04.*21:12/);
    if (overwrite) {
      el("overwriteSkips").checked=true;
      el("overwriteSkips").onchange();
      assert.match(el("repeatPreview").textContent,/覆盖.*跳过/);
    }
    await el("commitBatch").onclick();
    assert.equal(posted().plans["2027-01-01"],overwrite?"22:15":"skip");
    assert.equal(posted().plans["2027-01-04"],"22:15");
    assert.deepEqual(posted().scheduledDates,overwrite?["2027-01-01","2027-01-04"]:["2027-01-04"]);
  }
});
test("单选非首个账号每日模式默认保留自身时间，勾选更改后才覆盖，完整预览前后时间",async()=>{
  for (const overwrite of [false,true]) {
    const {el,posted}=await batchPage();
    el("batchMode").value="daily";
    el("batchMode").onchange();
    if(overwrite) {
      el("changeDefaults").checked=true;
      el("changeDefaults").onchange();
      el("repeatTime").value="23:15";
      el("repeatTime").onchange();
      assert.match(allText(el("batchImpact")),/22:40.*23:15/);
    }
    assert.match(el("repeatPreview").textContent,/1 个账号/);
    await el("commitBatch").onclick();
    assert.equal(posted().time,overwrite?"23:15":"22:40");
    assert.equal(posted().plans["2027-01-01"],"skip");
  }
});

test("整批日期均跳过时不改模式，改选日期或账号需重新确认覆盖",async()=>{
  const {el,calls}=await batchPage();
  el("until").value="2027-01-01";
  el("repeatTime").value="21:05";
  el("workdays").onclick();
  assert.equal(el("commitBatch").disabled,true);
  await el("commitBatch").onclick();
  assert.ok(!calls.some(c=>c.path.endsWith("/batch")));
  el("overwriteSkips").checked=true;
  el("overwriteSkips").onchange();
  assert.equal(el("commitBatch").disabled,false);
  el("pickAll").onclick();
  assert.equal(el("overwriteSkips").checked,false);
  assert.equal(el("commitBatch").disabled,true);
  el("overwriteSkips").checked=true;
  el("overwriteSkips").onchange();
  el("workdays").onclick();
  assert.equal(el("overwriteSkips").checked,false);
  assert.equal(el("commitBatch").disabled,true);
});

test("报告区分已提交待处理、日期不明确、尚未开放，避免误报待提交",async()=>{
  for(const [code,text] of [["SUBMIT_PENDING","已提交，处理中"],["ALREADY","日期待核对"],["NOT_OPEN","签到尚未开放"]]){
    const page=mount(path=>path.endsWith("/devices")?list:
      {...detail,today:"2027-01-01",report:{day:"2027-01-01",items:[{id:account.id,at:"21:02:22",code}]}});
    await page.login();
    await findButton(page.el("devices"),"查看详情").onclick();
    assert.ok(allText(page.el("accounts")).includes(text),code);
  }
});

test("设备联系状态区分近期在线、可能离线、长期失联、异常与未知，不把禁用当作在线", async () => {
  const now = Date.parse("2026-12-26T13:30:00Z");
  const ago = minutes => new Date(now - minutes * 60000).toISOString();
  const devices = [2,3,60,1440,-2,null,0,1].map((minutes,i) => ({
    ...device,id:"pc-"+i,lastSeen:minutes===null ? null : ago(minutes),
    disabled:i===6,appliedRevision:i===7 ? 7 : 2
  }));
  for (const lastSeen of [0,"2026-02-30T12:30:00Z",true,"2026-12-26"]){
    devices.push({...device,id:"invalid-"+devices.length,lastSeen});
  }
  const page = mount(() => ({devices,codes:[]}));
  page.setNow(now);
  await page.login();
  const rows = page.el("devices").children.map(row => allText(row));
  assert.match(rows[0],/近期在线/);
  assert.match(rows[1],/可能离线/);
  assert.match(rows[2],/长时间未联系/);
  assert.match(rows[3],/长时间未联系.*1 天/);
  assert.match(rows[4],/联系状态未知/);
  assert.match(rows[5],/联系状态未知/);
  assert.doesNotMatch(rows[6],/在线|离线/);
  assert.match(rows[7],/同步异常/);
  for (const row of rows.slice(8)) assert.match(row,/暂无记录.*联系状态未知/);
});
