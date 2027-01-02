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
#ifdef Quick
Compression=zip/1
#else
Compression=lzma2/max
SolidCompression=yes
#endif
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

[UninstallDelete]
Type: files; Name: "{app}\libvlc\win-x64\plugins\plugins.dat"

[Run]
; The slow part of a first start, done here while there is a progress window to look at.
Filename: "{app}\VlcRedesign.exe"; Parameters: "--prepare"; StatusMsg: "Getting ready for the first start..."; Flags: runhidden
; Tells Windows which files the player opens. What opens them now stays as it is until the user changes it.
Filename: "{app}\VlcRedesign.exe"; Parameters: "--register"; Flags: runhidden
Filename: "{app}\VlcRedesign.exe"; Description: "Open VLC Redesigned"; Flags: nowait postinstall skipifsilent
; The app updating itself runs this installer with /SILENT /UPDATE=1 and expects to be opened again.
Filename: "{app}\VlcRedesign.exe"; Flags: nowait; Check: Updating

[UninstallRun]
Filename: "{app}\VlcRedesign.exe"; Parameters: "--unregister"; Flags: runhidden; RunOnceId: "FileTypes"

[Code]
function Updating: Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;
