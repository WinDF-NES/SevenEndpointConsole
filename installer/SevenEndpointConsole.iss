#define MyAppName "SevenEndpoint Console"
#define MyAppVersion "1.5.6"
#define MyAppPublisher "NewEra Studio"
#define MyAppExeName "SevenEndpointConsole.exe"

[Setup]
AppId={{8F4B2E1A-6C3D-4E9F-9A21-7D5C1B0E3F42}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppSupportURL=https://github.com/WinDF-NES/SevenEndpointConsole
AppUpdatesURL=https://github.com/WinDF-NES/SevenEndpointConsole/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableDirPage=no
DisableProgramGroupPage=no
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
UsePreviousPrivileges=no
OutputDir=..\dist
OutputBaseFilename=SevenEndpointConsole-Setup-{#MyAppVersion}
SetupIconFile=..\Assets\SevenEndpoint.ico
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/fast
SolidCompression=no
CloseApplications=yes
RestartApplications=no
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} installer
VersionInfoProductName={#MyAppName}
VersionInfoVersion={#MyAppVersion}
VersionInfoCopyright=Copyright (C) 2026 NewEra Studio

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
en.StartupGroup=Startup options
zh.StartupGroup=启动选项
en.StartupTask=Start automatically at Windows sign-in
zh.StartupTask=Windows 登录时自动启动

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "{cm:StartupTask}"; GroupDescription: "{cm:StartupGroup}"

[Files]
Source: "..\dist\SevenEndpointConsole.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: """{app}\{#MyAppExeName}"""; Tasks: startup; Flags: uninsdeletevalue

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autoprograms}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall; Check: ShouldLaunchAfterUpdate

[Code]
function ShouldLaunchAfterUpdate: Boolean;
begin
  Result := (not WizardSilent) or (ExpandConstant('{param:UPDATE}') <> '');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  // v1.5.4's guard service accepts STOP; release the EXE before replacing it.
  // v1.5.5's service refuses ad-hoc STOP and is upgraded via the settings page.
  if CurStep = ssInstall then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop SevenEndpointGuard', '',
      SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
