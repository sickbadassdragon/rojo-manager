; Builds the Windows installer with Inno Setup. Run ..\build.ps1, which passes Version, Files and Output.
#define Repo "https://github.com/sickbadassdragon/rojo-manager"

[Setup]
AppId=RojoManager
AppName=Rojo Manager
AppVersion={#Version}
AppVerName=Rojo Manager {#Version}
AppPublisher=sickbadassdragon
AppPublisherURL={#Repo}
AppSupportURL={#Repo}/issues
AppUpdatesURL={#Repo}/releases
VersionInfoVersion={#Version}
DefaultDirName={autopf}\Rojo Manager
DisableDirPage=no
DisableProgramGroupPage=yes
; For this user only, so no administrator is needed: the right-click entries are the user's own too.
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#Output}
OutputBaseFilename=RojoManager-{#Version}-windows-x64-setup
SetupIconFile=..\Assets\rojo.ico
WizardSmallImageFile=logo.png
WizardSmallImageFileDynamicDark=logo.png
UninstallDisplayIcon={app}\RojoManager.exe
UninstallDisplayName=Rojo Manager
WizardStyle=modern dynamic
Compression=lzma2/max
SolidCompression=yes
; The app closes itself when asked (see PrepareToInstall), as it may only be in the tray.
CloseApplications=no
; The choices shown are the ones in use, which may have been changed in the app since.
UsePreviousTasks=no

[Tasks]
Name: contextmenu; Description: "Add ""Serve with Rojo"" to the folder right-click menu"
Name: startup; Description: "Start Rojo Manager in the background when Windows starts"; Flags: unchecked
Name: tray; Description: "Keep running in the system tray when the window is closed"
Name: desktopicon; Description: "Add a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Rojo Manager"; Filename: "{app}\RojoManager.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\Rojo Manager"; Filename: "{app}\RojoManager.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\RojoManager.exe"; Parameters: "setup --menu {code:OnOff|contextmenu} --startup {code:OnOff|startup} --tray {code:OnOff|tray}"; StatusMsg: "Saving your choices..."
Filename: "{app}\RojoManager.exe"; Description: "Open Rojo Manager"; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{app}\RojoManager.exe"; Parameters: "setup --menu off --startup off"; RunOnceId: "RemoveEntries"

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\RojoManager_is1';

function OnOff(Task: String): String;
begin
  if WizardIsTaskSelected(Task) then Result := 'on' else Result := 'off';
end;

function InstalledExe: String;
var
  Folder: String;
begin
  Result := '';
  if RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', Folder) then
    Result := AddBackslash(Folder) + 'RojoManager.exe';
end;

{ Starts the installed copy's own uninstaller, which says when it's done because of /TELL. }
procedure StartUninstaller;
var
  Command: String;
  Code: Integer;
begin
  if not RegQueryStringValue(HKCU, UninstallKey, 'UninstallString', Command) then exit;
  if not Exec(RemoveQuotes(Command), '/SILENT /TELL', '', SW_SHOW, ewNoWait, Code) then
    MsgBox('The uninstaller couldn''t be started: ' + SysErrorMessage(Code), mbError, MB_OK);
end;

{ A newer version replaces the installed one. The same version offers to uninstall instead. Silent runs always install. }
function InitializeSetup: Boolean;
var
  Installed: String;
  Theirs, Ours: Int64;
begin
  Result := True;
  if WizardSilent or (InstalledExe = '') or not FileExists(InstalledExe) then exit;
  if not RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', Installed) or not StrToVersion(Installed, Theirs) then exit;
  StrToVersion('{#Version}', Ours);
  Result := ComparePackedVersion(Ours, Theirs) > 0;
  if Result then exit;
  if ComparePackedVersion(Ours, Theirs) < 0 then
    MsgBox('A newer version of Rojo Manager (' + Installed + ') is already installed. To go back to {#Version}, uninstall the newer one first.', mbInformation, MB_OK)
  else if MsgBox('Rojo Manager is already installed. Do you want to uninstall it?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    StartUninstaller;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  I: Integer;
begin
  if Step <> usDone then exit;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/TELL') = 0 then MsgBox('Rojo Manager was removed. Your project list is kept.', mbInformation, MB_OK);
end;

{ Updates stay in the folder that was chosen before. }
function ShouldSkipPage(Page: Integer): Boolean;
begin
  Result := (Page = wpSelectDir) and (InstalledExe <> '') and FileExists(InstalledExe);
end;

{ Asks a running manager to stop its servers and close. False if the user or the manager refused. }
function CloseManager(Exe: String): Boolean;
var
  Code: Integer;
  Who: String;
begin
  Result := True;
  if not CheckForMutexes('RojoManager') or not FileExists(Exe) then exit;
  if IsUninstaller then Who := 'The uninstaller' else Who := 'Setup';
  Result := SuppressibleMsgBox('Rojo Manager is running. ' + Who + ' needs to close it, which will stop its servers.', mbConfirmation, MB_OKCANCEL, IDOK) = IDOK;
  if Result then
    Result := Exec(Exe, 'quit', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CloseManager(InstalledExe) then
    Result := 'Rojo Manager is still running. Close it, then try again.';
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseManager(ExpandConstant('{app}\RojoManager.exe'));
end;

{ When updating, start from what is on now instead of the defaults. }
procedure CurPageChanged(Page: Integer);
var
  Command, Folder: String;
  Saved: AnsiString;
begin
  if (Page <> wpSelectTasks) or (InstalledExe = '') or (ExpandConstant('{param:TASKS|-}{param:MERGETASKS|-}') <> '--') then exit;
  if not RegKeyExists(HKCU, 'Software\Classes\Directory\shell\RojoServe') then WizardSelectTasks('!contextmenu');
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Rojo Manager', Command) then WizardSelectTasks('startup');
  Folder := GetEnv('ROJO_MANAGER_HOME');
  if Folder = '' then Folder := GetEnv('USERPROFILE') + '\.rojo-manager';
  if LoadStringFromFile(Folder + '\settings.json', Saved) and (Pos('"CloseToTray": false', String(Saved)) > 0) then WizardSelectTasks('!tray');
end;
