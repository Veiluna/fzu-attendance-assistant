param([string]$OutputDir = (Join-Path $PSScriptRoot 'dist\portable'))
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'runtime\node.exe'))) { & (Join-Path $PSScriptRoot 'prepare-node.ps1') }
$fzuCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $fzuCompiler)) { throw '需要 Windows x64 与 .NET Framework 4.8。' }
$fzuFramework = Split-Path -Parent $fzuCompiler
$fzuReferences = @('System.Windows.Forms.dll','System.Drawing.dll','System.Web.Extensions.dll','System.Security.dll','System.IO.Compression.dll','Microsoft.CSharp.dll','System.Xaml.dll','System.Xml.dll','WPF\PresentationFramework.dll','WPF\PresentationCore.dll','WPF\WindowsBase.dll','WPF\WindowsFormsIntegration.dll') | ForEach-Object { '/r:' + (Join-Path $fzuFramework $_) }
[xml]$fzuProject = Get-Content -LiteralPath (Join-Path $PSScriptRoot '晚点名助手.csproj') -Raw -Encoding UTF8
$fzuSources = @($fzuProject.Project.ItemGroup.Compile | Where-Object { $_ } | ForEach-Object { Join-Path $PSScriptRoot $_.Include })
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
& $fzuCompiler /nologo /codepage:65001 /langversion:5 /target:winexe /optimize+ '/main:FzuAttendance.Program' "/out:$(Join-Path $OutputDir '晚点名助手.exe')" "/win32icon:$(Join-Path $PSScriptRoot 'assets\app.ico')" "/resource:$(Join-Path $PSScriptRoot 'src\Ui.xaml'),FzuAttendance.Ui.xaml" "/resource:$(Join-Path $PSScriptRoot 'src\DeviceWindow.xaml'),FzuAttendance.DeviceWindow.xaml" "/resource:$(Join-Path $PSScriptRoot 'docs\cloud-openapi.json'),FzuAttendance.CloudOpenApi.json" @fzuReferences @fzuSources
if ($LASTEXITCODE -ne 0) { throw '编译失败。' }
# Explicit payload allowlist: a reused portable directory can contain private data.
$fzuPayload = @('使用说明.md','docs\cloud-sync.md','docs\cloud-openapi.json','docs\agent-api.md','docs\agent-openapi.json','assets\app.ico','assets\app.png','assets\app.svg','runtime\node.exe','runtime\LICENSE','api\UPSTREAM.txt','api\bridge.js','api\bridge-state.js','api\index.js','api\lib\api.js','api\lib\auth-chain.js','api\lib\encrypt.js','api\lib\geo.js','api\lib\notify.js','api\lib\sso.js','api\lib\store.js','api\lib\util.js')
foreach ($fzuRelative in $fzuPayload) {
 $fzuDestination = Join-Path $OutputDir $fzuRelative
 New-Item -ItemType Directory -Path (Split-Path -Parent $fzuDestination) -Force | Out-Null
 Copy-Item -LiteralPath (Join-Path $PSScriptRoot $fzuRelative) -Destination $fzuDestination -Force
}
Write-Output ('已生成：' + (Join-Path $OutputDir '晚点名助手.exe'))
