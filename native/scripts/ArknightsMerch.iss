#ifndef Edition
  #define Edition "full"
#endif

#ifndef VersionTag
  #define VersionTag "v2.0"
#endif

#if Edition == "lite"
  #define AppIdGuid "{{9C5D7E2A-4B18-4F91-B320-6D8F41C3E202}"
  #define SelfRegKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{9C5D7E2A-4B18-4F91-B320-6D8F41C3E202}_is1"
  #define OtherRegKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{7A3E4C1B-2F90-4D62-A84B-5C1E90B2F101}_is1"
  #define AppName "TerraForge Lite"
  #define AppDisplayName "TerraForge Lite（泰拉造物工坊 精简版）"
  #define AppExeName "TerraForgeLite.exe"
  #define AppMutexName "Local\ArknightsMerchNative-Lite-App"
  #define EditionTag "Lite"
  #define FolderLabel "TerraForge Lite"
  #define SetupBaseName "TerraForge-Lite-" + VersionTag + "-Setup-win-x64"
  #define FallbackDataDir "ArknightsMerchNative-Lite"
  #define LegacyNetDir "明日方舟周边生成器-v2-精简版"
#else
  #define AppIdGuid "{{7A3E4C1B-2F90-4D62-A84B-5C1E90B2F101}"
  #define SelfRegKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{7A3E4C1B-2F90-4D62-A84B-5C1E90B2F101}_is1"
  #define OtherRegKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{9C5D7E2A-4B18-4F91-B320-6D8F41C3E202}_is1"
  #define AppName "TerraForge"
  #define AppDisplayName "TerraForge（泰拉造物工坊）"
  #define AppExeName "TerraForge.exe"
  #define AppMutexName "Local\ArknightsMerchNative-Full-App"
  #define EditionTag "Full"
  #define FolderLabel "TerraForge"
  #define SetupBaseName "TerraForge-Full-" + VersionTag + "-Setup-win-x64"
  #define FallbackDataDir "ArknightsMerchNative-Full"
  #define LegacyNetDir "明日方舟周边生成器-v2-完整版"
#endif

#ifndef PayloadDir
  #error "PayloadDir must be supplied via /DPayloadDir=..."
#endif
#ifndef OutputDir
  #define OutputDir "..\release_package"
#endif
#ifndef AppVersion
  #define AppVersion "2.0.0"
#endif

[Setup]
AppId={#AppIdGuid}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppDisplayName}
AppPublisher=TerraForge
DefaultDirName={code:GetDefaultInstallDir}
DefaultGroupName={#AppName}
DisableDirPage=no
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename={#SetupBaseName}
SetupIconFile=..\assets\shared\app-icon.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppDisplayName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
AppMutex={#AppMutexName}
DirExistsWarning=auto
AllowNoIcons=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
chinesesimplified.CreateDesktopIcon=创建桌面快捷方式(&D)
chinesesimplified.RemoveUserDataPrompt=是否同时删除本版本的用户数据和外部模板？%n%n选择「是」会删除 user-data、external-templates、本版本的本地备用目录和旧版缓存，包括恢复副本。请先备份。%n选择「否」将保留这些数据。
chinesesimplified.ConflictOtherEdition=所选安装目录与另一版本冲突（相同或相互嵌套），请选择独立文件夹。
chinesesimplified.ConflictUpgradeMove=检测到本版本已安装在：%n%1%n%n为避免产生重复安装残留，请保持原安装目录进行覆盖升级，或先卸载旧版本。
chinesesimplified.InvalidRemoveDataFlag=无效的 /REMOVEDATA 参数（仅接受 0 或 1）。
chinesesimplified.DirNotWritable=所选目录不可写入，请选择当前用户拥有写权限的目录（推荐非系统盘文件夹）。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{autoprograms}\{#AppName}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "立即启动 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: dirifempty; Name: "{app}\assets\fonts"
Type: dirifempty; Name: "{app}\assets\shared"
Type: dirifempty; Name: "{app}\assets\templates"
Type: dirifempty; Name: "{app}\assets"
Type: dirifempty; Name: "{app}"

[Code]
var
  gRemoveData: Boolean;
  gRemoveDataDecided: Boolean;
  gUninstallAppDir: string;

function NormalizeDir(const P: string): string;
begin
  Result := LowerCase(RemoveBackslashUnlessRoot(ExpandFilename(Trim(P))));
end;

function IsSameOrNested(const A, B: string): Boolean;
var
  NA, NB: string;
begin
  NA := NormalizeDir(A);
  NB := NormalizeDir(B);
  if (NA = '') or (NB = '') then
  begin
    Result := False;
    Exit;
  end;
  Result := (NA = NB) or
            (Pos(AddBackslash(NB), AddBackslash(NA)) = 1) or
            (Pos(AddBackslash(NA), AddBackslash(NB)) = 1);
end;

function CanWriteToDir(const DirPath: string): Boolean;
var
  Target, Probe: string;
  Created: Boolean;
begin
  Result := False;
  Created := False;
  Target := RemoveBackslashUnlessRoot(DirPath);
  if not DirExists(Target) then
  begin
    if not ForceDirectories(Target) then
      Exit;
    Created := True;
  end;
  Probe := AddBackslash(Target) + '.merch-write-test-' + GetDateTimeString('yyyymmddhhnnss', #0, #0) + '.tmp';
  try
    if SaveStringToFile(Probe, '1', False) then
    begin
      Result := True;
      DeleteFile(Probe);
    end;
  finally
    if Created then
      RemoveDir(Target);
  end;
end;

function GetDefaultInstallDir(Param: string): string;
var
  Candidate: string;
begin
  if DirExists('D:\') then
  begin
    Candidate := 'D:\{#FolderLabel}';
    if DirExists(Candidate) or CanWriteToDir('D:\') then
    begin
      Result := Candidate;
      Exit;
    end;
  end;
  Result := ExpandConstant('{localappdata}\Programs\{#FolderLabel}');
end;

function GetRegInstallLocation(const SubKey: string): string;
begin
  Result := '';
  RegQueryStringValue(HKCU, SubKey, 'InstallLocation', Result);
end;

function ValidateInstallDir(const TargetDir: string; var ErrMsg: string): Boolean;
var
  OtherDir, SelfDir: string;
begin
  Result := True;
  ErrMsg := '';

  OtherDir := GetRegInstallLocation('{#OtherRegKey}');
  if (OtherDir <> '') and IsSameOrNested(TargetDir, OtherDir) then
  begin
    ErrMsg := CustomMessage('ConflictOtherEdition');
    Result := False;
    Exit;
  end;

  SelfDir := GetRegInstallLocation('{#SelfRegKey}');
  if (SelfDir <> '') and (NormalizeDir(TargetDir) <> NormalizeDir(SelfDir)) then
  begin
    ErrMsg := FmtMessage(CustomMessage('ConflictUpgradeMove'), [SelfDir]);
    Result := False;
    Exit;
  end;

  if not CanWriteToDir(TargetDir) then
  begin
    ErrMsg := CustomMessage('DirNotWritable');
    Result := False;
    Exit;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ErrMsg: string;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    if not ValidateInstallDir(WizardDirValue, ErrMsg) then
    begin
      MsgBox(ErrMsg, mbError, MB_OK);
      Result := False;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ErrMsg: string;
begin
  Result := '';
  if not ValidateInstallDir(ExpandConstant('{app}'), ErrMsg) then
    Result := ErrMsg;
end;

function ParseRemoveDataFlag(var OutRemove: Boolean; var OutExplicit: Boolean): Boolean;
var
  I: Integer;
  Arg, Val: string;
begin
  Result := True;
  OutRemove := False;
  OutExplicit := False;
  for I := 1 to ParamCount do
  begin
    Arg := UpperCase(ParamStr(I));
    if Pos('/REMOVEDATA=', Arg) = 1 then
    begin
      Val := Copy(Arg, Length('/REMOVEDATA=') + 1, MaxInt);
      if Val = '1' then
      begin
        if OutExplicit and (not OutRemove) then
        begin
          Result := False;
          Exit;
        end;
        OutRemove := True;
        OutExplicit := True;
      end
      else if Val = '0' then
      begin
        if OutExplicit and OutRemove then
        begin
          Result := False;
          Exit;
        end;
        OutRemove := False;
        OutExplicit := True;
      end
      else
      begin
        Result := False;
        Exit;
      end;
    end;
  end;
end;

function InitializeUninstall(): Boolean;
var
  Explicit: Boolean;
begin
  gUninstallAppDir := ExpandConstant('{app}');
  gRemoveData := False;
  gRemoveDataDecided := False;
  if not ParseRemoveDataFlag(gRemoveData, Explicit) then
  begin
    if not UninstallSilent then
      MsgBox(CustomMessage('InvalidRemoveDataFlag'), mbError, MB_OK);
    Result := False;
    Exit;
  end;
  if Explicit then
  begin
    gRemoveDataDecided := True;
  end
  else if UninstallSilent then
  begin
    gRemoveData := False;
    gRemoveDataDecided := True;
  end;
  Result := True;
end;

function PathAttributes(Path: string): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function IsPlainDataTree(const Path: string): Boolean;
var
  Entry: TFindRec;
  Attr: LongWord;
begin
  Result := False;
  Attr := PathAttributes(Path);
  if (Attr = $FFFFFFFF) or ((Attr and $400) <> 0) then Exit;
  if FindFirst(AddBackslash(Path) + '*', Entry) then
  try
    repeat
      if (Entry.Name <> '.') and (Entry.Name <> '..') then
      begin
        if (Entry.Attributes and $400) <> 0 then Exit;
        if (Entry.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
          if not IsPlainDataTree(AddBackslash(Path) + Entry.Name) then Exit;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
  Result := True;
end;

procedure DeleteIfExistsTree(const Path: string);
begin
  if (Path <> '') and DirExists(Path) and IsPlainDataTree(Path) then
    DelTree(Path, True, True, True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  LocalFallback, OldNetCache: string;
begin
  if CurUninstallStep = usUninstall then
  begin
    if not gRemoveDataDecided then
    begin
      gRemoveData := MsgBox(CustomMessage('RemoveUserDataPrompt'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
      gRemoveDataDecided := True;
    end;
  end
  else if (CurUninstallStep = usPostUninstall) and gRemoveData then
  begin
    // Remove ONLY app-owned data subtrees; never wipe unrelated files if user chose a shared folder!
    DeleteIfExistsTree(AddBackslash(gUninstallAppDir) + 'user-data');
    DeleteIfExistsTree(AddBackslash(gUninstallAppDir) + 'external-templates');
    // Remove install folder itself only when completely empty (Inno also runs dirifempty after unins000 exits).
    if DirExists(gUninstallAppDir) then
      RemoveDir(gUninstallAppDir);

    // Clean up any legacy C-drive fallback dir for this exact edition (if ever created).
    LocalFallback := ExpandConstant('{localappdata}\{#FallbackDataDir}');
    DeleteIfExistsTree(LocalFallback);

    // Clean up any legacy .NET single-file extract cache for this edition.
    OldNetCache := ExpandConstant('{localappdata}\Temp\.net\{#LegacyNetDir}');
    DeleteIfExistsTree(OldNetCache);
  end;
end;
