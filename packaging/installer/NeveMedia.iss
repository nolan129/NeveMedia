; NeveMedia Windows installer (Inno Setup 6.5+). Built by packaging/Build-Installer.ps1, which passes:
;   /DAppVersion=<x.y.z>  /DSourceDir=<staging folder with the published app>  /DOutputDir=<folder for the setup exe>  /DRepoRoot=<repo root>
#ifndef AppVersion
  #error AppVersion is required (use packaging/Build-Installer.ps1)
#endif
#ifndef SourceDir
  #error SourceDir is required
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif
#ifndef RepoRoot
  #define RepoRoot ".."
#endif

#define AppName "NeveMedia"
#define AppExe "NeveMedia.Desktop.exe"
#define PlayerExe "NeveMediaPlayer.exe"
#define AppUrl "https://github.com/nolan129/NeveMedia"

[Setup]
; AppId identifies the installation for upgrades/uninstall. NEVER change it.
AppId={{6F1B7D4E-3A52-4C86-9D0B-5E8A21C4B7F3}
AppName={#AppName} (Media Toolkit)
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=nolan129
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoCopyright=Copyright (c) 2026 nolan129
; The user chooses the install folder (directory page is always shown on a fresh install).
DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
UsePreviousAppDir=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Default to a per-user install (no admin rights); the user may switch to "all users" in the first wizard page.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UsePreviousPrivileges=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=NeveMedia-Setup-{#AppVersion}
SetupIconFile={#RepoRoot}\src\Desktop\Assets\NeveMedia.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} (Media Toolkit)
LicenseFile={#RepoRoot}\LICENSE
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
LZMANumBlockThreads=4
; Close a running copy through the Restart Manager; the app relaunches itself only when /RELAUNCH=1 is passed (auto-update).
CloseApplications=yes
RestartApplications=no
CloseApplicationsFilter=*.exe,*.dll
AllowNoIcons=yes
ChangesAssociations=yes

[Languages]
Name: "vietnamese"; MessagesFile: "{#SourcePath}\Languages\Vietnamese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Offers the player in Windows' "Open with" list. It never takes over a file type by itself; the user chooses that.
; Files already opened with {#AppExe} keep working: it passes them on to the player.
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#PlayerExe}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}\SupportedTypes"; ValueType: string; ValueName: ".mp4"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}\SupportedTypes"; ValueType: string; ValueName: ".mkv"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}\SupportedTypes"; ValueType: string; ValueName: ".mov"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}\SupportedTypes"; ValueType: string; ValueName: ".avi"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}\SupportedTypes"; ValueType: string; ValueName: ".webm"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}\SupportedTypes"; ValueType: string; ValueName: ".m4v"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#PlayerExe}\SupportedTypes"; ValueType: string; ValueName: ".ts"; ValueData: ""

[Run]
; Interactive install: offer to start the app. Silent update (/SILENT /RELAUNCH=1): start it automatically.
; runasoriginaluser: in an all-users install the installer is elevated; the app must still start as the normal user, otherwise its single-instance
; pipe is unreachable from normal launches ("Access to the path is denied" when opening a file with the elevated instance running).
; Through explorer.exe: Setup runs with Windows' RedirectionGuard and child processes inherit it. An app started directly by Setup
; could not open anything behind a user-created symlink/junction (WinGet's ffmpeg, linked media folders) until it was restarted.
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#AppExe}"""; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#AppExe}"""; Flags: nowait runasoriginaluser; Check: ShouldRelaunch

[CustomMessages]
english.RemoveUserData=Also delete NeveMedia settings, history and downloaded AI models/runtime in %LOCALAPPDATA%\NeveMedia?%n%nChoose No to keep them (recommended if you plan to reinstall).
vietnamese.RemoveUserData=Xóa luôn cài đặt, lịch sử và model/runtime AI đã tải của NeveMedia trong %LOCALAPPDATA%\NeveMedia?%n%nChọn No để giữ lại (nên chọn nếu bạn định cài lại).

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;

function RmStartSession(var Session: DWORD; Flags: DWORD; SessionKey: String): DWORD;
  external 'RmStartSession@rstrtmgr.dll stdcall uninstallonly';
function RmRegisterResources(Session: DWORD; FileCount: UINT; Files: TArrayOfString; ProcessCount: UINT; Processes: DWORD_PTR; ServiceCount: UINT; Services: DWORD_PTR): DWORD;
  external 'RmRegisterResources@rstrtmgr.dll stdcall uninstallonly';
function RmShutdown(Session: DWORD; Flags: DWORD; Status: DWORD_PTR): DWORD;
  external 'RmShutdown@rstrtmgr.dll stdcall uninstallonly';
function RmEndSession(Session: DWORD): DWORD;
  external 'RmEndSession@rstrtmgr.dll stdcall uninstallonly';

// The tray process always runs, and a running program cannot be deleted. Setup closes running copies by itself (CloseApplications), the
// uninstaller does not. The Restart Manager asks only the processes that use these very files; another copy of NeveMedia is left alone.
procedure CloseRunningApp;
var
  Session, Error: DWORD;
  Files: TArrayOfString;
begin
  Error := RmStartSession(Session, 0, StringOfChar(' ', 64));
  if Error <> 0 then
  begin
    Log(Format('RmStartSession failed: %d', [Error]));
    Exit;
  end;
  try
    SetArrayLength(Files, 5);
    Files[0] := ExpandConstant('{app}\{#AppExe}');
    Files[1] := ExpandConstant('{app}\{#PlayerExe}');
    Files[2] := ExpandConstant('{app}\Recorder\NeveMedia.Recorder.Worker.exe');
    Files[3] := ExpandConstant('{app}\Tools\ffmpeg.exe');
    Files[4] := ExpandConstant('{app}\Tools\ffprobe.exe');
    Error := RmRegisterResources(Session, GetArrayLength(Files), Files, 0, 0, 0, 0);
    // 1 = RmForceShutdown: end a program that does not answer within Windows' time limit.
    if Error = 0 then Error := RmShutdown(Session, 1, 0);
    Log(Format('Closing running copies: %d', [Error]));
  finally
    RmEndSession(Session);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usUninstall then CloseRunningApp;
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\NeveMedia');
    if DirExists(DataDir) and (not UninstallSilent) then
      if MsgBox(CustomMessage('RemoveUserData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
