#define AppName "Pi-Harness"
#define AppPublisher "Pi-Harness"

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#define AppExeName "Pi-Harness.cmd"

[Setup]
AppId={{6D3F9A10-7C42-4E8B-9A5D-2F1B0C3E4D56}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\{#AppName}
DefaultGroupName={#AppName}
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
DisableDirPage=no
AllowNoIcons=yes
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir=installer
OutputBaseFilename=Pi-Harness-setup-{#AppVersion}-win-x64
UninstallDisplayIcon={app}\runtime\bun.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na área de trabalho"; Flags: unchecked

[Files]
Source: "payload\backend\*"; DestDir: "{app}\backend"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "payload\runtime\bun.exe"; DestDir: "{app}\runtime"; Flags: ignoreversion
Source: "payload\tui\dist\*"; DestDir: "{app}\tui\dist"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "payload\tui\node_modules\*"; DestDir: "{app}\tui\node_modules"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "payload\tui\package.json"; DestDir: "{app}\tui"; Flags: ignoreversion
Source: "payload\tui\bun.lock"; DestDir: "{app}\tui"; Flags: ignoreversion
Source: "payload\Pi-Harness.cmd"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\START_HERE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\.env.example"; DestDir: "{app}"; DestName: ".env.example"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Abrir o {#AppName} agora"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\artifacts"
