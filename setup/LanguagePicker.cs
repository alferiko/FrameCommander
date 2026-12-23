// Standalone first screen. Compiled with Windows' .NET Framework compiler, not .NET 8.
// Inno must receive /LANG before it loads the setup and uninstaller messages.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Frame Commander Setup")]
[assembly: AssemblyProduct("Frame Commander")]
[assembly: AssemblyCompany("zer0k0")]

internal sealed class LanguagePicker : Form
{
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(
        IntPtr window, int attribute, ref int enabled, int size);

    private sealed class LanguageChoice : RadioButton
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (SystemInformation.HighContrast) { base.OnPaint(e); return; }
            var g = e.Graphics;
            int diameter = (int)Math.Round(13 * g.DpiX / 96f);
            int y = (Height - diameter) / 2;
            g.Clear(ClientRectangle.Contains(PointToClient(Cursor.Position)) ?
                Color.FromArgb(33, 50, 67) : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int stroke = Checked ? diameter / 4 : Math.Max(1, diameter / 9);
            using (var brush = new SolidBrush(Checked ? Color.FromArgb(66, 192, 255) : Color.FromArgb(151, 163, 173)))
                g.FillEllipse(brush, 1, y, diameter, diameter);
            using (var brush = new SolidBrush(BackColor))
                g.FillEllipse(brush, 1+stroke, y+stroke, diameter-2*stroke, diameter-2*stroke);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(diameter+10, 0, Width-diameter-10, Height),
                ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, ClientRectangle, ForeColor, BackColor);
        }
    }

    private readonly LanguageChoice russian = new LanguageChoice(), english = new LanguageChoice();
    private readonly Button next = new Button(), cancel = new Button();
    private readonly Label heading = new Label();
    private readonly bool contrast = SystemInformation.HighContrast;
    private readonly float scale;
    private int Px(int units) { return (int)Math.Round(units * scale); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        if (!contrast && DwmSetWindowAttribute(Handle, 20, ref dark, 4) != 0)
            DwmSetWindowAttribute(Handle, 19, ref dark, 4);
    }

    private LanguagePicker(bool preferRussian)
    {
        AutoScaleMode = AutoScaleMode.None;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
        ClientSize = new Size(Px(440), Px(274));
        FormBorderStyle = FormBorderStyle.FixedSingle;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Segoe UI", 9);
        if (!contrast) {
            BackColor = Color.FromArgb(32, 43, 57);
            ForeColor = Color.FromArgb(224, 236, 244);
        }

        heading.Font = new Font(Font.FontFamily, 15, FontStyle.Bold);
        heading.SetBounds(Px(17), Px(13), Px(337), Px(31));
        var product = new Label { Text = "Frame Commander  " +
            Assembly.GetExecutingAssembly().GetName().Version.ToString(3) };
        product.SetBounds(Px(18), Px(43), Px(337), Px(24));
        var logo = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom };
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Header.png"))
        using (var image = Image.FromStream(stream)) logo.Image = new Bitmap(image);
        logo.SetBounds(ClientSize.Width-Px(58), Px(19), Px(39), Px(39));

        var card = new Panel();
        card.SetBounds(Px(19), Px(78), ClientSize.Width-2*Px(19), Px(118));
        if (!contrast) card.BackColor = Color.FromArgb(23, 35, 48);
        int d = Px(26);
        using (var outline = new GraphicsPath()) {
            outline.AddArc(0, 0, d, d, 180, 90);
            outline.AddArc(card.Width-d, 0, d, d, 270, 90);
            outline.AddArc(card.Width-d, card.Height-d, d, d, 0, 90);
            outline.AddArc(0, card.Height-d, d, d, 90, 90);
            outline.CloseFigure();
            card.Region = new Region(outline);
        }
        var rule = new Panel { BackColor = contrast ? SystemColors.ControlText : Color.FromArgb(49, 66, 83) };
        rule.SetBounds(Px(19), card.Height/2, card.Width-2*Px(19), 1);
        card.Controls.Add(rule);
        AddChoice(card, russian, "Русский", 0);
        AddChoice(card, english, "English", card.Height/2);
        (preferRussian ? russian : english).Checked = true;
        SetLanguage();
        russian.CheckedChanged += delegate { SetLanguage(); };
        AddAction(next, 243, DialogResult.OK);
        AddAction(cancel, 126, DialogResult.Cancel);
        AcceptButton = next;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { heading, product, logo, card, next, cancel });
        ActiveControl = preferRussian ? russian : english;
    }

    private void AddChoice(Panel card, RadioButton choice, string text, int y)
    {
        choice.Text = text;
        choice.Font = new Font(Font.FontFamily, 11, FontStyle.Bold);
        choice.SetBounds(Px(19), y+Px(3), card.Width-2*Px(19), card.Height/2-Px(6));
        choice.Cursor = Cursors.Hand;
        if (!contrast) choice.FlatStyle = FlatStyle.Flat;
        card.Controls.Add(choice);
    }

    private void AddAction(Button action, int right, DialogResult result)
    {
        action.DialogResult = result;
        action.SetBounds(ClientSize.Width-Px(right), ClientSize.Height-Px(49), Px(107), Px(30));
        if (contrast) return;
        action.FlatStyle = FlatStyle.Flat;
        bool primary = result == DialogResult.OK;
        action.ForeColor = Color.White;
        action.BackColor = primary ? Color.FromArgb(56,83,100) : Color.FromArgb(53,53,53);
        action.FlatAppearance.BorderColor = primary ? Color.FromArgb(64,183,240) : Color.FromArgb(74,74,74);
        action.FlatAppearance.MouseOverBackColor = Color.FromArgb(54, 100, 133);
    }

    private void SetLanguage()
    {
        Text = russian.Checked ? "Установка — Frame Commander" : "Setup — Frame Commander";
        heading.Text = russian.Checked ? "Язык установки" : "Setup language";
        next.Text = russian.Checked ? "Далее" : "Next";
        cancel.Text = russian.Checked ? "Отмена" : "Cancel";
    }

    private static bool RussianDefault()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\{991F4D59-0A42-44A0-9915-FFC2215274D3}_is1";
        string previous = Registry.GetValue(key, "Inno Setup: Language", null) as string;
        if (previous == "ru" || previous == "en") return previous == "ru";
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
    }

    // Keep quoting of /DIR, /LOG, /LOADINF and other Inno options intact.
    private static string OriginalArguments()
    {
        string line = Environment.CommandLine;
        bool quoted = false;
        for (int i = 0; i < line.Length; ++i) {
            if (line[i] == '"') quoted = !quoted;
            else if (!quoted && (line[i] == ' ' || line[i] == '\t')) return line.Substring(i);
        }
        return "";
    }

    private static int RunSetup(string options)
    {
        string folder = Path.Combine(Path.GetTempPath(), "FrameCommander-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(folder, "FrameCommander-Setup.exe");
        Directory.CreateDirectory(folder);
        try {
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("Setup.exe"))
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                source.CopyTo(output);
            using (Process child = Process.Start(new ProcessStartInfo(path, options) { UseShellExecute = false })) {
                child.WaitForExit();
                return child.ExitCode;
            }
        }
        finally {
            // A temporary file held by a scanner must not override the real setup exit code.
            try { File.Delete(path); Directory.Delete(folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        bool silent = Array.Exists(args, delegate(string a) {
            return a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase) ||
                   a.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase);
        });
        bool ru = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
        try {
            string options = OriginalArguments();
            if (!silent && !Array.Exists(args, a => a.StartsWith("/LANG=", StringComparison.OrdinalIgnoreCase))) {
                using (var picker = new LanguagePicker(RussianDefault())) {
                    if (picker.ShowDialog() != DialogResult.OK) return 1;
                    ru = picker.russian.Checked;
                    options += ru ? " /LANG=ru" : " /LANG=en";
                }
            }
            return RunSetup(options);
        }
        catch (Exception e) {
            if (!silent) MessageBox.Show((ru ? "Не удалось запустить установку." : "Setup could not start.") +
                Environment.NewLine + e.Message, "Frame Commander", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
    }
}
