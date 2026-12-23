; Kite 安装包脚本
; 用 Inno Setup 6 打开本文件并编译，输出 Kite-Setup-1.1.10.exe
; 需要本文件与 Kite-win-x64 文件夹位于同一目录

#define MyAppName "Kite"
#define MyAppVersion "1.1.10"
#define MyAppExeName "Kite.exe"

[Setup]
AppId={{8E3A2C71-6F4D-4B8E-9C3A-1D2E5F7A9B01}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppName}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
DisableProgramGroupPage=yes
OutputDir=.
OutputBaseFilename=Kite-Setup-{#MyAppVersion}
SetupIconFile=..\Kite\assets\kite.ico
Compression=lzma2/fast
SolidCompression=yes
PrivilegesRequired=lowest
UninstallDisplayIcon={app}\{#MyAppExeName}
; 需要中文界面时，取消下面两行注释，并确保已安装简体中文语言文件
; [Languages]
; Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标"

[Files]
Source: "Kite-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent
