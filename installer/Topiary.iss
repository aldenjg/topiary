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
; Declared without braces so both [Setup] and [Code] can derive their own form
; from one source: Windows lists this product under "{RawAppId}_is1".
#define RawAppId "6E1B4A0E-9C1D-4B84-9A63-2C5B3D7F4E21"

[Setup]
AppId={{{#RawAppId}}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
; Resolves to {localappdata}\Programs\Topiary, because PrivilegesRequired is
; lowest. Nothing here needs a machine-wide location.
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
; A per-user install, deliberately. The app's manifest is asInvoker and it
; elevates a separate short-lived helper only when the user asks for a fast MFT
; scan, so it never needs Program Files. Requiring admin here put a UAC prompt
; on top of SmartScreen's unsigned-publisher warning before the user had seen
; the app at all - two alarming dialogs to install a disk usage viewer.
PrivilegesRequired=lowest

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Evergreen bootstrapper: tiny stub that installs the WebView2 runtime if the
; machine lacks it (Windows 11 and updated Windows 10 already ship it). Run
; without elevation it installs the runtime for this user, which is all we need.
Source: "MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; \
  StatusMsg: "Installing Microsoft WebView2 runtime..."; Check: not IsWebView2Installed
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; \
  Flags: nowait postinstall skipifsilent

[Code]
// ---------------------------------------------------------------------------
// WebView2
// ---------------------------------------------------------------------------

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

// ---------------------------------------------------------------------------
// Earlier installs
//
// Topiary has shipped under more than one AppId, and until 0.9.1 it installed
// per machine. Windows keys "is this the same product?" on AppId and on the
// registry hive the entry lives in, so none of those older installs is replaced
// by this one: they accumulate in Apps & features instead. The 2025 build is
// the worst of them - it calls itself "version 1.0.0", so a dead app outranks
// the live one. Find them and offer to take them away.
// ---------------------------------------------------------------------------

const
  UninstallPath = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall';
  OurKeyName    = '{{#RawAppId}}_is1';

var
  OldNames:    TArrayOfString;  // what Apps & features calls each one
  OldCommands: TArrayOfString;  // the uninstaller to run
  OldFlags:    TArrayOfString;  // switches that uninstaller understands
  RemoveOld:   Boolean;

procedure NoteOldInstall(const DisplayName, Command, Flags: String);
var
  I, N: Integer;
begin
  // The same product is visible in more than one registry view; list it once.
  for I := 0 to GetArrayLength(OldCommands) - 1 do
    if CompareText(OldCommands[I], Command) = 0 then
      Exit;
  N := GetArrayLength(OldCommands);
  SetArrayLength(OldNames, N + 1);
  SetArrayLength(OldCommands, N + 1);
  SetArrayLength(OldFlags, N + 1);
  OldNames[N] := DisplayName;
  OldCommands[N] := Command;
  OldFlags[N] := Flags;
end;

// SkipOurOwn is true only for the hive this install writes to. An entry with
// our own AppId there is an ordinary upgrade and Inno Setup replaces it; the
// same AppId in HKLM is the old per-machine install, which it cannot see.
procedure FindOldInstalls(RootKey: Integer; SkipOurOwn: Boolean);
var
  Keys: TArrayOfString;
  I: Integer;
  SubKey, DisplayName, Command, Flags: String;
begin
  if not RegGetSubkeyNames(RootKey, UninstallPath, Keys) then
    Exit;
  for I := 0 to GetArrayLength(Keys) - 1 do
  begin
    if SkipOurOwn and (CompareText(Keys[I], OurKeyName) = 0) then
      Continue;
    SubKey := UninstallPath + '\' + Keys[I];
    if not RegQueryStringValue(RootKey, SubKey, 'DisplayName', DisplayName) then
      Continue;
    if CompareText(Copy(DisplayName, 1, 7), 'Topiary') <> 0 then
      Continue;
    if not RegQueryStringValue(RootKey, SubKey, 'UninstallString', Command) then
      Continue;
    // Only Inno Setup's own uninstaller is known to take these switches. Give
    // anything else no arguments and let its own window do the talking rather
    // than guess at a flag and have it behave in some way nobody asked for.
    Flags := '';
    if (Length(Keys[I]) > 4) and (CompareText(Copy(Keys[I], Length(Keys[I]) - 3, 4), '_is1') = 0) then
      Flags := '/SILENT /NORESTART /SUPPRESSMSGBOXES';
    NoteOldInstall(DisplayName, Command, Flags);
  end;
end;

// "C:\path with spaces\unins000.exe" /x  ->  exe and arguments
procedure SplitCommand(const Line: String; var Exe, Args: String);
var
  Rest: String;
  P: Integer;
begin
  Exe := Trim(Line);
  Args := '';
  if Exe = '' then
    Exit;
  if Exe[1] = '"' then
  begin
    Rest := Copy(Exe, 2, Length(Exe));
    P := Pos('"', Rest);
    if P > 0 then
    begin
      Args := Trim(Copy(Rest, P + 1, Length(Rest)));
      Exe := Copy(Rest, 1, P - 1);
    end;
  end
  else
  begin
    P := Pos(' ', Exe);
    if P > 0 then
    begin
      Args := Trim(Copy(Exe, P + 1, Length(Exe)));
      Exe := Copy(Exe, 1, P - 1);
    end;
  end;
end;

function DescribeOldInstalls: String;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to GetArrayLength(OldNames) - 1 do
    Result := Result + #13#10 + '    ' + OldNames[I];
end;

function InitializeSetup: Boolean;
var
  Question: String;
begin
  Result := True;
  RemoveOld := False;

  SetArrayLength(OldNames, 0);
  SetArrayLength(OldCommands, 0);
  SetArrayLength(OldFlags, 0);
  FindOldInstalls(HKLM32, False);
  FindOldInstalls(HKLM64, False);
  FindOldInstalls(HKCU, True);

  if GetArrayLength(OldCommands) = 0 then
    Exit;

  // Nobody is at the keyboard during a silent install, and removing another
  // program unasked is not a thing to do quietly. Leave them and carry on.
  if WizardSilent then
    Exit;

  Question :=
    'An earlier Topiary is still installed:' + #13#10 +
    DescribeOldInstalls + #13#10#13#10 +
    'Windows lists it as a separate program, so installing this version will ' +
    'leave you with both. Remove the earlier one now?' + #13#10#13#10 +
    'Windows may ask for permission.';
  RemoveOld := MsgBox(Question, mbConfirmation, MB_YESNO) = IDYES;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  I, ExitCode: Integer;
  Exe, Args: String;
begin
  Result := '';
  if not RemoveOld then
    Exit;
  for I := 0 to GetArrayLength(OldCommands) - 1 do
  begin
    SplitCommand(OldCommands[I], Exe, Args);
    if Exe = '' then
      Continue;
    if Trim(OldFlags[I]) <> '' then
      Args := Trim(Args + ' ' + OldFlags[I]);
    // ShellExec, not Exec: a per-machine uninstaller is manifested to require
    // administrator, and CreateProcess cannot start one from a process that is
    // not elevated. The result is deliberately ignored. The commonest failure
    // is the user declining that elevation prompt, which is an answer, not an
    // error, and a leftover entry in Apps & features is untidy, not broken -
    // neither is a reason to stop installing the thing they asked for.
    ShellExec('', Exe, Args, '', SW_SHOW, ewWaitUntilTerminated, ExitCode);
  end;
end;
