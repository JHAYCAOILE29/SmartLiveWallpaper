; SmartLiveWallpaper Inno Setup Installer Script
; Reusable installer configuration for Release builds

#define MyAppName "SmartLiveWallpaper"
#define MyAppVersion "1.0.1"
#define MyAppPublisher "SmartLiveWallpaper"
#define MyAppExeName "SmartLiveWallpaper.exe"
#define ReleaseDir "bin\Release\net8.0-windows\win-x64"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"

#if GetFileProductVersion(ReleaseDir + "\" + MyAppExeName) != MyAppVersion
  #error The published application version does not match Setup. Run build.ps1 -BuildInstaller.
#endif

[Setup]
AppId={{8E4A2F1C-7B3D-4E9A-9C5F-1D2E3F4A5B6C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoTextVersion={#MyAppVersion}
VersionInfoProductVersion={#MyAppVersion}.0
VersionInfoProductTextVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
UsePreviousTasks=no
CloseApplications=yes
CloseApplicationsFilter={#MyAppExeName}
RestartApplications=no
OutputDir=Distribution
OutputBaseFilename=SmartLiveWallpaper-Setup
SetupIconFile=Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startupicon"; Description: "Start {#MyAppName} automatically when Windows starts"; GroupDescription: "Startup:"; Flags: unchecked; Check: not StartupRegistered

[Files]
; The self-contained bundle includes the managed and native runtimes. Never package the build tree.
Source: "{#ReleaseDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion; AfterInstall: RemoveLegacyRuntime

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: """{app}\{#MyAppExeName}"" --silent"; Flags: uninsdeletevalue; Check: StartupRequested

[Run]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--silent"; WorkingDir: "{app}"; Flags: nowait; Check: WasRunning
Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent; Check: not WasRunning

[Code]
var
  ResumeController: Boolean;

function StartupRegistered: Boolean;
begin
  Result := RegValueExists(HKCU, '{#RunKey}', '{#MyAppName}');
end;

function StartupRequested: Boolean;
begin
  Result := StartupRegistered or WizardIsTaskSelected('startupicon');
end;

function WasRunning: Boolean;
begin
  Result := ResumeController;
end;

procedure RemoveLegacyFile(Name, Digest: String);
var
  Path: String;
begin
  Path := ExpandConstant('{app}\') + Name;
  if not FileExists(Path) then Exit;
  try
    if CompareText(GetSHA256OfFile(Path), Digest) = 0 then begin
      if not DeleteFile(Path) then
        Log('Could not remove obsolete runtime file: ' + Name)
      else if ExtractFileDir(Name) <> '' then
        RemoveDir(ExtractFileDir(Path));  { Only succeeds for an empty language directory. }
    end;
  except
    Log('Skipping inaccessible legacy file: ' + Name);
  end;
end;

procedure RemoveLegacyRuntime;
begin
  { Only the original 1.0.0 package used this dependency manifest. Its loose
    System.Private.CoreLib.dll can shadow the library in the new bundle. }
  if not FileExists(ExpandConstant('{app}\SmartLiveWallpaper.deps.json')) then Exit;
  if CompareText(GetSHA256OfFile(ExpandConstant('{app}\SmartLiveWallpaper.deps.json')),
      'B6A004ADBC4796F044D3DF3638474FFC6A8EDD3BD37F5CE1FB52BF19BC2DFB58') <> 0 then Exit;
  Log('Removing verified v1.0.0 runtime files.');
  #include "obj\Release\net8.0-windows\win-x64\LegacyRuntime.iss"
  RemoveLegacyFile('SmartLiveWallpaper.dll', 'C79D589AC8587189C78DB69C986321C0673ED763ACA58168129E7D6D012120CC');
  RemoveLegacyFile('SmartLiveWallpaper.runtimeconfig.json', 'DA934FEF7277E1BB10F9F506681E9A1B4FB6CAA6B54041CF0A7A57FBCF918409');
  RemoveLegacyFile('SmartLiveWallpaper.deps.json', 'B6A004ADBC4796F044D3DF3638474FFC6A8EDD3BD37F5CE1FB52BF19BC2DFB58');
end;

function OpenPipe(Name: String; Access, Share, Security, Disposition, Flags, Template: Cardinal): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function WritePipe(Pipe: THandle; Data: AnsiString; Size: Cardinal; var Written: Cardinal; Overlapped: Cardinal): Boolean;
  external 'WriteFile@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Pipe: THandle;
  Command: AnsiString;
  Written: Cardinal;
  I: Integer;
begin
  Result := '';
  if not CheckForMutexes('Local\SmartLiveWallpaper.Controller') then Exit;
  ResumeController := True;
  { Ask the controller to stop its worker and release the tray icon before file replacement. }
  Pipe := OpenPipe('\\.\pipe\SmartLiveWallpaper.Controller.Wake', $40000000, 0, 0, 3, $00110000, 0);
  if Pipe <> THandle(-1) then begin
    try
      Command := 'SHUTDOWN'#13#10;
      if WritePipe(Pipe, Command, Length(Command), Written, 0) then
        Log('Requested graceful SmartLiveWallpaper controller and worker shutdown.');
    finally
      CloseHandle(Pipe);
    end;
    for I := 1 to 50 do begin
      if not CheckForMutexes('Local\SmartLiveWallpaper.Controller') then begin
        Log('SmartLiveWallpaper controller released its mutex.');
        Exit;
      end;
      Sleep(100);
    end;
  end;
  { Older releases do not understand SHUTDOWN. Use normal, non-forced Restart Manager handling. }
  Log('Deferring legacy application shutdown to Windows Restart Manager.');
end;
