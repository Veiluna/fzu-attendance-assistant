# 晚点名助手远程计划 API

自 1.3.0 起支持计划接口。助手在 Windows 桌面会话中运行期间提供服务，关掉窗口仍可用，从托盘退出后停止。默认不监听端口。

## 从项目架构到调用流程

1. WPF 主窗体和托盘共用一份账号配置。原有 `MainController` 在启动和每秒轮询时调用 `Engine.Tick`，保存账号也会检查是否到点。
2. 新增的 `AgentServer` 负责传输和认证，`AgentApi` 在 WPF 调度线程上处理计划，与界面操作串行。写入先经过 `Store.SaveAutomation` 的锁和原子替换，再同步内存和界面。自动签到总开关和各账号的日期例外保存在原设置文件中。
3. `Rules.PlanTime` 解析北京时间当天的计划。总开关、账号开关均开启且当天没有跳过时，调度器按指定时间或原每日时间执行。已成功的账号当天不会因为改计划再次自动提交。失败后仍按原有五分钟间隔重试。
4. `ApiBackend` 通过标准流调用 Node.js 桥接，沿用原登录、定位、请求和结果判断。签到结果由桌面端写入各账号的日历。计划接口不读取这些结果，不提供立即提交、改定位、取密码或改登录账号的操作。

## 在 Windows 上启用

先在新版助手里保存账号，从托盘彻底退出。安装版的数据目录为 `%LOCALAPPDATA%\FzuAttendanceAssistant`，便携版为程序目录。以下 PowerShell 示例使用便携版，先进入程序目录。安装版请把第一行改成 `$data = Join-Path $env:LOCALAPPDATA 'FzuAttendanceAssistant'`。

示例仅监听回环地址，适用于同机 HTTPS 反向代理或加密隧道。若要直接提供 HTTPS，先按下一节配置证书和 URL 权限，并把 `$prefix` 换为实际地址。令牌由密码管理器或可信本地终端生成，设为 **32 个随机字节的 64 位小写十六进制字符串**。在 agent 的密钥管理器里保存原值，不要把它写进提示词、URL、仓库或 OpenAPI 文档。

```powershell
$data = (Get-Location).Path
$prefix = 'http://127.0.0.1:18765/'
$secret = Read-Host '输入 agent 密钥管理器中的 64 位令牌' -AsSecureString
$credential = [System.Net.NetworkCredential]::new('', $secret)
$token = $credential.Password
if ($token -cnotmatch '\A[0-9a-f]{64}\z') { throw '令牌格式不正确' }
$sha = [System.Security.Cryptography.SHA256]::Create()
try {
  $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($token))).Replace('-','').ToLowerInvariant()
  @{prefix=$prefix; tokenSha256=$digest} | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $data 'agent-api.json') -Encoding UTF8
} finally {
  $sha.Dispose()
  $secret.Dispose()
  Remove-Variable token,credential,secret
}
```

重新启动助手。首次连接前先检查本地日志有无“计划 API 启动失败”。轮换密钥时更新两端并重启。停用接口可退出助手，将 `agent-api.json` 移出数据目录再启动。停用只关闭监听，已保存的计划仍然有效。可从托盘暂停全部自动签到。

## 从另一台设备访问

- **通过反向代理**。在助手同机将一个受信任的 HTTPS 域名转发至 `http://127.0.0.1:18765/`，保留原路径、Authorization 和 Content-Type，向后端发送 Content-Length，避免分块传输。限制访问来源，关闭请求头和请求体日志。不要直接把明文 HTTP 端口暴露到网络。
- **直接 HTTPS**。使用明确的主机名，例如 `https://attendance.example.com:8443/`。先在 Windows HTTP.sys 绑定该域名的有效证书，再为运行助手的普通用户保留对应 URL。下方为管理员 PowerShell 示例，须替换域名、用户和证书指纹。证书位于本机个人证书存储，包含私钥，客户端须信任签发链。只向 agent 所在网络开放该端口。不要跳过证书验证。

```powershell
netsh http add urlacl url=https://attendance.example.com:8443/ user="电脑名\运行助手的用户"
netsh http add sslcert hostnameport=attendance.example.com:8443 certhash=证书指纹 appid="{88678949-3548-4601-8b44-d74cbcc20595}" certstorename=MY
```

若回环模式提示权限不足，可按同样方式为 `http://127.0.0.1:18765/` 保留 URL。不要用通配主机名。参见 [Microsoft 的 HTTP.sys 配置说明](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/netsh-http) 和 [HttpListener 文档](https://learn.microsoft.com/en-us/dotnet/api/system.net.httplistener?view=netframework-4.8)。

## Agent 调用约定

导入 [OpenAPI 文件](agent-openapi.json)，将 servers 中的示例地址换成实际 HTTPS 地址。所有请求都由工具运行时注入 `Authorization: Bearer <令牌>`。一个令牌可管理该助手的全部账号，仅交给可信 agent。只接受服务端请求，不支持带 Origin 的浏览器跨域调用或 URL 查询参数。PUT 使用 `application/json`，UTF-8 请求体最多 256 字节，仅含表中指定的一项。

| 方法 | 路径 | 请求体或作用 |
| --- | --- | --- |
| GET | `/v1/accounts` | 返回北京时间 today、总开关和各账号的匿名 ID、默认时间及今日计划 |
| GET / PUT | `/v1/automation` | 读取或设置总开关，写入 `{"enabled":false}` 或 `{"enabled":true}` |
| GET / PUT | `/v1/accounts/{id}/automation` | 读取或设置账号开关，写入同上 |
| GET | `/v1/accounts/{id}/plans/{date}` | 查询今天或未来某日的计划 |
| PUT | `/v1/accounts/{id}/plans/{date}` | 跳过用 `{"skip":true}`，改时用 `{"time":"22:30"}` |
| DELETE | `/v1/accounts/{id}/plans/{date}` | 清除该日例外，恢复日常时间，不改变开关 |

先用 `GET /v1/accounts` 取服务器日期和 ID。账号顺序与桌面列表一致，鼠标悬停在当前账号名称上可核对 ID。多账号目标不明确时先确认目标。日期为北京时间 `YYYY-MM-DD`，时间范围 21:00–23:59。多个日期逐日写入，分别检查结果。单日请求不自动打开任何开关。若只想跳过今天，写入当天的 skip，次日会恢复默认安排。

例如，agent 确认目标账号后，将 2027 年 1 月 1 日的时间改为 22:30。若该日期已过，换成目标日期。

```http
PUT /v1/accounts/0123456789abcdef0123456789abcdef/plans/2027-01-01 HTTP/1.1
Host: attendance.example.com:8443
Authorization: Bearer <由工具注入>
Content-Type: application/json
Content-Length: 16

{"time":"22:30"}
```

`plan` 为 null 时沿用默认值，为 skip 时跳过，也可为指定时间。`effectiveTime` 为 null 表示当天不自动执行。200 表示计划状态已确认，不代表签到成功。若已过设定时间，启用或恢复计划可能在下一轮轮询就执行。不会撤销已完成的操作，手动签到仍由本机用户控制。

重复写入相同值不会重置重试时间。400 表示输入无效，401 表示认证失败，404 表示账号或路径不存在。409 busy 表示正在签到、更新或有未保存的表单，稍后重新读取再决定。409 settings_changed 表示磁盘设置与内存冲突，请退出并重新打开助手核查。413/415 请检查长度和类型。503 或网络超时时先读取计划核对，避免盲目重试。

## 验证范围

运行 `./tests/run-offline.ps1`。设置 `$env:FZU_TEST_LOOPBACK='1'` 时还会在回环地址临时启动 HTTP 监听，验证未认证请求、长度限制和读写删除。测试使用虚构账号，不连接签到服务。远程 HTTPS 证书和网络可达性需要在实际部署环境验证。
