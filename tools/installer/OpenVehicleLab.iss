; The setup program a car owner downloads. Built only by tools/build-installer.ps1, which makes the files and passes
; AppVersion, Payload and OutputDir. It installs for this Windows user, needs no administrator rights, opens no port
; and writes nothing under %LOCALAPPDATA%\OpenVehicleLab, where recordings, settings and permissions live.

; Inno Setup is pinned: a new version is reviewed here and in tools/build-installer.ps1 together.
#if Ver != EncodeVer(6, 7, 3)
  #error This installer is built with Inno Setup 6.7.3 only.
#endif

#ifndef AppVersion
  #error Start tools/build-installer.ps1; it passes AppVersion, Payload and OutputDir.
#endif

#define AppName "OpenVehicleLab Car"
#define AppExe "OpenVehicleLab.Desktop.exe"

[Setup]
AppId={{6E0B3C4A-9D57-4B8E-9C2F-7A51D0E4B1F3}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=OpenVehicleLab project
UninstallDisplayName={#AppName}
DefaultDirName={localappdata}\Programs\OpenVehicleLab Car
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; The car build needs Windows 10 version 2004 for Bluetooth LE.
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=OpenVehicleLab-Setup-{#AppVersion}
SetupIconFile=..\..\src\OpenVehicleLab.Desktop\Assets\OpenVehicleLab.ico
UninstallDisplayIcon={app}\{#AppExe}
LicenseFile=..\..\LICENSE.md
InfoBeforeFile=before-install.txt
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Messages]
WelcomeLabel2=This puts [name/ver] on your computer. Nothing else needs to be installed.%n%nInstalling it does not connect to your car.

[Tasks]
Name: "desktopicon"; Description: "Put an icon on the Desktop"

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "Read your car with OpenVehicleLab"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "Read your car with OpenVehicleLab"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start {#AppName} now"; Flags: nowait postinstall skipifsilent
