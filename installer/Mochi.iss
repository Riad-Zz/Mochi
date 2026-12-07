#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{D6447B63-8F23-4FD6-A4C6-86EE31A66D61}
AppName=Mochi
AppVersion={#MyAppVersion}
AppVerName=Mochi {#MyAppVersion}
AppPublisher=Md.Riadul Islam Riad
AppPublisherURL=https://github.com/Riad-Zz/Mochi
AppSupportURL=https://github.com/Riad-Zz/Mochi/issues
AppUpdatesURL=https://github.com/Riad-Zz/Mochi/releases
DefaultDirName={autopf}\Mochi
DefaultGroupName=Mochi
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=..\src\Mochi.App\Assets\mochi.ico
UninstallDisplayIcon={app}\Mochi.exe
UninstallDisplayName=Mochi
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=yes
OutputDir={#OutputDir}
OutputBaseFilename=Mochi-Setup-{#MyAppVersion}-win-x64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Launch Mochi automatically when Windows starts"; GroupDescription: "Startup options:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,createdump.exe"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Mochi"; Filename: "{app}\Mochi.exe"; IconFilename: "{app}\Mochi.exe"
Name: "{group}\Uninstall Mochi"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Mochi"; Filename: "{app}\Mochi.exe"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Mochi"; ValueData: """{app}\Mochi.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Mochi.exe"; Description: "{cm:LaunchProgram,Mochi}"; Flags: nowait postinstall skipifsilent
