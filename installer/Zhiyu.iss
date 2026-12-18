; Build through scripts/package.ps1. Keep the installation ID stable across versions.
#ifndef TestInstall
  #define InstallId "BGD.Zhiyu"
  #define DisplayName "知屿"
  #define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
#else
  #define InstallId "BGD.Zhiyu.IsolatedTest"
  #define DisplayName "知屿安装测试"
  #define RunKey "Software\BGD.Zhiyu.IsolatedTest\Run"
#endif

[Setup]
AppId={#InstallId}
AppName={#DisplayName}
AppVersion={#AppVersion}
AppPublisher=BGD
AppUpdatesURL=https://github.com/woaye168/bgd-zhiyu/releases/latest
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#DisplayName}
DefaultDirName={localappdata}\Programs\BGD-Zhiyu
DisableDirPage=no
DisableProgramGroupPage=yes
DisableWelcomePage=no
UsePreviousTasks=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
ShowLanguageDialog=no
SetupIconFile=..\src\App\zhiyu.ico
UninstallDisplayIcon={app}\Zhiyu.exe
UninstallDisplayName={#DisplayName}
OutputBaseFilename=BGD-Zhiyu-v{#AppVersion}-win-x64-Setup
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=no
RestartApplications=no
SetupMutex=Local\{#InstallId}.Setup

[Languages]
Name: "zh_CN"; MessagesFile: "{#ChineseMessages}"

[Messages]
WelcomeLabel2=此向导将在当前用户的电脑上安装 [name/ver]。%n%n请先退出知屿。安装或升级会保留你的知识库配置和原始文档。%n%n运行知屿需要 Microsoft Edge WebView2 运行时。
ConfirmUninstall=是否卸载 %1？%n%n知识库配置、索引和原始文档将会保留。

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "NOTICE.txt"; DestDir: "{app}"; DestName: "INSTALLER-NOTICE.txt"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#DisplayName}"; Filename: "{app}\Zhiyu.exe"; WorkingDir: "{app}"; Check: CanCreateLink('{userprograms}')
Name: "{userdesktop}\{#DisplayName}"; Filename: "{app}\Zhiyu.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Check: CanCreateLink('{userdesktop}')

[Run]
Filename: "{app}\Zhiyu.exe"; Description: "启动{#DisplayName}"; Flags: nowait postinstall skipifsilent; Check: ManualInstall

[Code]
var
  Upgrading, Completed: Boolean;
  PreviousDir: String;

function OpenEvent(Access: Cardinal; InheritHandle: BOOL; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

{ Only touch ordinary installer-created links to this particular installation. }
function IsOurLink(const Path: String): Boolean;
var
  Shell, Shortcut: Variant;
  Probe: String;
begin
  Result := False;
  if not FileExists(Path) then Exit;
  { Legacy WScript on some Windows locales cannot open a Chinese .lnk filename. }
  Probe := ExpandConstant('{tmp}\zhiyu-link-check.lnk');
  if not FileCopy(Path, Probe, False) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(Probe);
    Result := (CompareText(Shortcut.TargetPath, ExpandConstant('{app}\Zhiyu.exe')) = 0) and
              (CompareText(Shortcut.WorkingDirectory, ExpandConstant('{app}')) = 0) and
              (Shortcut.Arguments = '');
  except
    Log('Preserved unrecognized shortcut: ' + Path);
  end;
  DeleteFile(Probe);
end;

function CanCreateLink(const Folder: String): Boolean;
var
  Path: String;
begin
  Path := ExpandConstant(Folder + '\{#DisplayName}.lnk');
  Result := not FileExists(Path) or IsOurLink(Path);
end;

procedure MigrateLink(const Folder: String; Selected: Boolean);
var
  OldPath, NewPath: String;
begin
  OldPath := ExpandConstant(Folder + '\BGD · {#DisplayName}.lnk');
  NewPath := ExpandConstant(Folder + '\{#DisplayName}.lnk');
  if Selected and not IsOurLink(NewPath) then Exit;
  if IsOurLink(OldPath) then
    if not DeleteFile(OldPath) then Log('Unable to remove legacy shortcut: ' + OldPath);
end;

function ManualInstall(): Boolean;
begin
  Result := not Upgrading;
end;

function InitializeSetup(): Boolean;
begin
  Upgrading := ExpandConstant('{param:UPGRADE|0}') = '1';
  Result := True;
end;

{ The updater already requests exit. For manual installs and uninstalls use
  the tray's explicit exit action, never WM_CLOSE or force termination. }
function DesktopStopped(): Boolean;
var
  Attempts: Integer;
  Event: THandle;
begin
  Result := True;
  if not CheckForMutexes('Local\{#InstallId}.Desktop') then Exit;
  if not Upgrading then begin
    Event := OpenEvent(2, False, 'Local\{#InstallId}.Desktop.Exit');
    Result := Event <> 0;
    if not Result then Exit;  { Older versions require manual exit. }
    Result := SetEvent(Event);
    CloseHandle(Event);
    if not Result then Exit;
  end;
  Attempts := 0;
  while CheckForMutexes('Local\{#InstallId}.Desktop') do begin
    if Attempts >= 240 then begin
      Result := False;
      Exit;
    end;
    Sleep(250);
    Attempts := Attempts + 1;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not DesktopStopped() then
    Result := '知屿仍在运行，请先退出知屿，然后重新安装。';
  RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#InstallId}_is1',
                      'InstallLocation', PreviousDir);
end;

{ Only migrate or delete the exact command for this installation. }
procedure UpdateLogin(const OldDir, NewDir: String);
var
  Value, Prefix, Args: String;
begin
  if OldDir = '' then Exit;
  if CompareText(AddBackslash(OldDir), AddBackslash(NewDir)) = 0 then Exit;
  if not RegQueryStringValue(HKCU, '{#RunKey}', '{#InstallId}', Value) then Exit;
  Prefix := '"' + AddBackslash(OldDir) + 'Zhiyu.exe" ';
  if CompareText(Value, Prefix + '--login') = 0 then Args := '--login'
  else if CompareText(Value, Prefix + '--background') = 0 then Args := '--background'
  else Exit;
  if NewDir = '' then begin
    if not RegDeleteValue(HKCU, '{#RunKey}', '{#InstallId}') then Log('Unable to remove login entry');
  end else if not RegWriteStringValue(HKCU, '{#RunKey}', '{#InstallId}',
      '"' + AddBackslash(NewDir) + 'Zhiyu.exe" ' + Args) then Log('Unable to migrate login entry');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then begin
    if not DesktopStopped() then begin
      SuppressibleMsgBox('请退出知屿，然后重新卸载。', mbError, MB_OK, IDOK);
      Abort;
    end;
  end else if CurUninstallStep = usPostUninstall then UpdateLogin(ExpandConstant('{app}'), '');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ErrorCode: Integer;
begin
  if CurStep <> ssDone then Exit;
  Completed := True;
  UpdateLogin(PreviousDir, ExpandConstant('{app}'));
  MigrateLink('{userprograms}', True);
  MigrateLink('{userdesktop}', WizardIsTaskSelected('desktopicon'));
  if Upgrading then begin
    if not Exec(ExpandConstant('{app}\Zhiyu.exe'), '', ExpandConstant('{app}'),
                SW_SHOWNORMAL, ewNoWait, ErrorCode) then
      MsgBox('更新已安装，但无法自动启动知屿。请从开始菜单打开。' + #13#10 +
             SysErrorMessage(ErrorCode), mbError, MB_OK);
  end;
end;

procedure DeinitializeSetup();
begin
  if Upgrading and not Completed then
    MsgBox('知屿更新未完成。请确保知屿已退出、安装目录可写并有足够空间，然后重试。' + #13#10 +
           '如需查看详情，请打开更新目录中的 upgrade.log。', mbError, MB_OK);
end;
