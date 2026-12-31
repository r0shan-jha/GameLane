; Built by tools/build-installer.ps1, which passes AppVersion, SourceDir and OutputDir.
; With TestBuild defined, setup needs no admin rights and uses its own name, so it cannot touch a real install.
#ifdef TestBuild
  #define AppName "GameLane Test"
  #define Id "{{0C2D1B57-61C8-4B0E-9E0B-5C1D7A3F2E90}"
#else
  #define AppName "GameLane"
  #define Id "{{7E1B0A4C-3D52-4F7B-A6C1-92D84E5F1B36}"
#endif

[Setup]
; The id must never change. Windows uses it to recognize an update.
AppId={#Id}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
; GameLane runs with admin rights, so its files belong where only administrators can change them.
#ifdef TestBuild
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19041
; Setup and uninstall wait until the user has closed GameLane.
AppMutex=GameLane.Running
CloseApplications=no
SetupIconFile=..\src\GameLane\Assets\off.ico
UninstallDisplayIcon={app}\GameLane.exe
UninstallDisplayName={#AppName}
WizardStyle=modern dynamic
#ifdef TestBuild
Compression=lzma2/fast
#else
Compression=lzma2/max
#endif
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=GameLane-{#AppVersion}-setup
; The uninstaller offers to delete the choices of the user who runs it.
UsedUserAreasWarning=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "pawnio"; Description: "Install the PawnIO driver to read the processor temperature. Some anti-cheat programs, such as FACEIT, may block it."; Check: PawnMissing

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\GameLane.exe"; Comment: "Blocks internet access for everything except your game"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\GameLane.exe"; Tasks: desktopicon

[Run]
; Setup already has admin rights, so this start needs no second prompt.
Filename: "{app}\GameLane.exe"; Description: "Open GameLane"; Flags: postinstall nowait skipifsilent runascurrentuser

#ifdef TestBuild
[UninstallDelete]
Type: files; Name: "{app}\PawnIO_setup.exe"
#endif

[Code]
const
  PawnUrl = 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe';
  // Setup refuses any other file. Change it together with the version in the address.
  PawnSha256 = '1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032';
  ERROR_SUCCESS_REBOOT_REQUIRED = 3010;

var
  RestartForPawn: Boolean;

function PawnMissing: Boolean;
begin
#ifdef TestBuild
  Result := True;
#else
  Result := not FileExists(ExpandConstant('{commonpf64}\PawnIO\PawnIOLib.dll'));
#endif
end;

// A problem here never stops the GameLane setup. Only the processor temperature needs PawnIO.
procedure InstallPawn;
var
  Url, Problem: String;
  Code: Integer;
begin
  Url := PawnUrl;
#ifdef TestBuild
  Url := ExpandConstant('{param:PawnUrl|' + PawnUrl + '}');
#endif
  WizardForm.StatusLabel.Caption := 'Installing PawnIO...';
  try
    DownloadTemporaryFile(Url, 'PawnIO_setup.exe', PawnSha256, nil);
#ifdef TestBuild
    // The test only checks the download. It must not install a driver.
    CopyFile(ExpandConstant('{tmp}\PawnIO_setup.exe'), ExpandConstant('{app}\PawnIO_setup.exe'), False);
#else
    if not Exec(ExpandConstant('{tmp}\PawnIO_setup.exe'), '-install -silent', '', SW_HIDE, ewWaitUntilTerminated, Code) then
      Problem := SysErrorMessage(Code)
    else if Code = ERROR_SUCCESS_REBOOT_REQUIRED then
      RestartForPawn := True
    else if Code <> 0 then
      Problem := SysErrorMessage(Code);
#endif
  except
    Problem := GetExceptionMessage;
  end;
  if Problem = '' then exit;
  Log('PawnIO: ' + Problem);
  SuppressibleMsgBox('PawnIO was not installed, so GameLane will not show the processor temperature. Everything else works. You can get PawnIO from pawnio.eu later.' + #13#10#13#10 + Problem, mbInformation, MB_OK, IDOK);
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if (Step = ssPostInstall) and WizardIsTaskSelected('pawnio') then InstallPawn;
end;

function NeedRestart: Boolean;
begin
  Result := RestartForPawn;
end;

#ifndef TestBuild
procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Folder: String;
begin
  if Step <> usPostUninstall then exit;
  Folder := ExpandConstant('{userappdata}\GameLane');
  if FileExists(Folder + '\settings.json') and not UninstallSilent then
    if MsgBox('Delete your saved choices too?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      DeleteFile(Folder + '\settings.json');
      RemoveDir(Folder);
    end;
end;
#endif
