#ifndef AppVersion
  #error AppVersion must be supplied by build-installer.ps1
#endif
#ifndef PayloadRoot
  #error PayloadRoot must be supplied by build-installer.ps1
#endif
[Setup]
AppId={{3AA5326A-1A94-4CA8-8CA4-328FF54A7EEE}
AppName=WBFonts
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=Warm Butter Design
AppPublisherURL=https://warmbutter.com
AppSupportURL=https://github.com/dgoldwas/WBFonts/issues
AppCopyright=Copyright (c) 2026 Warm Butter Design. MIT License.
DefaultDirName={autopf}\WarmButter\WBFonts
UsePreviousAppDir=no
DefaultGroupName=WBFonts
DisableProgramGroupPage=yes
; build-installer.ps1 -Verify compiles a per-user variant so the installer can be exercised without elevation.
#ifdef PerUserTest
PrivilegesRequired=lowest
OutputBaseFilename=WBFonts-{#AppVersion}-Setup-test
#else
PrivilegesRequired=admin
OutputBaseFilename=WBFonts-{#AppVersion}-Setup
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\WBFonts.App\assets\WBFonts.ico
UninstallDisplayIcon={app}\WBFonts.exe
; WBFonts keeps running in the notification area; Setup asks it to close and it exits properly when asked.
CloseApplications=yes
RestartApplications=no

[Files]
Source: "{#PayloadRoot}\WBFonts.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}\wbfonts-cli.exe"; DestDir: "{app}"; Flags: ignoreversion; Tasks: cli
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\WBFonts"; Filename: "{app}\WBFonts.exe"
Name: "{autodesktop}\WBFonts"; Filename: "{app}\WBFonts.exe"; Tasks: desktopicon

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked
Name: cli; Description: "Install the wbfonts-cli command-line tool"; Flags: unchecked

[Registry]
; "Start WBFonts when I sign in" is switched on from inside the app. Nothing is written here at install;
; this entry only makes uninstalling remove that start-up line. The font catalogue and vault in
; %LOCALAPPDATA%\WBFonts are the user's data and are left alone.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "WBFonts"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\WBFonts.exe"; Description: "Launch WBFonts"; Flags: nowait postinstall skipifsilent
