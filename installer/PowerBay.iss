; Instalador de PowerBay (Inno Setup 6).
; Uso: ISCC /DAppVersion=0.1.0 /DSourceDir=..\publish installer\PowerBay.iss
; Con /DSIGN=1 firma el instalador y el desinstalador con la herramienta "signtool" definida en la línea de comandos (/S).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif

[Setup]
AppId={{B766F41C-FE0A-4256-98C6-CBE50D16C4D3}
AppName=PowerBay
AppVersion={#AppVersion}
AppVerName=PowerBay {#AppVersion}
AppPublisher=PowerBay
AppPublisherURL=https://github.com/matiasdante/powerbay
AppSupportURL=https://github.com/matiasdante/powerbay/issues
DefaultDirName={autopf}\PowerBay
DefaultGroupName=PowerBay
UninstallDisplayIcon={app}\PowerBay.exe
SetupIconFile=..\src\PowerBay.App\Assets\icon.ico
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=PowerBay-{#AppVersion}-x64-setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Sin administrador por defecto (se instala en el perfil del usuario); el asistente permite elegir "para todos".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
VersionInfoVersion={#AppVersion}
#ifdef SIGN
SignTool=signtool
SignedUninstaller=yes
#endif

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Dirs]
; Carpeta para yt-dlp.exe (opcional, no se distribuye)
Name: "{app}\tools"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\PowerBay"; Filename: "{app}\PowerBay.exe"
Name: "{group}\{cm:UninstallProgram,PowerBay}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\PowerBay"; Filename: "{app}\PowerBay.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\PowerBay.exe"; Description: "{cm:LaunchProgram,PowerBay}"; Flags: nowait postinstall skipifsilent
