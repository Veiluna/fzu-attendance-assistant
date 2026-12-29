import { sealAccount } from "./delivery.mjs";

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
  <b class="brand row"><span class="mark">${cloud}</span>福大晚点名助手</b><span class="sub">云端管理 · 2.0.3</span>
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
    <h1>云端设备管理</h1><p>管理设备授权、账号和同步计划。</p>
  </div>
  <div class="access">
    <h2>管理后台登录</h2>
    <p>导入密钥文件，或粘贴管理员或协作密钥。</p>
    <input type="file" accept=".key" id="file" hidden>
    <button id="importKey">${icon("M3 19V5h7l3 3h8v11H3M12 17v-6m-3 3 3-3 3 3")}导入 .key 文件</button>
    <label for="token">登录密钥</label>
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
    <div class="row panelButtons"><button id="manageAccess">协作权限</button><button id="refresh">${icon("M20 10a8 8 0 1 0 0 4M20 4v6h-6")}刷新</button>
    <button class="primary" id="issue">${icon("M4 12h16M12 4v16")}签发授权码</button></div>
  </div>
  <small id="freshness" role="status"></small>
  <p id="message" class="message" role="status"></p>
  <div class="stats">
    <button id="filterAll" aria-pressed="true">${device}<span>全部设备</span><strong id="total"></strong></button>
    <button id="filterActive" aria-pressed="false">${cloud}<span>允许同步</span><strong id="active"></strong></button>
    <button id="filterDisabled" aria-pressed="false">${icon("M12 3a9 9 0 1 1-.01 0M9 9v6m6-6v6")}<span>已禁用</span><strong id="disabled"></strong></button>
  </div>
  <section class="card">
    <div class="row heading"><h2>设备列表 <span id="deviceCount"></span></h2>
      <input type="search" id="search" aria-label="搜索设备 ID 或备注" placeholder="搜索设备 ID 或备注" autocomplete="off" spellcheck="false">
    </div>
    <div class="grid legend"><span>设备 ID / 备注</span><span>同步权限</span><span>最近联系（北京时间）</span><span>已应用 / 云端版本</span><span>操作</span></div>
    <div id="devices"></div>
  </section>
  <section class="card" id="codesPanel">
    <div class="row heading"><h2>待使用的授权码</h2><small>一次有效 · 签发后 15 分钟过期</small></div>
    <div id="codes"></div>
  </section>
</section>
</main>
<dialog id="detail" aria-labelledby="deviceTitle">
  <div class="row heading">
    <h2 id="deviceTitle">设备详情</h2>
    <button id="refreshPlan" aria-label="刷新同步状态">${icon("M20 10a8 8 0 1 0 0 4M20 4v6h-6")}刷新</button>
    <button id="closeDetail" aria-label="关闭详情">${close}</button>
  </div>
  <p id="detailMessage" class="message" role="status"></p>
  <div class="detailBody" id="detailBody">
    <aside>
      <code class="identifier" id="deviceId"></code>
      <p id="info"></p>
      <button id="historyButton">查看操作历史</button>
      <div id="notePanel"><label for="note">设备备注（最多 60 字）</label>
      <div class="noteEditor">
        <input id="note" maxlength="60" autocomplete="off" spellcheck="false" placeholder="请勿填写个人信息">
        <button id="saveNote">保存备注</button>
      </div></div>
      <section id="queuePanel" hidden>
        <h3>待接收 <span id="queueCount"></span></h3>
        <div id="queue"></div>
      </section>
      <section id="receiptPanel" hidden>
        <h3>接收回执</h3>
        <div id="receipts"></div>
      </section>
    </aside>
    <section class="plans">
      <div class="row planHeading">
        <h3>账号计划</h3>
        <button id="openBatch">批量排期</button>
        <button id="addAccount" class="primary">${icon("M4 12h16M12 4v16")}新增账号</button>
      </div>
      <p id="plan"></p><small id="syncState" role="status"></small>
      <p id="unavailable"></p>
      <section id="accountForm" hidden aria-label="新增账号">
        <p>请与电脑上的公钥指纹核对 <code id="fingerprint"></code></p>
        <label class="row verifyKey"><input id="verified" type="checkbox" autocomplete="off">我已确认指纹一致</label>
        <div class="fields">
          <div><label for="newLabel">昵称</label>
            <input id="newLabel" maxlength="80" autocomplete="off" spellcheck="false"></div>
          <div><label for="newTime">签到时间（北京时间）</label>
            <input id="newTime" type="time" min="21:00" max="23:59" autocomplete="off"></div>
          <div class="campus"><label for="newCampus">签到校区</label>
            <select id="newCampus" autocomplete="off"><option value="qishan">旗山校区</option><option value="tongpan">铜盘校区</option></select></div>
          <div><label for="newAccount">登录账号</label>
            <input id="newAccount" autocomplete="off" autocapitalize="none" spellcheck="false"></div>
          <div><label for="newPassword">密码</label>
            <div class="row"><input id="newPassword" type="password" autocomplete="off" autocapitalize="none" spellcheck="false">
              <button id="showPassword" aria-label="显示密码">显示</button></div></div>
        </div>
        <p>校区和账号一起加密发送。请在 24 小时内用 2.0.3 或更高版本接收。新账号默认关闭自动签到。</p>
        <div class="row actions"><button id="cancelAccount">取消</button><button id="saveAccount" class="primary">加密发送</button></div>
      </section>
      <div id="accountTools" hidden>
        <div class="row">
          <label for="accountSearch">昵称</label>
          <input type="search" id="accountSearch" autocomplete="off" autocapitalize="none" spellcheck="false">
          <button id="clearAccountSearch" aria-label="清除昵称搜索" hidden>清除</button>
        </div>
        <p id="accountCount" role="status"></p>
      </div>
      <div id="accounts"></div>
    </section>
  </div>
  <div class="row foot" id="deviceActions"><button id="toggle"></button><button id="reset">重置密钥</button><button id="delete" class="danger">删除设备</button></div>
</dialog>
<dialog id="accessDialog" aria-labelledby="accessTitle">
  <div class="row heading"><h2 id="accessTitle">协作权限</h2><button id="closeAccess" aria-label="关闭协作权限">${close}</button></div>
  <div class="content">
    <p>协作者可查看所有设备和匿名计划。计划管理员还能调整排期。两种权限都不能查看备注、尾号、接收记录和签到报告。</p>
    <label for="grantRole">协作密钥有效期 30 天</label>
    <div class="row"><select id="grantRole"><option value="viewer">只读</option><option value="planner">计划管理</option></select>
      <button class="primary" id="issueGrant">签发密钥</button></div>
    <div id="grantResult" hidden>${copyField("grantKey","仅显示一次，请妥善保存")}<small id="grantSummary"></small></div>
    <p id="grantMessage" class="message" role="status"></p>
    <h3>有效授权</h3><div id="grantList"></div>
  </div>
</dialog>
<dialog id="historyDialog" aria-labelledby="historyTitle">
  <div class="row heading"><h2 id="historyTitle">操作历史</h2><button id="closeHistory" aria-label="关闭操作历史">${close}</button></div>
  <div class="content"><p>近 30 天内最近 30 条变更，时间均为北京时间。仅记录云端变更，不代表电脑已执行。</p>
    <p id="historyMessage" class="message" role="status"></p><div id="historyList"></div></div>
</dialog>
<dialog id="batchDialog" aria-labelledby="batchTitle">
  <div class="row heading"><h2 id="batchTitle">批量排期</h2><button id="closeBatch" aria-label="关闭批量排期">${close}</button></div>
  <div class="content">
    <div class="row pickInfo"><strong>选择账号</strong><button id="pickAll" class="link">全选</button></div>
    <div id="batchTargets"></div>
    <div class="row settings">
      <div><label for="batchMode">签到方式</label><select id="batchMode"><option value="dates">仅指定日期</option><option value="daily">每日签到</option><option value="paused">暂停签到</option></select></div>
      <div id="repeatSlot"><label for="repeatTime">签到时间（北京）</label><input type="time" id="repeatTime" min="21:00" max="23:59"></div>
    </div>
    <label id="defaultsPanel" class="row verifyKey" hidden><input type="checkbox" id="changeDefaults" autocomplete="off">统一修改所选账号的默认时间</label>
    <div id="repeatFields">
      <div class="row settings"><div><label for="since">开始日期</label><input id="since" type="date"></div>
        <div><label for="until">截止日期（含）</label><input id="until" type="date"></div></div>
      <div class="row presets"><strong>每周重复</strong><button id="workdays">工作日</button><button id="weekend">周末</button><button id="everyDay">每天</button></div>
      <div class="calendar" id="weekChoices"></div>
      <details id="templatePanel"><summary>复用排期模板</summary>
        <p>模板保存星期、天数和时间。套用时从所选开始日期计算，最多保存 20 个。</p>
        <button id="saveTemplate">保存当前规则</button><div id="templateList"></div>
        <p class="message" role="status" id="templateMessage"></p>
      </details>
      <p id="daysHelp">点击日期可单独增减。调整重复规则或日期范围将重新生成。</p>
      <div id="repeatDates"></div>
      <label id="skipPanel" class="row verifyKey" hidden><input type="checkbox" id="overwriteSkips" autocomplete="off">覆盖已有跳过记录，让这些日期也执行签到</label>
    </div>
    <p id="repeatPreview" role="status"></p>
    <div id="batchImpact"></div>
    <p id="batchMessage" class="message" role="alert"></p>
  </div>
  <div class="row foot"><button id="cancelBatch">取消</button><button class="primary" id="commitBatch">保存排期</button></div>
</dialog>
<dialog id="editor" aria-labelledby="editorTitle">
  <div class="row heading"><h2 id="editorTitle">编辑签到计划</h2><button id="closeEditor" aria-label="关闭计划编辑">${close}</button></div>
  <div class="content">
    <strong id="editName"></strong><small id="editContext"></small>
    <div class="row settings">
      <div><label for="mode">签到方式</label><select id="mode"><option value="dates">仅指定日期</option><option value="daily">每日签到</option><option value="paused">暂停签到</option></select></div>
      <div><label for="defaultTime">默认时间</label><input id="defaultTime" type="time" min="21:00" max="23:59"></div>
    </div>
    <p id="modeHelp"></p>
    <div id="datesPanel">
      <div class="row monthBar"><button id="prevMonth" aria-label="上个月">‹</button><strong id="month" aria-live="polite"></strong><button id="nextMonth" aria-label="下个月">›</button></div>
      <div class="calendar week" aria-hidden="true"><span>一</span><span>二</span><span>三</span><span>四</span><span>五</span><span>六</span><span>日</span></div>
      <div id="calendar" class="calendar"></div>
      <div class="row pickInfo"><span id="picked" role="status"></span><button id="unpick" class="link">清空选择</button></div>
      <div class="row batch">
        <input id="batchTime" type="time" aria-label="所选日期签到时间" min="21:00" max="23:59">
        <button id="applyTime">应用时间</button><button id="removeDates"></button><button id="resetDates">恢复默认</button>
      </div>
    </div>
    <p id="preview" role="status"></p>
    <p class="message" id="editorMessage" role="alert"></p>
  </div>
  <div class="row foot"><button id="discard">取消</button><button class="primary" id="savePlan">保存计划</button></div>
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
  const encrypt = (${sealAccount.toString()});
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
  const safeText = value => typeof value === "string" &&
    !/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069\ud800-\udfff]/u.test(value);
  const validLabel = value => safeText(value) && value.trim().length > 0 && value.trim().length <= 80;
  const validTime = value => typeof value === "string" && /^2[1-3]:[0-5]\d$/.test(value);
  const validAccount = a => typeof a?.id === "string" && /^[a-f0-9]{32}$/i.test(a.id) &&
    typeof a.enabled === "boolean" && (a.label === undefined || validLabel(a.label)) &&
    (a.suffix === undefined || typeof a.suffix === "string" && /^[A-Za-z0-9]{4}$/.test(a.suffix)) &&
    validTime(a.time) && a.plans && typeof a.plans === "object" && !Array.isArray(a.plans) &&
    (a.scheduledDates === undefined || (Array.isArray(a.scheduledDates) && a.scheduledDates.length > 0 &&
      a.scheduledDates.every(day => typeof day === "string" && Object.hasOwn(a.plans,day) && a.plans[day] !== "skip")));
  const validDelivery = key => key && typeof key.kid === "string" && validKey(key.kid) &&
    typeof key.n === "string" && /^[A-Za-z0-9_-]{512}$/.test(key.n) && key.e === "AQAB";
  const validQueued = item => typeof item?.id === "string" && /^[a-f0-9]{32}$/.test(item.id) &&
    typeof item.expiresAt === "string" && Number.isFinite(Date.parse(item.expiresAt));
  const idle = 15 * 60 * 1000;
  let remembered = false, role="admin", refreshTimer, background, bulk;
  const roleNames={viewer:"只读",planner:"计划管理",admin:"管理员"};
  let token = "", devices = [], accounts = [], selected, operation, generation = 0, pending, timer, deadline;
  let deviceFilter = "filterAll", recipient, initialized = false, stale = false, queue = [];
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
    clearBatch();
    clearHistory();
    clearEditor();
    overview = null;
    reportRows=[];
    clearTimeout(reportTimer);
    unconfirmed = "";
    text("syncState");
    $("receipts").replaceChildren();
    $("receiptPanel").hidden = true;
    selected = recipient = null;
    initialized = stale = false;
    queue = [];
    clearDraft();
    $("queue").replaceChildren();
    $("queuePanel").hidden = true;
    for (const id of ["fingerprint","unavailable","queueCount"]) text(id);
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
    clearTimeout(refreshTimer);
    background?.abort();
    clearAccess();
    text("freshness");
    clearTimeout(timer);
    pending?.abort();
    pending = null;
    deadline = 0;
    remembered = false;
    $("remember").checked = false;
    token = "";
    devices = [];
    deviceFilter = "filterAll";
    text("deviceCount");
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
      clearAccess();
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
  document.addEventListener("visibilitychange", () => {
    updateReportDates();
    if (document.hidden && ($("newPassword").value || $("newAccount").value)) {
      clearCredentials();
      if (!pending && !stale) text("detailMessage","页面已隐藏，登录账号和密码已清空。");
    }
    expired();
  });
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
    403:"当前权限不足，请重新登录。",413:"计划过大，请减少日期或账号。",404:"记录不存在，请刷新列表。",409:"设备或授权码状态已变化，请刷新列表后重试。",
    503:"服务暂不可用，请稍后刷新。",
    encryption:"未能加密，账号未发送。请刷新并重新核对电脑指纹。"};
  async function request(path, data, controller=pending) {
    const headers = remembered ? {"X-Admin-Session":"1"} : {Authorization:"Bearer " + token};
    const options = { headers, signal:controller.signal, redirect:"error", cache:"no-store",
      referrerPolicy:"same-origin", credentials:remembered ? "same-origin" : "omit", mode:"same-origin" };
    if (data) {
      headers["Content-Type"] = "application/json";
      options.method = "POST";
      options.body = JSON.stringify(data);
    }
    const response = await fetch("/admin/api/" + path, options);
    if (!response.ok) throw response.status;
    const result = await response.json();
    if (path === "grants" && data) {
      if (!validKey(result.key) || !validId(result.id)) throw 0;
    } else if (!data && (path==="grants" || path==="templates" || path.endsWith("/history"))) {
      if (!Array.isArray(result[path.split("/").at(-1)])) throw 0;
    } else if (path === "devices") {
      if (!["viewer","planner",undefined].includes(result.role)) throw 0;
      if (!Array.isArray(result.devices) || !result.devices.every(validDevice) ||
          !Array.isArray(result.codes) || !result.codes.every(versioned)) throw 0;
    } else if (!data) {
      if ((result.role ?? "admin") !== role) throw 401;
      const {device,plan,pending:items = [],receipts = []} = result;
      if (!Array.isArray(items) || !items.every(validQueued) || !Array.isArray(receipts) || !receipts.every(validQueued)) throw 0;
      if (!validDevice(device) || path !== "devices/"+device.id ||
          !(plan === null || (typeof plan?.enabled === "boolean" &&
            Array.isArray(plan.accounts) && plan.accounts.every(validAccount)))) throw 0;
    } else if (path === "codes") {
      if (!validKey(result.code) || !Number.isFinite(Date.parse(result.expiresAt))) throw 0;
    } else if (result.ok !== true) throw 0;
    return result;
  }
  const uncertainWrite = status => ![400,401,403,404,409,413,"encryption"].includes(status);
  async function run(message, work, success, uncertain = false, completed = "") {
    if (pending || expired() || (!token && !remembered)) return;
    background?.abort();
    const controller = pending = new AbortController();
    $(message).className = "message working";
    const timeout = setTimeout(() => controller.abort(), 20000);
    text(message,"处理中…");
    $("loginButton").disabled = $("refresh").disabled = $("issue").disabled = true;
    updateControls();
    try {
      const value = await work();
      if (pending !== controller || expired()) return;
      text(message);
      pending = null;
      return success(value);
    } catch (status) {
      if (pending !== controller || expired()) return;
      if (status === 401 && message !== "loginError" && !operation?.keys) return exit(errors[401]);
      if (status === 401 && operation?.keys) {
        token = "";
        operation.logout = true;
        text("impact","管理员认证失效，请保存新密钥。关闭后需重新登录。");
      }
      $(message).className = "message";
      const unknown = uncertain && uncertainWrite(status);
      if (message === "batchMessage" && bulk && (unknown || [404,409].includes(status))) {
        bulk.locked=true;
        $("commitBatch").disabled=true;
        invalidatePlan();
      }
      if (message === "editorMessage" && draft && (unknown || [404,409].includes(status))) {
        draft.locked = true;
        $("savePlan").disabled = true;
        invalidatePlan();
      }
      const fail = unknown ? "未能确认操作结果，请关闭弹窗并刷新核对。" : errors[status] || "未能读取数据，请检查网络后重试。";
      if (message === "actionMessage" && (unknown || [401,404,409].includes(status))) {
        $("verify").hidden = $("submitAction").hidden = $("acknowledge").hidden = true;
        text("cancel","关闭");
      }
      text(message, message === "editorMessage" && status === 409 ? "计划已变化或已跨日。请关闭编辑，刷新同步状态后重新核对。"
        : status === 413 && message === "editorMessage" ? "计划过大，请减少日期后重试。" : operation?.keys && unknown
        ? "结果未知，请保留新密钥。在已启用设备上用新密钥验证绑定。核实前请勿再次重置。"
        : completed + fail);
      if (selected && message!=="templateMessage" && (unknown || status === 404 || status === 409)) {
        stale = true;
        const sending = unconfirmed ? "（编号 "+unconfirmed.slice(0,8)+"）" : "";
        text("detailMessage",unknown ? "未能确认操作结果"+sending+"，请刷新核对后再操作。" : "设备状态已变化，请刷新详情后核对。");
      }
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
      if (!pending) $("loginButton").disabled = $("refresh").disabled = $("issue").disabled = false;
      updateControls();
    }
  }
  function utcMillis(value) {
    if (typeof value!=="string" || !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{3})?Z$/.test(value)) return NaN;
    const ms=Date.parse(value);
    if (!Number.isFinite(ms) || new Date(ms).toISOString()!==value.replace(/(\d\d:\d\d:\d\d)Z$/,"$1.000Z")) return NaN;
    return ms;
  }
  function time(value) {
    const ms=utcMillis(value);
    if (!Number.isFinite(ms)) return "暂无记录";
    return new Date(ms + 28800000).toISOString().slice(0,19).replace("T"," ");
  }
  function contact(device) {
    if (device.disabled) return "已禁用同步";
    const minutes=Math.floor((Date.now()-utcMillis(device.lastSeen))/60000);
    if (!Number.isFinite(minutes) || minutes < -1) return "联系状态未知";
    if (minutes < 3) return "近期在线";
    if (minutes < 60) return "可能离线 · "+minutes+" 分钟";
    const elapsed=minutes < 1440 ? Math.floor(minutes/60)+" 小时" : Math.floor(minutes/1440)+" 天";
    return "长时间未联系 · "+elapsed;
  }
  function canRefresh() {
    return !document.hidden && !$("panel").hidden && !pending && !operation && !draft && !bulk &&
      !stale && !$("historyDialog").open && !$("accessDialog").open && !unsaved() &&
      (!selected || $("accountForm").hidden) && !expired();
  }
  function scheduleRefresh() {
    clearTimeout(refreshTimer);
    if (!$("panel").hidden) refreshTimer=setTimeout(poll,30000);
  }
  async function poll() {
    updateReportDates();
    if (!canRefresh()) return scheduleRefresh();
    const controller=background=new AbortController(), target=selected;
    const timeout=setTimeout(()=>controller.abort(),15000);
    try {
      const result=await request(target ? "devices/"+target.id : "devices",undefined,controller);
      if (controller.signal.aborted || !canRefresh() || selected!==target) return;
      if (target) showDetail(result);
      else render(result);
    } catch (status) {
      if (background===controller && !controller.signal.aborted && status===401) return exit(errors[401]);
      if (background===controller && !pending) text("freshness","自动刷新未完成，上次数据可能已变化。");
    } finally {
      clearTimeout(timeout);
      if (background===controller) background=null;
      scheduleRefresh();
    }
  }
  function drawDevices() {
    const query = $("search").value.trim().toLowerCase();
    for (const name of ["filterAll","filterActive","filterDisabled"]) $(name).setAttribute("aria-pressed",String(deviceFilter === name));
    const rows = devices.filter(d => (deviceFilter === "filterAll" || d.disabled === (deviceFilter === "filterDisabled")) &&
      (d.id+" "+d.note).toLowerCase().includes(query)).map(d => {
      const row = node("div","","grid entry");
      const title = node("div","");
      title.append(node("code",d.id),node("small",d.note || "未填写备注"));
      const detail = node("button","查看详情","link");
      detail.onclick = () => run("message", () => request("devices/"+d.id), showDetail);
      const status = node("span",d.disabled ? "已禁用" : "已启用", d.disabled ? "badge off" : "badge");
      const version = node("span",(d.appliedRevision ?? "未知")+" / "+(d.revision ?? "未知"),"version");
      if (!d.disabled && Number.isSafeInteger(d.appliedRevision) && Number.isSafeInteger(d.revision) && d.revision > 0) {
        if (d.appliedRevision > d.revision) version.append(node("small","同步异常","lag"));
        if (d.appliedRevision < d.revision) version.append(node("small","等待应用","lag"));
        if (d.appliedRevision === d.revision) version.append(node("small","版本一致","synced"));
      }
      const seen=node("span",time(d.lastSeen),"time");
      seen.append(node("small",contact(d)));
      row.append(title,status,seen,version,detail);
      return row;
    });
    text("deviceCount",rows.length+" / "+devices.length);
    $("devices").replaceChildren(...(rows.length ? rows : [node("p",query || devices.length ? "没有匹配的设备，请更换关键词。" : "暂无设备。签发授权码后，在助手中注册新设备。","empty")]));
  }
  function updateDevices() {
    text("total",devices.length);
    text("active",devices.filter(d => d.disabled === false).length);
    text("disabled",devices.filter(d => d.disabled === true).length);
    drawDevices();
  }
  function render(result) {
    role = result.role ?? "admin";
    for (const id of ["issue","manageAccess","codesPanel","historyButton","addAccount","notePanel","deviceActions","unavailable"])
      $(id).hidden=role!=="admin";
    text("freshness",roleNames[role]+" · 每 30 秒自动刷新，编辑时暂停 · 最近更新 "+time(new Date().toISOString()).slice(11));
    devices = result.devices;
    updateDevices();
    const rows = result.codes.map(c => {
      const row = node("div","","row entry pairing");
      const button = node("button","撤销","danger");
      button.onclick = () => openAction("revoke",c);
      row.append(node("code",c.id),node("span",time(c.expiresAt)+" 到期（北京时间）"),button);
      return row;
    });
    $("codes").replaceChildren(...(rows.length ? rows : [node("p","当前没有待使用的授权码。","empty")]));
    $("panel").hidden = $("logout").hidden = false;
    if (!$("login").hidden) document.documentElement?.scrollTo(0,0);
    $("login").hidden = true;
    scheduleRefresh();
  }
  function refresh(completed = "") {
    return run("message", () => request("devices"), data => {
      render(data);
      text("message",completed || "列表已刷新。");
      $("message").className = "message success";
    }, false, completed ? completed + "列表未更新。" : "");
  }
  for (const name of ["filterAll","filterActive","filterDisabled"]) {
    $(name).onclick = () => { deviceFilter = name; drawDevices(); };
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
    reportRows=[];
    const input = $("accountSearch").value;
    const query = input.trim().toLowerCase();
    $("clearAccountSearch").hidden = !input;
    const rows = [];
    for (const [index,account] of accounts.entries()) {
      const name = account.label?.trim() || "账号 "+(index+1);
      if (query && !account.label?.trim().toLowerCase().includes(query)) continue;
      const entry = node("div","","account");
      const heading = node("div","","row accountHeading");
      heading.append(node("strong",name,"accountName"),
        node("span",account.label ? "序号 "+(index+1) : "无昵称","accountIndex"));
      const mode = account.scheduledDates ? "仅指定日期 · "+(account.enabled ? "今日启用" : "今日关闭")
        : (account.enabled ? "已开启" : "已关闭");
      const line = node("div","","row schedule");
      if (account.suffix) line.append(node("code","•••• "+account.suffix,"suffix"));
      line.append(node("span",mode,account.enabled ? "badge" : "badge off"),
        node("span","默认 "+account.time));
      entry.append(heading,line);
      for (const [day, value] of Object.entries(account.plans).sort()) {
        const note = account.scheduledDates?.includes(day) ? " · 当日启用" :
          value !== "skip" && (account.scheduledDates || !account.enabled) ? " · 仅保留时间" : "";
        entry.append(node("div",day+"　"+(value === "skip" ? "跳过" : value)+note));
      }
      if (role==="admin" && overview?.today) {
        const item=overview.report?.day===overview.today && overview.report.items.find(i=>i.id===account.id.toLowerCase());
        const labels=new Map([["ALREADY_TODAY","当日已签到"],["ALREADY","已有记录，日期待核对"],["PROCESSING","处理中"],
          ["SUBMIT_PENDING","已提交，处理中"],["SUBMITTED","本次提交成功"],["SUBMIT_UNCONFIRMED","提交未确认"],
          ["NOT_OPEN","签到尚未开放"],["ENDED","签到已结束"],["NO_PLAN","未取得计划"],
          ["CHECK_FAILED","签到条件未满足"],["PREPARE_ERROR","本机准备失败"],
          ["AMBIGUOUS","结果不明确"],["FAILED","失败"],["TIMEOUT","超时"],["AUTH_REQUIRED","需登录"],["UNKNOWN","结果未知"]]);
        const status=node("small","","report");
        const caption=item ? overview.today+" "+item.at+" · "+(labels.get(item.code)??"结果未知") : overview.today+" 暂无上报";
        reportRows.push({node:status,day:overview.today,text:caption});
        entry.append(status);
      }
      if (role!=="viewer" && overview?.today && !selected.disabled && !overview.confirming) {
        const edit = node("button","编辑计划","editButton");
        edit.onclick = () => openEditor(account,name,index);
        entry.append(edit);
      }
      const full = node("details","");
      const code = node("code","");
      full.append(node("summary","核对匿名 ID"),code);
      full.ontoggle = () => { code.textContent = full.open ? account.id : ""; };
      entry.append(full);
      rows.push(entry);
    }
    updateReportDates();
    $("accounts").replaceChildren(...rows);
    text("accountCount",!query ? "" : rows.length ? "匹配 "+rows.length+" 个账号" : "没有匹配的账号，请更换关键词。");
  }
  $("accountSearch").oninput = drawAccounts;
  $("clearAccountSearch").onclick = () => {
    $("accountSearch").value = "";
    drawAccounts();
    $("accountSearch").focus();
  };
  let overview, draft, unconfirmed = "", reportTimer, reportRows=[];
  function updateReportDates() {
    clearTimeout(reportTimer);
    if (!reportRows.length) return;
    const beijing=Date.now()+28800000;
    const day=new Date(beijing).toISOString().slice(0,10);
    for (const row of reportRows) row.node.textContent=row.text+(row.day===day?"":" · 已过时，请刷新");
    reportTimer=setTimeout(updateReportDates,86400000-beijing%86400000+5);
  }
  function hidePassword(hidden) {
    $("newPassword").type = hidden ? "password" : "text";
    text("showPassword",hidden ? "显示" : "隐藏");
    $("showPassword").setAttribute("aria-label",hidden ? "显示密码" : "隐藏密码");
  }
  function clearCredentials() {
    $("newPassword").value = $("newAccount").value = "";
    hidePassword(true);
  }
  function clearDraft() {
    clearCredentials();
    $("accountForm").hidden = true;
    $("newLabel").value = "";
    $("newTime").value = "21:05";
    $("newCampus").value = "qishan";
    $("verified").checked = false;
  }
  const draftChanged = () => !$("accountForm").hidden &&
    ($("newLabel").value || $("newTime").value !== "21:05" || $("newCampus").value !== "qishan" || $("newAccount").value || $("newPassword").value);
  const noteChanged = () => selected && $("note").value !== selected.note;
  const unsaved = () => noteChanged() || draftChanged();

  function updateControls() {
    if (!selected) return;
    const locked = !!pending || stale;
    const unavailable = selected.disabled ? "恢复设备同步后可新增账号。" :
      !initialized || !recipient ? "请将电脑端升级至 2.0.3 或更高版本，在「云端同步」勾选「接收加密账号」并同步。" :
      queue.length >= 20 ? "已有 20 个账号待接收，请先接收或撤销。" : "";
    text("unavailable",unavailable);
    for (const id of ["newLabel","newTime","newCampus","verified","newAccount","newPassword","showPassword","note",
      "refreshPlan","cancelAccount","closeDetail"]) $(id).disabled = !!pending;
    for (const id of ["toggle","delete","reset"]) $(id).disabled = locked;
    $("openBatch").hidden = role==="viewer" || !accounts.length || !overview?.today;
    $("openBatch").disabled = locked || selected.disabled || !!overview?.confirming;
    $("saveNote").disabled = locked || !noteChanged();
    $("saveAccount").disabled = locked || !!unavailable;
    $("addAccount").disabled = locked || !!unavailable || !$("accountForm").hidden;
    for (const row of $("queue").children) row.lastElementChild.disabled = locked;
  }
  function drawQueue() {
    $("queuePanel").hidden = !queue.length;
    text("queueCount",queue.length);
    const rows = queue.map(item => {
      const entry = node("div","","row queued");
      const summary = node("div","");
      summary.append(node("code","编号 "+item.id.slice(0,8)),node("small",time(item.expiresAt).slice(5,16)+" 到期（北京）"));
      const undo = node("button","撤销","danger");
      undo.onclick = () => {
        if (!queue.includes(item) || stale || pending || expired()) return;
        if (!window.confirm("撤销待接收的账号 "+item.id.slice(0,8)+"？若电脑已取走，撤销无法远程删除电脑上的账号。")) return;
        return writeDetail("cancel-account",{id:item.id},"已撤销。");
      };
      entry.append(summary,undo);
      return entry;
    });
    $("queue").replaceChildren(...rows);
  }
  function drawReceipts(receipts) {
    $("receiptPanel").hidden = !receipts.length;
    const labels = new Map([["added","已添加"],["duplicate","重复未覆盖"],["rejected","接收失败"],["expired","已过期"]]);
    $("receipts").replaceChildren(...receipts.map(item => {
      const row = node("div","","row receipt");
      row.append(node("code","编号 "+item.id.slice(0,8)),
        node("span",labels.get(item.result) || "结果未知",item.result === "added" ? "badge" : "badge off"));
      return row;
    }));
  }
  function showDetail(result) {
    overview = result;
    const {device,plan,pending:items = [],deliveryKey,today,awaitingSync,confirming} = result;
    const first = !selected;
    const edited = noteChanged();
    const noteConflict = edited && device.note !== selected.note && device.note !== $("note").value;
    const next = validDelivery(deliveryKey) ? deliveryKey : null;
    const changed = !first && (recipient?.kid !== next?.kid || recipient?.n !== next?.n);
    if (first) clearDraft();
    if (changed || device.disabled || !plan) {
      clearCredentials();
      $("verified").checked = false;
    }
    selected = device;
    recipient = next;
    initialized = !!plan;
    queue = items;
    stale = false;
    devices = devices.map(d => d.id === device.id ? device : d);
    updateDevices();
    const known = Number.isSafeInteger(device.revision) && Number.isSafeInteger(device.appliedRevision);
    const sync = device.disabled ? "已禁用同步" : confirming ? "设备编辑待确认" : awaitingSync ? "跨日开关待同步"
      : !known || !today || !plan ? "同步状态未知" : device.appliedRevision > device.revision ? "同步异常，请核对版本"
      : device.revision === device.appliedRevision ? "设备已应用" : "待设备同步";
    text("syncState",sync+" · 设备 "+(device.appliedRevision ?? "未知")+" / 云端 "+(device.revision ?? "未知")+" · 仅表示计划同步");
    text("deviceId",device.id);
    text("info",(device.disabled ? "已禁用" : "已启用")+" · 最近联系（北京时间）");
    $("info").append(node("span",time(device.lastSeen)),node("small",contact(device)));
    if (!edited) $("note").value = device.note;
    text("toggle",device.disabled ? "恢复同步" : "禁用设备");
    text("fingerprint",recipient?.kid.slice(0,16) || "不可用");
    accounts = plan?.accounts ?? [];
    text("plan",plan ? "自动签到总开关"+(plan.enabled ? "已开启" : "已关闭")+" · "+accounts.length+" 个账号 · 北京时间"
      : "设备尚未上传计划。");
    $("accountTools").hidden = !accounts.length || role!=="admin";
    if (first) $("accountSearch").value = "";
    drawAccounts();
    drawQueue();
    drawReceipts(result.receipts ?? []);
    updateControls();
    if (first) {
      $("detail").showModal();
      $("detailBody").scrollTop = 0;
    }
    const uncertain = unconfirmed && ![...items,...(result.receipts ?? [])].some(item => item.id === unconfirmed);
    const check = uncertain ? "未查到编号 "+unconfirmed.slice(0,8)+"，请核对目标电脑后再发送。" : "";
    unconfirmed = "";
    return [check,changed ? "接收密钥已变化，请重新核对指纹。" : "",
      noteConflict ? "云端备注已更改为「"+device.note+"」，已保留你的草稿。" : ""].join(" ").trim();
  }
  function reloadDetail(completed = "") {
    if (!selected || pending || expired()) return;
    return run("detailMessage",() => request("devices/"+selected.id), result => {
      const warning = showDetail(result);
      $("detailMessage").className = warning ? "message" : "message success";
      text("detailMessage",completed + (warning || (completed ? "" : "详情已刷新。")));
    },false,completed ? completed+"请刷新详情核对。" : "");
  }
  function writeDetail(action,data,completed) {
    if (!selected || pending || stale || expired()) return;
    const {id,stamp} = selected;
    const key = recipient;
    return run("detailMessage",async () => {
      let body = data;
      if (action === "accounts") {
        const controller = pending;
        clearCredentials();
        try {
          const {id:deliveryId,kid,envelope} = await encrypt(key,id,data);
          body = {id:deliveryId,kid,envelope,format:2};
        }
        catch { throw "encryption"; }
        if (controller !== pending || controller.signal.aborted || expired() || selected?.id !== id) throw "encryption";
        completed += "编号 "+body.id.slice(0,8)+"。";
        try { return await request("devices/"+id+"/accounts",{stamp,...body}); }
        catch (status) {
          if (pending === controller && uncertainWrite(status)) unconfirmed = body.id;
          throw status;
        }
      }
      return request("devices/"+id+"/"+action,{stamp,...body});
    },() => {
      stale = true;
      if (action === "accounts") clearDraft();
      if (action === "note") selected = {...selected,note:$("note").value};
      return reloadDetail(completed);
    },true);
  }
  $("refreshPlan").onclick = () => reloadDetail();
  $("note").oninput = updateControls;
  $("saveNote").onclick = () => {
    if (noteChanged()) return writeDetail("note",{note:$("note").value.trim()},"备注已保存。");
  };
  $("showPassword").onclick = () => hidePassword($("newPassword").type === "text");
  $("addAccount").onclick = () => {
    if (!selected || expired() || $("addAccount").disabled) return;
    $("accountForm").hidden = false;
    updateControls();
    $("newLabel").focus();
  };
  $("cancelAccount").onclick = () => {
    if (pending || draftChanged() && !window.confirm("放弃本次新增账号的内容？")) return;
    clearDraft();
    updateControls();
    $("addAccount").focus();
  };
  function invalid(field,message) {
    $("detailMessage").className = "message";
    text("detailMessage",message);
    $(field).focus();
  }
  $("saveAccount").onclick = () => {
    if (!selected || expired() || $("saveAccount").disabled || $("accountForm").hidden) return;
    const label = $("newLabel").value.trim(), account = $("newAccount").value.trim();
    const password = $("newPassword").value, time = $("newTime").value;
    if (!validLabel($("newLabel").value) || /^\d{5,}$|[0-9a-f]{64}/i.test(label))
      return invalid("newLabel","请输入 1–80 字的昵称，避免使用账号或密钥。");
    if (!safeText($("newAccount").value) || !account || account.length > 120)
      return invalid("newAccount","请输入 1–120 字的登录账号。");
    if (!safeText(password) || !password || password.length > 256)
      return invalid("newPassword","请输入 1–256 字的密码。");
    if (label.toLowerCase().includes(account.toLowerCase()) || label.includes(password))
      return invalid("newLabel","昵称不能包含登录账号或密码。");
    if (!validTime(time)) return invalid("newTime","请选择 21:00–23:59 的北京时间。");
    const campus = $("newCampus").value;
    if (campus !== "qishan" && campus !== "tongpan") return invalid("newCampus","请选择签到校区。");
    if (!$("verified").checked) return invalid("verified","请先核对电脑上的公钥指纹。");
    return writeDetail("accounts",{label,account,password,time,campus},"已加密发送，等待电脑接收。");
  };
  function invalidatePlan() {
    stale = true;
    accounts = [];
    $("accountTools").hidden = true;
    drawAccounts();
    text("plan");
    text("syncState","同步状态待核实，请刷新同步状态。");
    devices = devices.map(d => d.id === selected.id ? {...d,appliedRevision:null,revision:null} : d);
    drawDevices();
  }
  function clearEditor() {
    draft = null;
    for (const id of ["editName","editContext","month","picked","preview","editorMessage","modeHelp"]) text(id);
    $("calendar").replaceChildren();
    $("batchTime").value = $("defaultTime").value = "";
    $("editor").close();
  }
  function openEditor(a,name,index) {
    if (pending || expired() || !selected || stale || !accounts.includes(a)) return;
    const today = overview.today;
    draft = {id:a.id, month:today.slice(0,7), today, dates:new Set(a.scheduledDates),
      plans:{...a.plans}, picks:new Set(), locked:false};
    lockFields(false);
    text("editName",name+" · 序号 "+(index+1));
    text("editContext",selected.id+" · 北京时间 "+today+" · 可用时间 21:00–23:59"+
      (overview.canEditTime === true ? "" : "。修改默认时间前，请先升级电脑端至 1.6.0 并同步。"));
    $("mode").value = a.scheduledDates ? "dates" : a.enabled ? "daily" : "paused";
    $("defaultTime").value = $("batchTime").value = a.time;
    paint();
    $("editor").showModal();
  }
  function paint() {
    const {month,today,picks,dates,plans,locked} = draft;
    const daily = $("mode").value === "daily", paused = $("mode").value === "paused";
    $("datesPanel").hidden = paused;
    text("modeHelp",daily ? "每天按默认时间执行。可选中日期改时间、跳过或恢复默认。"
      : paused ? "保存后停止自动签到，清除指定日期授权，保留日期时间和跳过记录。"
      : "选中日期后点「应用时间」。绿色为已安排，蓝色为选中。最后一天结束后自动关闭。");
    text("month",month.replace("-"," 年 ")+" 月");
    $("prevMonth").disabled = month <= today.slice(0,7);
    $("nextMonth").disabled = month === "9999-12";
    const first = new Date(month+"-01T00:00:00Z");
    const cells = Array.from({length:(first.getUTCDay()+6)%7},()=>node("span",""));
    const count = new Date(Date.UTC(first.getUTCFullYear(),first.getUTCMonth()+1,0)).getUTCDate();
    for (let number=1;number<=count;number++) {
      const day = month+"-"+String(number).padStart(2,"0");
      const past = day < today, picked = picks.has(day), skip = daily && plans[day] === "skip";
      const active = !past && !paused && (daily ? !skip : dates.has(day));
      const value = past ? "" : skip ? "跳过" : active ? plans[day] || $("defaultTime").value : "";
      const cell = node("button",String(number),(active ? "planned " : "")+(picked ? "picked" : ""));
      cell.disabled = past;
      cell.setAttribute("aria-label",day+" "+(past ? "已过期" : value || "未安排"));
      cell.setAttribute("aria-pressed",String(picked));
      if (day === today) cell.setAttribute("aria-current","date");
      cell.append(node("small",value));
      cell.onclick = () => {
        if (pending || past || !draft || expired()) return;
        if (picked) picks.delete(day); else picks.add(day);
        paint();
        $("calendar").children[cells.indexOf(cell)].focus();
      };
      cells.push(cell);
    }
    $("calendar").replaceChildren(...cells);
    text("picked",picks.size ? "已选 "+picks.size+" 天"+([...picks].some(day=>!day.startsWith(month)) ? "（含其他月份）" : "") : "点击日期可多选，支持跨月");
    text("removeDates",daily ? "跳过" : "取消安排");
    $("resetDates").hidden = !daily;
    for (const id of ["applyTime","removeDates","resetDates","unpick"]) $(id).disabled = !picks.size;
    const ordered = [...dates].sort();
    const summary = paused ? "暂停签到" : daily ? "每日签到 · 默认 "+$("defaultTime").value
      : dates.size ? "仅签 "+dates.size+" 天 · "+ordered.map(d=>d.slice(2)+" "+plans[d]).join("、") : "尚未安排日期";
    text("preview",summary+(overview.plan.enabled ? "" : " · 总开关关闭，计划不会执行"));
    $("savePlan").disabled = locked || !!picks.size || (!paused && !daily && !dates.size);
    if (!locked) text("editorMessage",picks.size ? "所选日期还未应用，请先处理或清空选择。" : "");
  }
  function shiftMonth(n) {
    if (!draft || pending || expired()) return;
    const cursor = new Date(draft.month+"-01T00:00:00Z");
    cursor.setUTCMonth(cursor.getUTCMonth()+n);
    const month = cursor.toISOString().slice(0,7);
    if (month < draft.today.slice(0,7)) return;
    draft.month = month;
    paint();
  }
  $("prevMonth").onclick = () => shiftMonth(-1);
  $("nextMonth").onclick = () => shiftMonth(1);
  $("mode").onchange = $("defaultTime").onchange = () => {
    if (!draft || pending || expired()) return;
    draft.dirty = true;
    if ($("mode").value === "paused") draft.picks.clear();
    paint();
  };
  $("unpick").onclick = () => { if (draft && !pending) { draft.picks.clear(); paint(); } };
  function batch(action) {
    if (!draft || pending || expired() || !draft.picks.size || draft.locked) return;
    const daily = $("mode").value === "daily", value = $("batchTime").value;
    if (action === "set" && !validTime(value)) return text("editorMessage","请填写 21:00 至 23:59 的签到时间。");
    draft.dirty = true;
    for (const day of draft.picks) {
      if (action === "set") {
        draft.plans[day] = value;
        if (!daily) draft.dates.add(day);
      } else if (daily) {
        draft.dates.delete(day);
        if (action === "remove") draft.plans[day] = "skip";
        else delete draft.plans[day];
      } else if (draft.dates.delete(day)) {
        delete draft.plans[day];
      }
    }
    if (!daily && !draft.dates.size) $("mode").value = "paused";
    draft.picks.clear();
    paint();
  }
  $("applyTime").onclick = () => batch("set");
  $("removeDates").onclick = () => batch("remove");
  $("resetDates").onclick = () => batch("reset");
  function lockFields(locked) {
    for (const id of ["mode","batchTime","savePlan"]) $(id).disabled = locked;
    $("defaultTime").disabled = locked || overview?.canEditTime !== true;
  }
  $("savePlan").onclick = () => {
    if (!draft || pending || expired() || draft.locked || $("savePlan").disabled) return;
    const mode = $("mode").value, time = $("defaultTime").value;
    if (!validTime(time)) return text("editorMessage","默认时间应为 21:00 至 23:59。");
    const body = {stamp:selected.stamp,today:draft.today,accountId:draft.id,mode,time,plans:draft.plans,
      scheduledDates:mode === "dates" ? [...draft.dates].sort() : []};
    const editing = draft;
    lockFields(true);
    return run("editorMessage",()=>request("devices/"+selected.id+"/plan",body),()=>{
      clearEditor();
      invalidatePlan();
      return reloadDetail("已保存到云端。");
    },true).finally(()=>{ if (draft === editing && !editing.locked) lockFields(false); });
  };
  $("discard").onclick = $("closeEditor").onclick = () => {
    if (pending || !draft) return;
    if ((draft.dirty || draft.picks.size) && !window.confirm("放弃本次计划修改？")) return;
    clearEditor();
  };
  $("editor").oncancel = event => { event.preventDefault(); $("closeEditor").onclick(); };

  function clearAccess() {
    $("grantKey").value="";
    text("grantKeyCopy","复制");
    text("grantSummary");
    text("grantMessage");
    $("grantResult").hidden=true;
    $("grantList").replaceChildren();
    $("accessDialog").close();
  }
  function grants() {
    return run("grantMessage",()=>request("grants"),({grants:list})=>{
      const rows=list.map(item=>{
        const entry=node("div","","row receipt");
        const info=node("div",roleNames[item.role]+" · "+item.id.slice(0,8));
        info.append(node("small",time(item.expiresAt)+" 到期（北京）"));
        const revoke=node("button","撤销","danger");
        revoke.onclick=()=>{
          if (pending || !window.confirm("撤销 "+item.id.slice(0,8)+" 并立即结束该密钥的全部会话？")) return;
          return run("grantMessage",()=>request("grants/"+item.id+"/revoke",{}),()=>{
            $("grantKey").value="";
            $("grantResult").hidden=true;
            return grants();
          },true);
        };
        entry.append(info,revoke);
        return entry;
      });
      $("grantList").replaceChildren(...(rows.length ? rows : [node("small","暂无协作授权。")]));
    });
  }
  $("manageAccess").onclick=()=>{
    if (pending || expired() || role!=="admin") return;
    $("grantRole").value="viewer";
    $("accessDialog").showModal();
    return grants();
  };
  $("issueGrant").onclick=()=>{
    const chosen=$("grantRole").value;
    if (pending || role!=="admin" || !window.confirm("签发适用于全部设备的「"+roleNames[chosen]+"」密钥？新密钥仅显示一次。")) return;
    return run("grantMessage",()=>request("grants",{role:chosen}),item=>{
      $("grantResult").hidden=false;
      $("grantKey").value=item.key;
      text("grantKeyCopy","复制");
      text("grantSummary",roleNames[chosen]+" · "+item.id.slice(0,8)+" · "+time(item.expiresAt)+" 到期（北京）");
      return grants();
    },true);
  };
  $("grantKeyCopy").onclick=async()=>{
    const value=$("grantKey").value;
    if (expired() || !value) return;
    try {
      await navigator.clipboard.writeText(value);
      if ($("grantKey").value===value) text("grantKeyCopy","已复制");
    } catch {
      if ($("grantKey").value===value) $("grantKey").select();
    }
  };
  $("closeAccess").onclick=()=>{ if (!pending) clearAccess(); };
  $("accessDialog").oncancel=e=>{ e.preventDefault(); $("closeAccess").onclick(); };

  function clearHistory() {
    $("historyList").replaceChildren();
    text("historyMessage");
    $("historyDialog").close();
  }
  function historicalPlan(title,plan) {
    const box=node("div","","historic");
    box.append(node("strong",title));
    if (!plan) box.append(node("p","尚无计划"));
    else {
      box.append(node("p","总开关"+(plan.enabled?"开启":"关闭")));
      for (const a of plan.accounts) {
        const mode=a.dates?"仅指定日期":a.enabled?"每日":"暂停";
        const dates=Object.entries(a.plans).map(([d,v])=>d+" "+(v==="skip"?"跳过":v)+(a.dates?.includes(d)?" 启用":""));
        box.append(node("p",a.key+" · "+mode+" · 默认 "+a.time),node("small",dates.join("、")));
      }
    }
    return box;
  }
  $("historyButton").onclick=()=>{
    if (pending || expired() || !selected || role!=="admin") return;
    $("historyDialog").showModal();
    return run("historyMessage",()=>request("devices/"+selected.id+"/history"),({history})=>{
      const names={plan:"计划版本",note:"修改设备备注",enable:"恢复同步",disable:"禁用同步",rotate:"更换密钥",delivery:"收件箱变更"};
      const rows=history.map(item=>{
        const box=node(item.kind==="plan"?"details":"div","","historyRow");
        const name=(names[item.kind]??"设备变更")+(item.revision?" "+item.revision:"");
        box.append(node(item.kind==="plan"?"summary":"p",time(item.at)+" · "+name));
        if (item.kind==="plan") {
          const comparison=node("div","","comparison");
          comparison.append(historicalPlan("变更前",item.before),historicalPlan("变更后",item.after));
          box.append(comparison);
        }
        return box;
      });
      $("historyList").replaceChildren(...(rows.length?rows:[node("small","暂无操作记录。")]));
    });
  };
  $("closeHistory").onclick=()=>{ if (!pending) clearHistory(); };
  $("historyDialog").oncancel=e=>{ e.preventDefault(); $("closeHistory").onclick(); };


  const weekNames="一二三四五六日", oneDay=86400000;
  function clearBatch() {
    bulk=null;
    $("batchDialog").close();
    for (const id of ["batchTargets","weekChoices","repeatDates","templateList","batchImpact"]) $(id).replaceChildren();
    for (const id of ["repeatPreview","batchMessage","templateMessage"]) text(id);
    for (const id of ["since","until","repeatTime"]) $(id).value="";
  }
  function templateRule() {
    const start=Date.parse($("since").value), end=Date.parse($("until").value);
    const span=(end-start)/oneDay+1;
    if (!Number.isInteger(span) || span<1 || span>366 || $("since").value<bulk.today || $("until").value.length!==10) return null;
    return {week:bulk.week,span,time:$("repeatTime").value};
  }
  // The preview and payload share the same per-account decisions. Existing skips
  // take precedence unless explicitly overridden for this selection.
  function repeatSummary() {
    const mode=$("batchMode").value, count=bulk.ids.size;
    const dates=mode==="dates", daily=mode==="daily", chosen=$("repeatTime").value;
    const unify=daily && overview.canEditTime && $("changeDefaults").checked;
    const override=dates && $("overwriteSkips").checked;
    const edits=[], rows=[], days=dates?[...bulk.days].sort():[];
    let skipped=0, changed=0, collisions=0;
    for (const [index,a] of accounts.entries()) {
      if (!bulk.ids.has(a.id)) continue;
      const plans={...a.plans}, scheduled=new Set(dates?a.scheduledDates:[]);
      const time=unify?chosen:a.time, exceptions=[];
      let assigned=0;
      for (const day of days) {
        const prior=plans[day];
        if (prior==="skip") {
          skipped++;
          exceptions.push(day+(override?" 覆盖跳过 → "+(chosen||"时间待选"):" 保留跳过"));
          if (!override) continue;
        } else if (prior && prior!==chosen) {
          collisions++;
          exceptions.push(day+" "+prior+" → "+(chosen||"时间待选"));
        }
        plans[day]=chosen;
        scheduled.add(day);
        assigned++;
      }
      if (daily) for (const [day,value] of Object.entries(plans).sort())
        exceptions.push(day+" 保留"+(value==="skip"?"跳过":value));
      const include=!dates || assigned>0;
      if (include) {
        if (time!==a.time) changed++;
        edits.push({accountId:a.id,mode,time,plans,scheduledDates:[...scheduled].sort()});
      }
      const oldMode=a.scheduledDates?"指定日期":a.enabled?"每日":"暂停";
      const nextMode=!include?"不变":daily?"每日":dates?"指定日期（本次 "+assigned+" 天）":"暂停";
      const line=node("div",(index+1)+" · "+(a.label??"账号")+" · "+oldMode+" → "+nextMode+
        " · 默认 "+a.time+(time!==a.time?" → "+(time||"时间待选"):""));
      if (exceptions.length) line.append(node("small",exceptions.join("、")));
      rows.push(line);
    }
    $("batchImpact").replaceChildren(...rows);
    $("skipPanel").hidden=!dates || !skipped;
    $("defaultsPanel").hidden=!daily || !overview.canEditTime;
    $("repeatSlot").hidden=!(dates || unify);
    $("repeatFields").hidden=!dates;
    const needsTime=dates || unify;
    let hint=dates ? !templateRule() ? "请选择今天起连续 1–366 天的有效范围。" :
      !days.length ? "尚未安排日期。" : days.length+" 天 · "+(chosen||"时间待选")+"。保留其他指定日期，原每日账号将改为仅指定日期。"
      : daily ? "每日签到。"+(unify?"统一默认时间 "+(chosen||"时间待选")+"，变更 "+changed+" 个账号。":"沿用各账号默认时间。")+"保留原有跳过和单日时间。"
      : "暂停签到，清除指定日期授权，保留单日时间和跳过记录。";
    if (skipped) hint+=override?" 警告，将覆盖 "+skipped+" 条跳过记录。":" 保留 "+skipped+" 条跳过记录。";
    if (collisions) hint+=" 将覆盖 "+collisions+" 条单日时间。";
    if (edits.length<count) hint+=" 实际更新 "+edits.length+" 个账号。其余账号没有可安排的日期，保持原状。";
    if (needsTime && !validTime(chosen)) hint+=" 请选择 21:00 至 23:59 的时间。";
    text("repeatPreview",count+" 个账号 · "+hint+(overview.plan.enabled?"":" 总开关已关闭，计划不会执行。"));
    $("pickAll").textContent=count===accounts.length?"清空选择":"全选";
    $("commitBatch").disabled=bulk.locked || !edits.length || dates && !templateRule() || needsTime && !validTime(chosen);
    return edits;
  }
  function selectionChanged() {
    $("overwriteSkips").checked=false;
    repeatSummary();
  }
  function expandWeek(mask=bulk.week) {
    if (!bulk || bulk.locked) return;
    bulk.week=mask;
    const week=[...weekNames].map((name,i)=>{
      const cell=node("button",name);
      cell.setAttribute("aria-pressed",String(mask[i]==="1"));
      cell.onclick=()=>expandWeek(mask.slice(0,i)+(mask[i]==="1"?"0":"1")+mask.slice(i+1));
      return cell;
    });
    $("weekChoices").replaceChildren(...week);
    const rule=templateRule(), cells=[];
    bulk.days.clear();
    for (let i=0;i<(rule?.span??0);i++) {
      const date=new Date(Date.parse($("since").value)+oneDay*i);
      const day=date.toISOString().slice(0,10), weekday=(date.getUTCDay()+6)%7;
      const cell=node("button",day.slice(5)+" "+weekNames[weekday]);
      cell.setAttribute("aria-label",day+" 星期"+weekNames[weekday]);
      if (mask[weekday]==="1") bulk.days.add(day);
      cell.setAttribute("aria-pressed",String(bulk.days.has(day)));
      cell.onclick=()=>{
        if (!bulk || bulk.locked || pending) return;
        if (!bulk.days.delete(day)) bulk.days.add(day);
        cell.setAttribute("aria-pressed",String(bulk.days.has(day)));
        selectionChanged();
      };
      cells.push(cell);
    }
    $("repeatDates").replaceChildren(...cells);
    selectionChanged();
  }
  function templates() {
    return run("templateMessage",()=>request("templates"),({templates:list})=>{
      const entries=list.map(rule=>{
        const row=node("div","","row receipt");
        const days=[...weekNames].filter((_,i)=>rule.week[i]==="1").join("");
        const use=node("button","周"+days+" · "+rule.span+" 天 · "+rule.time,"link");
        use.onclick=()=>{
          if (!bulk || pending || bulk.locked) return;
          const start=Date.parse($("since").value || bulk.today);
          $("since").value=new Date(start).toISOString().slice(0,10);
          $("until").value=new Date(start+oneDay*(rule.span-1)).toISOString().slice(0,10);
          $("repeatTime").value=rule.time;
          expandWeek(rule.week);
        };
        const remove=node("button","删除","danger");
        remove.onclick=()=>{
          if (pending || !window.confirm("删除此模板？已保存的计划不受影响。")) return;
          return run("templateMessage",()=>request("templates/"+rule.id+"/delete",{}),templates,true);
        };
        row.append(use,remove);
        return row;
      });
      $("templateList").replaceChildren(...entries);
    });
  }
  $("saveTemplate").onclick=()=>{
    if (!bulk || pending) return;
    const rule=templateRule();
    if (!rule || !validTime(rule.time) || !rule.week.includes("1")) return text("templateMessage","请先选定星期、时间和日期范围。");
    return run("templateMessage",()=>request("templates",rule),templates,true);
  };
  $("openBatch").onclick=()=>{
    if (pending || expired() || stale || !selected || $("openBatch").disabled || $("openBatch").hidden) return;
    const today=overview.today;
    bulk={today,stamp:selected.stamp,ids:new Set(),days:new Set(),locked:false};
    const rows=accounts.map((a,i)=>{
      const row=node("label","","row"), check=node("input","");
      check.type="checkbox";
      check.onchange=()=>{
        if (check.checked) bulk.ids.add(a.id); else bulk.ids.delete(a.id);
        $("changeDefaults").checked=false;
        selectionChanged();
      };
      row.append(check,node("span",(i+1)+" · "+(a.label??"账号")+" · "+(a.scheduledDates?"指定日期":a.enabled?"每日":"暂停")));
      return row;
    });
    $("batchTargets").replaceChildren(...rows);
    $("pickAll").onclick=()=>{
      if (!bulk || bulk.locked || pending) return;
      const all=bulk.ids.size!==accounts.length;
      rows.forEach(row=>{row.children[0].checked=all;});
      bulk.ids=new Set(all?accounts.map(a=>a.id):[]);
      $("changeDefaults").checked=false;
      selectionChanged();
    };
    $("since").min=$("until").min=$("since").value=today;
    $("until").value=new Date(Date.parse(today)+13*oneDay).toISOString().slice(0,10);
    $("batchMode").value="dates";
    $("repeatTime").value="";
    $("changeDefaults").checked=false;
    $("templatePanel").open=false;
    expandWeek("1111100");
    $("batchDialog").showModal();
    return templates();
  };
  $("since").onchange=$("until").onchange=()=>expandWeek();
  $("workdays").onclick=()=>expandWeek("1111100");
  $("weekend").onclick=()=>expandWeek("0000011");
  $("everyDay").onclick=()=>expandWeek("1111111");
  $("batchMode").onchange=()=>{ $("changeDefaults").checked=false; selectionChanged(); };
  $("changeDefaults").onchange=$("overwriteSkips").onchange=$("repeatTime").onchange=repeatSummary;
  $("commitBatch").onclick=()=>{
    if (pending || !bulk || expired() || bulk.locked || stale) return;
    const edits=repeatSummary();
    if ($("commitBatch").disabled) return;
    const {stamp,today}=bulk;
    if (!window.confirm("将一次更新 "+edits.length+" 个账号。"+$("repeatPreview").textContent+" 确认保存？")) return;
    return run("batchMessage",()=>request("devices/"+selected.id+"/batch",{stamp,today,edits}),()=>{
      clearBatch();
      invalidatePlan();
      return reloadDetail("批量排期已保存。");
    },true);
  };
  $("closeBatch").onclick=$("cancelBatch").onclick=()=>{
    if (!pending && (!bulk?.ids.size || window.confirm("放弃本次批量排期？"))) clearBatch();
  };
  $("batchDialog").oncancel=e=>{e.preventDefault();$("closeBatch").onclick();};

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
    if (selected && (stale || unsaved())) return invalid("note","请先保存设备备注或完成新增账号。");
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
      if (pending) return;
      if (id === "detail" && unsaved() && !window.confirm("放弃未保存的修改并关闭详情？")) return;
      (id === "action" ? clearAction : clearDetail)();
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
button:disabled{opacity:.58;cursor:not-allowed}
.primary{background:var(--blue);color:white;border-color:transparent}
.primary:hover{color:white;background:#1149ad}
.danger{color:#b82f3d;background:#fff9f9;border-color:#f1c6ca}
.danger:hover{background:#fff1f2;border-color:#de7c84;color:#922238}
input{width:100%}input[type=checkbox]{width:18px;height:18px;min-height:auto;accent-color:var(--blue)}
:focus-visible{outline:3px solid #81b2fc;outline-offset:2px}
label{display:block;margin:18px 0 7px;font-size:14px;font-weight:600}
.message:not(:empty){padding:11px 14px;border-radius:9px;background:#fff4de;color:#80450c;margin:15px 0;overflow-wrap:anywhere}
.message.working:not(:empty){background:#edf4ff;color:#144da0}
.message.success:not(:empty){background:#e3f8f2;color:var(--green)}
.card,#login,.stats>button{background:white;border:1px solid var(--line);border-radius:17px;box-shadow:0 5px 15px #143c6606}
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
.stats>button[aria-pressed=true]{background:#f5f9ff;border-color:#6299e8;box-shadow:inset 0 0 0 1px #6299e8}
.stats>button:hover{border-color:#6299e8}
.stats>button{display:grid;text-align:left;row-gap:2px;grid-template-columns:auto 1fr;column-gap:16px;align-items:center;padding:20px 24px;font-size:14px;color:var(--muted)}
.stats strong{font-size:29px;color:#132e52;line-height:1.3}
.stats svg{grid-row:span 2;width:46px;height:46px;padding:11px;border-radius:13px;color:var(--blue);background:#edf4ff}
.stats button:nth-child(2) svg{color:var(--green);background:#def8f2}
.stats button:last-child svg{color:#855617;background:#fff4dc}
.card{margin-top:20px;overflow:hidden}
.heading,.entry,.legend,.foot{padding:18px 24px}
.heading h2{font-size:18px}
#deviceCount,#queueCount{display:inline-block;font-size:13px;background:#eef4fa;border-radius:6px;padding:1px 7px;color:var(--muted);vertical-align:middle}
.lag{color:#83541d}.synced{color:var(--green)}
.title code{user-select:all}
.entry>div{min-width:0}.entry small{unicode-bidi:isolate}
.time,.version,.schedule{font-variant-numeric:tabular-nums}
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
#detail{width:min(950px,96%);max-height:94dvh}
#detail[open]{display:flex;flex-direction:column;overflow:hidden}
#detail>.heading,#detail>.foot{flex:none;padding-block:13px}
#detail>.heading h2{margin-right:auto}
#refreshPlan{color:var(--blue);padding-inline:10px;background:#eff6ff}
#detailMessage:not(:empty){margin:0;border-radius:0;padding:10px 24px;max-height:24vh;overflow:auto;flex:none}
.detailBody{display:grid;grid-template-columns:290px minmax(0,1fr);overflow:auto;overscroll-behavior:contain;align-content:start}
.detailBody>aside{background:#f7fafe;border-right:1px solid var(--line)}
.detailBody>aside,.plans{padding:20px 24px;min-width:0}
#info,#plan,#accountCount{font-size:14px}
#info span{display:block;white-space:nowrap;font-variant-numeric:tabular-nums}
#syncState{margin-top:6px}
#saveNote{width:100%;margin-top:9px;color:var(--blue)}
#note{font-size:14px}
.queued,.receipt{justify-content:space-between;padding:10px 0;border-top:1px solid var(--line)}
.queued small{font-size:12px}
.queued button{padding:4px 10px;min-height:34px}
.planHeading,.monthBar,.pickInfo{justify-content:space-between}
.planHeading h3{margin:0;font-size:18px}
#unavailable:not(:empty){background:#fff5df;color:#71440a;border-radius:9px;padding:10px;margin-top:12px;font-size:14px}
#accountForm{padding:16px;border:1px solid #c2dcfa;border-radius:12px;margin-top:12px;background:#f6faff}
#accountForm p{font-size:14px;color:#23466d}
#accountForm p:last-of-type{margin-top:14px}
#fingerprint{font-weight:600;user-select:all;letter-spacing:.03em}
.fields{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));column-gap:14px}
.fields label,.verifyKey{margin:12px 0 4px}
.fields .campus{grid-column:1/-1}
#newCampus{width:100%;min-height:42px;padding:8px 12px;font:inherit;color:inherit;background:white;border:1px solid #cddaea;border-radius:9px}
.verifyKey{cursor:pointer}.verifyKey input{flex:none;margin:0}
#showPassword{min-width:54px;padding-inline:9px}
.actions{justify-content:flex-end;margin-top:12px}
#accountTools .row{margin:16px 0 10px}
#accountTools label{margin:0;white-space:nowrap}
#accountSearch::-webkit-search-cancel-button{appearance:none}
.schedule{flex-wrap:wrap;gap:6px 14px;margin:8px 0;color:#355071}
.account .suffix{font-size:15px;letter-spacing:.04em;padding:2px 8px;background:#edf3fc;border-radius:5px;margin:0}
.account details{margin-top:8px}
.account details summary{width:fit-content}
.account summary:focus-visible{border-radius:4px}
#accountCount:not(:empty){margin-top:8px}
.account{padding:15px 16px;background:#fff;border:1px solid var(--line);border-radius:12px;margin-top:12px;font-size:14px}
.accountHeading{justify-content:space-between;align-items:flex-start;margin-bottom:4px}
.accountName{min-width:0;unicode-bidi:isolate;font-size:16px}
.accountIndex{flex:none;color:var(--blue);background:#e4efff;border-radius:6px;font-size:13px;padding:2px 8px}
.account summary{cursor:pointer;color:var(--blue);font-size:14px;padding-top:6px}
.account code{display:block;user-select:all;margin-top:5px;font-size:13px}
.editButton{float:right;margin-top:4px;min-height:34px;color:var(--blue);padding:4px 12px}
#editor{width:min(570px,96%);max-height:96dvh}
#editor .content{padding-block:14px}
#editor>.heading{position:sticky;top:0;background:white;z-index:1}
#editor .foot{position:sticky;bottom:0;background:white;padding-block:12px}
#editName{unicode-bidi:isolate;font-size:17px}.settings>div{flex:1;min-width:0}.settings label{margin:10px 0 4px}
#mode{width:100%;font:inherit;color:inherit;border:1px solid #cddaea;border-radius:9px;min-height:42px;padding:6px;background:white}
#modeHelp,#preview,.pickInfo{font-size:13px}#modeHelp,#preview{margin-top:10px}
.monthBar{margin:10px 0 6px}.monthBar button{font-size:21px;min-height:34px;padding:0 15px}
.calendar{display:grid;grid-template-columns:repeat(7,minmax(0,1fr));gap:4px;text-align:center}
.week{font-size:12px;color:var(--muted);margin-bottom:4px}
.calendar button{display:block;padding:3px 0;line-height:1.3;min-height:45px;font-variant-numeric:tabular-nums}
.calendar small{color:inherit;min-height:14px;font-weight:400;font-size:11px}
.calendar [aria-current]{border:2px solid var(--blue)}
.calendar .planned{background:#def6ee;color:#066a5d;border-color:#b8e4d5}
.calendar .picked{background:var(--blue);color:white;border-color:var(--blue)}
#editor button:disabled{cursor:default;opacity:.43}.calendar button:disabled{border-color:transparent;background:white}
.batch{flex-wrap:wrap;gap:6px}.batch input{flex:1 1 105px;width:auto;min-width:105px;padding:5px}
.batch button,.pickInfo button{padding:6px 9px}.pickInfo{color:var(--blue)}
#preview{color:#254b73;background:#f1f6fd;padding:8px 12px;border-radius:8px}
.pickInfo button{min-height:36px}

#freshness{margin-top:6px}
.panelButtons,.planHeading,.presets{flex-wrap:wrap}
.planHeading h3,.presets strong{margin-right:auto}
#historyButton{width:100%;margin-top:14px;color:var(--blue)}
.report{margin-top:8px;color:#345c82}
#historyDialog,#batchDialog{width:min(660px,96%);max-height:94dvh}
#historyDialog .heading,#batchDialog .heading,#accessDialog .heading,#batchDialog .foot{position:sticky;top:0;background:white;z-index:1;padding-block:12px}
#batchDialog .foot{top:auto;bottom:0}
#historyList,#grantList{margin-top:10px}
.historyRow{padding:12px 0;border-top:1px solid var(--line);font-size:14px}
.historyRow summary,#templatePanel summary{color:var(--blue);cursor:pointer}
.comparison,#batchTargets{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:8px}
.historic{min-width:0;border-radius:10px;padding:12px;background:#f2f6fb;margin-top:10px}
.historic:last-child{background:#e9f9f4}
.historic p{font-size:13px;color:#294566;margin:5px 0}
#grantRole,#batchMode{font:inherit;color:inherit;background:#fff;width:100%;padding:6px;min-height:42px;border:1px solid #cddaea;border-radius:9px}
#grantResult{background:#edf7ff;border-radius:10px;padding:14px;margin-top:12px}
#grantResult label{margin-top:0}#grantSummary{margin-top:6px}
#batchImpact{max-height:162px;overflow:auto;font-size:13px;overscroll-behavior:contain}
#batchImpact>div{padding:7px 0;border-bottom:1px solid var(--line)}
#batchImpact small,#skipPanel{color:#874900}
#batchTargets,#repeatDates{max-height:164px;overflow:auto;overscroll-behavior:contain}
#batchTargets label{cursor:pointer;padding:8px 10px;background:#f3f7fc;margin:0;border-radius:8px;min-width:0;font-size:13px}
#batchTargets input{margin:0;flex:none}
#batchTargets label:has(input:checked){background:#e1f5f1;color:#056f60}
.presets{margin:14px 0 8px;gap:6px;font-size:14px}
.presets button,#templatePanel button{font-size:13px;padding:4px 9px;min-height:34px}
#templatePanel{padding:10px 0;font-size:14px}
#templatePanel p{font-size:13px;margin-block:6px}
#templatePanel .link{white-space:normal;text-align:left}
#daysHelp{font-size:13px;margin-bottom:8px}
#repeatDates{display:grid;grid-template-columns:repeat(auto-fill,minmax(76px,1fr));gap:5px}
#repeatDates button{min-height:34px;font-size:13px;padding:4px;color:var(--muted)}
#repeatDates [aria-pressed=true]{background:#e1f5f1;color:#006759;border-color:#8acfc1}
#weekChoices button{min-height:36px}
#weekChoices [aria-pressed=true]{background:var(--blue);color:#fff;border-color:var(--blue)}
#repeatPreview{margin-top:12px;background:#f1f6fd;color:#23466d;border-radius:9px;padding:10px 14px;font-size:14px}
@media(max-width:480px){
  .comparison,#batchTargets{grid-template-columns:minmax(0,1fr)}
  #batchDialog input[type=date]{padding-inline:2px;font-size:13px;min-width:0}
  .planHeading{gap:6px}.planHeading h3{font-size:16px}
  .planHeading button,.panelButtons button{padding-inline:7px;font-size:13px}
  .panelButtons{gap:5px}.panelButtons svg{display:none}
}

@media(max-width:410px){.calendar{gap:2px}.calendar small{font-size:10px}.batch button{padding-inline:7px;font-size:13px}.batch input{font-size:14px}}
.foot{justify-content:flex-end;border-top:1px solid var(--line);flex-wrap:wrap}
@media(max-width:850px){
  #login{grid-template-columns:1fr;max-width:490px;margin-top:24px}
  .art{width:170px;margin-bottom:8px}.welcome,.access{padding:26px}
  .welcome h1,.access h2,h1{font-size:23px}
  .stats>button{padding:14px;display:block}.stats svg{display:none}.stats strong{display:block}
  .grid{grid-template-columns:minmax(0,1fr) auto;gap:9px}.legend{display:none}
  .time,.version{grid-column:1/-1}.time:before{content:"最近联系（北京时间）　"}.version:before{content:"已应用 / 云端版本　"}
  .badge,.link{justify-self:end}.link{grid-column:2;grid-row:4;padding:0;min-height:30px}.version{grid-row:4;grid-column:1}
}
@media(max-width:760px){
  .detailBody{display:block}
  .detailBody>aside{border:0;border-bottom:1px solid var(--line)}
  .detailBody>aside,.plans{padding:16px}
  #queue,#receipts{max-height:175px;overflow:auto}
  #info{margin-bottom:8px}
  .noteEditor{display:flex;align-items:center;gap:8px}
  #note{flex:1}
  #saveNote{width:88px;padding-inline:5px;margin:0}
  aside label{margin-top:8px}
}
@media(max-width:540px){
  #detail{width:100%;height:100%;max-height:100dvh;border-radius:0}
  #detailMessage:not(:empty){padding:9px 15px}
  #detail>.heading,#detail>.foot{padding-block:10px}
  .fields{grid-template-columns:minmax(0,1fr)}
  .planHeading{margin-bottom:6px}
  #note{font-size:16px}
  .account{padding:12px}
  #accountForm{padding:12px}
  .calendar button{font-size:13px}
  #editor .heading{padding-block:8px}
  .verifyKey{margin-bottom:0}
  body{font-size:14px}.sub{display:none}.brand{font-size:16px}.mark{width:32px;height:32px}header .wrap{height:60px}
  #panel{padding-top:22px}.title .row{width:100%}.title button{flex:1}
  .stats{gap:7px;margin:18px 0}.stats>button{padding:10px 6px;text-align:center;font-size:13px}.stats strong{font-size:24px}
  .heading,.entry,.content,.foot{padding:15px}.foot{gap:6px}button{padding:8px 10px}
  #search{max-width:none}.time:before{content:"最近联系（北京） "}.pairing span{order:3;width:100%}
  .welcome{padding:16px}.welcome p{display:none}.access{padding:21px}.art{width:140px}
  input{font-size:16px}
  .account summary{padding-block:9px;margin-bottom:-6px}
}
`;
