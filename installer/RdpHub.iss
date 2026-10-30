; RDP Hub installer (Inno Setup 6). Build with tools\build-installer.ps1, which publishes the app first.
; By default one installer for both PC types: x64 (Intel/AMD) and ARM64 (Snapdragon). Both builds include .NET.
; Compiled with /DArch=arm64 it's an ARM64-only installer (rdphub_arm64_setup_<version>.exe). Same AppId,
; so either installer upgrades or replaces the other.

#define AppName "RDP Hub"
#define AppExe "RdpHub.exe"
#define SourceX64 "..\publish\x64"
#define SourceArm64 "..\publish\arm64"
#ifndef Arch
  #define Arch "both"
#endif
#if Arch == "arm64"
  #define AppVersion GetVersionNumbersString(SourceArm64 + "\" + AppExe)
#else
  #define AppVersion GetVersionNumbersString(SourceX64 + "\" + AppExe)
#endif

[Setup]
; Never change AppId: it's how Windows recognises upgrades and the uninstaller.
AppId={{6F3B2C1E-8A4D-4E7B-9C21-5D0F7A9B3E12}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Quantex Secure LLC
AppCopyright=Copyright (c) 2026 Joshua L. Gibson
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Install just for the current user (no admin prompt), with the option to install for everyone.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
; "x64compatible" covers Intel/AMD and ARM64 (which can also run x64); the Files section picks the native build.
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.17763
WizardStyle=modern
SetupIconFile=..\src\RdpHub\Assets\RdpHub.ico
; Shown as an "I accept" page during setup.
LicenseFile=..\LICENSE
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir=Output
#if Arch == "arm64"
OutputBaseFilename=rdphub_arm64_setup_{#AppVersion}
#else
OutputBaseFilename=RdpHub-Setup-{#AppVersion}
#endif
#ifdef Sign
; build-installer.ps1 defines the "rdphub" sign tool (GIBSON-CA for test builds, Artifact Signing for releases);
; it signs setup and the uninstaller.
SignTool=rdphub
SignedUninstaller=yes
#endif
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
; Close a running RDP Hub before replacing its files.
CloseApplications=yes
CloseApplicationsFilter={#AppExe}
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Upgrades overwrite every file (ignoreversion). Nothing outside the app's own files is ever deleted.
#if Arch == "arm64"
Source: "{#SourceArm64}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#else
Source: "{#SourceX64}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: not IsArm64
Source: "{#SourceArm64}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: IsArm64
#endif

Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// Uninstall keeps your PCs, groups and settings unless you say otherwise.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{userappdata}\RdpHub');
    if DirExists(DataDir) and not UninstallSilent then
      if MsgBox('Also delete your saved PCs, groups and settings?' + #13#10 + #13#10 +
                'Choose No to keep them for a future install. (Saved passwords stay in Windows Credential Manager either way.)',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
