param([string]$IsccPath = '', [string]$InstallerAppId = 'FzuAttendanceAssistant', [switch]$PortableOnly)
$ErrorActionPreference = 'Stop'
$fzuVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'VERSION') -Raw -Encoding UTF8).Trim()
if ($fzuVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION 格式应为 x.y.z。' }
& (Join-Path $PSScriptRoot 'tests\Verify-Release.ps1') -SourceOnly
& (Join-Path $PSScriptRoot 'tests\run-offline.ps1')
# Every release uses a new payload directory; never reuse a user's portable install.
$fzuPortable = Join-Path $PSScriptRoot ('dist\payload-' + [guid]::NewGuid().ToString('N').Substring(0,8))
& (Join-Path $PSScriptRoot 'build.ps1') -OutputDir $fzuPortable
$fzuRelease = Join-Path $PSScriptRoot 'dist\release'
New-Item -ItemType Directory -Path $fzuRelease -Force | Out-Null
$fzuArtifacts = @()
if (!$PortableOnly) {
 if (!$IsccPath) {
  $fzuCandidates = @('C:\Program Files (x86)\Inno Setup 6\ISCC.exe','C:\Program Files\Inno Setup 6\ISCC.exe','C:\Program Files\Inno Setup 7\ISCC.exe',"$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
  $IsccPath = $fzuCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
  if (!$IsccPath) { $fzuCommand = Get-Command ISCC.exe -ErrorAction SilentlyContinue; if ($fzuCommand) { $IsccPath = $fzuCommand.Source } }
 }
 if (!$IsccPath -or !(Test-Path -LiteralPath $IsccPath)) { throw '请先安装 Inno Setup，或传入 -IsccPath；仅生成便携包可用 -PortableOnly。' }
 & $IsccPath /Q "/DAppVersion=$fzuVersion" "/DPayloadDir=$fzuPortable" "/DReleaseDir=$fzuRelease" "/DAppIdValue=$InstallerAppId" (Join-Path $PSScriptRoot 'installer\setup.iss')
 if ($LASTEXITCODE -ne 0) { throw '安装包编译失败。' }
 $fzuArtifacts += Join-Path $fzuRelease "FzuAttendanceAssistant-Setup-$fzuVersion.exe"
}
$fzuZip = Join-Path $fzuRelease "FzuAttendanceAssistant-$fzuVersion-win-x64.zip"
Compress-Archive -LiteralPath (Get-ChildItem -LiteralPath $fzuPortable | ForEach-Object { $_.FullName }) -DestinationPath $fzuZip -Force
$fzuArtifacts += $fzuZip
# 仅发布运行模块、迁移脚本和部署说明。测试数据、环境配置和密钥不入包。
$fzuWorker = Join-Path $fzuRelease "FzuPlan-Worker-$fzuVersion.zip"
$fzuModules = @('cloud\worker.mjs','cloud\admin.mjs','cloud\admin-ui.mjs','cloud\delivery.mjs','cloud\platform.mjs','cloud\schema.sql','docs\cloud-sync.md','docs\cloud-openapi.json')
Compress-Archive -LiteralPath ($fzuModules | ForEach-Object { Join-Path $PSScriptRoot $_ }) -DestinationPath $fzuWorker -Force
$fzuArtifacts += $fzuWorker
$fzuArtifacts | ForEach-Object { $fzuHash=Get-FileHash -LiteralPath $_ -Algorithm SHA256; $fzuHash.Hash.ToLowerInvariant()+'  '+[IO.Path]::GetFileName($_) } | Set-Content -LiteralPath (Join-Path $fzuRelease 'SHA256SUMS.txt') -Encoding ascii
& (Join-Path $PSScriptRoot 'tests\Verify-Release.ps1') -PortableRoot $fzuPortable -PortableOnly:$PortableOnly
Write-Output ('发布文件：' + $fzuRelease)
