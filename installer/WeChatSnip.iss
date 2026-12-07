#define MyAppName "截图助手"
#define MyAppPublisher "WeChatSnip"
#define MyAppExeName "WeChatSnip.exe"

#ifndef MyAppVersion
  #define MyAppVersion "1.1.0"
#endif

; 发布目录由 build-installer.ps1 用 /DSourceDir 传入：
;   框架依赖版 → dist\framework（默认，安装包只有几 MB）
;   自包含版   → dist\selfcontained（附 .NET 运行时，几十 MB，用 /DFullPackage 标记）
#ifndef SourceDir
  #define SourceDir "..\dist\framework"
#endif

[Setup]
AppId={{8009BE79-581F-46F8-82D2-131FAF0FC8A9}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\WeChatSnip
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
#ifdef FullPackage
OutputBaseFilename=WeChatSnip-Setup-{#MyAppVersion}-full
#else
OutputBaseFilename=WeChatSnip-Setup-{#MyAppVersion}
#endif
SetupIconFile=..\src\WeChatSnip\Assets\app.ico
WizardSmallImageFile=..\docs\wizard-small.bmp
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=微信风格截图工具安装程序
CloseApplications=no

[CustomMessages]
CreateDesktopIcon=创建桌面快捷方式(&D)
AdditionalIcons=附加任务：
LaunchProgram=启动 %1
; 运行时缺失提示（框架依赖版才会用到）
RuntimeMissingTitle=需要安装 .NET 8 桌面运行时
RuntimeMissingText=截图助手是一个 .NET 8 程序，需要微软官方的「.NET 8 桌面运行时」才能启动。%n%n它大约 55 MB，只需安装一次；安装包本身因此可以从 68 MB 缩到几 MB。%n%n这台电脑上还没检测到它。%n%n点「是」打开微软下载页面（装完运行截图助手即可）；点「否」继续安装，但程序暂时无法启动。
DownloadRuntime=打开 .NET 8 下载页面

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Registry]
; 若勾选开机启动，Run 键由软件运行时写入；这里声明只为卸载时清掉这一条值，
; 避免卸载后 Windows 登录时还去启动一个已不存在的程序。
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "WeChatSnip"; Flags: uninsdeletevalue

[Files]
; 发布目录里的文件全部带走（单文件发布通常只有一个 exe，自包含版可能附带几个原生 dll）。
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml,*.json"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\dist\README.txt"; DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "..\docs\*.png"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\*.jpg"; DestDir: "{app}\docs"; Flags: ignoreversion

[InstallDelete]
; 老版本安装的是 Markdown 说明，升级时清掉，避免两份说明并存。
Type: files; Name: "{app}\README.md"
; 老版本留下的桌面快捷方式会被 Windows 一直缓存旧图标（换图标后桌面看着没变）。
; 装前先删掉，下面 [Icons] 再按新 exe 重建一个。
Type: files; Name: "{autodesktop}\{#MyAppName}.lnk"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent; Check: CanLaunchApp
; 换了程序图标之后，Windows 的图标缓存经常还显示旧图（尤其是老版本留下的桌面快捷方式）。
; 安装完顺手让外壳重建一次缓存，省得用户以为没生效。
Filename: "{sys}\ie4uinit.exe"; Parameters: "-show"; Flags: runhidden nowait; StatusMsg: "刷新图标缓存…"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
const
  RuntimeDownloadUrl = 'https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0';

/// <summary>
/// 检测 x64 的 .NET 8 桌面运行时。只看目录：
/// C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\8.x.y
/// 比翻注册表可靠——手动解压部署的运行时没有注册表项。
/// </summary>
function IsDotNet8DesktopInstalled(): Boolean;
var
  FindRec: TFindRec;
  SearchPath: String;
begin
  Result := False;
  SearchPath := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App');

  if FindFirst(SearchPath + '\8.*', FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;

/// <summary>自包含版不依赖系统运行时，永远允许启动。</summary>
function CanLaunchApp(): Boolean;
begin
#ifdef FullPackage
  Result := True;
#else
  Result := IsDotNet8DesktopInstalled();
#endif
end;

function PromptForRuntime(): Boolean;
var
  ResultCode: Integer;
begin
  Result := True;

  if MsgBox(ExpandConstant('{cm:RuntimeMissingText}'),
      mbConfirmation, MB_YESNO) = IDYES then
  begin
    ShellExec('open', RuntimeDownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
  end;

  // 无论用户是否现在去下载，都继续安装：装完运行时程序就能用，不必重装。
  Result := True;
end;

function InitializeSetup(): Boolean;
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/IM WeChatSnip.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

#ifndef FullPackage
  if not IsDotNet8DesktopInstalled() then
    PromptForRuntime();
#endif

  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
    Exec('taskkill.exe', '/IM WeChatSnip.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;
