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
DefaultGroupName=WarmButter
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
; Both programs are framework-dependent: they run on the machine-wide .NET 8 Desktop Runtime in
; C:\Program Files\dotnet, which [Code] below installs first when it is missing. Earlier versions were
; self-contained single-file exes with the same names, so an upgrade leaves nothing else behind in {app}.
Source: "{#PayloadRoot}\WBFonts.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}\wbfonts-cli.exe"; DestDir: "{app}"; Flags: ignoreversion; Tasks: cli
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[InstallDelete]
; Earlier versions put the shortcut straight in the Start menu's Programs folder; it now lives in WarmButter.
Type: files; Name: "{autoprograms}\WBFonts.lnk"

[Icons]
Name: "{autoprograms}\WarmButter\WBFonts"; Filename: "{app}\WBFonts.exe"
Name: "{autodesktop}\WBFonts"; Filename: "{app}\WBFonts.exe"; Tasks: desktopicon

[UninstallDelete]
; Shared with other Warm Butter apps. Setup only removes a folder it created itself, and another app may have created this one.
Type: dirifempty; Name: "{autoprograms}\WarmButter"

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked
Name: cli; Description: "Install the wbfonts-cli command-line tool"; Flags: unchecked

[Registry]
; "Start WBFonts when I sign in" is switched on from inside the app. Nothing is written here at install;
; this entry only makes uninstalling remove that start-up line. The font catalog and vault in
; %LOCALAPPDATA%\WBFonts are the user's data and are left alone.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "WBFonts"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\WBFonts.exe"; Description: "Launch WBFonts"; Flags: nowait postinstall skipifsilent

[Code]
// The Microsoft .NET 8 Desktop Runtime, shared by every installed Warm Butter .NET app.
// This section is the same in each of their installers.
const
  DotNetRuntimeUrl = 'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe';
  DotNetRuntimeFile = 'windowsdesktop-runtime-8-win-x64.exe';
  DotNetRuntimeHelp = 'https://dotnet.microsoft.com/download/dotnet/8.0';

var
  DotNetProgressPage: TOutputProgressWizardPage;

function IsDotNetDesktopRuntime8Installed: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*'), FindRec) then
  begin
    try
      repeat
        if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
        begin
          Result := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  if (DotNetProgressPage <> nil) and (ProgressMax > 0) then
    DotNetProgressPage.SetProgress(Integer(Progress div 1024), Integer(ProgressMax div 1024));
  Result := True;
end;

procedure InitializeWizard;
begin
  DotNetProgressPage := CreateOutputProgressPage('Installing the Microsoft .NET 8 Desktop Runtime',
    'WBFonts needs it to run. It is shared with other apps and installed once.');
end;

function DotNetRuntimeMissingMessage(const Reason: String): String;
begin
  Result := 'WBFonts needs the Microsoft .NET 8 Desktop Runtime, which could not be installed (' + Reason + '). ' +
    'Download it from ' + DotNetRuntimeHelp + ' (".NET Desktop Runtime", Windows x64), install it, then run this Setup again.';
end;

function InstallDotNetDesktopRuntime8(var NeedsRestart: Boolean): String;
var
  Installer: String;
  ResultCode: Integer;
begin
  Result := '';
  try
    DownloadTemporaryFile(DotNetRuntimeUrl, DotNetRuntimeFile, '', @OnDownloadProgress);
  except
    Result := DotNetRuntimeMissingMessage('the download failed: ' + GetExceptionMessage);
  end;
  if Result <> '' then Exit;
  Installer := ExpandConstant('{tmp}\' + DotNetRuntimeFile);
  DotNetProgressPage.SetText('Installing the .NET 8 Desktop Runtime...', '');
  DotNetProgressPage.SetProgress(0, 0);
  if not Exec(Installer, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := DotNetRuntimeMissingMessage('its installer could not be started: ' + SysErrorMessage(ResultCode))
  // 1638: a newer 8.x is already installed. 3010: installed, but Windows needs a restart to finish.
  else if ResultCode = 3010 then
    NeedsRestart := True
  else if (ResultCode <> 0) and (ResultCode <> 1638) then
    Result := DotNetRuntimeMissingMessage('its installer exited with code ' + IntToStr(ResultCode));
  if (Result = '') and not IsDotNetDesktopRuntime8Installed then
    Result := DotNetRuntimeMissingMessage('it is still missing after its installer finished');
end;

// Runs before any file is installed. A non-empty result stops Setup with that message, so WBFonts is never
// installed without a runtime to start it. Works in /SILENT and /VERYSILENT too (the self-updater uses /SILENT).
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if IsDotNetDesktopRuntime8Installed then Exit;
  DotNetProgressPage.SetText('Downloading the .NET 8 Desktop Runtime from Microsoft...', '');
  DotNetProgressPage.SetProgress(0, 0);
  DotNetProgressPage.Show;
  try
    Result := InstallDotNetDesktopRuntime8(NeedsRestart);
  finally
    DotNetProgressPage.Hide;
  end;
end;
