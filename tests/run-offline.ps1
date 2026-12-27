$ErrorActionPreference = 'Stop'
$fzuRoot = Split-Path -Parent $PSScriptRoot
& (Join-Path $PSScriptRoot 'Verify-Core.ps1')
if (!(Test-Path -LiteralPath (Join-Path $fzuRoot 'runtime\node.exe'))) { & (Join-Path $fzuRoot 'prepare-node.ps1') }
$fzuCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fzuFramework = Split-Path -Parent $fzuCompiler
$fzuReferences = @('System.Windows.Forms.dll','System.Drawing.dll','System.Web.Extensions.dll','System.Security.dll','System.IO.Compression.dll','Microsoft.CSharp.dll','System.Xaml.dll','System.Xml.dll','WPF\PresentationFramework.dll','WPF\PresentationCore.dll','WPF\WindowsBase.dll','WPF\WindowsFormsIntegration.dll') | ForEach-Object { '/r:' + (Join-Path $fzuFramework $_) }
[xml]$fzuProject = Get-Content -LiteralPath (Join-Path $fzuRoot '晚点名助手.csproj') -Raw -Encoding UTF8
$fzuSources = @($fzuProject.Project.ItemGroup.Compile | Where-Object { $_ } | ForEach-Object { Join-Path $fzuRoot $_.Include })
$fzuSources += @('AccountStoreTests.cs','SchedulerTests.cs','AgentTests.cs','CloudTests.cs','DeviceManagerTests.cs','DeviceWindowTests.cs','DashboardTests.cs','OfflineTests.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$fzuSources += Join-Path $PSScriptRoot 'DeliveryTests.cs'
$fzuSources += Join-Path $PSScriptRoot 'ActivityTests.cs'
$fzuSources += @('UpdateTests.cs','OverviewTests.cs','PlatformTests.cs','DashboardPlatformTests.cs','LogTests.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$fzuOutput = Join-Path $fzuRoot 'dist\offline'
New-Item -ItemType Directory -Path $fzuOutput -Force | Out-Null
$fzuTestExe = Join-Path $fzuOutput 'OfflineTests.exe'
& $fzuCompiler /nologo /codepage:65001 /langversion:5 /target:exe /warnaserror+ '/main:FzuAttendance.OfflineTests' "/out:$fzuTestExe" "/resource:$(Join-Path $fzuRoot 'src\Ui.xaml'),FzuAttendance.Ui.xaml" "/resource:$(Join-Path $fzuRoot 'src\DeviceWindow.xaml'),FzuAttendance.DeviceWindow.xaml" "/resource:$(Join-Path $fzuRoot 'docs\cloud-openapi.json'),FzuAttendance.CloudOpenApi.json" @fzuReferences @fzuSources
if ($LASTEXITCODE -ne 0) { throw '离线测试编译失败。' }
$fzuDataRoot = Join-Path $fzuOutput ('data-' + [guid]::NewGuid().ToString('N').Substring(0,8))
& $fzuTestExe $fzuDataRoot
if ($LASTEXITCODE -ne 0) { throw 'C# 离线测试失败。' }
& (Join-Path $fzuRoot 'runtime\node.exe') (Join-Path $PSScriptRoot 'ApiBridgeTests.cjs')
if ($LASTEXITCODE -ne 0) { throw 'API bridge 离线测试失败。' }
& (Join-Path $fzuRoot 'runtime\node.exe') --test (Join-Path $PSScriptRoot 'SmsLoginTests.cjs')
if ($LASTEXITCODE -ne 0) { throw '验证码登录离线测试失败。' }
& (Join-Path $fzuRoot 'runtime\node.exe') --test (Join-Path $fzuRoot 'cloud\worker.test.mjs') (Join-Path $fzuRoot 'cloud\admin.test.mjs') (Join-Path $fzuRoot 'cloud\admin-ui.test.mjs')
if ($LASTEXITCODE -ne 0) { throw 'Cloudflare Worker 离线测试失败。' }
Write-Output '全部离线回归通过。'
