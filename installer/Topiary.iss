; Inno Setup script for Topiary.
; Build with installer\build-installer.ps1, which publishes the app and
; downloads the WebView2 bootstrapper before invoking ISCC on this file.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "publish"
#endif
; AppVersion may carry a pre-release suffix (1.0.0-rc1); VersionInfoVersion
; is a Windows file version and accepts digits and dots only.
#ifndef NumericVersion
  #define NumericVersion AppVersion
#endif

#define AppName "Topiary"
#define AppPublisher "Alden Jimenez Gonzalez"
#define AppURL "https://github.com/aldenjg/topiary"
#define AppExeName "Topiary.Desktop.exe"

[Setup]
AppId={{6E1B4A0E-9C1D-4B84-9A63-2C5B3D7F4E21}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=output
OutputBaseFilename=TopiarySetup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\assets\topiary.ico
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#AppExeName}
; Version metadata Windows shows in the file properties and in Programs & Features.
VersionInfoVersion={#NumericVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Disk Space Analyzer Setup
VersionInfoProductName={#AppName}
; Topiary itself never runs elevated; the installer needs admin only to write to
; Program Files, and the installed app is launched as the invoking user.
PrivilegesRequired=admin

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Evergreen bootstrapper: tiny stub that installs the WebView2 runtime if the
; machine lacks it (Windows 11 and updated Windows 10 already ship it).
Source: "MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; \
  StatusMsg: "Installing Microsoft WebView2 runtime..."; Check: not IsWebView2Installed
; runasoriginaluser: the installer is elevated, the app must not be. Topiary asks
; for administrator rights per fast scan, in a separate helper process.
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; \
  Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
// The Evergreen WebView2 runtime registers its version ("pv") under this
// client GUID; a present, non-trivial value means the runtime is installed.
function IsWebView2Installed: Boolean;
var
  Version: string;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) or
     RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version))
    and (Version <> '') and (Version <> '0.0.0.0');
end;
