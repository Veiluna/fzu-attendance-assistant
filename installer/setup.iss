#ifndef AppVersion
  #define AppVersion "1.4.1"
#endif
#ifndef PayloadDir
  #define PayloadDir "..\dist\portable"
#endif
#ifndef ReleaseDir
  #define ReleaseDir "..\dist\release"
#endif
#ifndef AppIdValue
  #define AppIdValue "FzuAttendanceAssistant"
#endif
#define StartupKey "Software\Microsoft\Windows\CurrentVersion\Run"
#define StartupValue "FzuAttendanceAssistant"
[Setup]
AppId={#AppIdValue}
AppName=晚点名助手
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=Veiluna
AppPublisherURL=https://github.com/Veiluna/fzu-attendance-assistant
AppSupportURL=https://github.com/Veiluna/fzu-attendance-assistant/issues
AppUpdatesURL=https://github.com/Veiluna/fzu-attendance-assistant/releases
DefaultDirName={localappdata}\Programs\FzuAttendanceAssistant
DefaultGroupName=晚点名助手
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
MinVersion=10.0.18362
DisableWelcomePage=yes
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
DisableReadyMemo=yes
UsePreviousTasks=yes
WizardStyle=modern
WizardSizePercent=110
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\晚点名助手.exe
OutputDir={#ReleaseDir}
OutputBaseFilename=FzuAttendanceAssistant-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
AppMutex=Local\{#AppIdValue}.v1
UninstallLogMode=append
[Messages]
SetupAppTitle=晚点名助手
SetupWindowTitle=晚点名助手安装程序
WizardReady=准备安装
WizardInstalling=正在安装
WizardFinished=安装完成
ReadyLabel1=点击“立即安装”将按所选路径和选项安装。安装完成后，请打开助手添加账号并设置签到时间。
ReadyLabel2a=首次安装默认开启开机启动，可在助手内关闭。助手在托盘等待，按每个账号的时间依次执行，并记录近四年的签到历史。
ButtonInstall=立即安装(&I)
ButtonCancel=取消(&C)
ButtonFinish=完成(&F)
FinishedHeadingLabel=安装完成
FinishedLabel=晚点名助手已安装。首次使用请添加智汇福大账号，检查连接后按需启用自动签到。
InstallingLabel=正在安装晚点名助手，请稍候…
SetupAppRunningError=请先从托盘退出晚点名助手，然后重试安装。
UninstallAppRunningError=请先从托盘退出晚点名助手，然后重试卸载。
[Tasks]
Name: desktopicon; Description: "创建桌面快捷方式"
Name: startmenuicon; Description: "创建开始菜单快捷方式"
[Files]
Source: "{#PayloadDir}\docs\cloud-sync.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\cloud-openapi.json"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\agent-api.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\agent-openapi.json"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#PayloadDir}\api\lib\api.js"; DestDir: "{app}\api\lib"; Flags: ignoreversion
Source: "{#PayloadDir}\api\lib\auth-chain.js"; DestDir: "{app}\api\lib"; Flags: ignoreversion
Source: "{#PayloadDir}\api\lib\encrypt.js"; DestDir: "{app}\api\lib"; Flags: ignoreversion
Source: "{#PayloadDir}\api\lib\geo.js"; DestDir: "{app}\api\lib"; Flags: ignoreversion
Source: "{#PayloadDir}\api\lib\notify.js"; DestDir: "{app}\api\lib"; Flags: ignoreversion
Source: "{#PayloadDir}\api\lib\sso.js"; DestDir: "{app}\api\lib"; Flags: ignoreversion
Source: "{#PayloadDir}\api\lib\store.js"; DestDir: "{app}\api\lib"; Flags: ignoreversion
Source: "{#PayloadDir}\api\lib\util.js"; DestDir: "{app}\api\lib"; Flags: ignoreversion
Source: "{#PayloadDir}\api\bridge.js"; DestDir: "{app}\api"; Flags: ignoreversion
Source: "{#PayloadDir}\api\bridge-state.js"; DestDir: "{app}\api"; Flags: ignoreversion
Source: "{#PayloadDir}\api\index.js"; DestDir: "{app}\api"; Flags: ignoreversion
Source: "{#PayloadDir}\api\UPSTREAM.txt"; DestDir: "{app}\api"; Flags: ignoreversion
Source: "{#PayloadDir}\runtime\node.exe"; DestDir: "{app}\runtime"; Flags: ignoreversion
Source: "{#PayloadDir}\runtime\LICENSE"; DestDir: "{app}\runtime"; Flags: ignoreversion
Source: "{#PayloadDir}\晚点名助手.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\assets\app.ico"; DestDir: "{app}\assets"; Flags: ignoreversion
Source: "{#PayloadDir}\assets\app.png"; DestDir: "{app}\assets"; Flags: ignoreversion
Source: "{#PayloadDir}\assets\app.svg"; DestDir: "{app}\assets"; Flags: ignoreversion
Source: "{#PayloadDir}\使用说明.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "installed.flag"; DestDir: "{app}"; Flags: ignoreversion; Check: not FileExists(ExpandConstant('{app}\settings.json'))
#ifndef IsolatedTest
[Icons]
Name: "{group}\晚点名助手"; Filename: "{app}\晚点名助手.exe"; IconFilename: "{app}\assets\app.ico"; Tasks: startmenuicon
Name: "{group}\卸载晚点名助手"; Filename: "{uninstallexe}"; Tasks: startmenuicon
Name: "{userdesktop}\晚点名助手"; Filename: "{app}\晚点名助手.exe"; IconFilename: "{app}\assets\app.ico"; Tasks: desktopicon
[Registry]
Root: HKCU; Subkey: "{#StartupKey}"; ValueType: string; ValueName: "{#StartupValue}"; ValueData: """{app}\晚点名助手.exe"" --background"; Flags: createvalueifdoesntexist; Check: IsFirstInstallation
Root: HKCU; Subkey: "{#StartupKey}"; ValueType: string; ValueName: "{#StartupValue}"; ValueData: """{app}\晚点名助手.exe"" --background"; Check: ShouldMoveStartup
#endif
[Run]
Filename: "{app}\晚点名助手.exe"; Description: "打开晚点名助手进行首次配置"; Flags: postinstall nowait skipifsilent
[Code]
#ifndef IsolatedTest
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppIdValue}_is1';
var
  HasPreviousInstallation: Boolean;
  PreviousAppPath: String;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then begin
    HasPreviousInstallation := RegKeyExists(HKCU, UninstallKey);
    if HasPreviousInstallation then
      RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: App Path', PreviousAppPath);
  end;
end;

function IsFirstInstallation: Boolean;
begin
  Result := not HasPreviousInstallation;
end;

function StartupPointsTo(Directory: String): Boolean;
var
  StartupCommand: String;
begin
  Result := False;
  if RegQueryStringValue(HKCU, '{#StartupKey}', '{#StartupValue}', StartupCommand) then
    Result := CompareText(StartupCommand, '"' + AddBackslash(Directory) + '晚点名助手.exe" --background') = 0;
end;

function ShouldMoveStartup: Boolean;
begin
  Result := (PreviousAppPath <> '') and
    (CompareText(AddBackslash(PreviousAppPath), AddBackslash(ExpandConstant('{app}'))) <> 0) and
    StartupPointsTo(PreviousAppPath);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    if StartupPointsTo(ExpandConstant('{app}')) then
      RegDeleteValue(HKCU, '{#StartupKey}', '{#StartupValue}');
end;
#endif
