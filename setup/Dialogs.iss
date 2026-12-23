{ Compact removal dialogs share the wizard's colours, spacing and header icon. }
const
  RemovalWidth = 538;
  RemovalHeight = 286;

type
  TDialogLayout = record
    Form: TSetupForm;
    Body, Panel: TPanel;
    Heading, Description: TNewStaticText;
    Primary, Cancel: TNewButton;
  end;

function GetModuleHandle(Name: NativeUInt): NativeUInt;
  external 'GetModuleHandleW@kernel32.dll stdcall';
function LoadImage(Instance: NativeUInt; const Name: String; Kind, W, H, Flags: Integer): NativeUInt;
  external 'LoadImageW@user32.dll stdcall';
function DrawIconEx(DC: HDC; X, Y: Integer; Icon: NativeUInt; W, H, Step: Integer;
  Brush: NativeUInt; Flags: Integer): Boolean;
  external 'DrawIconEx@user32.dll stdcall';
function DestroyIcon(Icon: NativeUInt): Boolean;
  external 'DestroyIcon@user32.dll stdcall';

{ Use the running executable's own icon even after the installed files are gone. }
procedure HeaderLogo(Owner: TPanel; X,Y,Size: Integer);
var
  Icon: NativeUInt;
  Logo: TBitmapImage;
begin
  Icon := LoadImage(GetModuleHandle(0), 'MAINICON', 1, Size, Size, 0);
  if Icon = 0 then Exit;
  try
    Logo := TBitmapImage.Create(Owner);
    Logo.Parent := Owner;
    Logo.AutoSize := False;
    Logo.SetBounds(X, Y, Size, Size);
    if HighContrastActive then Logo.Bitmap.Canvas.Brush.Color := Owner.Color
    else Logo.Bitmap.Canvas.Brush.Color := WindowColor;
    Logo.Bitmap.Width := Size;
    Logo.Bitmap.Height := Size;
    DrawIconEx(Logo.Bitmap.Canvas.Handle, 0, 0, Icon, Size, Size, 0, 0, 3);
  finally
    DestroyIcon(Icon);
  end;
end;

var
  ContentWidth, ContentHeight: Integer;

procedure SizeRemovalForm(Form: TSetupForm; W, H: Integer);
begin
  Form.BorderStyle := bsSingle;
  Form.BorderIcons := [biSystemMenu];
  if Form.Handle = 0 then Exit;
  Form.SetBounds(Form.Left, Form.Top, Form.Width-Form.ClientWidth+W, Form.Height-Form.ClientHeight+H);
end;

procedure LayoutDialog(var D: TDialogLayout; WithCancel: Boolean);
var
  Pad, IconSize, NavTop, BtnW, RightEdge: Integer;
begin
  D.Form := CreateCustomForm(RemovalWidth, RemovalHeight, True, True);
  D.Form.Position := poScreenCenter;
  SizeRemovalForm(D.Form, ScaleX(RemovalWidth), ScaleY(RemovalHeight));
  { Use the actual styled client size for the progress window at this DPI. }
  ContentWidth := D.Form.ClientWidth;
  ContentHeight := D.Form.ClientHeight;
  D.Body := FlatPanel(D.Form, 0, 0, D.Form.ClientWidth, D.Form.ClientHeight, WindowColor);
  Pad := ScaleX(Inset);
  IconSize := ScaleX(36);
  RightEdge := D.Body.ClientWidth-Pad;
  HeaderLogo(D.Body, RightEdge-IconSize, Pad, IconSize);
  D.Heading := TextBlock(D.Body, '', Pad, ScaleY(11), RightEdge-IconSize-2*Pad, ScaleY(27), 15, Pale, True);
  D.Description := TextBlock(D.Body, '', Pad, ScaleY(39), RightEdge-IconSize-2*Pad, ScaleY(32), 9, Pale, False);
  D.Panel := RoundedPanel(D.Body, Pad, (D.Body.ClientHeight-ScaleY(140)) div 2,
    RightEdge-Pad, ScaleY(140));
  NavTop := D.Body.ClientHeight-Pad-ScaleY(28);
  BtnW := ScaleX(100);
  if WithCancel then RightEdge := RightEdge-BtnW-ScaleX(8);
  D.Primary := Button(D.Body, '', RightEdge-BtnW, NavTop, BtnW, nil);
  D.Primary.Height := ScaleY(28);
  D.Primary.ModalResult := mrOk;
  D.Primary.Default := True;
  if WithCancel then
  begin
    D.Cancel := Button(D.Body, SetupMessage(msgButtonCancel), RightEdge+ScaleX(8), NavTop, BtnW, nil);
    D.Cancel.Height := ScaleY(28);
    D.Cancel.ModalResult := mrCancel;
    D.Cancel.Cancel := True;
  end
  else D.Primary.Cancel := True;
end;

var
  ShowRemovalUI: Boolean;
  RemovalMeter: TMeter;
  RemovalTimer: NativeUInt;

function RemovalDialog(Confirming: Boolean): Boolean;
var
  D: TDialogLayout;
  X, W: Integer;
  Folder: TNewStaticText;
  Title, Description, Glyph: String;
begin
  LayoutDialog(D, Confirming);
  try
    D.Form.Caption := SetupMessage(msgUninstallAppFullTitle);
    X := ScaleX(Inset) + ScaleX(42);
    W := D.Panel.ClientWidth-X-ScaleX(Inset);
    if Confirming then
    begin
      D.Heading.Caption := CustomMessage('RemoveTitle');
      D.Description.Caption := CustomMessage('RemoveHint');
      D.Primary.Caption := CustomMessage('RemoveAction');
      D.Primary.Default := False;
      D.Cancel.Default := True;
      D.Form.ActiveControl := D.Cancel;
    end
    else
    begin
      D.Heading.Caption := CustomMessage('RemoveFinished');
      D.Description.Caption := CustomMessage('Removed');
      D.Primary.Caption := CustomMessage('CloseAction');
      D.Form.ActiveControl := D.Primary;
    end;
    PageIcon(D.Panel, #$F12B, ScaleY(25));
    TextBlock(D.Panel, '{#Title}  {#AppVersion}', X, ScaleY(14), W, ScaleY(22), 11, Pale, True);
    Folder := TextBlock(D.Panel, '', X, ScaleY(37), W, ScaleY(23), 9, Muted, False);
    Folder.WordWrap := False;
    ShowFolderPath(Folder, ExpandConstant('{app}'));
    Divider(D.Panel, ScaleY(70));
    Glyph := #$E73E;
    Title := CustomMessage('KeepFiles');
    Description := CustomMessage('KeepHint');
    if not Confirming then
    begin
      Title := CustomMessage('FilesKept');
      Description := CustomMessage('KeptHint');
    end;
    if not Confirming and FileExists(ExpandConstant('{app}\{#ProgramFile}')) then
    begin
      D.Description.Caption := CustomMessage('RemovePartial');
      Glyph := #$E7BA;
      Title := CustomMessage('CheckFolder');
      Description := CustomMessage('RemoveLater');
    end;
    PageIcon(D.Panel, Glyph, ScaleY(95));
    TextBlock(D.Panel, Title, X, ScaleY(84), W, ScaleY(22), 11, Pale, True);
    TextBlock(D.Panel, Description, X, ScaleY(107), W, ScaleY(32), 9, Muted, False);
    Result := D.Form.ShowModal = mrOk;
  finally
    D.Form.Free;
  end;
end;

function HasUninstallOption(const Option: String): Boolean;
var
  I: Integer;
begin
  Result := True;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Option) = 0 then Exit;
  Result := False;
end;

function InitializeUninstall: Boolean;
begin
  { /SILENT keeps Inno's progress window but skips its two message boxes.
    Only the interactive Windows entry requests our replacement dialogs. }
  ShowRemovalUI := UninstallSilent and HasUninstallOption('/FrameCommanderUI') and
    not HasUninstallOption('/VERYSILENT');
  Result := True;
  if ShowRemovalUI then Result := RemovalDialog(True);
end;

function SetTimer(Window, ID: NativeUInt; Delay: Cardinal; Handler: NativeUInt): NativeUInt;
  external 'SetTimer@user32.dll stdcall uninstallonly';
function KillTimer(Window, ID: NativeUInt): Boolean;
  external 'KillTimer@user32.dll stdcall uninstallonly';

procedure ReadRemovalProgress(Window: HWND; Msg: Cardinal; ID: NativeUInt; Time: Cardinal);
begin
  if (RemovalTimer <> 0) and (ID = RemovalTimer) then
    ShowProgress(RemovalMeter, RemovalMeter.Native.Position, RemovalMeter.Native.Max);
end;

procedure InitializeUninstallProgressForm;
var
  D: TUninstallProgressForm;
  Detail: TNewStaticText;
begin
  if HasUninstallOption('/VERYSILENT') then Exit;
  D := UninstallProgressForm;
  if ShowRemovalUI then SizeRemovalForm(D, ContentWidth, ContentHeight)
  else SizeRemovalForm(D, ScaleX(RemovalWidth), ScaleY(RemovalHeight));
  LayoutFrame(D, D.MainPanel, D.WizardSmallBitmapImage, D.PageNameLabel,
    D.PageDescriptionLabel, D.InnerNotebook, D.CancelButton);
  D.WizardSmallBitmapImage.Visible := False;
  HeaderLogo(D.MainPanel, D.WizardSmallBitmapImage.Left, D.WizardSmallBitmapImage.Top, ScaleX(36));
  D.CancelButton.Visible := False;
  Detail := TNewStaticText.Create(D);
  Detail.Caption := CustomMessage('KeepHint');
  Detail.WordWrap := True;
  MakeMeter(D.InstallingPage, D.StatusLabel, Detail, D.ProgressBar, #$E74D, nil, RemovalMeter);
  { Inno provides the real progress through its native gauge, with no uninstall
    progress event. Read it on the UI thread, never estimate progress by time. }
  RemovalTimer := SetTimer(0, 0, 50, CreateCallback(@ReadRemovalProgress));
  if RemovalTimer <> 0 then ReadRemovalProgress(0, 0, RemovalTimer, 0);
end;

procedure StopRemovalTimer;
begin
  if RemovalTimer <> 0 then
  begin
    KillTimer(0, RemovalTimer);
    RemovalTimer := 0;
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usPostUninstall then StopRemovalTimer;
  if (Step = usDone) and ShowRemovalUI then RemovalDialog(False);
end;

procedure DeinitializeUninstall;
begin
  StopRemovalTimer;
end;
