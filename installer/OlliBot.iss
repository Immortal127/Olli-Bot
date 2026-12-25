[Setup]
AppId=OlliBot
AppName=OlliBot
AppVersion=1.0
DefaultDirName={autopf}\OlliBot
DisableDirPage=yes
UsePreviousAppDir=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir=..\artifacts\installer
OutputBaseFilename=OlliBot-Setup
Compression=lzma2/fast
SolidCompression=yes

[Files]
Source: "Service.ps1"; Flags: dontcopy
Source: "..\artifacts\publish\appsettings.json"; DestDir: "{app}"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Excludes: "appsettings*.json,*.db,*.db-*,*.sqlite,*.sqlite-*,*.sqlite3,*.sqlite3-*,\browsers"; Flags: ignoreversion recursesubdirs createallsubdirs

[Code]
function RunServiceAction(Action: string): Boolean;
var
  ExitCode: Integer;
  Arguments: string;
begin
  Arguments := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ExpandConstant('{tmp}\Service.ps1') + '" -Action ' + Action +
    ' -Executable "' + ExpandConstant('{app}\OlliBot.Bot.exe') + '"';
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    Arguments, '', SW_HIDE, ewWaitUntilTerminated, ExitCode) and (ExitCode = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): string;
begin
  ExtractTemporaryFile('Service.ps1');
  if not RunServiceAction('Stop') then
    Result := 'Could not prepare the OlliBot service for installation.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    if not RunServiceAction('Register') then
      RaiseException('Could not register or restart the OlliBot service.');
end;
