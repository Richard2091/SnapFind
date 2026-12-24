#define MyAppName "SnapFind"
#ifndef MyAppVersion
  #error 请运行 scripts\build-installer.ps1，从项目读取版本号并重新构建。
#endif
#ifndef MyPublishDir
  #error 请运行 scripts\build-installer.ps1，使用本次构建的程序文件。
#endif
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
SetupIconFile=..\src\SnapFind.App\Assets\SnapFind.Light.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
VersionInfoDescription={#MyAppName} 安装程序
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}
OutputDir=..\artifacts\installer-preview
OutputBaseFilename=SnapFind-Setup-{#MyAppVersion}-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dynamic
WizardImageFile=Artwork\WizardLight.png
WizardImageFileDynamicDark=Artwork\WizardDark.png
WizardSmallImageFile=Artwork\WizardIcon.png
WizardSmallImageFileDynamicDark=Artwork\WizardIcon.png
DisableWelcomePage=no
ShowLanguageDialog=no
DisableProgramGroupPage=yes
CloseApplications=yes

[Languages]
Name: "zhcn"; MessagesFile: "ChineseSimplified.isl"

[Messages]
WelcomeLabel1=安装 [name]
WelcomeLabel2=即将安装 [name/ver]。%n%n使用全局快捷键打开搜索，输入文件名、拼音或首字母即可查找本机文件。%n%n如果 [name] 正在运行，安装时会自动关闭它并暂停索引。
WizardSelectDir=选择安装位置
SelectDirDesc=选择存放 [name] 程序文件的位置。
SelectDirLabel3=安装文件夹
WizardSelectTasks=安装选项
SelectTasksDesc=设置快捷方式、登录启动和文件索引。
SelectTasksLabel2=升级时，取消勾选会关闭对应功能。
ReadyLabel1=确认以下设置，然后单击“安装”。
ReadyLabel2a=如需更改设置，请单击“上一步”。
ReadyMemoDir=安装位置：
ReadyMemoTasks=安装选项：
FinishedHeadingLabel=[name] 安装完成
FinishedLabel=可以从开始菜单打开 [name]，或勾选下方选项立即启动。
FinishedLabelNoIcons=已安装 [name]。勾选下方选项可立即启动。
ClickFinish=单击“完成”退出安装向导。

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式"
Name: "autostart"; Description: "登录后自动启动并驻留系统托盘"; GroupDescription: "启动设置"
Name: "indexservice"; Description: "安装文件索引服务（开机运行，所有用户可用）"; GroupDescription: "索引设置"

[InstallDelete]
Type: files; Name: "{autodesktop}\{#MyAppName}.lnk"; Tasks: not desktopicon

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SnapFind"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Tasks: autostart; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "SnapFind"; Tasks: not autostart; Flags: deletevalue

[Run]
; --- Windows Service (SCM-hosted "SnapFind.Service.exe --service", LocalSystem, auto start) ---
; Migrate away from the legacy elevated scheduled task: both would serve the same pipe name.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#MyLegacyTaskName}"" /F"; Flags: runhidden waituntilterminated; StatusMsg: "正在移除旧版索引计划任务…"
; "create" fails harmlessly on upgrade (service already exists); "config" then refreshes binPath/start type either way.
Filename: "{sys}\sc.exe"; Parameters: "create {#MyServiceName} binPath= ""\""{app}\{#MyServiceExeName}\"" --service"" start= auto DisplayName= ""{#MyServiceDisplayName}"""; Tasks: indexservice; Flags: runhidden waituntilterminated; StatusMsg: "正在注册 SnapFind 索引服务…"
Filename: "{sys}\sc.exe"; Parameters: "config {#MyServiceName} binPath= ""\""{app}\{#MyServiceExeName}\"" --service"" start= auto DisplayName= ""{#MyServiceDisplayName}"""; Tasks: indexservice; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "description {#MyServiceName} ""为 SnapFind 建立并更新本机文件索引，以便按文件名、拼音或首字母快速查找文件。"""; Tasks: indexservice; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failure {#MyServiceName} reset= 86400 actions= restart/5000/restart/30000/restart/300000"; Tasks: indexservice; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start {#MyServiceName}"; Tasks: indexservice; Flags: runhidden waituntilterminated; StatusMsg: "正在启动 SnapFind 索引服务…"
; Task deselected on reinstall/upgrade: remove a previously registered service.
Filename: "{sys}\net.exe"; Parameters: "stop {#MyServiceName}"; Tasks: not indexservice; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "delete {#MyServiceName}"; Tasks: not indexservice; Flags: runhidden waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Description: "立即启动"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
; Stop through the SCM first: killing the service process would trigger the restart-on-failure actions.
Filename: "{sys}\net.exe"; Parameters: "stop {#MyServiceName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopSnapFindWindowsService"
Filename: "{sys}\sc.exe"; Parameters: "delete {#MyServiceName}"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteSnapFindWindowsService"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopSnapFindApp"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyServiceExeName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopSnapFindService"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#MyLegacyTaskName}"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteSnapFindTask"

[Code]
type
  TServiceStatus = record
    ServiceType, CurrentState, ControlsAccepted, Win32ExitCode: Cardinal;
    ServiceSpecificExitCode, CheckPoint, WaitHint: Cardinal;
  end;

function OpenSCManager(Machine, Database: THandle; Access: Cardinal): THandle;
  external 'OpenSCManagerW@advapi32.dll stdcall';
function OpenService(Manager: THandle; Name: String; Access: Cardinal): THandle;
  external 'OpenServiceW@advapi32.dll stdcall';
function QueryServiceStatus(Service: THandle; var Status: TServiceStatus): Boolean;
  external 'QueryServiceStatus@advapi32.dll stdcall';
function CloseServiceHandle(Handle: THandle): Boolean;
  external 'CloseServiceHandle@advapi32.dll stdcall';

const
  SC_MANAGER_CONNECT = 1;
  SERVICE_QUERY_STATUS = 4;
  SERVICE_START_PENDING = 2;
  SERVICE_RUNNING = 4;

function IndexServiceRunning: Boolean;
var
  Manager, Service: THandle;
  Status: TServiceStatus;
  Attempt: Integer;
begin
  Result := False;
  Manager := OpenSCManager(0, 0, SC_MANAGER_CONNECT);
  if Manager = 0 then Exit;
  try
    Service := OpenService(Manager, '{#MyServiceName}', SERVICE_QUERY_STATUS);
    if Service = 0 then Exit;
    try
      { A service that was already running is healthy even if "sc start" returned an error. }
      for Attempt := 0 to 10 do
      begin
        if not QueryServiceStatus(Service, Status) then Exit;
        Result := Status.CurrentState = SERVICE_RUNNING;
        if Status.CurrentState <> SERVICE_START_PENDING then Exit;
        if Attempt < 10 then Sleep(200);
      end;
    finally
      CloseServiceHandle(Service);
    end;
  finally
    CloseServiceHandle(Manager);
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID <> wpFinished) or WizardSilent then Exit;
  if not WizardIsTaskSelected('indexservice') then Exit;
  if not IndexServiceRunning then
  begin
    Log('未能确认文件索引服务已启动。');
    WizardForm.FinishedHeadingLabel.Caption := '索引服务待确认';
    { Keep the installer's own restart instructions when a reboot is required. }
    if not WizardForm.YesRadio.Visible then
      WizardForm.FinishedLabel.Caption := '主程序已安装。请稍后在“索引与服务”中检查连接。';
  end;
end;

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
