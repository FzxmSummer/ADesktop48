; Compile from PowerShell with Build-Installer.ps1. All files are local at install time.
#define Product "ADesktop48"
#define Binary "ADesktop48.exe"
#define Version "1.0.0-preview.38"
#define Bundle "..\.build\installer38"
#define Release "..\release\Avalonia-AOT-preview.38"
#define AppIcon "..\aot\Desktop48.Avalonia\Assets\icon"

[Setup]
AppId=Desktop48.Avalonia.Windows.x64
AppName={#Product}
AppVersion={#Version}
AppVerName={#Product} {#Version}
AppPublisher=Fzxm
AppPublisherURL=https://github.com/FzxmSummer/ADesktop48
AppSupportURL=https://github.com/FzxmSummer/ADesktop48/issues
AppUpdatesURL=https://github.com/FzxmSummer/ADesktop48/releases
VersionInfoVersion=1.0.0.38
VersionInfoProductVersion=1.0.0.38
VersionInfoProductTextVersion={#Version}
VersionInfoDescription=ADesktop48 离线安装程序
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Desktop48.Avalonia
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
DisableStartupPrompt=yes
UsePreviousAppDir=no
UsePreviousTasks=no
ShowLanguageDialog=no
CloseApplications=no
RestartApplications=no
UninstallDisplayName={#Product}
UninstallDisplayIcon={app}\{#Binary}
CreateUninstallRegKey=not IsIsolated
UninstallFilesDir={app}\uninstall
SetupMutex=Local\Desktop48.Avalonia.Setup
SetupIconFile={#AppIcon}.ico
WizardSmallImageFile={#AppIcon}.png
WizardSmallImageFileDynamicDark={#AppIcon}.png
WizardStyle=modern dynamic windows11 hidebevels
WizardSizePercent=100,100
WizardResizable=no
ShowComponentSizes=no
OutputDir={#Bundle}\built
OutputBaseFilename=ADesktop48-{#Version}-Setup-x64
Compression=lzma2/normal
; Keep matching codec data in the adjacent FFmpeg and FFprobe executables
; within one dictionary. Use one compression block worker to bound RAM.
LZMAUseSeparateProcess=yes
LZMADictionarySize=131072
LZMANumBlockThreads=1
LZMABlockSize=262144
SolidCompression=yes
DiskSpanning=no

[LangOptions]
LanguageName=简体中文
LanguageID=$0804
LanguageCodePage=936
DialogFontName=Microsoft YaHei UI
DialogFontSize=9

[Messages]
SetupAppTitle=安装程序
SetupWindowTitle=安装 %1
UninstallAppTitle=卸载程序
UninstallAppFullTitle=卸载 %1
InformationTitle=提示
ConfirmTitle=确认
ErrorTitle=安装遇到问题
ButtonCancel=取消
ButtonOK=确定
ButtonNext=继续
ButtonBack=上一步
ButtonInstall=安装
ButtonFinish=完成
ButtonYes=是
ButtonNo=否
ButtonYesToAll=全部是
ButtonNoToAll=全部否
SetupAlreadyRunning=安装程序已在运行。
SetupFileCorrupt=安装文件已损坏，请重新获取完整的安装包。
OnlyOnTheseArchitectures=请在 64 位 Windows 电脑上安装此版本。%n%n%1
ExitSetupTitle=取消安装
ExitSetupMessage=安装还未完成。确定要取消吗？
WizardPreparing=准备安装
PreparingDesc=正在检查应用是否可以安全更新。
WizardInstalling=正在安装 ADesktop48
InstallingLabel=正在为当前用户准备应用，完成后会自动打开。
StatusCreateDirs=正在创建应用目录…
StatusExtractFiles=正在安装应用和媒体组件…
StatusCreateIcons=正在创建桌面和开始菜单快捷方式…
StatusCreateRegistryEntries=正在写入安装信息…
StatusSavingUninstall=正在准备卸载程序…
StatusRunProgram=正在完成安装…
StatusRollback=正在撤销更改…
WizardUninstalling=正在卸载 ADesktop48
StatusUninstalling=正在移除 %1…
UninstallStatusLabel=正在卸载 %1，请稍候。
ConfirmUninstall=确定卸载 %1 吗？%n%n个人设置、下载的媒体和用户目录内的工具会保留。
UninstalledAll=%1 已卸载。
UninstalledMost=%1 已卸载。部分文件仍在使用中，请退出应用后重试。
UninstallProgram=卸载 %1
DiskSpaceWarningTitle=磁盘可用空间不足
DiskSpaceWarning=安装需要 %1 KB，可用空间为 %2 KB。是否继续？
ErrorCreatingDir=无法创建文件夹“%1”
RetryCancelSelectAction=请选择操作
RetryCancelRetry=重试
RetryCancelCancel=取消
AbortRetryIgnoreSelectAction=请选择操作
AbortRetryIgnoreRetry=重试
AbortRetryIgnoreIgnore=忽略错误并继续
AbortRetryIgnoreCancel=取消安装
ErrorExecutingProgram=无法运行以下文件%n%1
SetupAborted=未完成安装。请解决上述问题后重新运行安装程序。

[Files]
Source: "{#Release}\{#Binary}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Release}\Desktop48.Voice.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Release}\Desktop48.Sigua.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Release}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Release}\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Release}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs
Source: "{#Release}\libvlc\*"; DestDir: "{app}\libvlc"; Flags: ignoreversion recursesubdirs
Source: "安装说明.txt"; DestDir: "{app}"; Flags: ignoreversion
; Keep user-provided tools in {app}\ffmpeg untouched. Only own this version's four files.
Source: "{#Release}\ffmpeg\9.1\ffmpeg.exe"; DestDir: "{app}\ffmpeg\9.1"; Flags: ignoreversion
Source: "{#Release}\ffmpeg\9.1\ffprobe.exe"; DestDir: "{app}\ffmpeg\9.1"; Flags: ignoreversion
Source: "{#Release}\ffmpeg\9.1\LICENSE.txt"; DestDir: "{app}\ffmpeg\9.1"; Flags: ignoreversion
Source: "{#Release}\ffmpeg\9.1\README.txt"; DestDir: "{app}\ffmpeg\9.1"; Flags: ignoreversion

[Icons]
Name: "{code:ShortcutRoot|desktop}\{#Product}"; Filename: "{app}\{#Binary}"; WorkingDir: "{app}"; Comment: "打开 ADesktop48"
Name: "{code:ShortcutRoot|programs}\{#Product}"; Filename: "{app}\{#Binary}"; WorkingDir: "{app}"; Comment: "打开 ADesktop48"

[Run]
Filename: "{app}\{#Binary}"; WorkingDir: "{app}"; Flags: nowait skipifsilent; Check: CanStart

[Code]
const
  ExitHint = '请右键系统托盘里的 48 图标，选择“退出”，然后重试。';

function IsIsolated: Boolean;
begin
  { In CI, place both shortcuts in the disposable tree and leave the real profile alone. }
  Result := WizardSilent and (ExpandConstant('{param:ISOLATED|0}') = '1');
end;

function ShortcutRoot(Kind: String): String;
begin
  if IsIsolated then Result := ExpandConstant('{app}\test-links\') + Kind
  else if Kind = 'desktop' then Result := ExpandConstant('{userdesktop}')
  else Result := ExpandConstant('{userprograms}');
end;

function IsOpen: Boolean;
begin
  Result := CheckForMutexes('Local\Desktop48.Avalonia-' + GetUserNameString);
end;

function InstalledCopyBusy: Boolean;
var
  AppFile: String;
  Probe: TFileStream;
begin
  Result := False;
  AppFile := ExpandConstant('{app}\{#Binary}');
  if not (FileExists(AppFile) and IsOpen) then Exit;
  { A portable copy in another directory may own the single-instance mutex. }
  try
    Probe := TFileStream.Create(AppFile, fmOpenReadWrite or fmShareDenyNone);
    Probe.Free;
  except
    Result := True;
  end;
end;

function CanStart: Boolean;
begin
  Result := not IsOpen and not IsIsolated;
  if not Result and not WizardSilent then
    MsgBox('安装完成。另一个版本的 ADesktop48 仍在运行。' + #13#10 +
      '请从系统托盘退出旧版，再双击桌面上的“{#Product}”。', mbInformation, MB_OK);
end;

procedure InitializeWizard;
begin
  WizardForm.FilenameLabel.Visible := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if InstalledCopyBusy then
    Result := 'ADesktop48 正在运行。' + ExitHint;
end;

function InitializeUninstall: Boolean;
begin
  Result := not InstalledCopyBusy;
  if not Result and not UninstallSilent then MsgBox(ExitHint, mbInformation, MB_OK);
end;
