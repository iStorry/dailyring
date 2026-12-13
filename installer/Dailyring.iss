; Inno Setup script for the Dailyring installer.
; Built by .github/workflows/release.yml; to build by hand (Inno Setup 6):
;   dotnet publish Dailyring -c Release -o publish -p:SelfContained=true -p:Version=1.0.0
;   iscc /DAppVersion=1.0.0 installer\Dailyring.iss
; The installer lands in installer\Output\.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
; "1.2.0-beta.1" -> "1.2.0", for the file version fields
#define NumericVersion Copy(AppVersion, 1, Pos("-", AppVersion + "-") - 1)

[Setup]
AppId={{5A77C130-814D-4086-A2BD-E9FE8878164C}
AppName=Dailyring
AppVersion={#AppVersion}
AppVerName=Dailyring {#AppVersion}
AppPublisher=iStorry
AppPublisherURL=https://github.com/iStorry/dailyring
AppSupportURL=https://github.com/iStorry/dailyring/issues
AppUpdatesURL=https://github.com/iStorry/dailyring/releases
VersionInfoVersion={#NumericVersion}
VersionInfoProductVersion={#NumericVersion}
VersionInfoDescription=Dailyring Setup

; Per-user install: no admin prompt, and the app's background task and startup entry are per-user too.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Dailyring
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

OutputBaseFilename=Dailyring-{#AppVersion}-setup
SetupIconFile=..\Dailyring\Assets\AppIcon.ico
UninstallDisplayIcon={app}\Dailyring.exe
UninstallDisplayName=Dailyring
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
; Files are swapped while the app is closed (see PrepareToInstall), so no restart prompt is needed.
CloseApplications=no

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Clear out files left by an older version before copying the new ones.
Type: filesandordirs; Name: "{app}\*"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Dailyring"; Filename: "{app}\Dailyring.exe"
Name: "{autodesktop}\Dailyring"; Filename: "{app}\Dailyring.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Dailyring.exe"; Description: "{cm:LaunchProgram,Dailyring}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Undo what the app sets up for itself: the hourly task and the "Start with Windows" entry.
Filename: "{sys}\schtasks.exe"; Parameters: "/delete /tn Dailyring /f"; Flags: runhidden; RunOnceId: "DeleteTask"
Filename: "{sys}\reg.exe"; Parameters: "delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v Dailyring /f"; Flags: runhidden; RunOnceId: "DeleteRunEntry"
Filename: "{sys}\reg.exe"; Parameters: "delete HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run /v Dailyring /f"; Flags: runhidden; RunOnceId: "DeleteRunApproval"

[Code]
// Ends Dailyring processes running from the install folder (the tray app, or a background check),
// so their files can be replaced or removed. Copies running from anywhere else are left alone.
procedure StopInstalledApp();
var
  Code: Integer;
  Script: String;
begin
  Script := 'Get-Process Dailyring -ErrorAction SilentlyContinue | ' +
            'Where-Object { $_.Path -and $_.Path.StartsWith(''' + ExpandConstant('{app}') + '\'', ''OrdinalIgnoreCase'') } | ' +
            'Stop-Process -Force; Start-Sleep -Milliseconds 500';
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
       '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "' + Script + '"',
       '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopInstalledApp();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopInstalledApp();
  Result := True;
end;

// Sign-ins and history live in %LOCALAPPDATA%\Dailyring, outside the install folder: ask before removing them.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  DataDir := ExpandConstant('{localappdata}\Dailyring');
  if not DirExists(DataDir) then Exit;
  if UninstallSilent then Exit;
  if MsgBox('Also delete your game sign-ins and check-in history?' + #13#10#13#10 +
            'Keep them if you plan to install Dailyring again.',
            mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    DelTree(DataDir, True, True, True);
end;
