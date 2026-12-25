; OpenHC2Windows installer (Inno Setup 6).
; Build with desktop\installer\build-installer.ps1; the app must be published to ..\dist first.

#ifndef AppVersion
  #define AppVersion "0.1.4"
#endif

#define AppName "OpenHC"
#define AppPublisher "OpenHC"
#define AppUrl "https://atomgit.com/lqsxy/OpenHC2Windows"
#define AppExe "OpenHC.Desktop.exe"
; Stable application id; do not change between releases.
#define AppId "{{374EB2C1-D119-456C-91A7-9C1C67B16DC9}"

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
AppUpdatesURL={#AppUrl}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
MinVersion=10.0.17763
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=output
OutputBaseFilename=OpenHC-Setup-{#AppVersion}-x64
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\app\OpenHC.Desktop\Assets\openhc.ico
UninstallDisplayIcon={app}\{#AppExe}
LicenseFile=..\..\LICENSE
InfoBeforeFile=install-notes.txt
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
VersionInfoVersion=0.1.4.0
VersionInfoProductVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} installer
VersionInfoProductName={#AppName}

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"; Flags: checkedonce

[Files]
; Self-contained publish. Never ship the user's identity/trust/log files.
Source: "..\dist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,openhc-identity.json,trust.bin,*.log,logs\*"
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
{ 安装/升级/卸载前结束正在运行的 OpenHC（包括最小化到托盘的实例），
  否则 exe/DLL 被占用，卸载会残留文件、再次安装会失败。 }
procedure StopOpenHC();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM OpenHC.Desktop.exe /F', '',
    SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function InitializeSetup(): Boolean;
begin
  StopOpenHC();
  Result := True;
end;

function InitializeUninstall(): Boolean;
begin
  StopOpenHC();
  Result := True;
end;

