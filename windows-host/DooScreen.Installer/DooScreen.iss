; DooScreen Windows Host Inno Setup Script
; Compile with: iscc windows-host\DooScreen.Installer\DooScreen.iss
; Note: Does NOT bundle or silently install any third-party display driver or root certificate.

[Setup]
AppName=DooScreen
AppVersion=1.0.0
AppPublisher=DooScreen
DefaultDirName={localappdata}\Programs\DooScreen
DefaultGroupName=DooScreen
PrivilegesRequired=lowest
OutputDir=..\..\artifacts\installer
OutputBaseFilename=DooScreen-Host-Setup-1.0.0
Compression=lzma2
SolidCompression=yes
UninstallDisplayName=DooScreen Host (USB Extended Display)

[Files]
Source: "..\..\artifacts\windows-host\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\docs\*"; DestDir: "{app}\docs"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\SECURITY.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\DooScreen"; Filename: "{app}\DooScreen.Host.exe"
Name: "{group}\Driver Setup Guide"; Filename: "{app}\docs\DRIVER_SETUP.md"
Name: "{autodesktop}\DooScreen"; Filename: "{app}\DooScreen.Host.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Registry]
; Clean up optional per-user startup entry on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "DooScreenHost"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\DooScreen.Host.exe"; Description: "Launch DooScreen Host"; Flags: nowait postinstall skipifsilent
