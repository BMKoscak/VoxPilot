; VoxPilot installer (Inno Setup 6). Built by scripts/build-release.ps1, which passes AppVersion and StageDir.
#ifndef AppVersion
  #define AppVersion "4.0.0"
#endif
#ifndef StageDir
  #define StageDir "..\stage"
#endif

[Setup]
AppId=VoxPilot
AppName=VoxPilot
AppVersion={#AppVersion}
AppVerName=VoxPilot {#AppVersion}
AppPublisher=BMKoscak
AppPublisherURL=https://github.com/BMKoscak/VoxPilot
AppSupportURL=https://github.com/BMKoscak/VoxPilot/issues
AppUpdatesURL=https://github.com/BMKoscak/VoxPilot/releases
VersionInfoVersion={#AppVersion}
; Per user, so no administrator rights are needed. Same folder as versions 2 and 3.
DefaultDirName={localappdata}\Programs\VoxPilot
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
DisableDirPage=auto
DisableReadyPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=VoxPilot-Setup
SetupIconFile=..\desktop\Assets\voxpilot.ico
UninstallDisplayIcon={app}\app\VoxPilot.exe
UninstallDisplayName=VoxPilot
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes
CloseApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "sl"; MessagesFile: "compiler:Languages\Slovenian.isl"

[CustomMessages]
en.DesktopIcon=Create a desktop shortcut
sl.DesktopIcon=Ustvari bližnjico na namizju
en.StartWithWindows=Start VoxPilot with Windows
sl.StartWithWindows=Zaženi VoxPilot skupaj z Windows
en.Launch=Start VoxPilot
sl.Launch=Zaženi VoxPilot
en.RemoveData=Also delete your settings, nicknames and downloaded speech models?
sl.RemoveData=Ali želite izbrisati tudi nastavitve, vzdevke in prenesene govorne modele?

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked
Name: "startup"; Description: "{cm:StartWithWindows}"

[InstallDelete]
; Left over from older versions and replaced completely on every update.
Type: filesandordirs; Name: "{app}\app"
Type: filesandordirs; Name: "{app}\src"
Type: filesandordirs; Name: "{app}\bin"
Type: filesandordirs; Name: "{app}\runtime"
Type: filesandordirs; Name: "{app}\Assets"
Type: files; Name: "{app}\Uninstall-VoxPilot.exe"
Type: files; Name: "{app}\source_cache_hint.txt"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\VoxPilot"; Filename: "{app}\app\VoxPilot.exe"
Name: "{userdesktop}\VoxPilot"; Filename: "{app}\app\VoxPilot.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "VoxPilot"; ValueData: """{app}\app\VoxPilot.exe"" --background"; Tasks: startup; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "VoxPilot"; Tasks: not startup; Flags: deletevalue uninsdeletevalue
; The entry of the old custom installer, otherwise VoxPilot would be listed twice.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\VoxPilot"; ValueType: none; Flags: deletekey

[Run]
Filename: "{app}\app\VoxPilot.exe"; Description: "{cm:Launch}"; Flags: nowait postinstall skipifsilent

[Code]
procedure StopVoxPilot();
var
  Code: Integer;
  Script: String;
begin
  { Also ends the speech worker: node.exe from our folder only, never another Node.js program. }
  Script := '-NoProfile -ExecutionPolicy Bypass -Command "Get-Process VoxPilot -ErrorAction SilentlyContinue | Stop-Process -Force; ' +
            'Get-Process node -ErrorAction SilentlyContinue | Where-Object { $_.Path -like ''' + ExpandConstant('{localappdata}\Programs\VoxPilot') + '\*'' } | Stop-Process -Force; Start-Sleep -Milliseconds 500"';
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Script, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

{ Versions before 3.2.1 could contain links to a developer folder. Remove the link, never what it points to. }
procedure RemoveOldFolder(Name: String);
var
  Path: String;
  Code: Integer;
begin
  Path := ExpandConstant('{app}\') + Name;
  if not DirExists(Path) then exit;
  Exec(ExpandConstant('{cmd}'), '/c rmdir "' + Path + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if DirExists(Path) then DelTree(Path, True, True, True);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    StopVoxPilot();
    RemoveOldFolder('node_modules');
    RemoveOldFolder('models');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then StopVoxPilot();
  if (CurUninstallStep = usPostUninstall) and DirExists(ExpandConstant('{localappdata}\VoxPilot')) then
    if SuppressibleMsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(ExpandConstant('{localappdata}\VoxPilot'), True, True, True);
end;
