#ifndef PublishRoot
  #error Customer installers must be built by scripts/New-Release.ps1 with a verified publish directory.
#endif
#ifndef PublisherName
  #error A publisher name is required.
#endif
#ifndef EulaFile
  #error An approved EULA file is required.
#endif
[Setup]
AppId=SQL Desktop
AppName=SQLDiff Desktop
AppVersion=2.0.0
AppPublisher={#PublisherName}
DefaultDirName={autopf}\SQLDesktop
DefaultGroupName=SQLDiff Desktop
UninstallDisplayIcon={app}\SQLDiff.Desktop.exe
OutputDir={#ReleaseOutput}
OutputBaseFilename=SQLDiff-Desktop-2.0.0-Setup
SetupIconFile=SQLDiff.Desktop\app_icon.ico
LicenseFile={#EulaFile}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
[Files]
Source: "{#PublishRoot}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
[Icons]
Name: "{group}\SQLDiff Desktop"; Filename: "{app}\SQLDiff.Desktop.exe"
Name: "{autodesktop}\SQLDiff Desktop"; Filename: "{app}\SQLDiff.Desktop.exe"
[Run]
Filename: "{app}\SQLDiff.Desktop.exe"; Description: "Launch SQLDiff Desktop"; Flags: postinstall nowait skipifsilent
