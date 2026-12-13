#define MyAppName "SnapFind"
#define MyAppVersion "0.9.0"
#define MyAppPublisher "SnapFind"
#define MyAppExeName "SnapFind.App.exe"
#define MyServiceExeName "SnapFind.Service.exe"

[Setup]
AppId={{8E6A4C2B-9F71-4D53-A1C9-5B72F8D30E41}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
SetupIconFile=..\src\SnapFind.App\Assets\SnapFind.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=..\artifacts\installer
OutputBaseFilename=SnapFind-Setup-{#MyAppVersion}-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式 / Create desktop shortcut"; GroupDescription: "快捷方式 / Shortcuts:"
Name: "autostart"; Description: "开机自动启动并静默驻留托盘 / Start minimized at Windows logon"; GroupDescription: "启动与权限 / Startup & Indexing:"
Name: "elevatedindex"; Description: "注册后台 NTFS 极速索引任务（一次授权，后续无 UAC 弹窗） / Register elevated NTFS index task"; GroupDescription: "启动与权限 / Startup & Indexing:"

[Files]
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SnapFind"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{sys}\schtasks.exe"; Parameters: "/Create /TN ""SnapFind.IndexService"" /TR ""\""{app}\{#MyServiceExeName}\"" --standalone --pipe SnapFind.Ipc.v1"" /SC ONLOGON /RL HIGHEST /F"; Tasks: elevatedindex; Flags: runhidden waituntilterminated
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""SnapFind.IndexService"""; Tasks: elevatedindex; Flags: runhidden
Filename: "{app}\{#MyAppExeName}"; Description: "立即启动 SnapFind / Launch SnapFind now"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopSnapFindApp"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyServiceExeName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopSnapFindService"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""SnapFind.IndexService"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteSnapFindTask"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyServiceExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(250);
  Result := '';
end;
