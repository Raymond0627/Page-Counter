; ---------------------------------------------------------------------------
;  Lumeed Pcount - Inno Setup script
;
;  Build with:  installer\build-installer.ps1   (preferred, handles publish + staging)
;  Or directly: "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\setup.iss
;
;  Expected layout (produced by build-installer.ps1):
;    installer\staging\*  -> self-contained .NET 8 + Windows App SDK publish
;                             output (no runtime redistributable needed)
; ---------------------------------------------------------------------------

#define MyAppName        "Lumeed Pcount"
#define MyAppExeName     "LumeedPcount.exe"
#define MyAppPublisher   "Lumeed"
#define MyAppId          "{{04E7617D-06D6-4F5F-A29B-B66DDEF461CE}"

; Overridable at compile time, e.g. ISCC.exe /DMyAppVersion=1.2.0 setup.iss
#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#MyAppVersion}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\PdfPageCounter.App\Assets\AppIcon.ico
OutputDir=output
OutputBaseFilename=Lumeed-Pcount-Setup-{#MyAppVersion}-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
Uninstallable=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Self-contained .NET 8 + Windows App SDK (all runtimes bundled in the app
; folder, so no Windows App Runtime redistributable is required).
Source: "staging\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// Stops a running instance so an upgrade or uninstall can replace the files.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '',
      SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;
