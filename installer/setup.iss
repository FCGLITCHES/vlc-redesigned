; Built by .github/workflows/release.yml:  iscc /DVersion=1.1.0 installer\setup.iss
#ifndef Version
  #define Version "0.0.0"
#endif
[Setup]
AppId={{6B0B6C1E-6E0B-4B62-9C0E-5A3C7D1F2A90}
AppName=VLC Redesigned
AppVersion={#Version}
AppPublisher=FCGLITCHES (unofficial, not VideoLAN)
AppPublisherURL=https://github.com/FCGLITCHES/vlc-redesigned
DefaultDirName={localappdata}\Programs\VLC Redesigned
DefaultGroupName=VLC Redesigned
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
LicenseFile=..\LICENSES\GPL-3.0.txt
OutputDir=..\out
OutputBaseFilename=vlc-redesigned-{#Version}-win64-setup
SetupIconFile=..\src\VlcRedesign\Assets\app.ico
UninstallDisplayIcon={app}\VlcRedesign.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=yes

[Tasks]
Name: desktopicon; Description: "Add an icon to the desktop"; Flags: unchecked

[InstallDelete]
Type: filesandordirs; Name: "{app}\libvlc"

[Files]
Source: "..\out\app\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\VLC Redesigned"; Filename: "{app}\VlcRedesign.exe"
Name: "{autodesktop}\VLC Redesigned"; Filename: "{app}\VlcRedesign.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\VlcRedesign.exe"; Description: "Open VLC Redesigned"; Flags: nowait postinstall skipifsilent
