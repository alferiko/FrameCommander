using System.Diagnostics;
using System.Text.Json;
#if !LINUX_DESKTOP
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
#endif

namespace FrameControlCenter;

internal static class Program
{
    internal static readonly string Version = typeof(Program).Assembly.GetName().Version!.ToString(3);
#if LINUX_DESKTOP
    static int Main(string[] args) => ReleaseInstall.HandleWorker(args) ?? LinuxDesktop.Run(args);
#else
    [STAThread]
    static void Main(string[] args)
    {
        if (ReleaseInstall.HandleWorker(args) is int result) { Environment.ExitCode=result; return; }
        ApplicationConfiguration.Initialize();
        if(args is ["--valve-radio",var id,var mode]){
            Environment.ExitCode=ValveRadio.Elevated(id,mode);
            return;
        }
        try { Application.Run(new MainForm(autoConnect: !args.Contains("--no-autoconnect"))); }
        catch (Exception ex) { DiagnosticJournal.Fatal(ex); MessageBox.Show(ex.Message, "Frame Commander", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
#endif
}

internal sealed partial class MainForm
#if !LINUX_DESKTOP
    : Form
#endif
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
#if !LINUX_DESKTOP
    const string Origin = "https://frame.internal/";
    readonly WebView2 browser = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(23, 26, 33) };
    readonly Task<CoreWebView2Environment> environment;
#endif
    readonly DiagnosticJournal diagnostics;
    readonly DiagnosticExport reports;
    readonly Profiles profiles;
    readonly string? customRoot;
    readonly Lazy<SteamStore> steam;
    SteamStore store => steam.Value;
    readonly MetaStore meta;
    readonly Lazy<CommunityCatalog> modules;
    CommunityCatalog community => modules.Value;
    JsonElement? catalog;
    sealed record LaunchRequest(DisplayPreferences.PlayedGame Game,string? Alias);
    LaunchRequest? pendingLaunch;
    bool removingGame;
    bool editingFiles;
    sealed record CopyPrompt(string Id, TaskCompletionSource<ConflictAnswer> Reply);
    CopyPrompt? copyPrompt;
    sealed record ModuleClosePrompt(string Id, TaskCompletionSource<bool> Reply);
    ModuleClosePrompt? moduleClosePrompt;
    bool repairingGame;
    bool backingUp;
    Task<Session>? startup;
    readonly SemaphoreSlim remoteGate = new(1, 1);
    Session? session;
    bool monitorGraphs,monitorHidden;
    void UpdateMonitoring() => session?.SetMonitoring(CommanderLanguage.LightMonitoring, monitorGraphs, monitorHidden);
    DeviceTools? utilities;
    readonly DroppedGame archive=new();
    string[] dropped=[];
    bool inspecting;
    Package? package;
    CancellationTokenSource? job;
    CancellationTokenSource? pendingCopy;
    CancellationTokenSource? consoleCommand;
    bool connecting;
    bool shuttingDown;

    public MainForm(bool autoConnect = true, string? profileDirectory = null, SteamStore? steamStore = null,
        HttpMessageHandler? metaTransport=null)
    {
        diagnostics = new DiagnosticJournal(profileDirectory);
        reports = new DiagnosticExport(diagnostics,profileDirectory);
        profiles = Profiles.Load(profileDirectory);
        customRoot = profileDirectory;
        if(customRoot==null)_=Task.Run(ReleaseInstall.CleanCompleted);
#if !LINUX_DESKTOP
        // Start WebView on the owning STA while the form, language and profile UI are prepared.
        environment = CoreWebView2Environment.CreateAsync(null, Path.Combine(Profiles.Cache, "WebView"));
#endif
        CommanderLanguage.Initialize(profileDirectory ?? Profiles.Folder);
        steam = new(() => steamStore ?? new SteamStore(Path.Combine(Profiles.Cache, "Store")));
        meta = new MetaStore(profileDirectory,metaTransport);
        modules = new(() => new CommunityCatalog(profileDirectory ?? Profiles.Cache));
        if(autoConnect)meta.StartSaved();
        // A saved, pinned SSH profile can start connecting while WebView2 loads.
        // The normal connect request takes ownership of this one attempt.
        if (autoConnect && profiles.CanAutoConnect)
        {
            connecting = true;
            startup = Task.Run(profiles.ConnectOnStartup);
        }
#if !LINUX_DESKTOP
        Text = "Frame Commander";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(23, 26, 33);
        Padding = new Padding(4);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(920, 600);
        Size = new Size(1340, 850);
        Controls.Add(browser);
        Shown += Initialize;
        FormClosing += (_, e) => e.Cancel = !TryClose();
#endif
    }

    bool TryClose()
    {
        updateDownload?.Cancel();
        if (LinkBusy)
        {
            Event("notice", L10n.T("native.cancelTheTransferFirst"));
            return false;
        }
        if (editingFiles || removingGame || backingUp || repairingGame)
        {
            Event("notice", L10n.T(editingFiles ? "native.waitForFileOperationsToFinish" :
                repairingGame ? "native.waitForGameRepairToFinish" : backingUp ?
                "native.waitForTheBackupOperationTo" : "native.waitForGameRemovalToFinish"));
            return false;
        }
        if ((job ?? pendingCopy) is {} operation && !shuttingDown)
        {
            if (Confirm(L10n.T("native.cancelTransferAndExit")))
            {
                shuttingDown = true;
                operation.Cancel();
            }
            return false;
        }
        shuttingDown = true;
        if (startup is {} pending)
        {
            startup = null;
            _ = ClosePending(pending);
        }
        meta.Dispose();
        if (modules.IsValueCreated) community.Dispose();
        CloseTerminals();
        utilities?.Dispose();
        if(!inspecting) archive.Dispose();
        BindLink(null);
        session?.Dispose();
        session = null;
        return true;
    }

    static async Task ClosePending(Task<Session> pending)
    {
        try { (await pending.ConfigureAwait(false)).Dispose(); }
        catch (Exception) { /* The window closed before the login result could be displayed. */ }
    }

#if !LINUX_DESKTOP
    bool Confirm(string text, string title = "Frame Commander")
    {
        if (InvokeRequired) return (bool)Invoke(() => Confirm(text, title));
        return MessageBox.Show(this, text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if(m.Msg==0x219 && !shuttingDown && browser?.CoreWebView2!=null)Event("linksChanged",true); // WM_DEVICECHANGE
        if (m.Msg != 0x84 || WindowState != FormWindowState.Normal) return;
        var pt = PointToClient(Cursor.Position);
        int x = pt.X < Padding.Left ? -1 : pt.X >= Width - Padding.Right ? 1 : 0;
        int y = pt.Y < Padding.Top ? -1 : pt.Y >= Height - Padding.Bottom ? 1 : 0;
        if (x != 0 || y != 0) m.Result = y < 0 ? 12 + (x < 0 ? 1 : x > 0 ? 2 : 0)
            : y > 0 ? 15 + (x < 0 ? 1 : x > 0 ? 2 : 0) : x < 0 ? 10 : 11;
    }

    async void Initialize(object? sender, EventArgs e)
    {
        try
        {
            var area = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            CenterToScreen();
            var env = await environment;
            if (shuttingDown) return;
            await browser.EnsureCoreWebView2Async(env);
            if (shuttingDown) return;
            System.Net.NetworkInformation.NetworkAddressChangedEventHandler addressChanged=(_,_)=>Event("linksChanged",true);
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=addressChanged;
            Disposed+=(_,_)=>System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged-=addressChanged;
            var view = browser.CoreWebView2;
            view.Settings.AreDevToolsEnabled = false;
            view.Settings.AreDefaultContextMenusEnabled = false;
            view.Settings.AreBrowserAcceleratorKeysEnabled = false;
            view.Settings.IsZoomControlEnabled = false;
            view.Settings.IsPasswordAutosaveEnabled = false;
            view.Settings.IsGeneralAutofillEnabled = false;
            view.Settings.IsNonClientRegionSupportEnabled = true;
            browser.AllowExternalDrop = true;
            view.NewWindowRequested += (_, ev) =>
            {
                ev.Handled=true;
                if (!ev.IsUserInitiated || !Uri.TryCreate(ev.Uri,UriKind.Absolute,out var link) ||
                    link.Scheme!="https" || link.Host=="frame.internal" || link.IsLoopback) return;
                BeginInvoke(() =>
                {
                    if(MessageBox.Show(this,L10n.T("native.openInBrowser") + "\n"+link.AbsoluteUri,Text,MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    try { Process.Start(new ProcessStartInfo(link.AbsoluteUri){UseShellExecute=true}); }
                    catch(Exception ex) { Event("notice",ex.Message); }
                });
            };
            view.NavigationStarting += (_, ev) =>
            {
                ev.Cancel = ev.Uri != Origin || pendingCopy!=null || job!=null;
                if (!ev.Cancel) CloseTerminals();
            };
            view.PermissionRequested += (_, ev) => ev.State = CoreWebView2PermissionState.Deny;
            view.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            view.WebResourceRequested += (_, ev) =>
            {
                if (ev.ResourceContext==CoreWebView2WebResourceContext.Image && ev.Request.Uri.StartsWith("https://",StringComparison.Ordinal)
                    && !ev.Request.Uri.StartsWith(Origin,StringComparison.Ordinal)) return;
                var file = ev.Request.Uri switch
                {
                    Origin => "index.html",
                    Origin + "language.js" => "language.js",
                    Origin + "shell.css" => "shell.css",
                    Origin + "shell.js" => "shell.js",
                    Origin + "xterm.js" => "xterm.js",
                    Origin + "xterm.css" => "xterm.css",
                    Origin + "addon-fit.js" => "addon-fit.js",
                    Origin + "triage.mp3" => "triage.mp3",
                    Origin + "companion_cube.glb" => "companion_cube.glb",
                    Origin + "frame.png" => "frame.png",
                    Origin + "frame-arcturus.png" => "frame-arcturus.png",
                    Origin + "about.png" => "about.png",
                    Origin + "headset.svg" => "headset.svg",
                    _ => null
                };
                if (file == null)
                {
                    ev.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
                    return;
                }
                var type = Path.GetExtension(file) switch
                {
                    ".css" => "text/css", ".js" => "text/javascript", ".png" => "image/png",
                    ".svg" => "image/svg+xml", ".mp3" => "audio/mpeg",
                    ".glb" => "model/gltf-binary", _ => "text/html"
                };
                Stream content;
                try { content = CommanderLanguage.Current.Open(file); }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                {
                    ev.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
                    return;
                }
                ev.Response = env.CreateWebResourceResponse(content, 200, "OK",
                    $"Content-Type: {type}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n" +
                    "Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; media-src 'self' blob:; connect-src 'self'; img-src 'self' data: https://f-droid.org https://*.steamstatic.com https://*.fbcdn.net https://*.oculuscdn.com; frame-ancestors 'none'; base-uri 'none'; form-action 'none'");
            };
            view.WebMessageReceived += Message;
            view.Navigate(Origin);
        }
        catch (Exception ex)
        {
            DiagnosticJournal.Fatal(ex);
            MessageBox.Show(this, L10n.T("native.couldNotOpenInterfaceCheckMicrosoft") + "\n" + ex.Message, Text);
            Close();
        }
    }

    void Send(object message)
    {
        if (shuttingDown || IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => Send(message)); return; }
        browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
    }
    void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != Origin || shuttingDown) return;
        Receive(e.WebMessageAsJson, () => e.AdditionalObjects.OfType<CoreWebView2File>().Select(f => f.Path));
    }
#endif
    void Event(string type, object data) => Send(new { type, data });

    async void Receive(string json, Func<IEnumerable<string>>? dropFiles = null)
    {
        int id = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var msg = doc.RootElement;
            if(msg.TryGetProperty("op",out var op) && op.GetString()=="drop")
            {
                if(inspecting || job!=null) return;
                dropped=(dropFiles?.Invoke() ?? [])
                    .Where(p=>File.Exists(p)||Directory.Exists(p)).Select(Filesystem.Local).Distinct().ToArray();
                if(dropped.Length>0) Event("drop",dropped);
                else Event("notice",L10n.T("native.dropAFileOrFolderFrom"));
                return;
            }
            id = msg.GetProperty("id").GetInt32();
            var operation=msg.GetProperty("op").GetString()!;
            var args=msg.GetProperty("args");
            long started=Stopwatch.GetTimestamp();
            object? data;
            try { data=await Dispatch(operation,args); }
            catch(Exception failure)
            {
                diagnostics.Finish(operation,args,started,failure);
                throw;
            }
            diagnostics.Finish(operation,args,started);
            Send(new { id, data });
        }
        catch (Exception ex)
        {
            Send(new { id, canceled=ex is OperationCanceledException,
                error = ex is OperationCanceledException ? L10n.T("native.operationCanceled") : CommanderLanguage.Current.Label(ex.Message) });
            if (session != null && !session.Connected) Event("lost", L10n.T("native.headsetConnectionLost"));
        }
    }

    // Called on the transfer worker only. Replies bypass remoteGate, held for this batch.
    ConflictAnswer AskConflict(FileConflict conflict, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var prompt = new CopyPrompt(Guid.NewGuid().ToString("N"), new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (Interlocked.CompareExchange(ref copyPrompt, prompt, null) != null)
            throw new InvalidOperationException(L10n.T("native.finishThePreviousTransferFirst"));
        try
        {
            Event("copyConflict", new { prompt.Id, conflict });
            return prompt.Reply.Task.WaitAsync(token).GetAwaiter().GetResult();
        }
        finally { Interlocked.CompareExchange(ref copyPrompt, null, prompt); }
    }

    // The operation holds remoteGate, but no headset lock is held while the user decides.
    void AskModuleClose(string name, bool resume, string[] services, string op, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var prompt = new ModuleClosePrompt(Guid.NewGuid().ToString("N"), new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (Interlocked.CompareExchange(ref moduleClosePrompt, prompt, null) != null)
            throw new OperationCanceledException();
        try
        {
            Event("moduleClose", new { prompt.Id, name, resume, services, op });
            if (!prompt.Reply.Task.WaitAsync(token).GetAwaiter().GetResult()) throw new OperationCanceledException();
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            Interlocked.CompareExchange(ref moduleClosePrompt, null, prompt);
            Event("moduleCloseEnd", new { prompt.Id });
        }
    }

    async Task<object?> Dispatch(string op, JsonElement a)
    {
        string S(string key) => a.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
        bool B(string key) => a.TryGetProperty(key, out var value) && value.GetBoolean();
        byte[] SudoPassword(Profile profile) => B("saved") ? profiles.LoginForSudo(profile)
            : System.Text.Encoding.UTF8.GetBytes(S("password"));
        async Task<object?> EditFiles(Renci.SshNet.SftpClient? client)
        {
            if (editingFiles || job != null) throw new IOException(L10n.T("native.finishTheCurrentFileOperationFirst"));
            editingFiles = true;
            try
            {
                return await Task.Run<object?>(() =>
                {
                    if (op == "deleteFiles")
                        return Filesystem.DeleteFiles(client, S("path"), a.GetProperty("files"), B("recursive"));
                    Filesystem.Rename(client, S("path"), a.GetProperty("file"), S("name"));
                    return null;
                });
            }
            finally { editingFiles = false; }
        }
        switch (op)
        {
            case "window":
                switch (S("action"))
                {
#if !LINUX_DESKTOP
                    case "min": WindowState = FormWindowState.Minimized; break;
                    case "max":
                        MaximizedBounds = Screen.FromControl(this).WorkingArea;
                        WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                        break;
#endif
                    case "close": Close(); break;
                }
                return null;
            case "catalogue":return await Task.Run(DeviceTools.Catalog);
            case "moduleFeedCheck" or "moduleFeedStatus" or "moduleFeedRollback" or "moduleFeedResume":
                return await ModuleFeed(op,a);
            case "community":return await Task.Run(()=>community.View());
            case "communityUpdate":return await Task.Run(()=>community.Update(S("repo")));
            case "androidReports":return DeviceTools.AndroidReports(customRoot,a);
            case "steamBrowse":{
                var page=await store.Browse(S("query"));
                return new{page.Items,page.Cached};
            }
            case "gameDetails":{
                var id=S("id");
                if(!uint.TryParse(id,out var appId)||appId==0)return null;
                return await store.Get(id,"",CancellationToken.None);
            }
            case "openMedia":{
                var media=DeviceTools.CheckMediaPath(customRoot,S("path"));
                if(B("folder")){
#if LINUX_DESKTOP
                    Process.Start(new ProcessStartInfo(Path.GetDirectoryName(media)!){UseShellExecute=true});
#else
                    var explorer=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
                    explorer.ArgumentList.Add("/select,");
                    explorer.ArgumentList.Add(media);
                    Process.Start(explorer);
#endif
                }else Process.Start(new ProcessStartInfo(media){UseShellExecute=true});
                return null;
            }
            case "meta":return await Task.Run(()=>meta.Account(S("action"),S("token"),B("remember"),B("consent"),S("id")));
            case "metaCard":{
                var card=await meta.Card(S("id"));
                if(card?.Cover!=null||session is not {} headset||catalog is not {} games||
                    !a.TryGetProperty("slot",out var index)||!index.TryGetInt32(out var slot)||slot<0||slot>=games.GetArrayLength())
                    return card;
                var game=games[slot];
                if(!game.TryGetProperty("metaId",out var metaId)||metaId.GetString()!=S("id")||
                    !game.TryGetProperty("launchId",out var launchId))return card;
                var folder=game.GetProperty("metaFolder").GetString();
                var image=await Task.Run(()=>headset.Utility(new{folder,launchId},"library.py",12).GetString());
                return image==null?card:new MetaStore.StoreCard(game.GetProperty("name").GetString()!,card?.Description??"",image);
            }
            case "framePortRevision":return await Task.Run(()=>meta.Catalog.Revision);
            case "framePort":return await meta.CatalogAction(S("action"),S("tree"));
            case "report":return PowerLog.Save(this,S("type"),a.GetProperty("items"));
            case "streamQuality":
                CommanderLanguage.Save(customRoot ?? Profiles.Folder,null,streaming:StreamQuality.Read(a));
                return null;
            case "commanderSettings":
                if(connecting || job!=null || editingFiles || consoleCommand!=null || removingGame || repairingGame ||
                    inspecting || backingUp || adapterBusy || shuttingDown)
                    throw new IOException(CommanderLanguage.Current.Text("settings.busy"));
                bool? sharing=a.TryGetProperty("companionSharing",out var share)?share.GetBoolean():null;
                if (sharing == false && LinkBusy) throw new IOException(L10n.T("native.cancelTheTransferFirst"));
                CommanderLanguage.Save(customRoot ?? Profiles.Folder,
                    a.TryGetProperty("language",out var language)?language.GetString():null,
                    a.TryGetProperty("shortcuts",out var shortcuts)?shortcuts.Deserialize<string[]>():null,
                    a.TryGetProperty("lightMonitoring",out var light)?light.GetBoolean():null,
                    companionAutoStart:a.TryGetProperty("companionAutoStart",out var autoStart)?autoStart.GetBoolean():null,
                    companionSharing:sharing);
#if !LINUX_DESKTOP
                if(sharing.HasValue)RefreshLink();
#endif
                UpdateMonitoring();
                return null;
            case "monitorContext":
                monitorGraphs=B("graphs");
                monitorHidden=B("hidden");
                UpdateMonitoring();
                return null;
            case "init":
                var resumed=session is {Connected:true} ? session : null;
                return new { profiles = profiles.ForUi(), languageSelected=CommanderLanguage.HasPreference,
                    lightMonitoring=CommanderLanguage.LightMonitoring,
                    companionAutoStart=CommanderLanguage.CompanionAutoStart,
                    companionSharing=CommanderLanguage.CompanionSharing, linkStatus,
                    streaming=CommanderLanguage.Streaming,
                    shortcuts=CommanderLanguage.Shortcuts, autoConnect = startup!=null && resumed==null, matchGames = profiles.MatchGames,
                    home=resumed?.Home,layout=resumed==null?null:DisplayPreferences.Read(customRoot,resumed.Device),
                    sample=resumed==null?null:latestSample,
                    mediaProgress=resumed==null?null:utilities?.CurrentMediaProgress,
                    checkModuleUpdates=customRoot==null,
                    checkUpdates=customRoot==null && !CommunityCatalog.LocalFeedMode };
            case "matchGames": profiles.MatchGames=B("enabled"); return null;
            case "steamLink":
#if LINUX_DESKTOP
                await LinuxIntegrations.SteamLink();
#else
                foreach(var folder in new[]{Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles})
                {
                    var exe=Path.Combine(Environment.GetFolderPath(folder),"Steam Link","SteamLink.exe");
                    if(File.Exists(exe)){ Process.Start(new ProcessStartInfo(exe){UseShellExecute=true}); return null; }
                }
                Process.Start(new ProcessStartInfo("https://store.steampowered.com/remoteplay"){UseShellExecute=true});
#endif
                return null;
            case "setAutoConnect":
                if (connecting) throw new InvalidOperationException(L10n.T("native.waitForTheConnection"));
                profiles.SetAutoConnect(S("endpoint"), B("enabled"));
                return profiles.ForUi();
            case "help":
                var url = S("topic") switch
                {
                    "install" => "https://partner.steamgames.com/doc/steamhardware/steamframe/loadgames",
                    "debug" => "https://partner.steamgames.com/doc/steamhardware/steamframe/debugging",
                    _ => "https://partner.steamgames.com/doc/steamhardware/steamframe/setup"
                };
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return null;
            case "diagnosticPreview": return reports.Preview();
            case "diagnosticSave": return Path.GetFileName(reports.Save(S("id")));
            case "diagnosticFolder": reports.Reveal(S("id")); return null;
            case "diagnosticIssue": reports.OpenIssue(S("id")); return null;
            case "interfaceError": diagnostics.Background("interface"); return null;
            case "checkRelease": return await CommanderUpdates.Check();
            case "installRelease": return await InstallRelease(S("version"), S("digest"));
            case "cancelRelease": updateDownload?.Cancel(); return null;
            case "license": return Resources.Read("VALVE-LICENSE.txt");
            case "components": return CommanderLanguage.Current.Components();
            case "pick":
#if LINUX_DESKTOP
                return Pick(S("kind"));
#else
                if(S("kind")=="android"){
                    using var apk=new OpenFileDialog{Title=L10n.T("catalog.importAndroidGame"),Multiselect=true,
                        Filter=L10n.T("native.androidAppsAndData")+ "|*.apk;*.obb;*.xapk;*.apks;*.apkm;*.zip"};
                    if(apk.ShowDialog(this)!=DialogResult.OK)return null;
                    if(apk.FileNames.Length==1)return apk.FileName;
                    if(job!=null||inspecting)throw new IOException(L10n.T("native.waitForTheCurrentOperationTo"));
                    package=null;
                    return archive.SelectAndroid(apk.FileNames);
                }
                if (S("kind") == "folder")
                {
                    using var folder = new FolderBrowserDialog { Description = L10n.T("index.gameFolder"), UseDescriptionForTitle = true };
                    return folder.ShowDialog(this) == DialogResult.OK ? folder.SelectedPath : null;
                }
                using (var file = new OpenFileDialog { Title = S("kind") == "key" ? L10n.T("native.privateSshKey") : L10n.T("native.gameExecutable"),
                    Filter = S("kind") == "key" ? L10n.T("native.allFiles")+ "|*.*" : L10n.T("native.allFiles")+ "|*.*|" + L10n.T("native.zipWindowsAndAndroidFiles")+ "|*.zip;*.exe;*.apk;*.xapk;*.apks;*.apkm" })
                    return file.ShowDialog(this) == DialogResult.OK ? file.FileName : null;
#endif
            case "inspect":
                if(inspecting || job!=null) throw new IOException(L10n.T("native.waitForTheCurrentOperationTo"));
                inspecting=true;
                package = null;
                try { return package = await Task.Run(() => archive.Inspect(S("path"))); }
                finally { inspecting=false; if(shuttingDown) archive.Dispose(); }
            case "moduleCloseAnswer":
                var closing = Volatile.Read(ref moduleClosePrompt);
                if (closing != null && closing.Id == S("id")) closing.Reply.TrySetResult(B("accepted"));
                return null;
            case "copyAnswer":
                var prompt = Volatile.Read(ref copyPrompt);
                if (prompt == null || prompt.Id != S("id")) return null;
                var choice = S("choice") switch
                {
                    "replace" => FileChoice.Replace, "skip" => FileChoice.Skip, "both" => FileChoice.Both,
                    _ => (FileChoice?)null
                };
                if (choice is {} selectedChoice) prompt.Reply.TrySetResult(new(selectedChoice, B("all")));
                else prompt.Reply.TrySetCanceled();
                return null;
            case "cancel": (pendingCopy ?? job)?.Cancel(); return null;
            case "consoleCopy" or "consolePaste":
                return ConsoleClipboard(op, a);
            case "ptyOpen" or "ptyRead" or "ptyWrite" or "ptyResize" or "ptyClose":
                return await TerminalRequest(op, a);
            case "stopCommand":
                if (consoleCommand != null) await consoleCommand.CancelAsync();
                return null;
            case "runCommand":
                var target = session ?? throw new InvalidOperationException(L10n.T("controls.connectYourHeadset"));
                if (consoleCommand != null) throw new InvalidOperationException(L10n.T("native.waitForTheCommandToFinish"));
                using (var running = consoleCommand = new CancellationTokenSource())
                {
                    var run = a.GetProperty("run").GetInt32();
                    var text = S("command");
                    try
                    {
                        return await Task.Run(() => target.RunCommand(text, (chunk, error) =>
                        {
                            if (session == target) Event("output", new { run, chunk, error });
                        }, running.Token));
                    }
                    finally { consoleCommand = null; }
                }
            case "forget":
            case "forgetPassword":
                if (connecting || (session != null && op == "forget")) throw new InvalidOperationException(L10n.T("native.disconnectFirst"));
                profiles.Forget(S("endpoint"), op == "forgetPassword");
                return profiles.ForUi();
            case "connect":
                bool automatic = B("automatic");
                if (session != null || (connecting && !automatic))
                    throw new InvalidOperationException(L10n.T("native.sessionAlreadyOpen"));
                if (automatic && startup==null) throw new InvalidOperationException(L10n.T("native.automaticConnectionUnavailable"));
                connecting = true;
                try
                {
                    Session next;
                    if (startup is {} pending)
                    {
                        startup = null;
                        next = await pending;
                    }
                    else
                    {
                        var p = new Profile(S("host").Trim(), a.GetProperty("port").GetInt32(), S("user").Trim(), S("keyPath"))
                            { AutoConnect = B("autoConnect") };
                        next = await Task.Run(() => profiles.Connect(p, S("secret"), B("remember"), B("useSaved"),
                            fp => Confirm(L10n.T("native.firstConnectionTo0SshHost", p.Endpoint, fp),
                                L10n.T("native.steamFrameVerifySsh")), S("directIp"), B("byName"),
                                adapter:S("adapterId"),mode:S("routeMode")));
                    }
                    if (shuttingDown) { next.Dispose(); return null; }
                    return Attach(next);
                }
                finally { connecting = false; }
            case "usbStatus":return await Task.Run(FrameUsb.Discover);
            case "valve":return await AdapterAction(S("action"),S("id"),S("endpoint"),S("secret"));
            case "disconnect":
                if(connecting)throw new IOException(L10n.T("native.waitForTheConnection"));
                if (job != null || (LinkBusy && session?.Connected == true)) throw new InvalidOperationException(L10n.T("native.cancelTheTransferFirst"));

                await remoteGate.WaitAsync();
                try
                {
                    var old = session;
                    BindLink(null);
                    CloseTerminals();
                    pendingLaunch=null;
                    utilities?.Dispose();
                    utilities=null;
                    catalog = null;
                    session = null;
                    if (old != null) await Task.Run(old.Dispose);
                    return null;
                }
                finally { remoteGate.Release(); }
            case "list" when B("local"): return await Task.Run(() => Filesystem.Browse(null, S("path")));
            case "imagePreview" when B("local"):return await Task.Run(()=>Filesystem.ImagePreview(null,S("path"),S("name")));
            case "deleteFiles" or "renameFile" when B("local"): return await EditFiles(null);
            case "mkdir" when B("local"): Filesystem.MkDir(null, S("path"), S("name")); return null;
        }

        var device = session ?? throw new InvalidOperationException(L10n.T("controls.connectYourHeadset"));
        var panel=utilities??throw new IOException(L10n.T("controls.connectYourHeadset"));
        if(op=="speedRoutes")return await Task.Run(()=>TransferBenchmark.Discover(device));
        if(op=="layout")return DisplayPreferences.Save(customRoot,device.Device,a);
        if(op=="videoState")return new{share=await panel.Share("status",""),video=panel.VideoState()};
        if(op=="broadcast")return await panel.Share(S("action"),S("source"),
            a.TryGetProperty("quality",out var quality)?StreamQuality.Read(quality):CommanderLanguage.Streaming);
        if(op=="headsetVideo")return await panel.Video(this,a);
        if(op=="phone")return await panel.Phone(S("action"));
        if(op=="toolAction"){
            if(S("action")=="deleteMedia"){
                if(editingFiles || job!=null)throw new IOException(L10n.T("native.finishTheCurrentFileOperationFirst"));
                editingFiles=true;
                try{return await panel.Request(a);}
                finally{editingFiles=false;}
            }
            if(S("action") is "createBackup" or "restoreBackup"){
                if(backingUp)throw new IOException(L10n.T("native.waitForTheBackupOperationTo"));
                backingUp=true;
                try{return await panel.Request(a);}
                finally{backingUp=false;}
            }
            return await panel.Request(a);
        }
        if(op=="runningGames")
        {
            var pending=pendingLaunch;
            var live=await panel.RunningGames();
            // A successful Steam URI submission alone does not mean a game ran.
            if(pending!=null && session==device && ReferenceEquals(pending,pendingLaunch))
            {
                if(DateTimeOffset.UtcNow.ToUnixTimeSeconds()-pending.Game.At>45)pendingLaunch=null;
                else if(live.Any(g=>g.AppId==pending.Game.Id || g.AppId==pending.Alias ||
                    g.DevkitId!=null && "devkit:"+g.DevkitId==pending.Game.Id))
                {
                    pendingLaunch=null;
                    Event("gamePlayed",pending.Game);
                    try{DisplayPreferences.RememberGame(customRoot,device.Device,pending.Game);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                    { Event("notice",L10n.T("native.lastGameSaveFailed")); }
                }
            }
            return live;
        }
        if(op=="quitGame")
        {
            if(utilities==null)throw new IOException(L10n.T("native.refreshRunningGames"));
            await utilities.QuitGame(S("appId"));
            return null;
        }
        if(op=="rdp")
        {
            var ip=HostAddresses.Parse(device.Device.AddressHint??device.Device.Host);
#if LINUX_DESKTOP
            await LinuxIntegrations.RemoteDesktop(ip);
#else
            var rdp=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"mstsc.exe"));
            rdp.ArgumentList.Add("/v:"+ip);
            Process.Start(rdp);
#endif
            return null;
        }
        if(op=="controllers") return await Task.Run(()=>device.Controls(new {op="controllers"}));
        // Only look up confirmed entries from this connection, including titles
        // without a local manifest (e.g. a running non-Steam shortcut).
        if(op=="storeCard" && S("runningId") is {Length:>0} runningId)
        {
            var game=utilities?.FindRunning(runningId);
            if(game==null)return null;
            if(game.Source=="Steam")return await store.Get(game.AppId,"",device.Lifetime);
            return B("byTitle") ? await store.Get("",game.Name,device.Lifetime) : null;
        }
        if (op == "storeCard" && catalog is { } rows)
        {
            var row = rows[a.GetProperty("slot").GetInt32()];
            var source = row.GetProperty("source").GetString();
            if (source == "Steam")
                return await store.Get(row.GetProperty("appId").GetString()!, "", device.Lifetime);
            if (source != "Среды Steam" && B("byTitle"))
                return await store.Get("", row.GetProperty("name").GetString()!, device.Lifetime);
            return null;
        }
        // A slow directory listing can hold the SFTP channel when the user presses Copy.
        // Make Stop work immediately, before the copy takes ownership of that channel.
        if (op is "copy" or "dropCopy" or "speedTest")
        {
            if(op=="speedTest" && (connecting || adapterBusy || removingGame || repairingGame || backingUp || consoleCommand!=null))
                throw new IOException(L10n.T("settings.busy"));
            if (pendingCopy!=null || job!=null || editingFiles)
                throw new IOException(L10n.T("native.finishTheCurrentFileOperationFirst"));
            pendingCopy=CancellationTokenSource.CreateLinkedTokenSource(device.Lifetime);
            try
            {
                await remoteGate.WaitAsync(pendingCopy.Token);
                job=pendingCopy;
            }
            catch
            {
                pendingCopy.Dispose();
                if (shuttingDown && !IsDisposed) Close();
                throw;
            }
            finally { pendingCopy=null; }
        }
        else await remoteGate.WaitAsync();
        try
        {
            if (session != device || !device.Connected) throw new IOException(L10n.T("native.headsetDisconnected"));
            if (op is "companionStatus" or "companionDecline" or "companionInstall" or "companionUpdate" or "companionStart" or "companionAutoStart" or "companionAutoUpdate" or "companionUninstall")
            {
                if (op is not ("companionInstall" or "companionUpdate" or "companionAutoUpdate" or "companionUninstall")) return await Companion(device, op, S("key"));
                if (editingFiles || job != null) throw new IOException(L10n.T("native.finishTheCurrentFileOperationFirst"));
                editingFiles = true;
                try { return await Companion(device, op, S("key"), S("previous")); }
                finally { editingFiles = false; }
            }
            if (op=="speedTest")
            {
                var modes=a.GetProperty("modes").Deserialize<string[]>()??[];
                var network=B("network");
                var size=network?0:a.GetProperty("size").GetInt32();
                int? seconds=network?a.GetProperty("seconds").GetInt32():null;
                var streams=network?a.GetProperty("streams").GetInt32():1;
                var rounds=a.GetProperty("rounds").GetInt32();
                var token=job!.Token;
                await Task.Run(()=>TransferBenchmark.Run(profiles,device,S("secret"),modes,size,rounds,
                    progress=>Event("speedProgress",progress),token,seconds,streams));
                return null;
            }
            if (op=="controls") return await Task.Run(()=>device.Controls(a));
            if (op=="power")
            {
                if(!B("confirmed"))throw new OperationCanceledException();
                if(job!=null || pendingCopy!=null || backingUp || consoleCommand!=null || adapterBusy || editingFiles)
                    throw new IOException(L10n.T("controls.waitForHeadsetOperationsToFinish"));
                var action=S("action");
                var secret=action is "game" or "desktop" or "steamvr" ? Array.Empty<byte>() :
                    SudoPassword(device.Device);
                try { await Task.Run(()=>device.Power(action,secret)); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret); }
                return null;
            }
            if (op is "fileAccess" or "setFileAccess")
            {
                if (B("local") || editingFiles || job!=null)
                    throw new IOException(L10n.T("native.finishTheCurrentFileOperationFirst"));
                var apply=op=="setFileAccess";
                var elevated=apply && B("sudo");
                var secret=elevated ? SudoPassword(device.Device) : Array.Empty<byte>();
                editingFiles=true;
                try
                {
                    return await Task.Run(async () => {
                        var path=Filesystem.AccessPath(device.Files,S("path"),a.GetProperty("file"));
                        // Never serialize the browser request itself: it can contain a sudo password.
                        var request=new {op=apply?"apply":"read",path,revision=S("revision"),
                            mode=S("mode"),owner=S("owner"),group=S("group")};
                        return await device.RemoteAccess(request,elevated,secret);
                    });
                }
                finally
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret);
                    editingFiles=false;
                }
            }
            if (op == "list") return await Task.Run(() => Filesystem.Browse(device.Files, S("path")));
            if (op == "imagePreview")return await Task.Run(()=>Filesystem.ImagePreview(device.Files,S("path"),S("name")));
            if (op is "deleteFiles" or "renameFile") return await EditFiles(device.Files);
            if (op == "mkdir")
            {
                await Task.Run(() => Filesystem.MkDir(device.Files, S("path"), S("name")));
                return null;
            }
            if (op == "library")
            {
                var result = await Task.Run(device.Library);
                var games=result.GetProperty("games");
                catalog=games;
                if(B("quick"))return new {games};
                var profiles=await Task.Run(()=>games.EnumerateArray().Where(g=>g.TryGetProperty("metaPackage",out _))
                    .Select(g=>g.GetProperty("metaPackage").GetString()!).Where(pkg=>pkg.Length>0).Distinct()
                    .ToDictionary(pkg=>pkg,pkg=>meta.Catalog.Find(pkg,"")));
                return new{games,warnings=result.GetProperty("warnings"),profiles};
            }
            if (op == "launchGame")
            {
                var slot=a.GetProperty("slot").GetInt32();
                if(catalog is not { } latest || slot<0 || slot>=latest.GetArrayLength() ||
                    !latest[slot].TryGetProperty("launchId",out var id) || id.GetString()!=S("id"))
                    throw new IOException(L10n.T("native.gameListChangedRefreshLibrary"));
                var game=latest[slot];
                var launchId=S("id");
                var alias=game.GetProperty("source").GetString()=="Flatpak" ? "flatpak:"+game.GetProperty("appId").GetString() : null;
                // The home screen does not continuously poll the process list.
                if(B("quick"))await panel.RunningGames(latest);
                if(session!=device || !device.Connected)throw new IOException(L10n.T("native.headsetDisconnected"));
                if(panel.FindRunning(launchId)!=null || alias!=null && panel.FindRunning(alias)!=null)
                    throw new IOException(L10n.T("native.gameAlreadyRunning"));
                await Task.Run(()=>device.LaunchGame(game));
                if(session==device)pendingLaunch=new(new(launchId,DateTimeOffset.UtcNow.ToUnixTimeSeconds()),alias);
                return null;
            }
            if (op == "removeGame")
            {
                var token = S("token");
                if (catalog is not { } current || !current.EnumerateArray().Any(game =>
                    game.TryGetProperty("token", out var value) && value.GetString() == token))
                    throw new InvalidOperationException(L10n.T("native.refreshTheGameListBeforeUninstalling"));
                removingGame = true;
                try
                {
                    var removed = await Task.Run(() => device.RemoveGame(token));
                    catalog = null;
                    return removed;
                }
                finally { removingGame = false; }
            }
            if (op == "steamInstall") { await Task.Run(() => device.RequestSteamGame(S("appId"))); return null; }
            if(op=="communityInstalled"){
                using var snapshot=community.BeginModuleOperation(null);
                return await Task.Run(()=>community.Installed(device));
            }
            if(op is "communityInstall" or "communityUninstall" or "communityUpgrade" or "communityRepairSteam"){
                if(!B("confirmed"))throw new IOException(L10n.T("native.confirmModuleAction"));
                using var snapshot=community.BeginModuleOperation(
                    a.TryGetProperty("revision",out var rev) && rev.TryGetInt64(out long version)?version:-1);
                job=CancellationTokenSource.CreateLinkedTokenSource(device.Lifetime);
                var operationToken=job.Token;
                void AskClose(string name, bool resume, string[] services) => AskModuleClose(name,resume,services,op,operationToken);
                if(op=="communityRepairSteam")
                    return await Task.Run(()=>community.RepairSteamShortcut(device,S("repo"),S("sha256"),S("stamp")));
                if(op=="communityUninstall")
                    return await Task.Run(()=>community.Uninstall(device,S("repo"),S("sha256"),S("stamp"),info=>Event("progress",info),AskClose));
                return await Task.Run(()=>community.Install(device,S("repo"),S("sha256"),info=>Event("progress",info),job.Token,
                    op=="communityUpgrade"?S("stamp"):null,AskClose));
            }
            if(op=="metaRepair"){
                var slot=a.GetProperty("slot").GetInt32();
                if(!B("confirmed")||catalog is not {} list||slot<0||slot>=list.GetArrayLength()||
                    !list[slot].TryGetProperty("metaId",out var id)||id.GetString()!=S("id"))
                    throw new IOException(L10n.T("native.refreshYourLibraryAndSelectAn"));
                repairingGame=true;
                bool repairLaunch=B("repairLaunch");
                try{return await Task.Run(()=>meta.Repair(device,list[slot],repairLaunch));}
                finally{repairingGame=false;}
            }
            if(op=="metaInstall"){
                job=new CancellationTokenSource();
                JsonElement? installed=null;
                if(B("profileUpdate")){
                    var slot=a.GetProperty("slot").GetInt32();
                    if(!B("confirmed")||!B("patch")||catalog is not {} rowsForUpdate||slot<0||slot>=rowsForUpdate.GetArrayLength()||
                        !rowsForUpdate[slot].TryGetProperty("metaId",out var savedId)||savedId.GetString()!=S("id"))
                        throw new IOException(L10n.T("native.refreshGamesAndConfirmProfileChanges"));
                    installed=rowsForUpdate[slot];
                }
                return await Task.Run(()=>meta.Install(device,S("id"),S("build"),info=>Event("progress",info),job.Token,B("patch"),installed));
            }
            if(op=="fdroid"||op=="record"){
                job=new CancellationTokenSource();
                if(op=="record")return await panel.Record(S("source"),Math.Clamp(a.GetProperty("seconds").GetInt32(),1,10800),job.Token);
                return await Task.Run(()=>panel.InstallAndroid(S("id"),info=>Event("progress",info),job.Token));
            }
            if (op is not ("install" or "copy" or "dropCopy")) throw new InvalidOperationException(L10n.T("device.unknownOperation"));
            job ??= CancellationTokenSource.CreateLinkedTokenSource(device.Lifetime);
            var selected = package;
            void Progress(object data) => Event("progress", data);
            return await Task.Run<object>(() =>
            {
                if (op == "install") return Games.Install(device, selected ?? throw new IOException(L10n.T("native.selectAGame")),
                    S("name"), S("entry"), S("runtime"), B("flat"), Progress, job.Token);
                var token = job.Token;
                // Measure active copy time, excluding enumeration and waits for conflict decisions.
                var clock = new Stopwatch();
                var batch = new CopyBatch(conflict =>
                {
                    clock.Stop();
                    try { return AskConflict(conflict, token); }
                    finally { clock.Start(); }
                });
                // Plan the selection first so the progress bar covers all top-level items.
                var plans=new List<(Transfer Transfer, string Destination, string Name)>();
                long total=0, completed=0, last=0;
                void Report(TransferProgress part)
                {
                    var now=Environment.TickCount64;
                    if(now-last<100 && last!=0)return;
                    last=now;
                    var done = completed + part.Done;
                    Event("copyProgress",new { part.Current, done, total, sent = done - batch.SkippedBytes, elapsedMs = clock.ElapsedMilliseconds });
                }
                void PlanEntry(bool upload, string source, string destination, string name)
                {
                    if (name.Length == 0) throw new IOException(L10n.T("native.selectASpecificFolder"));
                    var transfer = new Transfer(device.Files, upload, Report, token);
                    transfer.Add(source);
                    total=checked(total+transfer.Size);
                    plans.Add((transfer,destination,name));
                }
                if (op == "dropCopy")
                {
                    var paths = a.GetProperty("paths").EnumerateArray().Select(p => p.GetString()!).ToArray();
                    if (!paths.SequenceEqual(dropped)) throw new IOException(L10n.T("native.selectionChangedDropTheFilesAgain"));
                    var destination = Filesystem.Remote(S("remotePath"));
                    foreach (var path in paths) PlanEntry(true, path, destination, Path.GetFileName(path));
                }
                else
                {
                    bool up = B("upload");
                    var local = Filesystem.Local(S("localPath"));
                    var remote = Filesystem.Remote(S("remotePath"));
                    foreach (var node in a.GetProperty("names").EnumerateArray())
                    {
                        var name = node.GetString()!;
                        PlanEntry(up, Filesystem.Child(up ? local : remote, name, up), up ? remote : local, name);
                    }
                }
                clock.Start();
                foreach(var (transfer,destination,name) in plans)
                {
                    transfer.Merge(destination,name,batch);
                    completed+=transfer.Size;
                }
                return batch;
            });
        }
        finally
        {
            job?.Dispose();
            job = null;
            remoteGate.Release();
            if (shuttingDown && !IsDisposed) Close();
        }
    }
}
