; Per-user installer. Used by build.ps1.
[Setup]
AppId={{C41B9D0E-52A7-4F0B-8E63-7D2A90C5B1F4}
AppName=USB Saver for Beyond
AppVersion={#Version}
AppPublisher=wetty_serial
DefaultDirName={localappdata}\Programs\UsbSaverForBeyond
DisableProgramGroupPage=yes
; asked on the first installation only: updates stay in the same folder
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=dist
OutputBaseFilename=UsbSaverForBeyond-Setup-{#Version}
SetupIconFile=src\UsbSaverForBeyond\app.ico
UninstallDisplayIcon={app}\UsbSaverForBeyond.exe
UninstallDisplayName=USB Saver for Beyond
CloseApplications=no
WizardStyle=modern
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[CustomMessages]
en.Launch=Start USB Saver for Beyond
ja.Launch=USB Saver for Beyond を起動
en.StillRunning=USB Saver for Beyond is still running. Quit it from its tray icon, then run this again.
ja.StillRunning=起動中の USB Saver for Beyond を終了できませんでした。タスクトレイのアイコンから終了して、もう一度実行してください。
en.NotRemoved=The camera setup could not be removed, so nothing was uninstalled.
ja.NotRemoved=カメラの登録を外せなかったため、削除を中止しました。

[Files]
Source: "{#App}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\USB Saver for Beyond"; Filename: "{app}\UsbSaverForBeyond.exe"

[Run]
Filename: "{app}\BeyondEye.exe"; Flags: nowait; Check: EyeWasRunning
Filename: "{app}\UsbSaverForBeyond.exe"; Description: "{cm:Launch}"; Flags: nowait postinstall skipifsilent
; an update from inside of the app: the user may be in VR, so no window
Filename: "{app}\UsbSaverForBeyond.exe"; Parameters: "--tray"; Flags: nowait; Check: WizardSilent

[Code]
var
  EyeRunning, AppEnded, Installed: Boolean;

function EyeWasRunning: Boolean;
begin
  Result := EyeRunning;
end;

function RunApp(Parameters: String): Boolean;
var
  Code: Integer;
begin
  Result := not FileExists(ExpandConstant('{app}\UsbSaverForBeyond.exe'))
    or (Exec(ExpandConstant('{app}\UsbSaverForBeyond.exe'), Parameters, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0));
end;

{ True when the marker was running. }
function EndEye: Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM BeyondEye.exe', '', SW_HIDE, ewWaitUntilTerminated, Code)
    and (Code = 0);
  Sleep(1000);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not RunApp('--quit') then
    Result := CustomMessage('StillRunning')
  else begin
    AppEnded := FileExists(ExpandConstant('{app}\UsbSaverForBeyond.exe'));
    EyeRunning := EndEye;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    Installed := True;
end;

{ A failed update must not leave the user, who may be in VR, without the camera and the app. }
procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if Installed or not AppEnded then
    Exit;
  if EyeRunning then
    Exec(ExpandConstant('{app}\BeyondEye.exe'), '', '', SW_HIDE, ewNoWait, Code);
  if WizardSilent then
    Exec(ExpandConstant('{app}\UsbSaverForBeyond.exe'), '--tray', '', SW_HIDE, ewNoWait, Code);
end;

function InitializeUninstall: Boolean;
begin
  Result := RunApp('--quit') and RunApp('--uninstall');
  if Result then
    EndEye
  else
    SuppressibleMsgBox(CustomMessage('NotRemoved'), mbError, MB_OK, IDOK);
end;
