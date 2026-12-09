; ShouTech ERP - Inno Setup installer script.
; Build with packaging/build-installer.ps1 on Windows (Inno Setup 6).
; Company data lives per Windows user under %LOCALAPPDATA%\ShouTech\ERP
; (AppPaths), outside the install folder: upgrades replace program
; files only, and uninstall asks before touching company data.

#ifndef MyAppVersion
  #define MyAppVersion "10.6.0"
#endif
#define MyAppName "ShouTech ERP"
#define MyAppPublisher "ShouTech Software"
#define MyAppExeName "ShouTech.ERP.exe"
#define MyPublishDir "publish"

[Setup]
AppId={{7E3A9C41-5B2D-4F08-9A6E-2C1D8B47F530}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\ShouTech ERP
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=output
OutputBaseFilename=ShouTech-ERP-Setup-{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupLogging=yes
LicenseFile=EULA.txt
#ifdef SignSetup
SignTool=shoutechsign
SignedUninstaller=yes
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
#ifdef IncludeDeviceIdentity
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
#else
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,StDevId.exe,StDevId.dll,StDevId.deps.json,StDevId.runtimeconfig.json"; Flags: ignoreversion recursesubdirs createallsubdirs
#endif

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Vendor activation (ShouTech employees only): sets the bundled
; PostgreSQL password. Unchecked by default so a customer running
; the installer never reaches it; the installing employee checks it.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--vendor-activate-postgres"; Description: "Activate bundled PostgreSQL (ShouTech employees only)"; Flags: postinstall skipifsilent unchecked
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  DeleteDataOnUninstall: Boolean;

{ StDevId is intentionally not installed or registered in customer
  packages until its receiving server exists. Uninstall still removes
  the scheduled task left by any older/internal build. }
#ifdef IncludeDeviceIdentity
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Started: Boolean;
begin
  if CurStep = ssPostInstall then
  begin
    if FileExists(ExpandConstant('{app}\\StDevId.exe')) then
    begin
      Started := ExecAsOriginalUser(ExpandConstant('{app}\\StDevId.exe'),
        '--install --home "' + ExpandConstant('{app}') + '"',
        ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
      if (not Started) or (ResultCode <> 0) then
        MsgBox('The device identity background task could not be installed.',
          mbInformation, MB_OK);
    end;
  end;
end;
#endif

function InitializeUninstall(): Boolean;
var
  Answer: Integer;
begin
  Result := True;
  DeleteDataOnUninstall := False;
  Answer := MsgBox(
    'Do you also want to delete the ShouTech company data of the current Windows user?' + #13#10 +
    'This removes company databases, backups, and settings under %LOCALAPPDATA%\ShouTech\ERP.' + #13#10 +
    'Choose No to keep the data (recommended).',
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2);
  DeleteDataOnUninstall := (Answer = IDYES);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  Removed: Boolean;
begin
  if CurUninstallStep = usUninstall then
  begin
    Removed := Exec(ExpandConstant('{sys}\\schtasks.exe'),
      '/Delete /TN "ShouTech Device Identity" /F', '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode);
    if (not Removed) or (ResultCode <> 0) then
      MsgBox('The ShouTech device identity scheduled task could not be removed automatically. ' +
        'Remove the task "ShouTech Device Identity" from Windows Task Scheduler.',
        mbInformation, MB_OK);
  end;
  if (CurUninstallStep = usPostUninstall) and DeleteDataOnUninstall then
    DelTree(ExpandConstant('{localappdata}\\ShouTech\\ERP'), True, True, True);
end;
