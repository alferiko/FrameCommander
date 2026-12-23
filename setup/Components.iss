const
  Desktop = 0;
  AspNet = 1;
  WebView = 2;
  NetKey = 'SOFTWARE\dotnet\Setup\InstalledVersions\x64';
  EdgeKey = 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  GiftUrl = 'https://www.donationalerts.com/r/zer0k0';
  ShortGiftUrl = 'https://dalink.to/zer0k0';
  Ethereum = '0xB1BFE7788D172aDc4a9E3E80a1D2ad781c95ACff';

type
  TComponentInfo = record
    Name, Hint, Url, FileName, Arguments, Installed: String;
    Status, VersionLabel: TNewStaticText;
    Manual: TNewButton;
  end;

var
  Parts: array [0..2] of TComponentInfo;
  Checks: TWizardPage;
  Downloads: TDownloadWizardPage;
  Installing: TOutputMarqueeProgressWizardPage;
  CheckList: TPanel;
  Summary: TNewStaticText;
  RefreshButton, InstallButton: TNewButton;
  Busy, PendingRestart: Boolean;

procedure ConfigureParts;
begin
  Parts[Desktop].Name := '.NET Desktop Runtime 8 (x64)';
  Parts[Desktop].Hint := CustomMessage('DesktopHint');
  Parts[Desktop].Url := 'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe';
  Parts[Desktop].FileName := 'windowsdesktop-runtime-win-x64.exe';
  Parts[Desktop].Arguments := '/install /quiet /norestart';

  Parts[AspNet].Name := 'ASP.NET Core Runtime 8 (x64)';
  Parts[AspNet].Hint := CustomMessage('AspHint');
  Parts[AspNet].Url := 'https://aka.ms/dotnet/8.0/aspnetcore-runtime-win-x64.exe';
  Parts[AspNet].FileName := 'aspnetcore-runtime-win-x64.exe';
  Parts[AspNet].Arguments := Parts[Desktop].Arguments;

  Parts[WebView].Name := 'Microsoft Edge WebView2 Runtime';
  Parts[WebView].Hint := CustomMessage('WebHint');
  Parts[WebView].Url := 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';
  Parts[WebView].FileName := 'MicrosoftEdgeWebview2Setup.exe';
  Parts[WebView].Arguments := '/silent /install';
end;

function RuntimeVersion(const Root, Framework, LibraryName: String): String;
var
  Base, Name: String;
  Patch, Best: Integer;
  Search: TFindRec;
begin
  Result := '';
  Best := -1;
  Base := AddBackslash(Root) + 'shared\' + Framework + '\';
  if FindFirst(Base + '8.0.*', Search) then
  try
    repeat
      Name := Search.Name;
      Patch := StrToIntDef(Copy(Name, 5, Length(Name)), -1);
      { A preview, an incomplete directory or a different major cannot satisfy net8.0. }
      if (Patch > Best) and (Name = '8.0.' + IntToStr(Patch)) and
         FileExists(Base + Name + '\' + LibraryName) and
         FileExists(Base + Name + '\' + Framework + '.deps.json') then
      begin
        Best := Patch;
        Result := Name;
      end;
    until not FindNext(Search);
  finally
    FindClose(Search);
  end;
end;

function WebViewVersion: String;
var
  V: String;
  Ver: Int64;
  I: Integer;
  Key: HKEY;
begin
  Result := '';
  for I := 0 to 2 do
  begin
    case I of
      0: Key := HKLM32;
      1: Key := HKCU;
      2: Key := HKCU32;
    end;
    if RegQueryStringValue(Key, EdgeKey, 'pv', V) and StrToVersion(V, Ver) and (Ver > 0) then
    begin
      Result := V;
      Exit;
    end;
  end;
end;

function Detect: Boolean;
var
  Root: String;
  I: Integer;
begin
  if not RegQueryStringValue(HKLM32, NetKey, 'InstallLocation', Root) or (Root = '') then
    Root := ExpandConstant('{commonpf64}\dotnet');
  Parts[Desktop].Installed := '';
  Parts[AspNet].Installed := '';
  if (RuntimeVersion(Root, 'Microsoft.NETCore.App', 'coreclr.dll') <> '') and
     DirExists(AddBackslash(Root) + 'host\fxr') then
  begin
    Parts[Desktop].Installed := RuntimeVersion(Root, 'Microsoft.WindowsDesktop.App', 'System.Windows.Forms.dll');
    Parts[AspNet].Installed := RuntimeVersion(Root, 'Microsoft.AspNetCore.App', 'Microsoft.AspNetCore.Hosting.dll');
  end;
  Parts[WebView].Installed := WebViewVersion;
  Result := True;
  for I := Desktop to WebView do
  begin
    Log(Parts[I].Name + ' = ' + Parts[I].Installed);
    if Parts[I].Installed = '' then Result := False;
  end;
end;

{ The header is taller than the navigation row. Use the window's client centre. }
function BlockTop(Page: TNewNotebookPage; H: Integer): Integer;
begin
  if IsUninstaller then
    Result := (UninstallProgressForm.ClientHeight - H) div 2 -
      UninstallProgressForm.OuterNotebook.Top - UninstallProgressForm.InnerNotebook.Top
  else
    Result := (WizardForm.ClientHeight - H) div 2 - WizardForm.OuterNotebook.Top - WizardForm.InnerNotebook.Top;
  if Result + H > Page.ClientHeight then Result := Page.ClientHeight - H;
  if Result < 0 then Result := 0;
end;

{ Centre the entire visible group, including any wrapped hint and download controls. }
procedure CentreChecks;
var
  H, Gap: Integer;
begin
  Gap := ScaleY(14);
  Summary.AdjustHeight;
  H := CheckList.Height + Gap + Summary.Height;
  if RefreshButton.Visible then H := H + Gap + RefreshButton.Height;
  CheckList.Top := BlockTop(Checks.Surface, H);
  Summary.Top := CheckList.Top + CheckList.Height + Gap;
  InstallButton.Top := Summary.Top + Summary.Height + Gap;
  RefreshButton.Top := InstallButton.Top;
end;

procedure UpdateChecks(Sender: TObject);
var
  Ready, Have: Boolean;
  I: Integer;
begin
  Ready := Detect;
  for I := Desktop to WebView do
  begin
    Have := Parts[I].Installed <> '';
    if Have then
    begin
      Parts[I].Status.Caption := '✓  ' + CustomMessage('Installed');
      Parts[I].VersionLabel.Caption := Parts[I].Installed;
      if not HighContrastActive then Parts[I].Status.Font.Color := $A2DB83;
    end
    else begin
      Parts[I].Status.Caption := CustomMessage('Missing');
      if not HighContrastActive then Parts[I].Status.Font.Color := $709BFF;
    end;
    Parts[I].VersionLabel.Visible := Have;
    Parts[I].Manual.Visible := not Have;
  end;
  if PendingRestart then Summary.Caption := CustomMessage('Restart')
  else if Ready then Summary.Caption := CustomMessage('AllReady')
  else Summary.Caption := CustomMessage('HelpMissing');
  InstallButton.Visible := not Ready and not PendingRestart;
  RefreshButton.Visible := not Ready;
  CentreChecks;
  WizardForm.NextButton.Enabled := Ready and not Busy and not PendingRestart;
end;

{ Only a fixed base name is sent to PowerShell. No user-controlled path or URL
  is evaluated as a command. An unavailable verifier means manual install only. }
function SignedByMicrosoft(I: Integer): Boolean;
var
  Args: String;
  Code: Integer;
begin
  { Microsoft uses both ".NET" and "Microsoft Corporation" as the common name. }
  Args := '-NoLogo -NoProfile -NonInteractive -Command "' +
    '$ErrorActionPreference=''Stop''; ' +
    'Import-Module -Name ($PSHOME+''\Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1''); ' +
    '$s=Get-AuthenticodeSignature -LiteralPath ''.\' +
    Parts[I].FileName + '''; $s.Status; $s.SignerCertificate.Subject; if ($s.Status -eq ''Valid'' -and ' +
    '$s.SignerCertificate.GetNameInfo(''SimpleName'',$false) -in ''.NET'',''Microsoft Corporation'' -and ' +
    '$s.SignerCertificate.Subject -match ''(?:^|, )O=Microsoft Corporation(?:,|$)'') ' +
    '{exit 0}; exit 1"';
  Result := ExecAndLogOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Args,
                 ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code, nil) and (Code = 0);
  Log('Signature verification exit code: ' + IntToStr(Code));
end;

function Fetch(I: Integer; var Error: String): Boolean;
begin
  Result := False;
  Downloads.Clear;
  Downloads.Add(Parts[I].Url, Parts[I].FileName, '');
  Downloads.Show;
  try
    try
      Downloads.Download;
      Result := True;
    except
      if not Downloads.AbortedByUser then Error := GetExceptionMessage;
    end;
  finally
    Downloads.Hide;
  end;
end;

function InstallPart(I: Integer; var Error: String): Boolean;
var
  Path, Verb: String;
  Code: Integer;
begin
  Result := False;
  Error := '';
  Path := ExpandConstant('{tmp}\') + Parts[I].FileName;
  try
    if not Fetch(I, Error) then Exit;
    Installing.SetText(Parts[I].Name, CustomMessage('Verify'));
    Installing.Show;
    try
      Installing.Animate;
      if not SignedByMicrosoft(I) then
      begin
        Error := CustomMessage('SignatureError');
        Exit;
      end;
      Log('Verified Microsoft installer: ' + Parts[I].FileName);
      Installing.SetText(Parts[I].Name, CustomMessage('InstallBody'));
      { .NET is installed machine-wide. WebView2 supports per-user installation. }
      if I = WebView then Verb := 'open' else Verb := 'runas';
      if not ShellExec(Verb, Path, Parts[I].Arguments, ExpandConstant('{tmp}'),
                       SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then
      begin
        Error := SysErrorMessage(Code);
        Exit;
      end;
      if (Code = 3010) or (Code = 1641) then
      begin
        PendingRestart := True;
        Exit;
      end;
      Detect;
      if Parts[I].Installed = '' then
      begin
        if Code <> 0 then Error := FmtMessage(CustomMessage('InstallFailed'),[IntToStr(Code)])
        else Error := CustomMessage('NotDetected');
        Exit;
      end;
      Result := True;
    finally
      Installing.Hide;
    end;
  finally
    DeleteFile(Path);
  end;
end;

function InstallRequired: Boolean;
var
  I: Integer;
  Error: String;
  Success: Boolean;
begin
  Result := False;
  for I := Desktop to WebView do
  begin
    Detect;
    if Parts[I].Installed = '' then
    begin
      Log('Installing ' + Parts[I].Name);
      try
        Success := InstallPart(I, Error);
      except
        Success := False;
        Error := GetExceptionMessage;
      end;
      if not Success then
      begin
        if Error <> '' then
        begin
          Log('Installation failed: ' + Error);
          MsgBox(Parts[I].Name + #13#10#13#10 + Error, mbError, MB_OK);
        end;
        Exit;
      end;
      Log('Component finished: ' + Parts[I].Name);
    end;
  end;
  Result := True;
end;

procedure InstallMissing(Sender: TObject);
begin
  if Busy or PendingRestart then Exit;
  Busy := True;
  InstallButton.Enabled := False;
  RefreshButton.Enabled := False;
  try
    if InstallRequired then
    begin
      Log('All requested components processed.');
    end;
  finally
    Busy := False;
    InstallButton.Enabled := True;
    RefreshButton.Enabled := True;
    UpdateChecks(nil);
  end;
end;
