#ifndef AppVer
  #define AppVer "1.1.0"
#endif
#define ProductVersion GetVersionNumbersString("..\artifacts\" + AppVer + "\publish\GlassDock.exe")
[Setup]
AppId=GlassDock.jarommagtibay
AppName=GlassDock
AppVersion={#ProductVersion}
AppPublisher=2xOps
VersionInfoCompany=2xOps
AppPublisherURL=https://github.com/jarommagtibay/GlassDock
DefaultDirName={localappdata}\Programs\GlassDock
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern
DisableProgramGroupPage=yes
OutputDir=..\artifacts\{#AppVer}
OutputBaseFilename=GlassDock-Setup
SetupIconFile=GlassDock.ico
UninstallDisplayIcon={app}\GlassDock.exe
VersionInfoVersion={#ProductVersion}
Compression=lzma2/fast
AppMutex=Local\GlassDock.SingleInstance.v1
CloseApplications=no

[Tasks]
Name: replacetaskbar; Description: "Replace the Windows taskbar"
Name: startup; Description: "Start GlassDock with Windows"
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\artifacts\{#AppVer}\publish\GlassDock.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\GlassDock"; Filename: "{app}\GlassDock.exe"
Name: "{userdesktop}\GlassDock"; Filename: "{app}\GlassDock.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "GlassDock"; ValueData: """{app}\GlassDock.exe"""; Tasks: startup

[Run]
Filename: "{app}\GlassDock.exe"; Description: "Open GlassDock"; Tasks: replacetaskbar; Flags: postinstall nowait skipifsilent
Filename: "{app}\GlassDock.exe"; Parameters: "--no-replace-taskbar"; Description: "Open GlassDock"; Tasks: not replacetaskbar; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{app}\GlassDock.exe"; Parameters: "--restore-taskbar"; Flags: runhidden waituntilterminated skipifdoesntexist

[Code]
function InitializeUninstall(): Boolean;
begin
  Result := not CheckForMutexes('Local\GlassDock.SingleInstance.v1');
  if not Result then
    SuppressibleMsgBox('Exit GlassDock from its tray menu first ("Restore Windows taskbar and exit").', mbInformation, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Entry: String;
begin
  if (Step = usUninstall) and
     RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'GlassDock', Entry) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'GlassDock');
end;
