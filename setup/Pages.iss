{ Keep Inno's directory picker, file labels and progress controls connected to
  the installer. Only their layout and presentation are changed. }
type
  TMeter = record
    Native: TNewProgressBar;
    Track, Fill: TPanel;
    Percent: TNewStaticText;
  end;

var
  ReviewPath, ReviewShortcut: TNewStaticText;
  AppMeter, DownloadMeter: TMeter;

procedure PlaceHint(Page: TNewNotebookPage; Panel: TPanel; Hint: TNewStaticText);
var
  Gap: Integer;
begin
  Gap := ScaleY(14);
  PlaceLabel(Hint, Page, 0, 0, Page.ClientWidth, ScaleY(40), 10, Pale, False);
  Hint.WordWrap := True;
  Hint.AdjustHeight;
  Panel.Top := BlockTop(Page, Panel.Height + Gap + Hint.Height);
  Hint.Top := Panel.Top + Panel.Height + Gap;
end;

procedure MakeDirectoryPage;
var
  Page: TNewNotebookPage;
  Panel: TPanel;
  Pad, W, NameX, BrowseWidth, FieldTop: Integer;
begin
  Page := WizardForm.SelectDirPage;
  WizardForm.SelectDirBitmapImage.Visible := False;
  WizardForm.SelectDirBrowseLabel.Visible := False;
  Panel := Card(Page, ScaleY(170));
  Pad := ScaleX(Inset);
  W := Panel.ClientWidth - 2*Pad;
  NameX := Pad + ScaleX(42);
  PageIcon(Panel, #$F12B, ScaleY(25));
  TextBlock(Panel, '{#Title}', NameX, ScaleY(14), W-ScaleX(42), ScaleY(22), 11, Pale, True);
  PlaceLabel(WizardForm.DiskSpaceLabel, Panel, NameX, ScaleY(37), W-ScaleX(42), ScaleY(23), 9, Muted, False);

  BrowseWidth := ScaleX(100);
  FieldTop := ScaleY(70);
  WizardForm.DirEdit.Parent := Panel;
  WizardForm.DirEdit.Font.Size := 10;
  WizardForm.DirEdit.SetBounds(Pad, FieldTop + (ScaleY(30)-WizardForm.DirEdit.Height) div 2,
    W-BrowseWidth-ScaleX(10), WizardForm.DirEdit.Height);
  WizardForm.DirBrowseButton.Parent := Panel;
  WizardForm.DirBrowseButton.SetBounds(Pad+W-BrowseWidth, FieldTop, BrowseWidth, ScaleY(30));
  Divider(Panel, ScaleY(117));
  DesktopCheck := CheckBox(Panel, CustomMessage('DesktopIcon'), Pad, ScaleY(131), W);
  DesktopCheck.Font.Size := 10;
  PlaceHint(Page, Panel, WizardForm.SelectDirLabel);
end;

procedure MakeReviewPage;
var
  Page: TNewNotebookPage;
  Panel: TPanel;
  NameX, W: Integer;
begin
  Page := WizardForm.ReadyPage;
  Panel := Card(Page, ScaleY(140));
  NameX := ScaleX(Inset) + ScaleX(42);
  W := Panel.ClientWidth - NameX - ScaleX(Inset);
  PageIcon(Panel, #$F12B, ScaleY(25));
  TextBlock(Panel, SetupMessage(msgWizardSelectDir), NameX, ScaleY(14), W, ScaleY(22), 11, Pale, True);
  ReviewPath := TextBlock(Panel, '', NameX, ScaleY(37), W, ScaleY(23), 9, Muted, False);
  ReviewPath.WordWrap := False;
  Divider(Panel, ScaleY(70));
  PageIcon(Panel, #$E7F4, ScaleY(95));
  TextBlock(Panel, CustomMessage('ShortcutTitle'), NameX, ScaleY(84), W, ScaleY(22), 11, Pale, True);
  ReviewShortcut := TextBlock(Panel, '', NameX, ScaleY(107), W, ScaleY(23), 9, Muted, False);
end;

procedure ShowFolderPath(LabelControl: TNewStaticText; const Path: String);
var
  W, Keep: Integer;
begin
  W := LabelControl.Width;
  LabelControl.Hint := Path;
  LabelControl.AutoSize := True;
  LabelControl.Caption := MinimizePathName(Path, LabelControl.Font, W);
  { A single folder name can itself be wider than the card. }
  Keep := Length(Path) div 2;
  while (LabelControl.Width > W) and (Keep > 0) do
  begin
    Keep := Keep * 3 div 4;
    LabelControl.Caption := Copy(Path, 1, Keep) + '…' + Copy(Path, Length(Path)-Keep+1, Keep);
  end;
  LabelControl.AutoSize := False;
  LabelControl.Width := W;
  LabelControl.ShowHint := LabelControl.Caption <> Path;
end;

procedure RefreshReview;
begin
  ShowFolderPath(ReviewPath, WizardDirValue);
  if WantDesktop then ReviewShortcut.Caption := CustomMessage('WithShortcut')
  else ReviewShortcut.Caption := CustomMessage('NoShortcut');
  PlaceHint(WizardForm.ReadyPage, TPanel(ReviewPath.Parent), WizardForm.ReadyLabel);
end;

procedure ShowProgress(var Meter: TMeter; Done, Total: Int64);
var
  PercentText: String;
begin
  { Keep the native marquee for an unknown total and system colours in high contrast. }
  Meter.Native.Visible := (Total <= 0) or HighContrastActive;
  Meter.Track.Visible := not Meter.Native.Visible;
  if Total <= 0 then
    PercentText := ''
  else
  begin
    if Done < 0 then Done := 0;
    if Done > Total then Done := Total;
    Meter.Fill.Width := (Done * Meter.Track.Width) div Total;
    PercentText := IntToStr((Done * 100) div Total) + ' %';
  end;
  if Meter.Percent.Caption <> PercentText then Meter.Percent.Caption := PercentText;
end;

procedure MakeMeter(Page: TNewNotebookPage; Stage, Detail: TNewStaticText;
  Gauge: TNewProgressBar; const Glyph: String; AbortButton: TNewButton; var Meter: TMeter);
var
  Panel: TPanel;
  Pad, W, NameX, TrackY, TrackH, Height: Integer;
begin
  Pad := ScaleX(Inset);
  NameX := Pad + ScaleX(42);
  Height := ScaleY(112);
  if AbortButton <> nil then Height := Height + ScaleY(47);
  Panel := Card(Page, Height);
  W := Panel.ClientWidth - 2*Pad;
  PageIcon(Panel, Glyph, ScaleY(26));
  PlaceLabel(Stage, Panel, NameX, ScaleY(15), W-ScaleX(116), ScaleY(23), 11, Pale, True);
  PlaceLabel(Detail, Panel, NameX, ScaleY(39), W-ScaleX(42), ScaleY(32), 9, Muted, False);
  Gauge.Parent := Panel;
  TrackY := ScaleY(78);
  TrackH := ScaleY(9);
  Gauge.SetBounds(Pad, TrackY, W, TrackH);
  if not HighContrastActive then ClipCorners(Gauge, 5);
  if not IsUninstaller then
    if Page = Installing.Surface then Exit;

  Meter.Percent := TextBlock(Panel, '', Pad+W-ScaleX(73), ScaleY(14), ScaleX(73), ScaleY(25), 12, Sky, True);
  Meter.Percent.Alignment := taRightJustify;
  if not HighContrastActive then
  begin
    Meter.Percent.StyleElements := [];
    Meter.Percent.Color := RowColor;
  end;
  Meter.Track := FlatPanel(Panel, Pad, TrackY, W, TrackH, LineColor);
  ClipCorners(Meter.Track, 5);
  Meter.Fill := FlatPanel(Meter.Track, 0, 0, 0, TrackH, Sky);
  Meter.Native := Gauge;
  ShowProgress(Meter, 0, 0);
  if AbortButton <> nil then
  begin
    AbortButton.Parent := Panel;
    AbortButton.SetBounds(Pad, ScaleY(107), ScaleX(182), ScaleY(30));
  end;
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  ShowProgress(AppMeter, CurProgress, MaxProgress);
end;

function ComponentProgress(const Url, FileName: String; const Done, Total: Int64): Boolean;
begin
  ShowProgress(DownloadMeter, Done, Total);
  Result := True;
end;

procedure MakeProgressPages;
var
  Marquee: TMeter;
begin
  Installing := CreateOutputMarqueeProgressPage(CustomMessage('InstallTitle'), CustomMessage('InstallBody'));
  MakeMeter(WizardForm.InstallingPage, WizardForm.StatusLabel, WizardForm.FilenameLabel,
    WizardForm.ProgressGauge, #$E896, nil, AppMeter);
  Downloads := CreateDownloadPage(CustomMessage('FetchTitle'), CustomMessage('FetchBody'), @ComponentProgress);
  Downloads.ShowBaseNameInsteadOfUrl := True;
  MakeMeter(Downloads.Surface, Downloads.Msg1Label, Downloads.Msg2Label,
    Downloads.ProgressBar, #$E896, Downloads.AbortButton, DownloadMeter);
  MakeMeter(Installing.Surface, Installing.Msg1Label, Installing.Msg2Label,
    Installing.ProgressBar, #$E73E, nil, Marquee);
end;
