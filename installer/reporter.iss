; ==============================================================================
;  SMSATBOX 上报端 Windows 安装包
;  ------------------------------------------------------------------------------
;  CI 调用：
;    ISCC.exe /DMyAppVersion=3.0.3
;             /DMySourceDir=..\dist\rep-x64
;             /DMyOutputBaseFilename=smsatbox-reporter-setup-3.0.3
;             /DMyArchitecturesAllowed=x64compatible
;             installer\reporter.iss
;
;  与完整版的区别：上报端没有常驻界面，装完启动一次配置窗口即可。
; ==============================================================================

#ifndef MyAppVersion
  #define MyAppVersion "3.0.3"
#endif

#ifndef MySourceDir
  #define MySourceDir "..\dist\rep-x64"
#endif

#ifndef MyOutputBaseFilename
  #define MyOutputBaseFilename "smsatbox-reporter-setup"
#endif

#ifndef MyArchitecturesAllowed
  #define MyArchitecturesAllowed "x64compatible"
#endif

#ifndef MyArchitecturesInstallIn64BitMode
  #define MyArchitecturesInstallIn64BitMode ""
#endif

[Setup]
AppId={{B72C4E19-3A85-4F2D-9C6E-5D1A8B3F7E42}
AppName=SMSATBOX 上报端
AppVersion={#MyAppVersion}
AppVerName=SMSATBOX 上报端 {#MyAppVersion}
AppPublisher=SMSATBOX
AppPublisherURL=https://github.com/beibing173/smsatbox
AppSupportURL=https://github.com/beibing173/smsatbox/issues

DefaultDirName={autopf}\SMSATBOX Reporter
DefaultGroupName=SMSATBOX 上报端
DisableProgramGroupPage=yes
PrivilegesRequired=admin

OutputDir=..\dist
OutputBaseFilename={#MyOutputBaseFilename}
Compression=lzma2/max
SolidCompression=yes
SetupIconFile=..\src\SmsatBox.Ui\app.ico

ArchitecturesAllowed={#MyArchitecturesAllowed}
ArchitecturesInstallIn64BitMode={#MyArchitecturesInstallIn64BitMode}

WizardStyle=modern
UninstallDisplayName=SMSATBOX 上报端
UninstallDisplayIcon={app}\smsatbox-reporter.exe

MinVersion=10.0

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务:"; Flags: checkedonce
Name: "startupicon"; Description: "开机自动启动（推荐）"; GroupDescription: "附加任务:"; Flags: unchecked

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\docs\架构说明.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\配置上报端"; Filename: "{app}\smsatbox-reporter.exe"
Name: "{group}\SMSATBOX 主程序（完整版）"; Filename: "{autopf}\SMSATBOX\SMSATBOX.exe"; Flags: skipifsourcedoesntexist
Name: "{group}\卸载 SMSATBOX 上报端"; Filename: "{uninstallexe}"
Name: "{autodesktop}\配置上报端"; Filename: "{app}\smsatbox-reporter.exe"; Tasks: desktopicon

[Run]
; 装完直接跑一次，弹出配置窗口让用户填地址
Filename: "{app}\smsatbox-reporter.exe"; Description: "立即配置上报端"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\reporter.json.bak"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; \
  ValueType: string; ValueName: "SMSATBOX Reporter"; \
  ValueData: """{app}\smsatbox-reporter.exe"" --silent"; \
  Flags: uninsdeletevalue; Tasks: startupicon

[Code]
// 开机自启时带 --silent 参数，不弹配置窗口直接跑
