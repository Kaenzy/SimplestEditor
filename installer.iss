; Run build.ps1 first, then: ISCC.exe installer.iss
[Setup]
AppId=SimplestEditor
AppName=SimplestEditor
AppVersion=1.0.0
DefaultDirName={localappdata}\Programs\SimplestEditor
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
DisableDirPage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
SetupIconFile=src\app.ico
UninstallDisplayIcon={app}\SimplestEditor.exe
WizardStyle=modern
Compression=lzma2/max
LZMADictionarySize=262144
LZMAUseSeparateProcess=yes
SolidCompression=yes
OutputDir=.
OutputBaseFilename=SimplestEditor-Setup

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"

[Files]
Source: "app\*"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\SimplestEditor"; Filename: "{app}\SimplestEditor.exe"
Name: "{autodesktop}\SimplestEditor"; Filename: "{app}\SimplestEditor.exe"; Tasks: desktopicon

[Run]
Filename: "{sys}\compact.exe"; Parameters: "/c /exe:lzx ""{app}\*.exe"" ""{app}\*.dll"""; Flags: runhidden; StatusMsg: "Reducing disk space..."
Filename: "{app}\SimplestEditor.exe"; Description: "Open SimplestEditor"; Flags: nowait postinstall skipifsilent
