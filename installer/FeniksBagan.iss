#define MyAppName "Феникс-Баган"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "FeniksBagan"
#define MyAppExeName "FeniksBagan.exe"
#define KktSettingsExeName "KKT ATOL SETTINGS.exe"

[Setup]
AppId={{B1E3D8C2-9A74-4F8D-AE52-6DCE5F0B77A1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\FeniksBagan
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=FeniksBagan-Setup-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные задачи:"; Flags: unchecked
Name: "kktdesktopicon"; Description: "Создать ярлык KKT ATOL SETTINGS на рабочем столе"; GroupDescription: "Дополнительные задачи:"; Flags: unchecked
Name: "uninstalldesktopicon"; Description: "Создать ярлык удаления Феникс-Баган на рабочем столе"; GroupDescription: "Дополнительные задачи:"; Flags: unchecked

[Files]
Source: "..\artifacts\FeniksBagan-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\KKT-ATOL-SETTINGS-win-x64\*"; DestDir: "{app}\KKT ATOL SETTINGS"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\FeniksBagan-Data-Reset-win-x64\*"; DestDir: "{app}\FeniksBagan DATA RESET"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autoprograms}\\{#MyAppName}\\Удалить Феникс-Баган"; Filename: "{uninstallexe}"; WorkingDir: "{app}"
Name: "{autodesktop}\\Удалить Феникс-Баган"; Filename: "{uninstallexe}"; WorkingDir: "{app}"; Tasks: uninstalldesktopicon
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{autoprograms}\{#MyAppName}\KKT ATOL SETTINGS"; Filename: "{app}\KKT ATOL SETTINGS\{#KktSettingsExeName}"
Name: "{autoprograms}\{#MyAppName}\СБРОС ДАННЫХ И АДМИНИСТРАТОР"; Filename: "{app}\FeniksBagan DATA RESET\FeniksBagan Data Reset.exe"
Name: "{autodesktop}\KKT ATOL SETTINGS"; Filename: "{app}\KKT ATOL SETTINGS\{#KktSettingsExeName}"; Tasks: kktdesktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName}"; Flags: postinstall nowait skipifsilent
