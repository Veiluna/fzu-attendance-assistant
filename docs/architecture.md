# 晚点名助手 2.0 架构与发布检查

## 一次操作的处理顺序

1. Windows 客户端用 `AccountStore.cs` 保存账号和计划，用 `CloudSync.cs` 核对已绑定设备的计划版本。界面中的未保存内容单独保留。启用云同步后，自动执行仍需取得当前分钟的计划确认。
2. `Assistant.cs` 中原有的 `Rules`、`Engine` 决定是否执行。原始接口在 `api/`，桌面使用 `ApiBackend.cs` 处理与子进程的通信。调度、提交、冷却及成功记账沿用 v1.6.0。
3. `RunLog.cs` 把这次操作实际收到的状态交给 `LocalActivity.cs`。只保存脱敏标识、结果类别和时间等展示信息。月历和概览从这里读取详情。保留近 30 天，主文件暂不可写时尝试暂存，合并后清除。结果不明或时间异常时需核对。原调度器不读取这些文件。
4. `DashboardOverview.cs` 汇总各账号的计划和状态，`DashboardPlatform.cs` 负责草稿、冲突预览及按文件变更复用月历记录，`ActivityAlerts.cs` 合并提醒。分组、显示偏好和日志留存与主配置单独存储。`AccountBackup.cs` 只恢复白名单字段。
5. `DashboardLogs.cs` 和 `LogReader.cs` 按日期增量读取日志，同一操作可展开查看。`LogsDiagnostics.cs` 只导出白名单字段。原始日志、配置、会话和备份不进入诊断包。

## 云端边界

Worker 从 `cloud/worker.mjs` 分派请求。D1 保存计划、版本、管理员授权和设备同步状态。`admin.mjs` 执行权限与版本检查，`admin-ui.mjs` 提供浏览器界面，`delivery.mjs` 处理加密账号投递，`platform.mjs` 处理当日结果和定时清理。部署顺序和角色范围见[云端说明](cloud-sync.md)。

- 设备使用 `/sync` 同步计划。新版通过能力标头取得日期范围和收件箱变更标记。选择保留本机时会连同有效日期提交，并按原版本条件一次写入。冲突预览使用只读 `/snapshot`。
- 浏览器使用配对电脑的公钥加密账号。电脑在本地保存账号和接收回执，重传回执不会重复添加。收件箱开关、尾号、备注和当日结果各自授权。
- `ReportSync.cs` 默认关闭。开启后通过 `/reports` 更新当日状态快照。发送前先保存序号，未决重试沿用原序号。服务端拒绝过期或同序号不同内容的写入。关闭共享后即使存在计划冲突也可以请求清空。设备 Agent 不接收报告。
- 客户端依赖电脑运行、联网、有效会话与准确的北京时间。服务器仍在处理或请求跨日返回时，显示独立警告。原核心可能在返回日记账，助手不会按显示状态自动改写账本或重复提交。

## 更新与发布

`UpdateClient.cs` 查询同一来源的正式版。匿名接口配额用尽时，等待重置期间只通过该仓库的公开发布页和校验文件检查最新版。`UpdateTransfer.cs` 负责逐跳验证、传输和重试，`UpdateCache.cs` 按仓库、文件名及 SHA-256 隔离进度。`UpdateDialog.cs` 展示更新说明。安装交接前等待当前操作结束并再校验文件。选择旧版只替换程序，不恢复旧配置。

1. 用 `./tests/Verify-Core.ps1` 校验 v1.6.0 的 17 份文件及 `Rules`、`Engine`。用 `./tests/Verify-Release.ps1 -SourceOnly` 核对源版本和后台模块列表。
2. 用 `./release.ps1 -IsccPath '安装目录\ISCC.exe'` 完成离线回归、构建和发布检查。使用 `-PortableOnly` 时不生成安装程序。每次使用独立的便携目录，避免打包已有用户数据。
3. 同一提交的正式版应包含 Setup、win-x64.zip、Worker ZIP 和 SHA256SUMS.txt。仅上传本次校验的文件。后台应从同一 Worker 包部署。使用 GitHub Release 的文件大小和摘要核对上传结果，确认标签指向已评审的提交。
4. 如需复核线上模块，把从已部署内容计算的文件名、原始字节数和小写 SHA-256 存为 JSON 对象，每个文件名对应两项数组。运行 `./tests/Verify-Release.ps1 -PortableRoot '本次构建目录' -DeployedHashesPath '模块摘要.json'`。摘要文件不应包含密钥、绑定或个人数据。
