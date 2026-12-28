#ifndef AppVersion
  #define AppVersion "0.3.3"
#endif

[Setup]
AppId={{B4C6D0E2-1F3A-4B5C-8D7E-9F0A1B2C3D4E}
AppName=琉璃岛
AppVersion={#AppVersion}
AppVerName=琉璃岛 {#AppVersion}
AppPublisher=Golcl
AppPublisherURL=https://github.com/Golcl/liuli-isle
AppSupportURL=https://github.com/Golcl/liuli-isle/issues
AppUpdatesURL=https://github.com/Golcl/liuli-isle/releases
DefaultDirName={localappdata}\Programs\LiuliIsle
DefaultGroupName=琉璃岛
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist\installer
OutputBaseFilename=LiuliIsle-Setup-{#AppVersion}
SetupIconFile=..\assets\icon.ico
UninstallDisplayIcon={app}\LiuliIsle.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=no
RestartIfNeededByRun=no
Uninstallable=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "在桌面创建琉璃岛快捷方式"; GroupDescription: "附加快捷方式:"; Flags: unchecked

[Files]
Source: "..\dist\pkg-{#AppVersion}\LiuliIsle\*"; DestDir: "{app}"; Excludes: "native\*,data\*,*.pdb,unins000.*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\dist\pkg-{#AppVersion}\LiuliIsle\native\*"; DestDir: "{app}\native"; Flags: onlyifdoesntexist

[Icons]
Name: "{autoprograms}\琉璃岛"; Filename: "{app}\LiuliIsle.exe"; IconFilename: "{app}\LiuliIsle.exe"
Name: "{autodesktop}\琉璃岛"; Filename: "{app}\LiuliIsle.exe"; IconFilename: "{app}\LiuliIsle.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LiuliIsle.exe"; Description: "运行琉璃岛"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\native\taskbar.ini"
Type: files; Name: "{app}\native\taskbar.log"

[Code]
procedure RemoveDataFolder;
var
  Dir: String;
begin
  Dir := ExpandConstant('{app}\data');
  if DirExists(Dir) then
  begin
    DelTree(Dir, True, True, True);
  end;
end;

procedure StopRunningApp;
var
  ResultCode: Integer;
begin
  Exec('powershell.exe',
    '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -Command "try { $e = [Threading.EventWaitHandle]::OpenExisting(''Local\LiuliIsle.Exit''); if ($e) { $e.Set(); $e.Dispose() } } catch {}; Wait-Process -Name LiuliIsle -Timeout 15 -ErrorAction SilentlyContinue"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningApp;
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    StopRunningApp;
  if CurUninstallStep = usPostUninstall then
  begin
    RemoveDataFolder;
    RemoveDir(ExpandConstant('{app}'));
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'LiuliIsle');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\LiuliIsle');
  end;
end;
