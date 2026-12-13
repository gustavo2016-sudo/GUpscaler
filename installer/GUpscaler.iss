#ifndef AppVersion
  #error AppVersion must be supplied by create-installer.ps1
#endif

[Setup]
AppId={{26508BED-5899-4873-8901-15276A4A6D45}
AppName=GUpscaler
AppVersion={#AppVersion}
AppPublisher=gustavo2016-sudo
AppPublisherURL=https://github.com/gustavo2016-sudo/GUpscaler
AppUpdatesURL=https://github.com/gustavo2016-sudo/GUpscaler/releases
VersionInfoVersion={#AppVersion}.0
DefaultDirName={localappdata}\Programs\GUpscaler
DefaultGroupName=GUpscaler
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=GUpscaler-Setup
SetupIconFile=..\src\GUpscaler\Assets\GUpscaler.ico
UninstallDisplayIcon={app}\GUpscaler.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\GUpscaler.Running
SetupMutex=Local\GUpscaler.Setup
CloseApplications=no
RestartApplications=no
DisableProgramGroupPage=yes
UninstallDisplayName=GUpscaler

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "Tools\*,Settings\*,Logs\*,Updates\*"

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked

[Icons]
Name: "{userprograms}\GUpscaler"; Filename: "{app}\GUpscaler.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\GUpscaler"; Filename: "{app}\GUpscaler.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\GUpscaler.exe"; WorkingDir: "{app}"; Description: "Launch GUpscaler"; Flags: nowait postinstall skipifsilent
Filename: "{app}\GUpscaler.exe"; WorkingDir: "{app}"; Flags: nowait; Check: IsUpdate

[Code]
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:GUUPDATE|0}') = '1';
end;

function InitializeSetup: Boolean;
var
  Attempts: Integer;
begin
  Result := True;
  if IsUpdate then begin
    Attempts := 0;
    while CheckForMutexes('Local\GUpscaler.Running') and (Attempts < 1200) do begin
      Sleep(100);
      Attempts := Attempts + 1;
    end;
    Result := not CheckForMutexes('Local\GUpscaler.Running');
    if not Result then MsgBox('Close GUpscaler before installing the update. The current installation was kept.', mbError, MB_OK);
  end;
end;
