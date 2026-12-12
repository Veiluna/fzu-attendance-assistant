const icon = path => '<svg aria-hidden="true" viewBox="0 0 24 24"><path d="' + path + '"/></svg>';
const cloud = icon("M7 19H5a4 4 0 0 1-1-7.9A8 8 0 0 1 19.5 9 5 5 0 0 1 19 19h-2M8 14l3 3 5-6");
const key = icon("M13 12a5.5 5.5 0 1 0-1.5-3L3 17.5V21h4v-3h3v-3zM17 7h.1");
const close = icon("M6 6l12 12M6 18 18 6");
const device = icon("M4 4h16q2 0 2 2v9q0 2-2 2H4q-2 0-2-2V6q0-2 2-2M12 17v4m-5 0h10");
const copyField = (id, label) => `<label for="${id}">${label}</label><div class="row secret">
  <input id="${id}" readonly autocomplete="off" spellcheck="false"><button id="${id}Copy">复制</button></div>`;
export const html = `<!doctype html>
<html lang="zh-CN"><head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>云端设备管理 · 福大晚点名助手</title>
<link rel="stylesheet" href="/admin/style.css"><script defer src="/admin/app.js"></script>
</head><body>
<header><div class="wrap row">
  <b class="brand row"><span class="mark">${cloud}</span>福大晚点名助手</b><span class="sub">云端管理</span>
  <button id="logout" hidden>${icon("M10 4H4v16h6m-1-8h12m-5-5 5 5-5 5")}退出登录</button>
</div></header>
<main class="wrap">
<section id="login">
  <div class="welcome">
    <div class="art" aria-hidden="true">
      <svg viewBox="0 0 360 194" class="diagram">
        <ellipse cx="179" cy="118" rx="150" ry="55"/><ellipse cx="179" cy="118" rx="106" ry="38"/>
        <path d="M76 126 183 80l106 46M183 80v71" stroke-dasharray="4 6"/>
        <circle cx="124" cy="169" r="4"/><circle cx="316" cy="96" r="4"/>
      </svg>
      <i class="mainIcon">${cloud}</i><i class="left">${device}</i><i class="right">${key}</i><i class="bottom">${icon("m5 12 5 5 9-10")}</i>
    </div>
    <h1>云端设备管理</h1><p>为新设备签发授权码，查看账号计划和同步进度。</p>
  </div>
  <div class="access">
    <h2>管理员登录</h2>
    <p>导入密钥文件，或直接粘贴管理员密钥。</p>
    <input type="file" accept=".key" id="file" hidden>
    <button id="importKey">${icon("M3 19V5h7l3 3h8v11H3M12 17v-6m-3 3 3-3 3 3")}导入 .key 文件</button>
    <label for="token">管理员密钥</label>
    <input type="password" autocomplete="off" id="token" spellcheck="false" placeholder="64 位小写十六进制密钥">
    <label class="row remember"><input type="checkbox" id="remember" autocomplete="off">在这台设备上记住登录 30 天</label>
    <button id="loginButton" class="primary">登录管理后台 ${icon("M4 12h16m-6-6 6 6-6 6")}</button>
    <p id="loginError" class="message" role="alert"></p>
    <button id="retryLogout" hidden>重试退出登录</button>
    <small>仅在私人设备上勾选。未勾选时，刷新或闲置 15 分钟后需重新登录。</small>
  </div>
</section>
<noscript>请启用 JavaScript 后重新打开管理页。</noscript>
<section id="panel" hidden>
  <div class="row title"><div><h1>设备管理</h1><p>助手服务地址 <code id="origin"></code></p></div>
    <div class="row"><button id="refresh">${icon("M20 10a8 8 0 1 0 0 4M20 4v6h-6")}刷新</button>
    <button class="primary" id="issue">${icon("M4 12h16M12 4v16")}签发授权码</button></div>
  </div>
  <p id="message" class="message" role="status"></p>
  <div class="stats">
    <div>${device}<span>全部设备</span><strong id="total"></strong></div>
    <div>${cloud}<span>允许同步</span><strong id="active"></strong></div>
    <div>${icon("M12 3a9 9 0 1 1-.01 0M9 9v6m6-6v6")}<span>已禁用</span><strong id="disabled"></strong></div>
  </div>
  <section class="card">
    <div class="row heading"><h2>设备列表</h2>
      <input type="search" id="search" aria-label="搜索设备 ID 或备注" placeholder="搜索设备 ID 或备注" autocomplete="off" spellcheck="false">
    </div>
    <div class="grid legend"><span>设备 ID / 备注</span><span>同步权限</span><span>最近联系（北京时间）</span><span>已应用 / 云端版本</span><span>操作</span></div>
    <div id="devices"></div>
  </section>
  <section class="card">
    <div class="row heading"><h2>待使用的授权码</h2><small>一次有效 · 签发后 15 分钟过期</small></div>
    <div id="codes"></div>
  </section>
</section>
</main>
<dialog id="detail" aria-labelledby="deviceTitle">
  <div class="row heading"><h2 id="deviceTitle">设备详情</h2><button id="closeDetail" aria-label="关闭详情">${close}</button></div>
  <div class="content">
    <code class="identifier" id="deviceId"></code>
    <p id="info"></p>
    <label for="note">设备备注（最多 60 字）</label>
    <div class="row"><input id="note" maxlength="60" autocomplete="off" spellcheck="false" placeholder="请勿填写个人信息"><button id="saveNote">保存备注</button></div>
    <h3>账号计划</h3><p id="plan"></p>
    <div id="accountTools" hidden>
      <small>序号按当前计划排列。要显示备注，请在助手「云端同步」中勾选「同步账号备注」。</small>
      <div class="row">
        <input type="search" id="accountSearch" aria-label="搜索当前设备的账号备注或匿名 ID" placeholder="搜索账号备注或匿名 ID" autocomplete="off" autocapitalize="none" spellcheck="false">
        <button id="clearAccountSearch" aria-label="清除账号搜索" hidden>清除</button>
      </div>
      <small id="accountCount" role="status"></small>
    </div>
    <div id="accounts"></div>
    <p id="detailMessage" class="message" role="status"></p>
  </div>
  <div class="row foot"><button id="toggle"></button><button id="reset">重置密钥</button><button id="delete" class="danger">删除设备</button></div>
</dialog>
<dialog id="action" aria-labelledby="actionTitle">
  <div class="row heading"><h2 id="actionTitle"></h2><button id="closeAction" aria-label="关闭操作">${close}</button></div>
  <div class="content">
    <code id="target" class="identifier"></code>
    <p id="impact"></p>
    <div id="newKeys" hidden>
      ${copyField("deviceKey","设备密钥")}${copyField("agentKey","Agent 密钥")}
      <label class="row" id="acknowledge"><input type="checkbox" id="saved" autocomplete="off">我已妥善保存这两枚新密钥</label>
    </div>
    <div id="issued" hidden>${copyField("code","一次性授权码")}</div>
    <div id="verify">
      <label id="confirmLabel" for="confirmId">输入设备 ID 确认</label>
      <input id="confirmId" autocomplete="off" spellcheck="false" autocapitalize="none" maxlength="48">
    </div>
    <p id="actionMessage" class="message" role="alert"></p>
  </div>
  <div class="row foot"><button id="cancel">取消</button><button class="primary" id="submitAction">确认</button></div>
</dialog>
</body></html>`;

export const js = String.raw`
(() => {
  "use strict";
  const $ = id => document.getElementById(id);
  const text = (id, value = "") => { $(id).textContent = value; };
  function node(tag, value, className = "") {
    const item = document.createElement(tag);
    item.className = className;
    item.textContent = value;
    return item;
  }
  const validKey = value => /^[0-9a-f]{64}$/.test(value);
  const validId = value => typeof value === "string" && /^[a-z0-9-]{1,48}$/.test(value);
  const versioned = item => validId(item?.id) && typeof item.stamp === "string" && item.stamp.length > 0;
  const validDevice = item => versioned(item) && typeof item.disabled === "boolean" && typeof item.note === "string";
  const validAccount = a => typeof a?.id === "string" && typeof a.enabled === "boolean" &&
    (a.label === undefined || (typeof a.label === "string" && a.label.trim() &&
      a.label.length <= 80 && !/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069\ud800-\udfff]/u.test(a.label))) &&
    typeof a.time === "string" && a.plans && typeof a.plans === "object";
  const idle = 15 * 60 * 1000;
  let remembered = false;
  let token = "", devices = [], accounts = [], selected, operation, generation = 0, pending, timer, deadline;
  const dialogs = ["action","detail"];
  function clearAction() {
    operation = null;
    for (const id of ["deviceKey","agentKey","code","confirmId"]) $(id).value = "";
    $("saved").checked = false;
    for (const id of ["deviceKey","agentKey","code"]) text(id+"Copy","复制");
    for (const id of ["actionMessage","target","impact"]) text(id);
    $("action").close();
  }
  function clearDetail() {
    selected = null;
    $("note").value = "";
    accounts = [];
    $("accountSearch").value = "";
    $("accountTools").hidden = $("clearAccountSearch").hidden = true;
    $("accounts").replaceChildren();
    for (const id of ["deviceId","info","plan","accountCount","detailMessage"]) text(id);
    $("detail").close();
  }
  function exit(reason = "") {
    generation++;
    clearTimeout(timer);
    pending?.abort();
    pending = null;
    deadline = 0;
    remembered = false;
    $("remember").checked = false;
    token = "";
    devices = [];
    $("panel").hidden = $("logout").hidden = true;
    $("login").hidden = false;
    clearAction();
    clearDetail();
    for (const id of ["token","file","search"]) $(id).value = "";
    for (const id of ["devices","codes"]) $(id).replaceChildren();
    for (const id of ["message","total","active","disabled"]) text(id);
    text("loginError",reason);
    $("loginButton").disabled = $("refresh").disabled = false;
  }
  function expired() {
    if (!deadline || Date.now() < deadline) return false;
    if (remembered && !pending) {
      clearAction();
      clearDetail();
      deadline = 0;
      return false;
    }
    exit("已闲置 15 分钟，请重新登录。");
    return true;
  }
  function touch() {
    if (expired()) return;
    clearTimeout(timer);
    deadline = Date.now() + idle;
    timer = setTimeout(expired, idle);
  }
  for (const name of ["pointerdown","keydown","input","wheel"]) document.addEventListener(name,touch,true);
  document.addEventListener("visibilitychange",expired);
  window.addEventListener("pagehide", () => exit());
  // A persisted login uses only an HttpOnly session cookie. Never persist the administrator key in JS.
  async function session(path, method, key = "") {
    const headers = {"X-Admin-Session":"1"};
    if (key) headers.Authorization = "Bearer " + key;
    const options = {method,headers,credentials:"same-origin",mode:"same-origin",
      redirect:"error",cache:"no-store",referrerPolicy:"same-origin"};
    if (method === "POST") {
      headers["Content-Type"] = "application/json";
      options.body = "{}";
    }
    const controller = new AbortController();
    options.signal = controller.signal;
    const timeout = setTimeout(() => controller.abort(), 15000);
    try {
      const res = await fetch("/admin/api/" + path, options);
      if (!res.ok) throw res.status;
      const result = await res.json();
      if (method === "POST" && result.ok !== true) throw 0;
      return result;
    } finally { clearTimeout(timeout); }
  }
  window.addEventListener("pageshow", async () => {
    if (pending || remembered || token || $("token").value || !$("retryLogout").hidden) return;
    const attempt = generation;
    try {
      const result = await session("session","GET");
      if (attempt !== generation || pending || result.authenticated !== true) return;
      remembered = true;
      touch();
      await run("loginError", () => request("devices"), render);
    } catch { /* Manual login remains available if cookie discovery fails. */ }
  });
  async function logout() {
    exit();
    $("loginButton").disabled = $("retryLogout").disabled = $("importKey").disabled = true;
    text("loginError","正在退出…");
    try {
      await session("logout","POST");
      $("retryLogout").hidden = true;
      text("loginError","已退出登录。");
    } catch {
      $("retryLogout").hidden = false;
      text("loginError","未确认会话已撤销。请联网后重试退出，或清除此站点的 Cookie。");
    } finally {
      $("loginButton").disabled = $("retryLogout").disabled = $("importKey").disabled = false;
    }
  }
  $("retryLogout").hidden = true;
  $("logout").onclick = $("retryLogout").onclick = logout;
  $("origin").textContent = location.origin;
  const errors = {400:"输入不符合要求，请检查后重试。",401:"管理员密钥无效，请重新登录。",
    404:"记录不存在，请刷新列表。",409:"设备或授权码状态已变化，请刷新列表后重试。",
    503:"服务暂不可用，请稍后刷新。"};
  async function request(path, data) {
    const headers = remembered ? {"X-Admin-Session":"1"} : {Authorization:"Bearer " + token};
    const options = { headers, signal:pending.signal, redirect:"error", cache:"no-store",
      referrerPolicy:"same-origin", credentials:remembered ? "same-origin" : "omit", mode:"same-origin" };
    if (data) {
      headers["Content-Type"] = "application/json";
      options.method = "POST";
      options.body = JSON.stringify(data);
    }
    const response = await fetch("/admin/api/" + path, options);
    if (!response.ok) throw response.status;
    const result = await response.json();
    if (path === "devices") {
      if (!Array.isArray(result.devices) || !result.devices.every(validDevice) ||
          !Array.isArray(result.codes) || !result.codes.every(versioned)) throw 0;
    } else if (!data) {
      const {device,plan} = result;
      if (!validDevice(device) || path !== "devices/"+device.id ||
          !(plan === null || (typeof plan?.enabled === "boolean" &&
            Array.isArray(plan.accounts) && plan.accounts.every(validAccount)))) throw 0;
    } else if (path === "codes") {
      if (!validKey(result.code) || !Number.isFinite(Date.parse(result.expiresAt))) throw 0;
    } else if (result.ok !== true) throw 0;
    return result;
  }
  async function run(message, work, success, uncertain = false, completed = "") {
    if (pending || expired() || (!token && !remembered)) return;
    const controller = pending = new AbortController();
    $(message).className = "message";
    const timeout = setTimeout(() => controller.abort(), 20000);
    text(message,"处理中…");
    $("loginButton").disabled = $("refresh").disabled = true;
    try {
      const value = await work();
      if (pending !== controller || expired()) return;
      text(message);
      pending = null;
      success(value);
    } catch (status) {
      if (pending !== controller || expired()) return;
      if (status === 401 && message !== "loginError" && !operation?.keys) return exit(errors[401]);
      if (status === 401 && operation?.keys) {
        token = "";
        operation.logout = true;
        text("impact","管理员认证失效，请保存新密钥。关闭后需重新登录。");
      }
      const unknown = uncertain && ![400,401,404,409].includes(status);
      const fail = unknown ? "未能确认操作结果，请关闭弹窗并刷新核对。" : errors[status] || "未能读取数据，请检查网络后重试。";
      if (message === "actionMessage" && (unknown || [401,404,409].includes(status))) {
        $("verify").hidden = $("submitAction").hidden = $("acknowledge").hidden = true;
        text("cancel","关闭");
      }
      text(message, operation?.keys && unknown
        ? "结果未知，请保留新密钥。在已启用设备上用新密钥验证绑定。核实前请勿再次重置。"
        : completed + fail);
      if (message === "loginError") {
        if (remembered && status !== 401 || !$("retryLogout").hidden) {
          $("retryLogout").hidden = false;
          text(message,"登录状态未确认。请刷新重试，或点击下方按钮撤销本次登录。");
        }
        token = ""; remembered = false;
      }
    } finally {
      clearTimeout(timeout);
      if (pending === controller) pending = null;
      if (!pending) $("loginButton").disabled = $("refresh").disabled = false;
    }
  }
  function time(value) {
    if (!value || !Number.isFinite(Date.parse(value))) return "暂无记录";
    return new Date(Date.parse(value) + 28800000).toISOString().slice(0,19).replace("T"," ");
  }
  function drawDevices() {
    const query = $("search").value.trim().toLowerCase();
    const rows = devices.filter(d => (d.id+" "+d.note).toLowerCase().includes(query)).map(d => {
      const row = node("div","","grid entry");
      const title = node("div","");
      title.append(node("code",d.id),node("small",d.note || "未填写备注"));
      const detail = node("button","查看详情","link");
      detail.onclick = () => run("message", () => request("devices/"+d.id), showDetail);
      const status = node("span",d.disabled ? "已禁用" : "已启用", d.disabled ? "badge off" : "badge");
      const version = node("span",(d.appliedRevision ?? "未知")+" / "+(d.revision ?? "未知"),"version");
      row.append(title,status,node("span",time(d.lastSeen),"time"),version,detail);
      return row;
    });
    $("devices").replaceChildren(...(rows.length ? rows : [node("p",query ? "没有匹配的设备，请更换关键词。" : "暂无设备。签发授权码后，在助手中注册新设备。","empty")]));
  }
  function render(result) {
    devices = result.devices;
    text("total",devices.length);
    text("active",devices.filter(d => d.disabled === false).length);
    text("disabled",devices.filter(d => d.disabled === true).length);
    drawDevices();
    const rows = result.codes.map(c => {
      const row = node("div","","row entry pairing");
      const button = node("button","撤销","danger");
      button.onclick = () => openAction("revoke",c);
      row.append(node("code",c.id),node("span",time(c.expiresAt)+" 到期（北京时间）"),button);
      return row;
    });
    $("codes").replaceChildren(...(rows.length ? rows : [node("p","当前没有待使用的授权码。","empty")]));
    $("panel").hidden = $("logout").hidden = false;
    $("login").hidden = true;
  }
  function refresh(completed = "") {
    return run("message", () => request("devices"), data => {
      render(data);
      text("message",completed || "列表已刷新。");
      $("message").className = "message success";
    }, false, completed ? completed + "列表未更新。" : "");
  }
  $("search").oninput = drawDevices;
  $("refresh").onclick = () => refresh();
  $("loginButton").onclick = () => {
    if (!$("retryLogout").hidden) return text("loginError","请先重试退出，或清除此站点的 Cookie 后刷新。");
    if ($("loginButton").disabled || pending || expired()) return;
    generation++;
    const value = $("token").value.trim();
    $("token").value = "";
    if (!validKey(value)) return text("loginError","请输入 64 位小写十六进制密钥。");
    token = value;
    touch();
    const attempt = generation, persist = $("remember").checked;
    $("token").disabled = $("remember").disabled = $("importKey").disabled = true;
    return run("loginError", async () => {
      // Until the response is confirmed, a Set-Cookie header may already have taken effect.
      if (persist) {
        try {
          await session("session","POST",token);
          if (attempt !== generation || !pending) throw 0;
        } catch (error) {
          if (error !== 401) $("retryLogout").hidden = false;
          throw error;
        }
        token = "";
        remembered = true;
        return request("devices");
      }
      const result = await request("devices");
      if (attempt !== generation || !pending) throw 0;
      // An interrupted discovery may have left a valid cookie from an older visit.
      try { await session("logout","POST"); }
      catch (error) { $("retryLogout").hidden = false; throw error; }
      return result;
    }, render).finally(() => {
      $("token").disabled = $("remember").disabled = $("importKey").disabled = false;
    });
  };
  $("token").onkeydown = event => { if (event.key === "Enter") $("loginButton").onclick(); };
  $("token").oninput = () => {generation++; text("loginError");};
  $("token").onpaste = event => {
    const value = event.clipboardData.getData("text").trim();
    if (/[\r\n]/.test(value)) {
      event.preventDefault();
      generation++;
      $("token").value = "";
      text("loginError","密钥中间不能包含换行。");
    }
  };
  $("importKey").onclick = () => $("file").click();
  $("file").onchange = async () => {
    const file = $("file").files[0];
    $("file").value = "";
    if (!file || pending || expired()) return;
    const attempt = ++generation;
    $("token").value = "";
    try {
      if (!file.name.endsWith(".key") || file.size > 4096) throw 0;
      const value = (await file.text()).trim();
      if (attempt !== generation || expired()) return;
      if (!validKey(value)) throw 0;
      $("token").value = value;
      text("loginError","密钥已导入，请点击登录。");
      $("loginButton").focus();
    } catch {
      if (attempt === generation) text("loginError","请选择只含 64 位小写十六进制密钥的 .key 文件。");
    }
  };

  function drawAccounts() {
    const input = $("accountSearch").value;
    const query = input.trim().toLowerCase();
    $("clearAccountSearch").hidden = !input;
    const rows = [];
    for (const [index,account] of accounts.entries()) {
      const name = account.label?.trim() || "账号 "+(index+1);
      if (!name.toLowerCase().includes(query) && !account.id.toLowerCase().includes(query)) continue;
      const entry = node("div","","account");
      const heading = node("div","","row accountHeading");
      heading.append(node("strong",name,"accountName"),
        node("span",account.label ? "序号 "+(index+1) : "无备注","accountIndex"));
      entry.append(heading,node("p",(account.enabled ? "已开启" : "已关闭")+" · 默认时间 "+account.time));
      for (const [day, value] of Object.entries(account.plans).sort()) {
        entry.append(node("div",day+"　"+(value === "skip" ? "跳过" : value)));
      }
      const full = node("details","");
      const code = node("code","");
      full.append(node("summary","核对匿名 ID"),code);
      full.ontoggle = () => { code.textContent = full.open ? account.id : ""; };
      entry.append(full);
      rows.push(entry);
    }
    $("accounts").replaceChildren(...rows);
    text("accountCount",!query ? "" : rows.length ? "匹配 "+rows.length+" 个账号" : "没有匹配的账号，请更换关键词。");
  }
  $("accountSearch").oninput = drawAccounts;
  $("clearAccountSearch").onclick = () => {
    $("accountSearch").value = "";
    drawAccounts();
    $("accountSearch").focus();
  };
  function showDetail({device,plan}) {
    selected = device;
    text("deviceId",device.id);
    text("info",(device.disabled ? "已禁用" : "已启用")+" · 最近联系（北京时间）"+time(device.lastSeen));
    $("note").value = device.note || "";
    text("toggle",device.disabled ? "恢复同步" : "禁用设备");
    accounts = plan?.accounts ?? [];
    text("plan",plan ? "自动签到总开关"+(plan.enabled ? "已开启" : "已关闭")+" · "+accounts.length+" 个账号 · 北京时间"
      : "设备尚未上传计划。");
    $("accountTools").hidden = !accounts.length;
    $("accountSearch").value = "";
    drawAccounts();
    $("detail").showModal();
  }
  $("saveNote").onclick = () => {
    const {id,stamp} = selected;
    const note = $("note").value.trim();
    return run("detailMessage", () => request("devices/"+id+"/note",{stamp,note}), () => {
      clearDetail();
      refresh("备注已保存。");
    },true);
  };
  const actions = {
    issue:["签发授权码","仅限新设备。ID 可用 1 至 48 位小写字母、数字和连字符。如已有有效授权码，请先撤销。"],
    revoke:["撤销授权码","此授权码将立即失效，无法再用于注册设备。"],
    disable:["禁用设备","暂停此设备的云端同步，保留云端计划和密钥。"],
    enable:["恢复同步","允许此设备再次同步云端计划。"],
    delete:["删除设备","将永久删除此设备的云端计划和密钥，不影响本地数据。此操作无法撤销。"],
    reset:["重置密钥","请先分别保存下面两枚新密钥。重置后旧密钥失效，云端计划保留。需在助手和 Agent 中更新密钥。"]
  };
  const hex = bytes => Array.from(bytes, b => b.toString(16).padStart(2,"0")).join("");
  const random = () => hex(crypto.getRandomValues(new Uint8Array(32)));
  const hash = async value => hex(new Uint8Array(await crypto.subtle.digest("SHA-256",new TextEncoder().encode(value))));
  function openAction(type,item) {
    if (pending || expired() || (!token && !remembered)) return;
    if (type === "reset" && !globalThis.crypto?.subtle)
      return text("detailMessage","当前环境不支持安全重置，请使用 HTTPS。");
    const [title,hint] = actions[type];
    operation = {type,item};
    $("newKeys").hidden = type !== "reset";
    $("issued").hidden = true;
    $("verify").hidden = $("submitAction").hidden = $("acknowledge").hidden = false;
    text("actionTitle",title);
    text("target",item?.id);
    text("impact",hint);
    text("confirmLabel",item ? "输入设备 ID 确认" : "新设备 ID");
    text("cancel","取消");
    text("submitAction","确认"+title);
    $("submitAction").className = ["revoke","disable","delete","reset"].includes(type) ? "danger" : "primary";
    if (type === "reset") {
      operation.keys = [random(),random()];
      [$("deviceKey").value,$("agentKey").value] = operation.keys;
    }
    $("action").showModal();
    $("confirmId").focus();
  }
  $("issue").onclick = () => openAction("issue");
  $("toggle").onclick = () => openAction(selected.disabled ? "enable" : "disable",selected);
  $("delete").onclick = () => openAction("delete",selected);
  $("reset").onclick = () => openAction("reset",selected);
  $("submitAction").onclick = () => {
    if (!operation || pending || expired() || $("submitAction").hidden) return;
    const {type,item,keys} = operation;
    const id = $("confirmId").value;
    if (!validId(id) || (item && item.id !== id)) return text("actionMessage","请准确输入设备 ID。");
    if (keys && !$("saved").checked) return text("actionMessage","请先保存两枚新密钥并勾选确认。");
    const current = operation;
    return run("actionMessage", async () => {
      if (type === "issue") return request("codes",{id});
      if (type === "revoke") return request("codes/"+id+"/revoke",{stamp:item.stamp});
      const body = {stamp:item.stamp};
      if (type === "delete" || keys) body.confirm = id;
      if (keys) {
        [body.deviceHash, body.agentHash] = await Promise.all(keys.map(hash));
        if (operation !== current || expired()) throw 0;
      }
      return request("devices/"+id+"/"+type,body);
    }, result => {
      if (type === "issue" || keys) {
        $("verify").hidden = $("submitAction").hidden = $("acknowledge").hidden = true;
        text("cancel","完成");
        text("target",id);
        text("actionTitle",keys ? "密钥已重置" : "授权码已签发");
        if (keys) text("impact","旧密钥已失效。关闭后无法再次查看新密钥。");
        else {
          $("issued").hidden = false;
          $("code").value = result.code;
          text("impact","请立即复制到助手中，仅显示一次。北京时间 "+time(result.expiresAt)+" 到期。");
        }
      } else clearAction();
      clearDetail();
      refresh(actions[type][0]+"成功。");
    },true);
  };
  for (const id of ["deviceKey","agentKey","code"]) {
    $(id+"Copy").onclick = async () => {
      if (expired()) return;
      const active = operation;
      try {
        await navigator.clipboard.writeText($(id).value);
        if (active === operation) text(id+"Copy","已复制");
      } catch {
        if (active === operation) {
          $(id).select();
          text("actionMessage","请手动复制已选中的内容。");
        }
      }
    };
  }
  for (const id of dialogs) {
    const close = () => {
      if (!pending && operation?.logout) return exit(errors[401]);
      if (!pending) (id === "action" ? clearAction : clearDetail)();
    };
    $(id).oncancel = event => { event.preventDefault(); close(); };
    if (id === "action") $("closeAction").onclick = $("cancel").onclick = close;
    else $("closeDetail").onclick = close;
  }
})();
`;

export const css = `
:root{font:15px/1.6 "Segoe UI","Microsoft YaHei",sans-serif;color:#132e52;background:#f4f8fc;--line:#dce6f0;--muted:#556b83;--blue:#1457cf;--green:#007a6a}
*{box-sizing:border-box}
[hidden]{display:none!important}
body,h1,h2,h3,p{margin:0}
h1{font-size:30px;letter-spacing:.02em}h2{font-size:21px}h3{margin:22px 0 8px;font-size:16px}
p,small{color:var(--muted)}small{display:block;font-size:13px}
code,.secret input{font:14px/1.55 Consolas,monospace;overflow-wrap:anywhere}
svg{flex:none;width:19px;height:19px;fill:none;stroke:currentColor;stroke-linecap:round;stroke-linejoin:round;stroke-width:1.8}
.wrap{width:min(1120px,92%);margin:auto}
.row,button,.mark,.art i{display:flex;align-items:center;gap:10px}
header{background:#fff;border-bottom:1px solid var(--line)}
header .wrap{height:72px}
.brand{font-size:18px}.mark{justify-content:center;background:var(--blue);color:white;border-radius:11px;width:38px;height:38px}
.mark svg{width:28px;height:28px}.sub{margin-left:8px;border-left:1px solid var(--line);padding-left:18px;color:var(--muted)}
#logout,#delete{margin-left:auto}
button,input{font:inherit;border-radius:9px;border:1px solid #cddaea;background:white;color:inherit;min-height:42px;padding:8px 14px;min-width:0}
button{font-size:14px;cursor:pointer;justify-content:center;white-space:nowrap;font-weight:600}
button:hover{border-color:#8ab1ef;color:var(--blue);background:#f3f8ff}
button:disabled{opacity:.6;cursor:progress}
.primary{background:var(--blue);color:white;border-color:transparent}
.primary:hover{color:white;background:#1149ad}
.danger{color:#b82f3d;background:#fff9f9;border-color:#f1c6ca}
.danger:hover{background:#fff1f2;border-color:#de7c84;color:#922238}
input{width:100%}input[type=checkbox]{width:18px;height:18px;min-height:auto;accent-color:var(--blue)}
:focus-visible{outline:3px solid #81b2fc;outline-offset:2px}
label{display:block;margin:18px 0 7px;font-size:14px;font-weight:600}
.message:not(:empty){padding:11px 14px;border-radius:9px;background:#fff4de;color:#80450c;margin:15px 0;overflow-wrap:anywhere}
.message.success:not(:empty){background:#e3f8f2;color:var(--green)}
.card,#login,.stats>div{background:white;border:1px solid var(--line);border-radius:17px;box-shadow:0 5px 15px #143c6606}
#login{display:grid;grid-template-columns:1fr 1fr;width:min(940px,100%);margin:clamp(36px,14vh,150px) auto 36px;overflow:hidden;box-shadow:0 22px 85px #1639640e}
.welcome,.access{padding:clamp(28px,4vw,56px);display:flex;flex-direction:column;justify-content:center}
.welcome{background:radial-gradient(ellipse at left top,#e0f9f4,transparent 70%),linear-gradient(135deg,#f4fbff,#e5efff);text-align:center}
.welcome p,.access p{margin-top:6px}
.art{position:relative;aspect-ratio:360/194;margin:0 auto 26px;width:min(100%,360px)}
.diagram{width:100%;height:100%;stroke:#93bbdc;stroke-width:1.25}
.diagram circle{fill:#1aa391;stroke:white;stroke-width:2}
.art i{position:absolute;transform:translate(-50%,-50%);width:15%;aspect-ratio:1;justify-content:center;border-radius:28%;background:white;color:var(--blue);box-shadow:0 12px 26px #376fb521}
.art i svg{width:58%;height:58%}
.art .mainIcon{width:28%;left:50%;top:34%;background:linear-gradient(135deg,#2b83ed,#1646c1);color:white;box-shadow:0 16px 30px #255cd340}
.art .left{left:21%;top:65%}.art .right{left:80%;top:65%}.art .bottom{left:50%;top:80%;background:#008577;color:white;width:12%}
.access h2{font-size:25px}
.access button,.access input{width:100%;min-height:48px}
.access button{margin-top:23px}
.access small{margin-top:16px}
.access .remember{align-self:flex-start;font-size:14px;cursor:pointer;color:#27446b;margin:14px 0 0}
.access .remember input[type=checkbox]{width:18px;height:18px;min-height:18px;flex:0 0 18px;margin:0;padding:0}
#importKey{border:1px dashed #8cafe0;color:var(--blue);background:#f6faff}
#panel{padding:38px 0 64px}
.title,.heading,.pairing{justify-content:space-between;flex-wrap:wrap}
.title p{margin-top:4px;overflow-wrap:anywhere}.title>div{min-width:0}
.stats{display:grid;grid-template-columns:repeat(3,1fr);gap:16px;margin:24px 0}
.stats>div{display:grid;grid-template-columns:auto 1fr;column-gap:16px;align-items:center;padding:20px 24px;font-size:14px;color:var(--muted)}
.stats strong{font-size:29px;color:#132e52;line-height:1.3}
.stats svg{grid-row:span 2;width:46px;height:46px;padding:11px;border-radius:13px;color:var(--blue);background:#edf4ff}
.stats div:nth-child(2) svg{color:var(--green);background:#def8f2}
.stats div:last-child svg{color:#855617;background:#fff4dc}
.card{margin-top:20px;overflow:hidden}
.heading,.entry,.legend,.foot{padding:18px 24px}
.heading h2{font-size:18px}
#search{max-width:320px}
.grid{display:grid;grid-template-columns:minmax(0,1.6fr) 1fr 1.5fr 1.2fr 88px;align-items:center;gap:12px}
.legend{background:#f5f8fc;font-size:13px;color:var(--muted);padding-block:11px}
.entry{border-top:1px solid #edf1f6;font-size:14px;overflow-wrap:anywhere}
.entry:hover{background:#fafdff}
.entry code,.identifier{font-size:16px;font-weight:600}
.badge{justify-self:start;padding:3px 11px;background:#e3f8f2;color:var(--green);border-radius:24px;font-size:13px}
.badge.off{color:#83541d;background:#fff2d7}
.link{border-color:transparent;color:var(--blue);background:transparent}
.legend span:last-child{text-align:center}
.empty{padding:30px 20px 40px;text-align:center}
dialog{width:min(560px,94%);max-height:92vh;max-width:none;padding:0;color:inherit;border:none;border-radius:18px;box-shadow:0 22px 80px #001c4940;overflow-wrap:anywhere}
dialog::backdrop{background:#0b244968}
dialog .heading{border-bottom:1px solid var(--line)}
dialog .heading button{padding:6px;min-height:32px;border:none}
.content{padding:20px 24px}
.identifier{display:block;margin-bottom:6px}.identifier:empty{display:none}
#accountTools .row{margin-top:12px}
#accountCount:not(:empty){margin-top:8px}
.account{padding:12px;background:#f5f8fc;border-radius:10px;margin-top:8px;font-size:14px}
.accountHeading{justify-content:space-between;align-items:flex-start;margin-bottom:4px}
.accountName{min-width:0;unicode-bidi:isolate;font-size:16px}
.accountIndex{flex:none;color:var(--blue);background:#e4efff;border-radius:6px;font-size:13px;padding:2px 8px}
.account summary{cursor:pointer;color:var(--blue);font-size:14px;padding-top:6px}
.account code{display:block;user-select:all;margin-top:5px;font-size:13px}
.foot{justify-content:flex-end;border-top:1px solid var(--line);flex-wrap:wrap}
@media(max-width:850px){
  #login{grid-template-columns:1fr;max-width:490px;margin-top:24px}
  .art{width:170px;margin-bottom:8px}.welcome,.access{padding:26px}
  .welcome h1,.access h2,h1{font-size:23px}
  .stats>div{padding:14px;display:block}.stats svg{display:none}.stats strong{display:block}
  .grid{grid-template-columns:minmax(0,1fr) auto;gap:9px}.legend{display:none}
  .time,.version{grid-column:1/-1}.time:before{content:"最近联系（北京时间）　"}.version:before{content:"已应用 / 云端版本　"}
  .badge,.link{justify-self:end}.link{grid-column:2;grid-row:4;padding:0;min-height:30px}.version{grid-row:4;grid-column:1}
}
@media(max-width:540px){
  body{font-size:14px}.sub{display:none}.brand{font-size:16px}.mark{width:32px;height:32px}header .wrap{height:60px}
  #panel{padding-top:22px}.title .row{width:100%}.title button{flex:1}
  .stats{gap:7px;margin:18px 0}.stats>div{padding:12px;font-size:13px}.stats strong{font-size:24px}
  .heading,.entry,.content,.foot{padding:15px}.foot{gap:6px}button{padding:8px 10px}
  #search{max-width:none}.time:before{content:"最近联系（北京） "}.pairing span{order:3;width:100%}
  .welcome{padding:16px}.welcome p{display:none}.access{padding:21px}.art{width:140px}
  input{font-size:16px}
  .account summary{padding-block:9px;margin-bottom:-6px}
}
`;
