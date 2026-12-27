param(
 [string]$PortableRoot,
 [switch]$PortableOnly,
 [switch]$SourceOnly,
 [string]$DeployedHashesPath,
 [string]$ExpectedVersion
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
function Read-ProjectText([string]$Name) {
 return [IO.File]::ReadAllText((Join-Path $root $Name))
}
function Get-ProjectDigest([string]$Path) {
 return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
$ver = (Read-ProjectText 'VERSION').Trim()
if ($ver -notmatch '^\d+\.\d+\.\d+$' -or ($ExpectedVersion -and $ExpectedVersion -cne $ver)) { throw "版本号不一致 $ver" }
$assembly = Read-ProjectText 'src/AssemblyInfo.cs'
foreach ($attr in @('AssemblyVersion','AssemblyFileVersion')) {
 if (!$assembly.Contains(('[assembly: {0}("{1}.0")]' -f $attr,$ver))) { throw "$attr 与 VERSION 不一致" }
}
if (!(Read-ProjectText 'installer/setup.iss').Contains(('#define AppVersion "{0}"' -f $ver))) { throw '安装包默认版本不一致' }
if (((Read-ProjectText 'docs/cloud-openapi.json' | ConvertFrom-Json).info.version) -cne $ver) { throw '云端 OpenAPI 版本不一致' }
if (!(Read-ProjectText 'RELEASE_NOTES.md').StartsWith("## $ver ")) { throw '更新说明未以本版开头' }
$modules = @('worker.mjs','admin.mjs','admin-ui.mjs','delivery.mjs','platform.mjs')
$actual = @(Get-ChildItem -LiteralPath (Join-Path $root 'cloud') -Filter '*.mjs' -File | Where-Object { $_.Name -notlike '*.test.mjs' } | ForEach-Object Name)
if (Compare-Object -CaseSensitive $modules $actual) { throw '后台运行模块清单有变化，请核对发布脚本' }
$workerFiles = @{}
foreach ($name in ($modules + 'schema.sql')) { $workerFiles[$name] = Join-Path $root "cloud/$name" }
foreach ($name in @('cloud-sync.md','cloud-openapi.json')) { $workerFiles[$name] = Join-Path $root "docs/$name" }
if ($DeployedHashesPath) {
 # Only byte lengths and SHA-256 digests, never bindings or production data.
 $online = Get-Content -LiteralPath $DeployedHashesPath -Raw -Encoding UTF8 | ConvertFrom-Json
 if (Compare-Object -CaseSensitive $modules @($online.PSObject.Properties.Name)) { throw '线上模块清单不一致' }
 foreach ($name in $modules) {
  $item = $online.$name
  if ($item -isnot [array] -or $item.Count -ne 2 -or
      ($item[0] -isnot [int] -and $item[0] -isnot [long]) -or
      $item[1] -isnot [string] -or $item[1] -cnotmatch '^[0-9a-f]{64}$' -or
      $item[0] -ne (Get-Item -LiteralPath $workerFiles[$name]).Length -or
      $item[1] -cne (Get-ProjectDigest $workerFiles[$name])) { throw "线上模块不一致 $name" }
 }
 Write-Output "线上 $($modules.Count) 个模块与源码逐字节一致。"
}
if ($SourceOnly) { Write-Output "版本与模块清单检查通过 $ver"; return }
if (!$PortableRoot) { throw '需要本次构建的便携目录。' }
$portable = (Resolve-Path -LiteralPath $PortableRoot).Path
$release = Join-Path $root 'dist/release'
$zip = "FzuAttendanceAssistant-$ver-win-x64.zip"
$worker = "FzuPlan-Worker-$ver.zip"
$setup = "FzuAttendanceAssistant-Setup-$ver.exe"
$expected = @($zip,$worker)
if (!$PortableOnly) { $expected += $setup }
$lines = @(Get-Content -LiteralPath (Join-Path $release 'SHA256SUMS.txt') -Encoding ASCII)
if ($lines.Count -ne $expected.Count) { throw '校验文件条目数错误。' }
foreach ($name in $expected) {
 $hash = Get-ProjectDigest (Join-Path $release $name)
 if ($lines -cnotcontains "$hash  $name") { throw "校验不一致 $name" }
}
$exe = Join-Path $portable '晚点名助手.exe'
if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -cne "$ver.0") { throw '便携程序文件版本不一致。' }
if (!$PortableOnly) {
 $version = (Get-Item -LiteralPath (Join-Path $release $setup)).VersionInfo
 if ("$($version.FileMajorPart).$($version.FileMinorPart).$($version.FileBuildPart).$($version.FilePrivatePart)" -cne "$ver.0") { throw '安装程序文件版本不一致。' }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Test-PackageEntries([string]$Package,[hashtable]$Files) {
 $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $release $Package))
 try {
  $seen = @{}
  foreach ($entry in $archive.Entries) {
   $name = $entry.FullName.Replace('\','/')
   if ($entry.Name -eq '' -and $entry.Length -eq 0 -and $name -cin @('docs/','assets/','api/','api/lib/','runtime/')) { continue }
   if ($seen.ContainsKey($name) -or $Files.Keys -cnotcontains $name) { throw "重复或未允许的条目 $name" }
   $seen[$name] = $true
   $stream = $entry.Open()
   try { $hash = (Get-FileHash -Algorithm SHA256 -InputStream $stream).Hash }
   finally { $stream.Dispose() }
   if ($hash -ne (Get-ProjectDigest $Files[$name])) { throw "内容与源码不符 $name" }
  }
  if ($seen.Count -ne $Files.Count) { throw "缺少文件 $Package" }
  Write-Output "$Package 共 $($Files.Count) 个文件，清单和内容检查通过。"
 } finally { $archive.Dispose() }
}
$payload = @{'晚点名助手.exe'=$exe}
$files = @('使用说明.md','docs/cloud-sync.md','docs/cloud-openapi.json','docs/agent-api.md','docs/agent-openapi.json',
 'runtime/node.exe','runtime/LICENSE','assets/app.ico','assets/app.png','assets/app.svg','api/UPSTREAM.txt',
 'api/bridge.js','api/bridge-state.js','api/index.js','api/lib/api.js','api/lib/auth-chain.js','api/lib/encrypt.js',
 'api/lib/geo.js','api/lib/notify.js','api/lib/sso.js','api/lib/store.js','api/lib/util.js')
foreach ($name in $files) { $payload[$name] = Join-Path $root $name }
Test-PackageEntries $zip $payload
Test-PackageEntries $worker $workerFiles
Write-Output "v$ver 发布检查通过。"
