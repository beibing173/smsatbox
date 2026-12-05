; ==============================================================================
;  SMSATBOX Windows 安装包
;  ------------------------------------------------------------------------------
;  用 Inno Setup 6 编译。CI 里通过命令行参数传入变量：
;
;    ISCC.exe /DMyAppVersion=3.0.2
;             /DMySourceDir=..\dist\exe\win-x64
;             /DMyOutputBaseFilename=smsatbox-setup-3.0.2
;             /DMyArchitecturesAllowed=x64compatible
;             /DMyArchitecturesInstallIn64BitMode=x64compatible
;             installer\smsatbox.iss
;
;  注意：所有相对路径都以本 .iss 文件所在目录（installer/）为基准。
; ==============================================================================

#ifndef MyAppVersion
  #define MyAppVersion "3.0.2"
#endif

#ifndef MySourceDir
  #define MySourceDir "..\dist\exe\win-x64"
#endif

#ifndef MyOutputBaseFilename
  #define MyOutputBaseFilename "smsatbox-setup"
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

DefaultDirName={autopf}\SMSATBOX
DefaultGroupName=SMSATBOX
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
UninstallDisplayName=SMSATBOX
UninstallDisplayIcon={app}\SMSATBOX.exe

MinVersion=10.0

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务:"; Flags: checkedonce
Name: "startupicon"; Description: "开机自动启动"; GroupDescription: "附加任务:"; Flags: unchecked

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\docs\使用说明.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\docs\架构说明.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\drivers\windows\DrvInstaller_x64.exe"; DestDir: "{app}\drivers"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\drivers\windows\DrvInstaller.exe"; DestDir: "{app}\drivers"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\drivers\README.md"; DestDir: "{app}\drivers"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\SMSATBOX"; Filename: "{app}\SMSATBOX.exe"
Name: "{group}\使用说明"; Filename: "{app}\docs\使用说明.md"
Name: "{group}\卸载 SMSATBOX"; Filename: "{uninstallexe}"
Name: "{autodesktop}\SMSATBOX"; Filename: "{app}\SMSATBOX.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\SMSATBOX.exe"; Description: "立即启动 SMSATBOX"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\debug.log"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; \
  ValueType: string; ValueName: "SMSATBOX"; ValueData: """{app}\SMSATBOX.exe"""; \
  Flags: uninsdeletevalue; Tasks: startupicon
