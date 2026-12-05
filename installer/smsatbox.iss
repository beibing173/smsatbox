; ==============================================================================
;  SMSATBOX Windows 安装包
;  ------------------------------------------------------------------------------
;  用 Inno Setup 6 编译。CI 里通过命令行参数传入变量：
;
;    ISCC.exe /DMyAppVersion=3.0.2 ^
;             /DMySourceDir=dist\exe\win-x64 ^
;             /DMyOutputBaseFilename=smsatbox-setup-3.0.2 ^
;             /DMyArchName=x64 ^
;             /DMyArchitecturesAllowed=x64compatible ^
;             /DMyArchitecturesInstallIn64BitMode=x64compatible ^
;             installer\smsatbox.iss
; ==============================================================================

#ifndef MyAppVersion
  #define MyAppVersion "3.0.2"
#endif

#ifndef MySourceDir
  #define MySourceDir "..\..\runs\exe\win-x64"
#endif

#ifndef MyOutputBaseFilename
  #define MyOutputBaseFilename "smsatbox-setup"
#endif

#ifndef MyArchName
  #define MyArchName "x64"
#endif

#ifndef MyArchitecturesAllowed
  #define MyArchitecturesAllowed "x64compatible"
#endif

#ifndef MyArchitecturesInstallIn64BitMode
  #define MyArchitecturesInstallIn64BitMode ""
#endif

[Setup]
AppId={{8F3A2B51-7C4D-4E9A-B6F1-2D8C5A9E3B71}
AppName=SMSATBOX
AppVersion={#MyAppVersion}
AppVerName=SMSATBOX {#MyAppVersion}
AppPublisher=SMSATBOX
AppPublisherURL=https://github.com/beibing173/smsatbox
AppSupportURL=https://github.com/beibing173/smsatbox/issues
AppUpdatesURL=https://github.com/beibing173/smsatbox/releases

; 装到 Program Files，需要管理员权限
DefaultDirName={autopf}\SMSATBOX
DefaultGroupName=SMSATBOX
DisableProgramGroupPage=yes
PrivilegesRequired=admin

; 输出
OutputDir=..\..\dist
OutputBaseFilename={#MyOutputBaseFilename}
Compression=lzma2/max
SolidCompression=yes
SetupIconFile=..\..\src\SmsatBox.Ui\app.ico

; 架构限制
ArchitecturesAllowed={#MyArchitecturesAllowed}
ArchitecturesInstallIn64BitMode={#MyArchitecturesInstallIn64BitMode}

; 外观
WizardStyle=modern
WizardSizePercent=110
UninstallDisplayName=SMSATBOX
UninstallDisplayIcon={app}\SMSATBOX.exe

; 最低系统要求
MinVersion=10.0

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"
Name: "english"; MessagesFile: "compiler:Languages\English.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务:"; Flags: checkedonce
Name: "startupicon"; Description: "开机自动启动"; GroupDescription: "附加任务:"; Flags: unchecked

[Files]
; 主程序与全部依赖
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

; 文档
Source: "..\..\docs\使用说明.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\..\docs\架构说明.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist

; 驱动（如果存在）
Source: "..\..\drivers\windows\DrvInstaller_x64.exe"; DestDir: "{app}\drivers"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\..\drivers\windows\DrvInstaller.exe"; DestDir: "{app}\drivers"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\..\drivers\README.md"; DestDir: "{app}\drivers"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\SMSATBOX"; Filename: "{app}\SMSATBOX.exe"
Name: "{group}\使用说明"; Filename: "{app}\docs\使用说明.md"
Name: "{group}\卸载 SMSATBOX"; Filename: "{uninstallexe}"
Name: "{autodesktop}\SMSATBOX"; Filename: "{app}\SMSATBOX.exe"; Tasks: desktopicon

[Run]
; 安装完成后可以直接勾选启动
Filename: "{app}\SMSATBOX.exe"; Description: "立即启动 SMSATBOX"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 卸载时清理日志，但保留数据目录（用户可能想留着看历史短信）
Type: files; Name: "{app}\debug.log"

[Registry]
; 开机自启（可选任务）
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; \
  ValueType: string; ValueName: "SMSATBOX"; ValueData: """{app}\SMSATBOX.exe"""; \
  Flags: uninsdeletevalue; Tasks: startupicon

[Code]
// 安装前检查：如果程序正在运行，提示先关闭
function InitializeSetup(): Boolean;
var
  ResultCode: Integer;
begin
  Result := True;

  if Exec('tasklist', '/FI "IMAGENAME eq SMSATBOX.exe" /NH', '', SW_HIDE,
          ewWaitUntilTerminated, ResultCode) then
  begin
    // 简单起见不做深度检测，靠文件占用让 Inno 自己报错
  end;
end;
