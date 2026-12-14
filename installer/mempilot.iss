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
; v0.68.0：让安装器 exe 的文件版本可被发布链核对（release.yml 读取 FileVersionInfo）。
VersionInfoVersion={#AppVersion}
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
; v0.42.0：**改为引用仓库内的语言文件**，不用 compiler:Languages\ChineseSimplified.isl。
;
; 为什么：Inno Setup 官方发行版**不含**中文语言文件（实测 6.7.1 的 29 个 language
; 文件里没有中文，官方 Unofficial 目录也没有）。原写法 `compiler:Languages\...`
; 指向一个从不存在的文件 —— 这个安装器从写出来那天起就编译不过，只是没人跑过 ISCC。
;
; 来源：https://github.com/kira-96/Inno-Setup-Chinese-Simplified-Translation
; 许可：MIT；适用：Inno Setup 6.5.0+（本项目用 6.7.1）
; 维护：Zhenghan Yang (Kira)，417 stars / 58 forks，持续更新
; 该仓库 README 明确给出 CI 用法：文件入库 + 相对路径，即下面这一行。
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Start MemPilot when Windows starts"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
; v0.42.0：改为打包 **self-contained 单文件**（用户拍板：零依赖优先）。
;
; 旧配置指向 ..\dist\portable\*（framework-dependent，173 KB），安装后还需要用户
; 自己装 .NET 10 Desktop Runtime——陌生人第一步就卡住，这是"3 步装好"的最大障碍。
;
; 现在指向 dist\single\MemPilot.exe：PublishSingleFile 的产物只有一个文件，
; 不需要 recursesubdirs（那会去扫一个只有一个文件的目录）。
; release.yml 的 "Publish self-contained single exe" 步骤先产出 dist/single，
; 然后 "Build installer" 步骤才调 ISCC，顺序不能反。
Source: "..\dist\single\MemPilot.exe"; DestDir: "{app}"; Flags: ignoreversion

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
// v0.42.0：**.NET Runtime 检测整段已删除**。
//
// 为什么删：安装器现在打包 self-contained 单文件（见 [Files] 段），
// .NET 运行时已经嵌在里面，检测它既多余又误导——
// 对着一个零依赖的安装包问"你要装 .NET 10 吗"，用户会以为安装器搞错了。
//
// 这段曾经是必要的（framework-dependent 时代），历史见 git log。
// tools/check-runtime.ps1 仍保留，供用便携版（portable.zip）的用户自查。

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
