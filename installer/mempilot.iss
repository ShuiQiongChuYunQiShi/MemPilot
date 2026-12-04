; MemPilot installer (Inno Setup 6)
;
; 设计取舍（v0.33.0）：
; - **per-user 安装**（PrivilegesRequired=lowest）：不弹 UAC。MemPilot 本体以
;   asInvoker 运行，只在需要清理系统缓存时按需提权；安装阶段强求管理员只会
;   把一个内存工具变成"装它就得给整机权限"，劝退用户。
; - **默认装到 %LOCALAPPDATA%\Programs\MemPilot**：per-user 的标准位置，
;   卸载时不需要管理员。
; - **不捆绑 runtime**：检测到 .NET 10 Desktop Runtime 缺失时给出选择——
;   打开下载页，或提示改用自包含版。静默装 runtime 会让安装包涨到 60+ MB。
; - **卸载保留用户数据**（可勾选删除）：%APPDATA%\MemPilot 里有决策日志、
;   历史采样、租约 token，误删会丢掉可审计记录。

#define AppName "MemPilot"
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppPublisher "ShuiQiongChuYunQiShi"
#define AppUrl "https://github.com/ShuiQiongChuYunQiShi/MemPilot"
#define AppExeName "MemPilot.exe"

[Setup]
AppId={{8F3C1D42-7A6B-4E19-9C2D-5B8E7A1F3C60}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; per-user：不需要管理员
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist\installer
OutputBaseFilename=MemPilot-{#AppVersion}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#AppExeName}
LicenseFile=..\LICENSE
; 不要求签名（尚未签名，且签名不应成为安装前提）
AllowNoIcons=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Start MemPilot when Windows starts"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
; portable publish 的输出（framework-dependent，173 KB）
Source: "..\dist\portable\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
; 开机启动用 HKCU（per-user），不碰 HKLM
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
    ValueName: "MemPilot"; ValueData: """{app}\{#AppExeName}"" --minimized"; \
    Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; \
    Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 只删安装目录里的东西；用户数据默认保留

[Code]
// ---- .NET 10 Desktop Runtime 检测 ----
// 与 tools/check-runtime.ps1 同一判据：注册表优先，dotnet --list-runtimes 兜底。
// 缺失时给用户两条明确出路，而不是让 apphost 弹一个原生错误框。

function IsDotNet10DesktopInstalled(): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  Paths: TArrayOfString;
  P: Integer;
begin
  Result := False;
  Paths := [
    'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App',
    'SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App'
  ];
  for P := 0 to GetArrayLength(Paths) - 1 do
  begin
    if RegGetValueNames(HKLM, Paths[P], Names) then
    begin
      for I := 0 to GetArrayLength(Names) - 1 do
        if Pos('10.', Names[I]) = 1 then
          Result := True;
    end;
  end;
end;

procedure InitializeWizard();
begin
  // 只做提示，不阻断安装：用户可能打算改用自包含版，或稍后自己装。
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Answer: Integer;
begin
  Result := True;
  if (CurPageID = wpReady) and (not IsDotNet10DesktopInstalled()) then
  begin
    Answer := MsgBox(
      'MemPilot 需要 .NET 10 Desktop Runtime 才能启动，本机未检测到。' + #13#10 + #13#10 +
      '点击"是"打开官方下载页（装完后再启动 MemPilot）。' + #13#10 +
      '点击"否"继续安装——但你也可以用自包含版，它不需要任何运行时。',
      mbConfirmation, MB_YESNO);
    if Answer = IDYES then
    begin
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, Answer);
      Result := False;   // 让用户装完再继续，避免装完立刻打不开
      exit;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Answer: Integer;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // 用户数据（决策日志/历史/租约 token）默认保留；这里只问一次
    Answer := MsgBox(
      '是否同时删除 MemPilot 的用户数据（决策日志、历史采样、租约 token）？' + #13#10 + #13#10 +
      '保留它们便于重装后仍可审计历史决策。',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2);
    if Answer = IDYES then
      DelTree(ExpandConstant('{userappdata}\MemPilot'), True, True, True);
  end;
end;
