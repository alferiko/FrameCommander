const
  WindowColor = $392B20;
  Inset = 18;
  PanelRadius = 12;
  RowColor = $302317;
  LineColor = $534231;
  Sky = $F4C066;
  Pale = $F4ECE0;
  Muted = $CBB7A7;

var
  Cover: TPanel;
  DesktopCheck, LaunchCheck: TNewCheckBox;
  Wallet: TNewEdit;
  CopyButton: TNewButton;
  LegacyResources: TStringList;

function WantDesktop: Boolean;
begin
  Result := DesktopCheck.Checked;
end;

procedure PlaceLabel(LabelControl: TNewStaticText; Parent: TWinControl;
  X, Y, W, H, Size: Integer; Colour: TColor; Strong: Boolean);
begin
  LabelControl.Parent := Parent;
  LabelControl.AutoSize := False;
  LabelControl.ShowAccelChar := False;
  LabelControl.SetBounds(X, Y, W, H);
  LabelControl.Font.Size := Size;
  if Strong then LabelControl.Font.Style := [fsBold];
  if not HighContrastActive then
  begin
    LabelControl.StyleElements := [seClient, seBorder];
    LabelControl.Font.Color := Colour;
  end;
end;

function TextBlock(Owner: TWinControl; const Value: String; X, Y, W, H, Size: Integer;
                   Color: TColor; Strong: Boolean): TNewStaticText;
begin
  Result := TNewStaticText.Create(Owner);
  PlaceLabel(Result, Owner, X, Y, W, H, Size, Color, Strong);
  Result.WordWrap := True;
  Result.Caption := Value;
end;

function Button(Owner: TWinControl; const Value: String; X,Y,W: Integer;
                Handler: TNotifyEvent): TNewButton;
begin
  Result := TNewButton.Create(Owner);
  Result.Parent := Owner;
  Result.SetBounds(X, Y, W, ScaleY(30));
  Result.Caption := Value;
  Result.OnClick := Handler;
end;

function CheckBox(Owner: TWinControl; const Value: String; X,Y,W: Integer): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(Owner);
  Result.Parent := Owner;
  Result.SetBounds(X, Y, W, ScaleY(25));
  Result.Caption := Value;
  Result.Checked := True;
end;

procedure OpenLink(Sender: TObject);
var
  Code, Index: Integer;
  Link: String;
begin
  Index := TNewButton(Sender).Tag;
  case Index of
    -1: Link := GiftUrl;
    -2: Link := ShortGiftUrl;
    Desktop..WebView: Link := Parts[Index].Url;
  else
    Exit;
  end;
  if not ShellExec('open', Link, '', '', SW_SHOWNORMAL, ewNoWait, Code) then
    MsgBox(CustomMessage('OpenError') + #13#10 + Link, mbError, MB_OK);
end;

function LinkButton(Owner: TWinControl; const Value: String;
                    Index, X,Y,W: Integer): TNewButton;
begin
  Result := Button(Owner, Value + '  ↗', X, Y, W, @OpenLink);
  Result.Tag := Index;
  Result.Height := ScaleY(26);
  if Index = -1 then Result.Hint := GiftUrl
  else if Index = -2 then Result.Hint := ShortGiftUrl
  else Result.Hint := Parts[Index].Url;
  Result.ShowHint := True;
end;

procedure CopyWallet(Sender: TObject);
begin
  Wallet.SelectAll;
  SendMessage(Wallet.Handle, $0301, 0, 0);
  CopyButton.Caption := CustomMessage('Copied');
end;

{ Setup and uninstall share the same header and bottom navigation margins. }
procedure LayoutFrame(Form: TSetupForm; Header: TPanel; Image: TBitmapImage;
  Title, Description: TNewStaticText; Notebook: TNewNotebook; Cancel: TNewButton);
var
  Pad, W, IconSize: Integer;
begin
  Pad := ScaleX(Inset);
  W := Form.ClientWidth - 2*Pad;
  IconSize := ScaleX(36);
  Header.Height := 2*Pad + IconSize;
  Image.SetBounds(Pad+W-IconSize, Pad, IconSize, IconSize);
  Title.Font.Size := 15;
  Title.SetBounds(Pad, ScaleY(11), W-IconSize-Pad, ScaleY(27));
  Description.SetBounds(Pad, ScaleY(39), W-IconSize-Pad, ScaleY(32));
  Notebook.Left := Pad;
  Notebook.Width := W;
  Cancel.SetBounds(Pad+W-ScaleX(92), Form.ClientHeight-Pad-ScaleY(28), ScaleX(92), ScaleY(28));
end;

procedure LayoutWizard;
var
  NavTop, NavWidth, Space: Integer;
begin
  LayoutFrame(WizardForm, WizardForm.MainPanel, WizardForm.WizardSmallBitmapImage,
    WizardForm.PageNameLabel, WizardForm.PageDescriptionLabel, WizardForm.InnerNotebook, WizardForm.CancelButton);
  Space := ScaleX(8);
  NavTop := WizardForm.CancelButton.Top;
  NavWidth := WizardForm.CancelButton.Width;
  WizardForm.NextButton.SetBounds(WizardForm.CancelButton.Left-NavWidth-Space, NavTop, NavWidth, ScaleY(28));
  WizardForm.BackButton.SetBounds(WizardForm.NextButton.Left-NavWidth-Space, NavTop, NavWidth, ScaleY(28));
end;

function FlatPanel(Owner: TWinControl; X,Y,W,H: Integer; Fill: TColor): TPanel;
begin
  Result := TPanel.Create(Owner);
  Result.Parent := Owner;
  Result.BevelOuter := bvNone;
  Result.Caption := '';
  Result.SetBounds(X, Y, W, H);
  if not HighContrastActive then
  begin
    Result.StyleElements := [];
    Result.ParentBackground := False;
    Result.Color := Fill;
  end;
end;

function CreateRoundRectRgn(X1, Y1, X2, Y2, EllipseW, EllipseH: Integer): NativeUInt;
  external 'CreateRoundRectRgn@gdi32.dll stdcall';
function SetWindowRgn(Window: HWND; Region: NativeUInt; Redraw: Integer): Integer;
  external 'SetWindowRgn@user32.dll stdcall';
function DeleteObject(Obj: NativeUInt): Integer;
  external 'DeleteObject@gdi32.dll stdcall';

procedure ClipCorners(Control: TWinControl; Radius: Integer);
var
  Clip: NativeUInt;
  Diameter: Integer;
begin
  Diameter := 2 * ScaleX(Radius);
  Clip := CreateRoundRectRgn(0, 0, Control.Width + 1, Control.Height + 1, Diameter, Diameter);
  if Clip = 0 then Exit;
  { Windows owns the region after a successful SetWindowRgn. }
  if SetWindowRgn(Control.Handle, Clip, 1) = 0 then DeleteObject(Clip);
end;

function RoundedPanel(Owner: TWinControl; X,Y,W,H: Integer): TPanel;
begin
  Result := FlatPanel(Owner, X, Y, W, H, RowColor);
  ClipCorners(Result, PanelRadius);
end;

function Card(Page: TNewNotebookPage; Height: Integer): TPanel;
begin
  Result := RoundedPanel(Page, 0, BlockTop(Page, Height), Page.ClientWidth, Height);
end;

procedure Divider(Panel: TPanel; Y: Integer);
var
  Pad: Integer;
begin
  Pad := ScaleX(Inset);
  FlatPanel(Panel, Pad, Y, Panel.ClientWidth-2*Pad, 1, LineColor);
end;

procedure PageIcon(Panel: TPanel; const Glyph: String; Y: Integer);
var
  Icon: TNewStaticText;
begin
  Icon := TextBlock(Panel, Glyph, ScaleX(Inset), Y, ScaleX(28), ScaleY(28), 16, Sky, False);
  Icon.Font.Name := 'Segoe MDL2 Assets';
end;

#include "Pages.iss"

procedure MakeChecks;
var
  I, Y, W, LineHeight, NameX, RightX, RightW, Pad: Integer;
  Body: TNewNotebookPage;
  Glyph: String;
begin
  Checks := CreateCustomPage(wpWelcome, CustomMessage('CheckTitle'), CustomMessage('CheckDescription'));
  Body := Checks.Surface;
  W := Checks.SurfaceWidth;
  Pad := ScaleX(Inset);
  RightW := ScaleX(152);
  RightX := W - RightW - Pad;
  NameX := Pad + ScaleX(42);
  LineHeight := ScaleY(70);
  CheckList := Card(Body, LineHeight*3);
  for I := Desktop to WebView do
  begin
    Y := I * LineHeight;
    if I > Desktop then Divider(CheckList, Y);
    case I of
      Desktop: Glyph := #$E7F4;
      AspNet: Glyph := #$E701;
      WebView: Glyph := #$E774;
    end;
    PageIcon(CheckList, Glyph, Y+ScaleY(25));
    TextBlock(CheckList, Parts[I].Name, NameX, Y+ScaleY(14), RightX-NameX-ScaleX(4), ScaleY(22), 11, Pale, True);
    TextBlock(CheckList, Parts[I].Hint, NameX, Y+ScaleY(37), RightX-NameX-ScaleX(4), ScaleY(25), 9, Muted, False);
    Parts[I].Status := TextBlock(CheckList, '', RightX, Y+ScaleY(14), RightW, ScaleY(21), 10, Pale, True);
    Parts[I].Status.Alignment := taRightJustify;
    Parts[I].VersionLabel := TextBlock(CheckList, '', RightX, Y+ScaleY(37), RightW, ScaleY(21), 9, Muted, False);
    Parts[I].VersionLabel.Alignment := taRightJustify;
    Parts[I].Manual := LinkButton(CheckList, CustomMessage('Manual'), I,
                                  RightX, Y+ScaleY(34), RightW);
  end;
  Summary := TextBlock(Body, '', 0, 0, W, ScaleY(40), 10, Pale, False);
  InstallButton := Button(Body, CustomMessage('InstallMissing'), 0, 0, ScaleX(196), @InstallMissing);
  RefreshButton := Button(Body, CustomMessage('CheckAgain'), ScaleX(208), 0, ScaleX(170), @UpdateChecks);
end;

{ The artwork extends alongside the button row on both end pages. }
procedure MakeCovers;
var
  X, W, H, Gap, Top, ArtHeight, ArtWidth: Integer;
  P: TNewNotebookPage;
begin
  P := WizardForm.WelcomePage;
  H := P.ClientHeight;
  Gap := ScaleX(Inset);
  ArtHeight := WizardForm.ClientHeight - 2*Gap;
  ArtWidth := (ArtHeight * 542 + 493) div 986;
  Cover := FlatPanel(WizardForm, Gap, Gap, ArtWidth, ArtHeight, RowColor);
  WizardForm.WizardBitmapImage.Parent := Cover;
  WizardForm.WizardBitmapImage.Align := alClient;
  ClipCorners(Cover, PanelRadius);
  WizardForm.WizardBitmapImage2.Visible := False;
  X := ArtWidth + 2*Gap;
  W := WizardForm.ClientWidth - X - Gap;
  WizardForm.WelcomeLabel1.Visible := False;
  WizardForm.WelcomeLabel2.Visible := False;
  Top := H div 7;
  TextBlock(P, CustomMessage('Edition'), X, Top, W, ScaleY(23), 9, Sky, True);
  TextBlock(P, '{#Title}', X-ScaleX(2), Top+ScaleY(24), W, ScaleY(48), 22, Pale, True);
  TextBlock(P, SetupMessage(msgWelcomeLabel2), X, Top+ScaleY(84), W, ScaleY(84), 11, Pale, False);
  TextBlock(P, CustomMessage('NextStep'), X, Top+ScaleY(191), W, ScaleY(25), 11, Sky, True);
  TextBlock(P, CustomMessage('WhatNext'), X, Top+ScaleY(222), W, ScaleY(120), 10, Muted, False);

  P := WizardForm.FinishedPage;
  WizardForm.FinishedHeadingLabel.Visible := False;
  WizardForm.FinishedLabel.Visible := False;
  Top := ScaleY(31);
  TextBlock(P, SetupMessage(msgFinishedHeadingLabel), X, Top, W, ScaleY(36), 17, Pale, True);
  TextBlock(P, SetupMessage(msgFinishedLabel), X, Top+ScaleY(48), W, ScaleY(36), 10, Muted, False);
  LaunchCheck := CheckBox(P, CustomMessage('Launch'), X, Top+ScaleY(88), W);
  TextBlock(P, CustomMessage('Support'), X, Top+ScaleY(146), W, ScaleY(28), 12, Sky, True);
  TextBlock(P, CustomMessage('SupportText'), X, Top+ScaleY(180), W, ScaleY(49), 10, Pale, False);
  LinkButton(P, 'DonationAlerts', -1, X, Top+ScaleY(231), (W-ScaleX(10)) div 2);
  LinkButton(P, 'dalink.to/zer0k0', -2, X+(W+ScaleX(10)) div 2, Top+ScaleY(231), (W-ScaleX(10)) div 2);
  TextBlock(P, 'Ethereum (ETH)', X, Top+ScaleY(285), W-ScaleX(118), ScaleY(22), 9, Muted, False);
  Wallet := TNewEdit.Create(P);
  Wallet.Parent := P;
  Wallet.ReadOnly := True;
  Wallet.Text := Ethereum;
  Wallet.Font.Size := 9;
  Wallet.SetBounds(X,Top+ScaleY(312),W,ScaleY(28));
  CopyButton := Button(P, CustomMessage('Copy'), X+W-ScaleX(108),Top+ScaleY(276),ScaleX(108), @CopyWallet);
end;

procedure InitializeWizard;
begin
  ConfigureParts;
  LayoutWizard;
  MakeChecks;
  MakeCovers;
  MakeDirectoryPage;
  MakeReviewPage;
  MakeProgressPages;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  Cover.Visible := (CurPageID = wpWelcome) or (CurPageID = wpFinished);
  if CurPageID = wpReady then RefreshReview;
  if CurPageID = Downloads.ID then ShowProgress(DownloadMeter, 0, 0);
  if CurPageID = wpFinished then WizardForm.NextButton.Left := WizardForm.CancelButton.Left;
  if (CurPageID = Checks.ID) and not Busy then
  begin
    UpdateChecks(nil);
    if not WizardSilent and InstallButton.Visible then WizardForm.ActiveControl := InstallButton;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := not Busy;
  if not Result then Exit;
  if CurPageID = Checks.ID then
  begin
    UpdateChecks(nil);
    Result := WizardForm.NextButton.Enabled;
    if WizardSilent and not Result then Log(CustomMessage('NoSilent'));
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if PendingRestart then Result := CustomMessage('Restart')
  else if not Detect then Result := CustomMessage('NoSilent');
end;

{ Keep the installed program's normal uninstall entry, add our interactive UI
  switch only to the matching command. QuietUninstallString stays untouched. }
procedure RegisterRemovalUI;
var
  Key, Command, Target: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#SetupSetting("AppId")}') + '_is1';
  Target := ExpandConstant('{uninstallexe}');
  if RegQueryStringValue(HKCU64, Key, 'UninstallString', Command) and
      (CompareText(RemoveQuotes(Command), Target) = 0) then
    if not RegWriteStringValue(HKCU64, Key, 'UninstallString', '"' + Target + '" {#RemovalArgs}') then
      Log('Could not register the custom uninstall dialog.');
end;


{ Limit upgrades to exact files included in this package. Never sweep the
  application folder. Keep differing legacy files in a separate backup. }
procedure TrackResource;
var
  Prefix, Installed: String;
begin
  if LegacyResources = nil then Exit;
  Prefix := ExpandConstant('{app}\resources\');
  Installed := ExpandConstant(CurrentFileName);
  if CompareText(Copy(Installed, 1, Length(Prefix)), Prefix) = 0 then
    LegacyResources.Add(Copy(Installed, Length(Prefix)+1, Length(Installed)));
end;

function PathAttributes(Path: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall setuponly';

procedure MigrateResource(Rel: String);
var
  Root, Old, Installed, Backup, Dir: String;
begin
  Root := ExpandConstant('{app}');
  Old := AddBackslash(Root) + Rel;
  Installed := AddBackslash(Root) + 'resources\' + Rel;
  if not FileExists(Old) or not FileExists(Installed) then Exit;
  Dir := Old;
  while Length(Dir) > Length(Root) do
  begin
    if (PathAttributes(Dir) and $400) <> 0 then Exit;
    Dir := ExtractFileDir(Dir);
  end;
  if GetSHA256OfFile(Old) = GetSHA256OfFile(Installed) then
    DeleteFile(Old)
  else begin
    Backup := AddBackslash(Root) + 'resources\previous\' + Rel;
    if not FileExists(Backup) and ForceDirectories(ExtractFileDir(Backup)) then
      RenameFile(Old, Backup);
  end;
  Dir := ExtractFileDir(Old);
  while Length(Dir) > Length(Root) do
  begin
    if not RemoveDir(Dir) then Break;
    Dir := ExtractFileDir(Dir);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  I, Code: Integer;
begin
  if (CurStep = ssInstall) and FileExists(ExpandConstant('{app}\{#ProgramFile}')) and
     FileExists(ExpandConstant('{app}\Frame Commander.dll')) and
     FileExists(ExpandConstant('{app}\Frame Commander.deps.json')) and
     FileExists(ExpandConstant('{app}\Frame Commander.runtimeconfig.json')) then
    LegacyResources := TStringList.Create;
  if (CurStep = ssPostInstall) and (LegacyResources <> nil) then
  begin
    Log('Checking ' + IntToStr(LegacyResources.Count) + ' legacy resource paths');
    for I := 0 to LegacyResources.Count - 1 do
      try
        MigrateResource(LegacyResources[I]);
      except
        Log('Leaving previous file in place: ' + LegacyResources[I]);
      end;
    LegacyResources.Free;
    LegacyResources := nil;
  end;
  if CurStep = ssPostInstall then RegisterRemovalUI;
  if (CurStep = ssDone) and not WizardSilent and LaunchCheck.Checked and not PendingRestart then
    if not Exec(ExpandConstant('{app}\{#ProgramFile}'), '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, Code) then
      MsgBox(SysErrorMessage(Code), mbError, MB_OK);
end;
