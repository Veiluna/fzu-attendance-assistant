# 福大晚点名助手

Windows 桌面端通过智汇福大接口查询和提交晚点名。可以在同一台电脑上管理多个账号，每个账号单独保存签到时间、位置和签到日历。

## 安装与更新

从 [GitHub Releases](https://github.com/Veiluna/fzu-attendance-assistant/releases/latest) 下载安装程序或便携包。便携包需完整解压后运行。1.6.0 支持更新重试、同一次下载内续传和浏览器备用入口。旧版遇到下载问题时，先从上面的链接手动升级一次。

展开左下角的“设置更新来源”可修改更新来源。填写公开 GitHub 仓库的 `owner/repo` 或完整 HTTPS 仓库地址，保存后生效。默认来源为 `Veiluna/fzu-attendance-assistant`。切换时请选择你信任的维护者，后续更新将下载该仓库发布的安装程序。

## 首次使用

1. 安装后打开晚点名助手。使用便携包时，运行 `晚点名助手.exe`，并把 `api` 和 `runtime` 文件夹留在程序旁。
2. 添加账号，输入统一身份认证账号、密码和便于识别的备注。核对该账号的位置与北京时间签到时间，保存后检查连接。如统一认证要求短信验证，在窗口中完成验证。
3. 对需要定时签到的账号启用自动签到，或选中一个账号手动签到。定时执行需要 Windows 保持运行并联网。
4. 点击“签到月历”或“账号设置”上方的当前账号，按备注或登录账号搜索。点击结果或按回车切换。日历按北京时间记录当天的处理结果，可浏览最近四年的记录。空白日期表示本机没有该账号当日的记录。

“最近七天日志”和“云端同步”是全局功能。日志汇总本机所有账号今天及之前六个自然日的记录，所有账号共用一套云端同步设置。密码由当前 Windows 用户加密保存。安装版数据位于 `%LOCALAPPDATA%\FzuAttendanceAssistant`，便携版数据位于程序所在文件夹。升级前请退出托盘程序，保留原数据目录。

「最近七天日志」实时刷新，可以按级别、操作编号和内容筛选并复制脱敏结果。日志中的账号序号按运行时列表顺序显示。常见事件及诊断范围见[使用说明](使用说明.md#查看日历和日志)。

## 源码与构建

在 Windows x64 上使用 PowerShell 运行 `./build.ps1`，生成的便携程序位于 `dist/portable`。需要 .NET Framework 4.8。首次构建会下载固定版本的 Node.js 并校验哈希。运行 `./tests/run-offline.ps1` 可执行离线测试。运行 `./release.ps1 -PortableOnly` 可生成便携 ZIP 和 SHA-256 校验文件。制作安装包还需要 Inno Setup，可运行 `./release.ps1 -IsccPath '安装目录\ISCC.exe'`。

[个人 fork](https://github.com/Veiluna/fzu-attendance-assistant) · [上游桌面项目](https://github.com/shuiyilianmian17/fzu-attendance-assistant) · [签到接口代码来源](https://github.com/BOY-Chinese/fzu-evening-rollcall)

## 云端同步

进入「云端同步 → 设备与密钥」，使用管理员签发的一次性授权码注册，或绑定已有设备。可分别复制设备密钥和 Agent 密钥、导出不含凭据的 OpenAPI 配置、换钥或解绑。

Windows 客户端主动向 Cloudflare Workers 和 D1 同步计划，无需给客户端开放入站端口。功能默认关闭。启用后，未确认新计划时会暂缓自动执行。

服务管理员可在 Worker 地址的 `/admin` 页面签发注册授权码、查看同步进度和计划、编辑设备备注、禁用或删除设备、重置两枚设备相关密钥。后台使用独立的管理员密钥。在客户端「云端同步」中勾选「同步账号备注」后，后台可按备注搜索账号，Agent 也能读取备注。该选项默认关闭。详见[管理后台配置](docs/cloud-sync.md#网页管理后台)。

已配对电脑可分别开启「接收加密账号」和「共享账号后四位」。管理员核对设备公钥指纹后可加密发送新账号，电脑自动添加。登录凭据不进入计划 API。

[接入和自部署说明](docs/cloud-sync.md) · [云端 OpenAPI](docs/cloud-openapi.json) · [Worker 源码](cloud/worker.mjs)

## Agent 计划接口

可通过远程 HTTPS 暂停或恢复自动签到，按账号调整今天或未来日期的计划。默认关闭。参见 [配置和调用说明](docs/agent-api.md) 与 [OpenAPI 定义](docs/agent-openapi.json)。
