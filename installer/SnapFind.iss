#define MyAppName "SnapFind"
#define MyAppVersion "0.9.0"
#define MyAppPublisher "SnapFind"
#define MyAppExeName "SnapFind.App.exe"
#define MyServiceExeName "SnapFind.Service.exe"
; Must match SnapFind.Service ServiceOptions.WindowsServiceName.
#define MyServiceName "SnapFindService"
#define MyServiceDisplayName "SnapFind 文件索引服务"
; Legacy (<= 0.9.0) one-time elevated scheduled task, superseded by the Windows Service.
#define MyLegacyTaskName "SnapFind.IndexService"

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
Name: "indexservice"; Description: "安装 NTFS 极速索引 Windows 服务（开机自动运行，所有用户免 UAC） / Install NTFS index Windows Service"; GroupDescription: "启动与权限 / Startup & Indexing:"

[Files]
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SnapFind"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
; --- Windows Service (SCM-hosted "SnapFind.Service.exe --service", LocalSystem, auto start) ---
; Migrate away from the legacy elevated scheduled task: both would serve the same pipe name.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#MyLegacyTaskName}"" /F"; Tasks: indexservice; Flags: runhidden waituntilterminated; StatusMsg: "正在移除旧版索引计划任务..."
; "create" fails harmlessly on upgrade (service already exists); "config" then refreshes binPath/start type either way.
Filename: "{sys}\sc.exe"; Parameters: "create {#MyServiceName} binPath= ""\""{app}\{#MyServiceExeName}\"" --service"" start= auto DisplayName= ""{#MyServiceDisplayName}"""; Tasks: indexservice; Flags: runhidden waituntilterminated; StatusMsg: "正在注册 SnapFind 索引服务..."
Filename: "{sys}\sc.exe"; Parameters: "config {#MyServiceName} binPath= ""\""{app}\{#MyServiceExeName}\"" --service"" start= auto DisplayName= ""{#MyServiceDisplayName}"""; Tasks: indexservice; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "description {#MyServiceName} ""为 SnapFind 提供本地 NTFS 卷 MFT/USN 实时文件索引与毫秒级检索（Named Pipe: SnapFind.Ipc.v1）。"""; Tasks: indexservice; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failure {#MyServiceName} reset= 86400 actions= restart/5000/restart/30000/restart/300000"; Tasks: indexservice; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start {#MyServiceName}"; Tasks: indexservice; Flags: runhidden waituntilterminated; StatusMsg: "正在启动 SnapFind 索引服务..."
; Task deselected on reinstall/upgrade: remove a previously registered service.
Filename: "{sys}\net.exe"; Parameters: "stop {#MyServiceName}"; Tasks: not indexservice; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "delete {#MyServiceName}"; Tasks: not indexservice; Flags: runhidden waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Description: "立即启动 SnapFind / Launch SnapFind now"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
; Stop through the SCM first: killing the service process would trigger the restart-on-failure actions.
Filename: "{sys}\net.exe"; Parameters: "stop {#MyServiceName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopSnapFindWindowsService"
Filename: "{sys}\sc.exe"; Parameters: "delete {#MyServiceName}"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteSnapFindWindowsService"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopSnapFindApp"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyServiceExeName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopSnapFindService"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#MyLegacyTaskName}"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteSnapFindTask"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  { Stop the Windows Service cleanly (net stop waits for SERVICE_STOPPED) so its files can be replaced
    and the SCM does not treat the stop as a crash and restart it mid-install. }
  Exec(ExpandConstant('{sys}\net.exe'), 'stop {#MyServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyServiceExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(250);
  Result := '';
end;
