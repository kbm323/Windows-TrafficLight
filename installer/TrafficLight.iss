; Inno Setup script for Windows TrafficLight.
; Build with build-installer.ps1, which publishes the app and passes AppVersion.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#define AppName "Windows TrafficLight"
#define AppExe "WindowsTrafficLight.exe"
#define AppUrl "https://github.com/kbm323/Windows-TrafficLight"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
#define RunValue "WindowsTrafficLight.Preview"
; Must match TrayApp.ControlWindowName.
#define ControlWindow "WindowsTrafficLight.Preview.Control"

[Setup]
AppId={{1667BBB3-9636-4BA3-8388-7B19480DBC96}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=PedroRuedas
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\kbm323\Windows TrafficLight
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist\installer
OutputBaseFilename=WindowsTrafficLight-Setup-{#AppVersion}
SetupIconFile=..\assets\TrafficLight.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ptbr.StartupTask=Iniciar automaticamente com o Windows
en.StartupTask=Start automatically with Windows
ptbr.LaunchApp=Abrir o Windows TrafficLight agora
en.LaunchApp=Launch Windows TrafficLight now
ptbr.CloseApp=Feche o Windows TrafficLight pelo ícone da bandeja antes de continuar.
en.CloseApp=Exit Windows TrafficLight from its tray icon before continuing.

[Tasks]
Name: "startup"; Description: "{cm:StartupTask}"; Flags: unchecked

[Files]
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autoprograms}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"

[Registry]
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "{#RunValue}"; ValueData: """{app}\{#AppExe}"""; Tasks: startup
Root: HKCU; Subkey: "{#RunKey}"; ValueType: none; ValueName: "{#RunValue}"; Flags: deletevalue; Tasks: not startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FindWindowByWindowName('{#ControlWindow}') <> 0 then
    Result := CustomMessage('CloseApp');
end;

function InitializeUninstall(): Boolean;
begin
  Result := FindWindowByWindowName('{#ControlWindow}') = 0;
  if not Result then
    MsgBox(CustomMessage('CloseApp'), mbError, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RegDeleteValue(HKEY_CURRENT_USER, '{#RunKey}', '{#RunValue}');
end;
