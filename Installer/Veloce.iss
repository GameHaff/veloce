#ifndef AppVersion
  #define AppVersion "2.0.0-rc.2"
#endif
#ifndef SourceDir
  #define SourceDir "..\Build\Standalone"
#endif
#ifndef OutputDir
  #define OutputDir "..\Build\Installer"
#endif
#ifndef PresentMonFile
  #define PresentMonFile "..\Build\ThirdParty\PresentMon-2.6.0-x64.exe"
#endif

[Setup]
AppId={{D6C4BB10-30A7-4B8F-B0D8-E0B2DC5C0AA2}
AppName=Veloce
AppVersion={#AppVersion}
AppPublisher=GameHaff
DefaultDirName={autopf}\Veloce
DefaultGroupName=Veloce
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=Veloce-Setup-win-x64
#ifdef SignToolName
SignTool={#SignToolName}
SignedUninstaller=yes
#endif
SetupIconFile=..\Source\Veloce.App\Assets\Veloce.ico
UninstallDisplayIcon={app}\Veloce.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
AppMutex=Veloce_Gaming_System_Optimizer_Mutex
CloseApplications=no
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[CustomMessages]
english.InstallPresentMonTask=Install Intel PresentMon 2.6.0 x64 (for in-game FPS & frametime metrics, MIT License)
korean.InstallPresentMonTask=Intel PresentMon 2.6.0 x64 함께 설치 (게임 FPS·프레임타임 측정용, MIT 라이선스)

[Tasks]
Name: "presentmon"; Description: "{cm:InstallPresentMonTask}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\Veloce.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Veloce.PowerBroker.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PresentMonFile}"; DestDir: "{app}\Tools"; DestName: "PresentMon-2.6.0-x64.exe"; Tasks: presentmon; Flags: ignoreversion
Source: "ThirdParty\PresentMon\LICENSE.txt"; DestDir: "{app}\Licenses"; DestName: "PresentMon-LICENSE.txt"; Tasks: presentmon; Flags: ignoreversion
Source: "ThirdParty\PresentMon\THIRD_PARTY.txt"; DestDir: "{app}\Licenses"; DestName: "PresentMon-THIRD_PARTY.txt"; Tasks: presentmon; Flags: ignoreversion

[Icons]
Name: "{group}\Veloce"; Filename: "{app}\Veloce.exe"
Name: "{group}\Uninstall Veloce"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Veloce"; Filename: "{app}\Veloce.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Veloce.exe"; Description: "{cm:LaunchProgram,Veloce}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
var
  RemoveData: Boolean;

function IsVeloceRunning: Boolean;
begin
  Result := CheckForMutexes('Local\Veloce_Gaming_System_Optimizer_Mutex,Global\Veloce_Gaming_System_Optimizer_Mutex,Veloce_Gaming_System_Optimizer_Mutex');
end;

function HasPurgeOption: Boolean;
var I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/PURGEDATA') = 0 then Result := True;
end;

function InitializeUninstall: Boolean;
var
  Form: TSetupForm;
  Check: TNewCheckBox;
  LabelText: TNewStaticText;
  OKButton, CancelButton: TNewButton;
begin
  Result := True;
  RemoveData := False;
  if IsVeloceRunning then begin
    if not UninstallSilent then begin
      if ActiveLanguage = 'korean' then
        MsgBox('제거하기 전에 시스템 트레이 메뉴에서 Veloce를 종료해 주세요.', mbError, MB_OK)
      else
        MsgBox('Close Veloce from its system tray menu before uninstalling.', mbError, MB_OK);
    end;
    Result := False;
    exit;
  end;
  if UninstallSilent then begin
    { Silent removal preserves user data unless explicitly requested. }
    RemoveData := HasPurgeOption;
    exit;
  end;
  Form := CreateCustomForm(470, 170, False, False);
  try
    Form.Caption := 'Veloce';
    Form.ClientWidth := ScaleX(470);
    Form.ClientHeight := ScaleY(170);
    Form.Position := poScreenCenter;
    LabelText := TNewStaticText.Create(Form);
    LabelText.Parent := Form;
    LabelText.Left := ScaleX(16);
    LabelText.Top := ScaleY(16);
    LabelText.Width := ScaleX(438);
    LabelText.WordWrap := True;
    LabelText.AutoSize := False;
    LabelText.Height := ScaleY(60);
    if ActiveLanguage = 'korean' then
      LabelText.Caption := '기본적으로 설정과 게임 기록, 스냅샷 및 로그를 보존합니다. 스냅샷을 삭제하면 이전 시스템 설정을 복구하는 데 필요한 정보가 사라질 수 있습니다.'
    else
      LabelText.Caption := 'Settings, game history, snapshots and logs are kept by default. Deleting snapshots may remove information needed to restore system settings.';
    Check := TNewCheckBox.Create(Form);
    Check.Parent := Form;
    Check.Left := ScaleX(16);
    Check.Top := ScaleY(86);
    Check.Width := ScaleX(438);
    Check.Checked := False;
    if ActiveLanguage = 'korean' then Check.Caption := '사용자 데이터와 캐시도 삭제'
    else Check.Caption := 'Also delete user data and cache';
    OKButton := TNewButton.Create(Form);
    OKButton.Parent := Form;
    OKButton.Left := ScaleX(280);
    OKButton.Top := ScaleY(130);
    OKButton.Width := ScaleX(80);
    OKButton.Caption := SetupMessage(msgButtonOK);
    OKButton.ModalResult := mrOk;
    OKButton.Default := True;
    CancelButton := TNewButton.Create(Form);
    CancelButton.Parent := Form;
    CancelButton.Left := ScaleX(370);
    CancelButton.Top := ScaleY(130);
    CancelButton.Width := ScaleX(80);
    CancelButton.Caption := SetupMessage(msgButtonCancel);
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;
    Result := Form.ShowModal = mrOk;
    if Result then RemoveData := Check.Checked;
  finally
    Form.Free;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var DataDir, ErrorText: String;
begin
  if CurUninstallStep = usUninstall then begin
    if IsVeloceRunning then begin
      if not UninstallSilent then begin
        if ActiveLanguage = 'korean' then
          MsgBox('Veloce가 실행 중이어서 제거를 중단합니다. 트레이 메뉴에서 종료한 뒤 다시 시도하세요.', mbError, MB_OK)
        else
          MsgBox('Veloce is running and uninstall cannot continue. Close Veloce from the system tray and retry.', mbError, MB_OK);
      end;
      Abort;
    end;
  end;
  if CurUninstallStep = usPostUninstall then begin
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Veloce');
    if RemoveData then begin
      DataDir := ExpandConstant('{localappdata}\Veloce');
      if DirExists(DataDir) and not DelTree(DataDir, True, True, True) then begin
        if not UninstallSilent then begin
          if ActiveLanguage = 'korean' then
            ErrorText := '사용자 데이터를 삭제할 수 없습니다: ' + DataDir
          else
            ErrorText := 'Could not remove user data: ' + DataDir;
          MsgBox(ErrorText, mbError, MB_OK);
        end;
      end;
    end;
  end;
end;

function RemoveRunAsAdminToken(const RawValue: String; var Removed: Boolean): String;
var
  Work, Token, OutText: String;
  I, Len: Integer;
  HasTilde: Boolean;
  Ch: Char;
begin
  Removed := False;
  Work := Trim(RawValue);
  HasTilde := False;
  if (Length(Work) > 0) and (Work[1] = '~') then begin
    HasTilde := True;
    Delete(Work, 1, 1);
    Work := Trim(Work);
  end;
  OutText := '';
  Token := '';
  Len := Length(Work);
  for I := 1 to Len + 1 do begin
    if I <= Len then Ch := Work[I] else Ch := ' ';
    if (Ch = ' ') or (Ch = #9) then begin
      if Token <> '' then begin
        if CompareText(Token, 'RUNASADMIN') = 0 then
          Removed := True
        else if OutText = '' then
          OutText := Token
        else
          OutText := OutText + ' ' + Token;
        Token := '';
      end;
    end else
      Token := Token + Ch;
  end;
  if not Removed then
    Result := RawValue
  else if OutText = '' then
    Result := ''
  else if HasTilde then
    Result := '~ ' + OutText
  else
    Result := OutText;
end;

procedure ClearLegacyRunAsAdminFlag(const RootKey: Integer; const ExePath: String);
var
  LayersKey, RawValue, CleanedValue: String;
  Removed: Boolean;
begin
  LayersKey := 'Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers';
  if RegQueryStringValue(RootKey, LayersKey, ExePath, RawValue) then begin
    CleanedValue := RemoveRunAsAdminToken(RawValue, Removed);
    if Removed then begin
      if CleanedValue = '' then
        RegDeleteValue(RootKey, LayersKey, ExePath)
      else
        RegWriteStringValue(RootKey, LayersKey, ExePath, CleanedValue);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExePath: String;
begin
  if CurStep = ssPostInstall then begin
    ExePath := ExpandConstant('{app}\Veloce.exe');
    ClearLegacyRunAsAdminFlag(HKEY_CURRENT_USER, ExePath);
    ClearLegacyRunAsAdminFlag(HKEY_LOCAL_MACHINE, ExePath);
  end;
end;

