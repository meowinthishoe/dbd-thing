; Lantern setup. Installs for the current user only, never asks for administrator rights,
; adds no autostart and no background service. Built by .github/workflows/build.yml:
;   ISCC /DAppVersion=1.0.0 installer\lantern.iss
#ifndef AppVersion
  #error AppVersion is missing
#endif

[Setup]
AppId={{6B0C3C0E-6E0B-4C51-9A35-0B1E6F1D7A42}
AppName=Lantern
AppVersion={#AppVersion}
AppVerName=Lantern {#AppVersion}
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Lantern
DisableProgramGroupPage=yes
DisableDirPage=auto
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
AppMutex=Local\Lantern.Running
SourceDir=..
OutputDir=dist
OutputBaseFilename=Lantern-Setup-{#AppVersion}
SetupIconFile=src\Lantern\lantern.ico
UninstallDisplayIcon={app}\Lantern.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; files of an older version that the new one no longer has
Type: files; Name: "{app}\*.dll"

[Icons]
Name: "{autoprograms}\Lantern"; Filename: "{app}\Lantern.exe"
Name: "{autodesktop}\Lantern"; Filename: "{app}\Lantern.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Lantern.exe"; Description: "{cm:LaunchProgram,Lantern}"; Flags: nowait postinstall skipifsilent

[Code]
{ Uninstalling leaves the settings and pictures unless you say otherwise. }
procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Data: String;
begin
  Data := ExpandConstant('{localappdata}\Lantern');
  if (Step = usPostUninstall) and not UninstallSilent and DirExists(Data) then
    if MsgBox('Also delete the settings, the saved key and the downloaded pictures?', mbConfirmation, MB_YESNO) = IDYES then
      DelTree(Data, True, True, True);
end;
