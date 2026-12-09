param([switch]$ContractOnly, [string]$Compiler)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$setup = Get-Content -LiteralPath (Join-Path $projectRoot 'installer/setup.iss') -Raw -Encoding UTF8
$update = Get-Content -LiteralPath (Join-Path $projectRoot 'src/UpdateClient.cs') -Raw -Encoding UTF8
function Assert-That([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
Assert-That ($setup -match '(?m)^DisableDirPage=no\s*$') '安装目录页必须显示。'
Assert-That ($setup -notmatch 'Result\s*:=\s*PageID\s*=\s*wpSelectTasks') '任务页不得硬跳过。'
$taskSection = [regex]::Match($setup, '(?ms)^\[Tasks\]\r?\n(.*?)(?=^\[)').Groups[1].Value
$taskNames = [regex]::Matches($taskSection, '(?m)^Name:\s*(\w+);') | ForEach-Object { $_.Groups[1].Value }
Assert-That (($taskNames -join ',') -eq 'desktopicon,startmenuicon') '安装向导只能提供桌面和开始菜单两个快捷方式选项。'
Assert-That ($setup -notmatch '(?im)^.*\bTasks:\s*[^\r\n]*\bstartup\b') '已删除的启动任务不得再被引用。'
Assert-That ($setup -match '(?m)^ReadyLabel2a=[^\r\n]*首次安装默认开启开机启动，可在助手内关闭。') '安装前必须提示默认自启和关闭方式。'
foreach ($line in ($setup -split "`r?`n" | Where-Object { $_ -like 'Name: "{group}*' })) {
 Assert-That ($line -match 'Tasks: startmenuicon') '开始菜单快捷方式必须受任务选项控制。'
}
Assert-That ($setup -match '(?m)^UsePreviousTasks=yes\s*$') '升级必须继承任务选项。'
Assert-That ($setup -notmatch '(?m)^Name: desktopicon;[^\r\n]*checkedonce') '桌面选项不得在升级时被 checkedonce 清除。'
Assert-That ($update -notmatch ' /TASKS=') '更新不得覆盖全部任务选项。'
Assert-That ($update -notmatch ' /MERGETASKS=|Startup\.Enabled\(') '更新交接须由安装程序保留实时启动设置。'
if ($ContractOnly) { Write-Output '通过：安装选项与更新参数静态约束。'; return }
if (!$Compiler) {
 $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
 if ($command) { $Compiler = $command.Source }
 if (!$Compiler) {
  $candidates = @(
   (Join-Path $projectRoot 'dist/build-tools/inno-6.7.4/compiler/ISCC.exe'),
   (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'),
   (Join-Path $env:ProgramFiles 'Inno Setup 6/ISCC.exe')
  )
  $Compiler = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
 }
}
Assert-That ($Compiler -and (Test-Path -LiteralPath $Compiler)) '找不到 ISCC.exe；请使用 -Compiler 指定 Inno Setup 编译器，或以 -ContractOnly 仅运行静态检查。'
# Text placeholders only; shell links and startup values are redirected to the fixture.
$fixtureRoot = Join-Path $projectRoot ('dist/installer-options-' + [guid]::NewGuid().ToString('N'))
$payloadRoot = Join-Path $fixtureRoot 'payload'
$appDir = Join-Path $fixtureRoot 'chosen path'
$relocatedDir = Join-Path $fixtureRoot 'relocated path'
$fallbackDir = Join-Path $fixtureRoot 'unused fallback path'
$fixtureId = 'FzuInstallerFixture-' + [guid]::NewGuid().ToString('N')
$runSubkey = 'Software\FzuInstallerFixture\' + $fixtureId + '\Run'
$registryPath = 'HKCU:\' + $runSubkey
function Assert-FixtureDirectory([string]$Directory) {
 $resolved = [IO.Path]::GetFullPath($Directory)
 Assert-That ($resolved.StartsWith([IO.Path]::GetFullPath($fixtureRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) '拒绝使用夹具目录以外的位置。'
 return $resolved
}
$null = Assert-FixtureDirectory $appDir
$null = Assert-FixtureDirectory $relocatedDir
$null = Assert-FixtureDirectory $fallbackDir
Assert-That ($appDir -ne $fallbackDir) '夹具 fallback 必须与所选安装路径不同。'
New-Item -ItemType Directory -Path $payloadRoot -Force | Out-Null
@{ AppId = $fixtureId; Directory = $appDir; RelocatedDirectory = $relocatedDir; FallbackDirectory = $fallbackDir; RunSubkey = $runSubkey } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixtureRoot 'fixture.json') -Encoding UTF8
foreach ($match in [regex]::Matches($setup, 'Source: "\{#PayloadDir\}\\([^"]+)"')) {
 $file = Join-Path $payloadRoot $match.Groups[1].Value
 New-Item -ItemType Directory -Path (Split-Path -Parent $file) -Force | Out-Null
 Set-Content -LiteralPath $file -Value 'Harmless installer fixture; never execute.' -Encoding UTF8
}
$fixtureCode = @'
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  if CurPageID = wpSelectDir then Log('fixture-page:dir');
  if CurPageID = wpSelectTasks then Log('fixture-page:tasks');
  Result := True;
end;
<event('CurStepChanged')>
procedure RecordFixtureStep(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    Log('fixture-selected-tasks:' + WizardSelectedTasks(False));
    Log('fixture-selected-dir:' + WizardDirValue);
    SaveStringToFile(ExpandConstant('{app}\fixture-tasks.txt'), WizardSelectedTasks(False), False);
    SaveStringToFile(ExpandConstant('{app}\fixture-dir.txt'), WizardDirValue, False);
  end;
end;
'@
function Build-Fixture([string]$ScriptText, [string]$Name) {
 $scriptDir = Join-Path $fixtureRoot $Name
 $script = $ScriptText.Replace('SetupIconFile=..\assets\app.ico', 'SetupIconFile=' + (Join-Path $projectRoot 'assets/app.ico'))
 $originalDefaultDirs = [regex]::Matches($script, '(?m)^DefaultDirName=[^\r\n]*')
 Assert-That ($originalDefaultDirs.Count -eq 1) '夹具脚本必须恰有一个默认目录指令。'
 $script = $script.Replace($originalDefaultDirs[0].Value, 'DefaultDirName=' + $fallbackDir)
 $script = $script.Replace('{group}', '{app}\fixture-shell\menu').Replace('{userdesktop}', '{app}\fixture-shell\desktop')
 $script = $script.Replace('Software\Microsoft\Windows\CurrentVersion\Run', $runSubkey)
 $script = $script.Replace('CloseApplications=yes', 'CloseApplications=no')
 $script = $script -replace '(?ms)^\[Run\]\r?\n.*?(?=^\[)', ''
 $script += "`r`n" + $fixtureCode
 $defaultDirs = [regex]::Matches($script, '(?m)^DefaultDirName=[^\r\n]*')
 Assert-That ($defaultDirs.Count -eq 1 -and $defaultDirs[0].Value -ceq ('DefaultDirName=' + $fallbackDir)) '夹具默认目录必须在写入脚本前重写为隔离 fallback。'
 New-Item -ItemType Directory -Path $scriptDir -Force | Out-Null
 Set-Content -LiteralPath (Join-Path $scriptDir 'setup.iss') -Value $script -Encoding UTF8
 Set-Content -LiteralPath (Join-Path $scriptDir 'installed.flag') -Value 'fixture only' -Encoding UTF8
 $output = & $Compiler '/Q' ("/DPayloadDir=$payloadRoot") ("/DReleaseDir=$scriptDir") ("/DAppIdValue=$fixtureId") '/DAppVersion=9.8.7' (Join-Path $scriptDir 'setup.iss') 2>&1
 if ($LASTEXITCODE -ne 0) { throw "安装夹具编译失败：$output" }
 return (Join-Path $scriptDir 'FzuAttendanceAssistant-Setup-9.8.7.exe')
}
function Invoke-Fixture([string]$Exe, [string[]]$Options, [string]$Label) {
 $log = Join-Path $fixtureRoot ($Label + '.log')
 $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', ('/LOG="' + $log + '"')) + $Options
 $process = Start-Process -FilePath $Exe -ArgumentList $arguments -PassThru -WindowStyle Hidden
 if (!$process.WaitForExit(60000)) { $process.Kill(); throw "安装夹具超时：$Label" }
 Assert-That ($process.ExitCode -eq 0) "安装夹具失败：$Label，代码 $($process.ExitCode)，日志 $log"
 if ($Label -notlike 'uninstall-*') {
  Assert-That (!(Test-Path -LiteralPath $fallbackDir)) "隔离 fallback 被使用，安装路径未继承：$Label"
 }
 return $log
}
function Remove-FixtureInstall {
 foreach ($installation in @($relocatedDir, $appDir, $fallbackDir)) {
 $uninstaller = Join-Path (Assert-FixtureDirectory $installation) 'unins000.exe'
 if (Test-Path -LiteralPath $uninstaller) {
  $log = Invoke-Fixture $uninstaller @() ('uninstall-' + [guid]::NewGuid().ToString('N'))
  # The launcher's exit precedes the uninstaller's second-phase cleanup.
  $deadline = [DateTime]::UtcNow.AddSeconds(30)
  do {
   $finished = (Test-Path -LiteralPath $log) -and ((Get-Content -LiteralPath $log -Raw) -match 'Uninstallation process succeeded\.[\s\S]*Log closed\.')
   if ($finished -and !(Test-Path -LiteralPath $uninstaller)) { break }
   if ([DateTime]::UtcNow -gt $deadline) { throw "卸载夹具未完成：$log" }
   Start-Sleep -Milliseconds 100
  } while ($true)
 }
 }
}
function Get-StartupCommand {
 (Get-ItemProperty -LiteralPath $registryPath -Name FzuAttendanceAssistant -ErrorAction SilentlyContinue).FzuAttendanceAssistant
}
function Get-ExpectedStartupCommand([string]$Directory) {
 '"' + (Join-Path $Directory '晚点名助手.exe') + '" --background'
}
function Assert-Choices([string]$Tasks, [bool]$Desktop, [bool]$Menu, [bool]$Startup, [string]$Directory = $appDir) {
 Assert-That (!(Test-Path -LiteralPath $fallbackDir)) '隔离 fallback 不应被创建。'
 $actual = Get-Content -LiteralPath (Join-Path $Directory 'fixture-tasks.txt') -Raw
 Assert-That (($actual -join '') -eq $Tasks) "任务未保持，实际 $actual，预期 $Tasks"
 Assert-That ((Test-Path -LiteralPath (Join-Path $Directory 'fixture-shell/desktop/晚点名助手.lnk')) -eq $Desktop) '桌面快捷方式不符合选择。'
 foreach ($name in @('晚点名助手.lnk', '卸载晚点名助手.lnk')) {
  Assert-That ((Test-Path -LiteralPath (Join-Path $Directory ('fixture-shell/menu/' + $name))) -eq $Menu) '开始菜单快捷方式不符合选择。'
 }
 $command = Get-StartupCommand
 if ($Startup) { Assert-That ($command -ceq (Get-ExpectedStartupCommand $Directory)) "启动项未指向本次安装：$command" }
 else { Assert-That ($null -eq $command) '已禁用的启动项被恢复。' }
 Assert-That ((Get-Content -LiteralPath (Join-Path $Directory 'fixture-dir.txt') -Raw) -eq $Directory) '安装路径未保持。'
}
try {
 $candidate = Build-Fixture $setup 'candidate'
 # Recreate the prior startup task and unconditional Start menu links.
 $legacyScript = $setup -replace '(?m)^Name: startmenuicon;[^\r\n]*\r?\n', ''
 $legacyScript = $legacyScript.Replace('[Files]', "Name: startup; Description: `"登录 Windows 后自动运行助手`"; Flags: checkedonce`r`n[Files]")
 $legacyRegistry = @'
[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "FzuAttendanceAssistant"; ValueData: """{app}\晚点名助手.exe"" --background"; Tasks: startup
'@
 $legacyScript = $legacyScript -replace '(?m)^\[Registry\]\r?\n(?:^Root:[^\r\n]*\r?\n)+', ($legacyRegistry + "`r`n")
 $legacyScript = $legacyScript.Replace('; Tasks: startmenuicon', '').Replace('DisableDirPage=no', 'DisableDirPage=yes')
 $legacyScript = $legacyScript.Replace('Name: desktopicon; Description: "创建桌面快捷方式"', 'Name: desktopicon; Description: "创建桌面快捷方式"; Flags: checkedonce')
 $legacyScript += "`r`nfunction ShouldSkipPage(PageID: Integer): Boolean;`r`nbegin`r`n  Result := PageID = wpSelectTasks;`r`nend;`r`n"
 $legacy = Build-Fixture $legacyScript 'legacy'
 foreach ($tasks in @('', 'desktopicon', 'startmenuicon', 'desktopicon,startmenuicon')) {
  $desktop = ($tasks -split ',') -contains 'desktopicon'
  $menu = ($tasks -split ',') -contains 'startmenuicon'
  $log = Invoke-Fixture $candidate @('/DIR="' + $appDir + '"', '/TASKS="' + $tasks + '"') ('fresh-' + [guid]::NewGuid().ToString('N'))
  Assert-Choices $tasks $desktop $menu $true
  $text = Get-Content -LiteralPath $log -Raw
  Assert-That ($text.Contains('fixture-page:dir') -and $text.Contains('fixture-page:tasks')) '安装向导逻辑未访问目录和任务页。'
  $null = Invoke-Fixture $candidate @() ('upgrade-' + [guid]::NewGuid().ToString('N'))
  Assert-Choices $tasks $desktop $menu $true
  # The app's existing switch removes the value when disabling startup.
  Remove-ItemProperty -LiteralPath $registryPath -Name FzuAttendanceAssistant
  $null = Invoke-Fixture $candidate @() ('no-startup-' + [guid]::NewGuid().ToString('N'))
  Assert-Choices $tasks $desktop $menu $false
  Remove-FixtureInstall
 }
 # The newly introduced Start menu task should preserve legacy unconditional links.
 foreach ($legacyTasks in @('desktopicon,startup', 'startup', 'desktopicon', '')) {
  $desktop = ($legacyTasks -split ',') -contains 'desktopicon'
  $startup = ($legacyTasks -split ',') -contains 'startup'
  $tasks = if ($desktop) { 'desktopicon,startmenuicon' } else { 'startmenuicon' }
  $staleStartupTask = if ($startup) { '!startup' } else { 'startup' }
  $null = Invoke-Fixture $legacy @('/DIR="' + $appDir + '"', '/TASKS="' + $legacyTasks + '"') ('legacy-install-' + [guid]::NewGuid().ToString('N'))
  Assert-Choices $legacyTasks $desktop $true $startup
  $null = Invoke-Fixture $candidate @('/MERGETASKS="' + $staleStartupTask + '"') ('legacy-update-handoff-' + [guid]::NewGuid().ToString('N'))
  Assert-Choices $tasks $desktop $true $startup
  Remove-FixtureInstall
 }
 $null = Invoke-Fixture $candidate @('/DIR="' + $appDir + '"') 'fresh-defaults'
 Assert-Choices 'desktopicon,startmenuicon' $true $true $true
 $null = Invoke-Fixture $candidate @('/DIR="' + $relocatedDir + '"') 'relocated-upgrade'
 Assert-Choices 'desktopicon,startmenuicon' $true $true $true $relocatedDir
 Remove-FixtureInstall
 Assert-That ($null -eq (Get-StartupCommand)) '卸载必须清理指向卸载目录的启动项。'
 $null = New-Item -Path $registryPath -Force
 $foreign = '"' + (Join-Path $fixtureRoot 'foreign.exe') + '" --background'
 Set-ItemProperty -LiteralPath $registryPath -Name FzuAttendanceAssistant -Value $foreign
 $null = Invoke-Fixture $candidate @('/DIR="' + $appDir + '"') 'fresh-with-foreign-entry'
 Assert-That ((Get-StartupCommand) -ceq $foreign) '首次安装覆盖了已有同名启动项。'
 $null = Invoke-Fixture $candidate @() 'upgrade-with-foreign-entry'
 Assert-That ((Get-StartupCommand) -ceq $foreign) '升级覆盖了已有同名启动项。'
 Remove-FixtureInstall
 Assert-That ((Get-StartupCommand) -ceq $foreign) '卸载删除了不指向本安装的启动项。'
 Write-Output "通过：快捷方式组合、安装路径与启动状态继承、旧版升级、迁移目录及卸载清理。夹具与日志：$fixtureRoot"
} finally {
 Remove-FixtureInstall
 $fixtureRegistry = 'HKCU:\Software\FzuInstallerFixture\' + $fixtureId
 if (Test-Path -LiteralPath $fixtureRegistry) { Remove-Item -LiteralPath $fixtureRegistry -Recurse -Force }
 # Both possible installation directories are isolated, including failure cleanup.
 foreach ($installation in @($appDir, $relocatedDir, $fallbackDir)) {
  $resolved = Assert-FixtureDirectory $installation
  if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
 }
}
