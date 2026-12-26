; Fettle's installer. Build it with installer\build.ps1.
; /DTEST makes a copy that touches nothing real: its own name, no administrator rights, downloads from this computer, and it starts no downloaded file.

#ifndef Version
  #define Version "0.0.0"
#endif
#ifndef Files
  #define Files "..\artifacts\app"
#endif
#define DriverHash "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032"
#ifdef TEST
  #ifndef Name
    #define Name "Fettle Setup Test"
  #endif
  #define DriverUrl "http://127.0.0.1:8099/driver.exe"
  #define WebViewUrl "http://127.0.0.1:8099/webview.exe"
  #ifdef TESTHASH
    #define DriverHash TESTHASH
  #endif
#else
  #define Name "Fettle"
  ; The same file and hash as in Windows' package manager (namazso.PawnIO 2.2.0). Change both together.
  #define DriverUrl "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
  ; Microsoft's own link. It always gives the newest version, so the signature is checked in place of a hash.
  #define WebViewUrl "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
#endif

[Setup]
#ifdef TEST
AppId={#Name}
PrivilegesRequired=lowest
#else
AppId={{6F1B2B0E-5C1D-4B57-9C0E-0F2A7D9E4C31}
; Fettle can restart itself as administrator, so its files must be where only administrators can change them.
PrivilegesRequired=admin
#endif
AppName={#Name}
AppVersion={#Version}
AppPublisher=ADON DOMINIC
VersionInfoCopyright=Copyright (C) 2026 ADON DOMINIC
AppVerName={#Name} {#Version}
VersionInfoVersion={#Version}
DefaultDirName={autopf}\{#Name}
DisableProgramGroupPage=yes
DisableDirPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern dynamic
WizardImageFile=side.png
WizardSmallImageFile=small.png
WizardImageFileDynamicDark=side.png
WizardSmallImageFileDynamicDark=small.png
SetupIconFile=..\src\Fettle.App\fettle.ico
UninstallDisplayIcon={app}\Fettle.exe
UninstallDisplayName={#Name}
OutputDir=..\artifacts\installer
OutputBaseFilename=Fettle-{#Version}-setup
#ifdef TEST
Compression=none
#else
Compression=lzma2/max
#endif
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: desktop; Description: "Put Fettle on the desktop"; Flags: unchecked

[InstallDelete]
; An update leaves no files of the old version behind.
Type: filesandordirs; Name: "{app}\wwwroot"

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\Fettle.exe"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\Fettle.exe"; Tasks: desktop

[Run]
Filename: "{app}\Fettle.exe"; Description: "Open Fettle"; Flags: postinstall nowait skipifsilent

#ifndef TEST
[UninstallRun]
; Removes the tasks behind "Always open as administrator".
Filename: "{app}\Fettle.exe"; Parameters: "--forget-admin all"; Flags: runhidden; RunOnceId: "ForgetAdmin"
#endif

[Code]
const
#ifdef TEST
  Run = 'Software\FettleTrial';
#else
  Run = 'Software\Microsoft\Windows\CurrentVersion\Run';
#endif
#ifdef TEST
  Approved = 'Software\FettleTrial\Approved';
#else
  Approved = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';
#endif
  WebViewKey = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

var
  DriverPage: TInputOptionWizardPage;

function HasDriver: Boolean;
begin
#ifdef TEST
  Result := ExpandConstant('{param:hasdriver|0}') = '1';
#else
  Result := RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO') or RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO');
#endif
end;

function HasWebView: Boolean;
var V: String;
begin
#ifdef TEST
  Result := ExpandConstant('{param:haswebview|1}') = '1';
#else
  Result := (RegQueryStringValue(HKLM32, 'SOFTWARE\' + WebViewKey, 'pv', V) and (V <> '') and (V <> '0.0.0.0'))
    or (RegQueryStringValue(HKCU, 'Software\' + WebViewKey, 'pv', V) and (V <> '') and (V <> '0.0.0.0'));
#endif
end;

function WantsDriver: Boolean;
begin
  if HasDriver then Result := False
  else if WizardSilent then Result := ExpandConstant('{param:driver|0}') = '1'
  else Result := DriverPage.SelectedValueIndex = 0;
end;

procedure InitializeWizard;
begin
  DriverPage := CreateInputOptionPage(wpSelectTasks, 'Sensor driver', 'Do you want processor temperature and fan speed too?',
    'Windows does not give these readings to apps. They need PawnIO, a signed driver by the developer namazso (pawnio.eu). It is a separate product with its own terms, not part of Fettle.' + #13#10#13#10 +
    'It lets programs you run as administrator read the hardware directly. You can remove it at any time under Installed apps. Everything else in Fettle works without it.' + #13#10, True, False);
  DriverPage.Add('Yes, download and install the driver (3.4 MB)');
  DriverPage.Add('No. I can add it later from Fettle');
  if GetPreviousData('Driver', '') = 'no' then DriverPage.SelectedValueIndex := 1;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  if not HasDriver and not WantsDriver then SetPreviousData(PreviousDataKey, 'Driver', 'no');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = DriverPage.ID) and HasDriver;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = DriverPage.ID) and not WizardSilent and (DriverPage.SelectedValueIndex < 0) then
  begin
    MsgBox('Choose yes or no first.', mbInformation, MB_OK);
    Result := False;
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := 'Install to:' + NewLine + Space + ExpandConstant('{app}') + NewLine;
  if MemoTasksInfo <> '' then Result := Result + NewLine + MemoTasksInfo + NewLine;
  if WantsDriver or not HasWebView then Result := Result + NewLine + 'Download and install:' + NewLine;
  if not HasWebView then Result := Result + Space + 'Microsoft Edge WebView2 Runtime, which draws Fettle''s window' + NewLine;
  if WantsDriver then Result := Result + Space + 'PawnIO sensor driver 2.2.0' + NewLine;
end;

procedure Tell(Text: String);
begin
  Log(Text);
  SuppressibleMsgBox(Text, mbInformation, MB_OK, IDOK);
end;

function Progress(const Url, FileName: String; const Done, Total: Int64): Boolean;
begin
  Result := True;
end;

procedure Fetch(Url, BaseName, Hash: String);
var Problem: String;
begin
  try
    DownloadTemporaryFile(Url, BaseName, Hash, @Progress);
    exit;
  except
    Problem := GetExceptionMessage;
  end;
  Log('Download: ' + Problem);
  if Pos('hash', Lowercase(Problem)) > 0 then RaiseException('the downloaded file is not the expected one, so it was not opened')
  else RaiseException('it could not be downloaded. Check the internet connection');
end;

{ The folder of a downloaded file is open only to administrators while Setup runs as one. }
function Start(FileName, Params: String; var Code: Integer): Boolean;
begin
#ifdef TEST
  Log('TEST: would start ' + FileName + ' ' + Params);
  Code := StrToInt(ExpandConstant('{param:exitcode|0}'));
  Result := True;
#else
  Result := Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, Code);
#endif
end;

function FromMicrosoft(FileName: String): Boolean;
var Code: Integer;
begin
  Result := Exec(ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -NonInteractive -Command "$env:PSModulePath = $PSHOME + ''\Modules''; $s = Get-AuthenticodeSignature -LiteralPath ''' + FileName + '''; if ($s.Status -eq ''Valid'' -and $s.SignerCertificate.Subject -match ''O=Microsoft Corporation(,|$)'') { exit 0 }; exit 1"', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

procedure AddWebView;
var FileName: String; Code: Integer;
begin
  WizardForm.StatusLabel.Caption := 'Downloading the Microsoft Edge WebView2 Runtime';
  try
    Fetch('{#WebViewUrl}', 'webview.exe', '');
    FileName := ExpandConstant('{tmp}\webview.exe');
    if not FromMicrosoft(FileName) then RaiseException('the file is not signed by Microsoft');
    WizardForm.StatusLabel.Caption := 'Installing the Microsoft Edge WebView2 Runtime';
    if not Start(FileName, '/silent /install', Code) or (Code <> 0) then RaiseException('its installer stopped with code ' + IntToStr(Code));
    Log('WebView2 installed');
  except
    Tell('Fettle is installed, but it cannot open yet: the Microsoft Edge WebView2 Runtime is missing (' + GetExceptionMessage + '). Get it from Microsoft at developer.microsoft.com/microsoft-edge/webview2');
  end;
end;

procedure AddDriver;
var Code: Integer;
begin
  WizardForm.StatusLabel.Caption := 'Downloading the sensor driver';
  try
    Fetch('{#DriverUrl}', 'driver.exe', '{#DriverHash}');
    WizardForm.StatusLabel.Caption := 'Installing the sensor driver';
    if not Start(ExpandConstant('{tmp}\driver.exe'), '-install -silent', Code) or ((Code <> 0) and (Code <> 3010)) then RaiseException('its installer stopped with code ' + IntToStr(Code));
    Log('Driver installed');
    { Inno asks NeedRestart before this point, so say it here. }
    if Code = 3010 then Tell('Restart Windows to finish installing the sensor driver.');
  except
    Tell('Fettle is installed, but the sensor driver is not: ' + GetExceptionMessage + '.' + #13#10#13#10 + 'You can try again later from the Sensors page in Fettle.');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if not HasWebView then AddWebView;
    if WantsDriver then AddDriver;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  while Result and CheckForMutexes('{#Name == "Fettle" ? "FettleRunning" : "FettleRunningTest"}') do
    Result := SuppressibleMsgBox('Fettle is open. Close it first. If it is watching in the background, right-click its icon next to the clock and choose Quit.', mbError, MB_RETRYCANCEL, IDCANCEL) = IDRETRY;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Value, Data: String;
begin
  if CurUninstallStep <> usPostUninstall then exit;
  if RegQueryStringValue(HKCU, Run, 'Fettle', Value) and (Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Value)) > 0) then
  begin
    RegDeleteValue(HKCU, Run, 'Fettle');
    RegDeleteValue(HKCU, Approved, 'Fettle');
  end;
#ifdef TEST
  Data := ExpandConstant('{param:data|C:\none}');
#else
  Data := ExpandConstant('{localappdata}\Fettle');
#endif
  if DirExists(Data) and (SuppressibleMsgBox('Delete your Fettle history and settings too?' + #13#10#13#10 + 'If you used Clean-up, the old Windows settings are in there. Without them, Fettle can no longer put those settings back.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
    DelTree(Data, True, True, True);
end;
