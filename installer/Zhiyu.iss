; Build through scripts/package.ps1. Keep the installation ID stable across versions.
#ifndef TestInstall
  #define InstallId "BGD.Zhiyu"
  #define DisplayName "BGD · 知屿"
#else
  #define InstallId "BGD.Zhiyu.IsolatedTest"
  #define DisplayName "BGD · 知屿安装测试"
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
Name: "{userprograms}\{#DisplayName}"; Filename: "{app}\Zhiyu.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#DisplayName}"; Filename: "{app}\Zhiyu.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Zhiyu.exe"; Description: "启动{#DisplayName}"; Flags: nowait postinstall skipifsilent; Check: ManualInstall

[Code]
var
  Upgrading, Completed: Boolean;

function ManualInstall(): Boolean;
begin
  Result := not Upgrading;
end;

function InitializeSetup(): Boolean;
begin
  Upgrading := ExpandConstant('{param:UPGRADE|0}') = '1';
  Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Attempts: Integer;
begin
  Result := '';
  Attempts := 0;
  while CheckForMutexes('Local\{#InstallId}.Desktop') do begin
    if (not Upgrading) or (Attempts >= 240) then begin
      Result := '知屿仍在运行，请先退出知屿，然后重新安装。';
      Exit;
    end;
    Sleep(250);
    Attempts := Attempts + 1;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := not CheckForMutexes('Local\{#InstallId}.Desktop');
  if not Result then
    SuppressibleMsgBox('请退出知屿，然后重新卸载。', mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ErrorCode: Integer;
begin
  if CurStep <> ssDone then Exit;
  Completed := True;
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
