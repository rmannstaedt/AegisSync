#define GuidePrefix "AegisSync-" + GuideEdition + "-"

[Setup]
AppId={{374B53E1-FB69-4F9B-BD0A-5A824F716247}
AppName=AegisSync Acceptance
AppVersion={#BuildVersion}
AppPublisher=visualtech.dk
DefaultDirName={autopf}\AegisSync Acceptance
DisableDirPage=yes
UsePreviousAppDir=no
DefaultGroupName=AegisSync Acceptance
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
Compression=lzma2
SolidCompression=yes
OutputDir={#BuildDir}
OutputBaseFilename={#SetupName}
LicenseFile={#RepoDir}\LICENSE
CloseApplications=no

[Types]
Name: "control"; Description: "Control machine"
Name: "firebird"; Description: "FIREBIRD endpoint"
Name: "aegis"; Description: "AEGIS endpoint"
Name: "custom"; Description: "Custom selection"; Flags: iscustom

[Components]
Name: "desktop"; Description: "AegisSync desktop app"; Types: control
Name: "cli"; Description: "AegisSync command-line tool"; Types: control
Name: "orchestrator"; Description: "Orchestrator service files"; Types: control
Name: "firebird"; Description: "FIREBIRD endpoint service files"; Types: firebird
Name: "aegis"; Description: "AEGIS endpoint service files"; Types: aegis

[Files]
Source: "{#BuildDir}\desktop\*"; DestDir: "{app}\Desktop"; Components: desktop; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#BuildDir}\cli\*"; DestDir: "{app}\Cli"; Components: cli; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#BuildDir}\service\*"; DestDir: "{app}\Service"; Components: orchestrator or firebird or aegis; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#RepoDir}\installer\Configure-Service.ps1"; DestDir: "{app}"; Components: orchestrator or firebird or aegis; Flags: ignoreversion
Source: "{#RepoDir}\installer\roles\Orchestrator.json"; DestDir: "{app}\Roles"; Components: orchestrator; Flags: ignoreversion
Source: "{#RepoDir}\installer\roles\Firebird.json"; DestDir: "{app}\Roles"; Components: firebird; Flags: ignoreversion
Source: "{#RepoDir}\installer\roles\Aegis.json"; DestDir: "{app}\Roles"; Components: aegis; Flags: ignoreversion
Source: "{#RepoDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\docs\{#GuidePrefix}Installation-Guide.pdf"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#BuildDir}\docs\{#GuidePrefix}User-Manual-Getting-Started.pdf"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#BuildDir}\docs\{#GuidePrefix}User-Reference.pdf"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#BuildDir}\docs\{#GuidePrefix}Administrators-Guide.pdf"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#RepoDir}\docs\AegisSync-AcceptanceInstallation.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#RepoDir}\docs\AegisSync-Operations.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#RepoDir}\docs\AegisSync-CliReference.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#RepoDir}\docs\PROJECT-GUIDE.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#RepoDir}\.agents\implementation-plans\completed\2026-12-14-two-way-sync.md"; DestDir: "{app}\.agents\implementation-plans\completed"; Flags: ignoreversion
Source: "{#BuildDir}\build-info.json"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\AegisSync"; Filename: "{app}\Desktop\AegisSync.Presentation.Wpf.exe"; Parameters: "--orchestrator-url aegissync://localhost:51428"; WorkingDir: "{app}\Desktop"; Components: desktop
Name: "{group}\Installation Guide"; Filename: "{app}\docs\{#GuidePrefix}Installation-Guide.pdf"
Name: "{group}\User Manual"; Filename: "{app}\docs\{#GuidePrefix}User-Manual-Getting-Started.pdf"
Name: "{group}\User Reference"; Filename: "{app}\docs\{#GuidePrefix}User-Reference.pdf"
Name: "{group}\Administrator's Guide"; Filename: "{app}\docs\{#GuidePrefix}Administrators-Guide.pdf"
Name: "{group}\Acceptance installation guide"; Filename: "{app}\docs\AegisSync-AcceptanceInstallation.md"
Name: "{group}\Operator guide"; Filename: "{app}\docs\AegisSync-Operations.md"

[InstallDelete]
; These three unversioned paths belong to the previous bundled guide set.
Type: files; Name: "{app}\docs\AegisSync-Installation-Guide.pdf"
Type: files; Name: "{app}\docs\AegisSync-User-Manual.pdf"
Type: files; Name: "{app}\docs\AegisSync-Administrators-Guide.pdf"

[Code]
function HasRegisteredRole(): Boolean;
begin
  Result :=
    RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\AegisSync.Orchestrator') or
    RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\AegisSync.Endpoint.Firebird') or
    RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\AegisSync.Endpoint.Aegis');
end;

function InitializeSetup(): Boolean;
begin
  Result := not HasRegisteredRole();
  if not Result then
    SuppressibleMsgBox('Stop and unregister the AegisSync acceptance services before replacing these binaries. See the acceptance installation guide for the data-preserving procedure.', mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    if CompareText(ExpandConstant('{app}'), ExpandConstant('{autopf}\AegisSync Acceptance')) <> 0 then
      RaiseException('Install AegisSync Acceptance at its standard Program Files path.');
end;

function InitializeUninstall(): Boolean;
begin
  Result := not HasRegisteredRole();
  if not Result then
    SuppressibleMsgBox('Stop and unregister the AegisSync acceptance services before removing these binaries. See the acceptance installation guide.', mbError, MB_OK, IDOK);
end;
