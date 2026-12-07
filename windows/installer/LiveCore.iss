; Inno Setup script. Built by .github/workflows/windows.yml: iscc /DAppVersion=x.y.z LiveCore.iss
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
AppId={{6B1E3C52-7F0A-4C1B-9E64-3C1D2A7B9F10}
AppName=LiveCore Studio
AppVersion={#AppVersion}
AppPublisher=wartamimi
DefaultDirName={autopf}\LiveCore Studio
DefaultGroupName=LiveCore Studio
OutputDir=..\out
OutputBaseFilename=LiveCoreStudio-{#AppVersion}-Setup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "..\out\app\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\LiveCore Studio"; Filename: "{app}\LiveCoreStudio.exe"
Name: "{autodesktop}\LiveCore Studio"; Filename: "{app}\LiveCoreStudio.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"

[Run]
Filename: "{app}\LiveCoreStudio.exe"; Description: "Launch LiveCore Studio"; Flags: nowait postinstall skipifsilent
