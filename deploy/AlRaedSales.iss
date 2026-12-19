; Setup file for the program (Inno Setup 6). Build it with deploy\publish.ps1, which publishes the program first.
#define AppName "نظام الرائد للمبيعات"
#define AppExe "AlRaedSales.exe"
#define AppVersion "1.0.0"
; SQL Server Express LocalDB, copied here by publish.ps1, is installed silently on a machine without LocalDB: a new
; installation connects to LocalDB by default (defaults.json); SQL Server is set up by hand and chosen in the settings.
#define LocalDbMsi AddBackslash(SourcePath) + "..\artifacts\prereq\SqlLocalDB.msi"
#if !FileExists(LocalDbMsi)
  #error SqlLocalDB.msi is missing: run deploy\publish.ps1, which copies it to artifacts\prereq.
#endif

[Setup]
AppId={{6F2B6C31-5C1E-4C61-9D51-6A0E3D1B7A42}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppName}
DefaultDirName={autopf}\AlRaedSales
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\artifacts
OutputBaseFilename=AlRaedSales-Setup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\AlRaedSales\Assets\logo.ico
WizardStyle=modern

[Languages]
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\artifacts\AlRaedSales\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#LocalDbMsi}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsLocalDb

[Dirs]
; Activation key and trial data, shared by every Windows user of this machine.
Name: "{commonappdata}\AlRaedSales"; Permissions: users-modify

[Registry]
; The first installation date bounds the trial; kept when the program is removed, so reinstalling does not restart it.
Root: HKLM; Subkey: "Software\AlRaedSales"; ValueType: string; ValueName: "Installed"; ValueData: "{code:Today}"; Flags: createvalueifdoesntexist

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "msiexec.exe"; Parameters: "/i ""{tmp}\SqlLocalDB.msi"" /qn /norestart IACCEPTSQLLOCALDBLICENSETERMS=YES"; StatusMsg: "SQL Server Express LocalDB..."; Flags: waituntilterminated; Check: NeedsLocalDb
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// LocalDB registers each installed version under this key (15.0 for SQL Server 2019); any version is enough.
function Today(Param: String): String;
begin
  Result := GetDateTimeString('yyyy-mm-dd', '-', ':');
end;

function NeedsLocalDb: Boolean;
var Versions: TArrayOfString;
begin
  Result := not (RegGetSubkeyNames(HKLM64, 'SOFTWARE\Microsoft\Microsoft SQL Server Local DB\Installed Versions', Versions)
                 and (GetArrayLength(Versions) > 0));
end;
