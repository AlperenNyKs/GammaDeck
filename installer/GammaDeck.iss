; GammaDeck installer (Inno Setup 6)
; Local build:
;   dotnet publish src/GammaDeck/GammaDeck.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o publish
;   ISCC.exe installer\GammaDeck.iss
; The release workflow passes /DAppVersion and /DAppNumericVersion.

#ifndef AppVersion
  #define AppVersion "1.5.0"
#endif
#ifndef AppNumericVersion
  #define AppNumericVersion "1.5.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif

[Setup]
AppId={{7C0B7C1E-3B0D-4E0B-9D55-6A7B0C5D2F41}
AppName=GammaDeck
AppVersion={#AppVersion}
AppVerName=GammaDeck {#AppVersion}
AppPublisher=AlperenNyKs
AppPublisherURL=https://github.com/AlperenNyKs/GammaDeck
; Per user, no admin rights: GammaDeck does not need them, and updates can then run without a UAC prompt.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\GammaDeck
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\installer-output
OutputBaseFilename=GammaDeck-Setup-{#AppVersion}
SetupIconFile=..\src\GammaDeck\app.ico
UninstallDisplayIcon={app}\GammaDeck.exe
UninstallDisplayName=GammaDeck
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
VersionInfoVersion={#AppNumericVersion}
; The running app is asked to close in PrepareToInstall, see CloseGammaDeck.
CloseApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[CustomMessages]
english.StillRunning=GammaDeck is still running. Exit it from its tray icon and try again.
turkish.StillRunning=GammaDeck hâlâ çalışıyor. Tepsi simgesinden çıkış yapıp yeniden deneyin.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\GammaDeck"; Filename: "{app}\GammaDeck.exe"
Name: "{autodesktop}\GammaDeck"; Filename: "{app}\GammaDeck.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\GammaDeck.exe"; Description: "{cm:LaunchProgram,GammaDeck}"; Flags: nowait postinstall skipifsilent
; Update from inside the app: start the new version the way the old one was running.
Filename: "{app}\GammaDeck.exe"; Parameters: "{param:LAUNCHARGS|}"; Flags: nowait; Check: WizardSilent

[Code]
const
  WM_CLOSE = $0010;
  InstanceMutex = 'Local\GammaDeck.SingleInstance';

function FindWindowEx(Parent, After: HWND; ClassName: Longint; Title: String): HWND;
  external 'FindWindowExW@user32.dll stdcall';
function GetClassName(Wnd: HWND; Name: String; MaxCount: Integer): Integer;
  external 'GetClassNameW@user32.dll stdcall';

{ GammaDeck must never be killed: it puts the original screen colors back while closing. So its windows get
  a normal close request, which also works for versions that were run as a plain exe under any file name. }
function CloseGammaDeck: Boolean;
var
  Wnd: HWND;
  Name: String;
  Len, I: Integer;
begin
  if CheckForMutexes(InstanceMutex) then
  begin
    Wnd := FindWindowEx(0, 0, 0, 'GammaDeck');
    while Wnd <> 0 do
    begin
      Name := StringOfChar(#0, 256);
      Len := GetClassName(Wnd, Name, 256);
      if Pos('HwndWrapper[GammaDeck', Copy(Name, 1, Len)) = 1 then
        PostMessage(Wnd, WM_CLOSE, 0, 0);
      Wnd := FindWindowEx(0, Wnd, 0, 'GammaDeck');
    end;
    for I := 1 to 80 do
    begin
      if not CheckForMutexes(InstanceMutex) then Break;
      Sleep(100);
    end;
    Sleep(300); { the exe file is released just after the mutex }
  end;
  Result := not CheckForMutexes(InstanceMutex);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if CloseGammaDeck then Result := ''
  else Result := CustomMessage('StillRunning');
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseGammaDeck;
  if not Result then
    SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  { "Start with Windows" is written by the app itself. Profiles in %AppData%\GammaDeck are kept. }
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'GammaDeck');
end;
