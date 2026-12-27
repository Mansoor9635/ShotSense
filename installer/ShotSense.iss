; ShotSense Windows Installer (Inno Setup 6)
; Build via: installer\build-installer.ps1  or  ISCC.exe installer\ShotSense.iss

#define MyAppName "ShotSense"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "ShotSense"
#define MyAppExeName "ShotSense.exe"
#define MyAppMutex "Local\ShotSense_SingleInstance_Mutex"
#define MyAppId "{{E7A93B2C-6F4D-4B1E-9C8A-5D2F1E0A74B9}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\publish
OutputBaseFilename=ShotSense-Setup-{#MyAppVersion}
SetupIconFile=..\src\ShotSense.App\Assets\ShotSense.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/fast
SolidCompression=no
WizardStyle=modern
AppMutex={#MyAppMutex}
CloseApplications=yes
CloseApplicationsFilter=ShotSense.exe
RestartApplications=no
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Start ShotSense minimized to the system tray when I sign in"; GroupDescription: "Startup options:"

[Files]
Source: "..\publish\ShotSense\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion isreadme

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "Advanced screenshot, OCR, annotation, and recording toolkit"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Comment: "Advanced screenshot, OCR, annotation, and recording toolkit"

[Registry]
; Optional launch-minimized-to-tray on Windows sign-in (removed automatically on uninstall via uninsdeletevalue)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: """{app}\{#MyAppExeName}"" --tray"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName} now"; Flags: nowait postinstall skipifsilent
