using System.Net;
using System.Net.Sockets;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FrameControlCenter;

internal static class Resources
{
    internal static Stream Open(string name)
    {
        if (name is "about.png" or "frame-arcturus.png" or "triage.mp3") return File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ui", name));
        if (name == "companion_cube.glb")
        {
            // The file:// manual cannot fetch binary files. Share its encoded model,
            // decoding only data (never executing local scripts in the app).
            var dir = Path.Combine(AppContext.BaseDirectory, "ui");
            var data = new FileInfo(Path.Combine(dir, "cube-data.js"));
            if (!data.Exists) return File.OpenRead(Path.Combine(dir, name));
            var prefix = "const cubeBase64='"u8;
            var suffix = "';"u8;
            if (data.Length > 16 << 20) throw new IOException(name);
            var source = File.ReadAllBytes(data.FullName);
            var bytes = source.AsSpan();
            if (bytes.Length <= prefix.Length + suffix.Length || !bytes.StartsWith(prefix) || !bytes.EndsWith(suffix))
                throw new IOException(name);
            var payload = bytes[prefix.Length..^suffix.Length];
            if (System.Buffers.Text.Base64.DecodeFromUtf8InPlace(payload,out var size) != System.Buffers.OperationStatus.Done)
                throw new IOException(name);
            return new MemoryStream(source,prefix.Length,size,writable:false);
        }
        return Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
    }
    internal static string Read(string name)
    {
        using var r = new StreamReader(Open(name));
        return r.ReadToEnd();
    }
}

internal sealed partial class Session : IDisposable
{
    readonly SshClient ssh;
    readonly SftpClient sftp;
    readonly PrivateKeyFile? key;
    readonly CancellationTokenSource lifetime = new();
    public string Home => sftp.WorkingDirectory;
    public SftpClient Files => sftp;
    public bool Connected => ssh.IsConnected && sftp.IsConnected;
    public CancellationToken Lifetime => lifetime.Token;
    public Profile Device { get; private set; }
    bool receivedHostKey;

    public Session(Profile profile, byte[] password, string? passphrase = null, IPAddress? route = null)
    {
        if (Uri.CheckHostName(profile.Host) == UriHostNameType.Unknown || profile.Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(profile.User) || profile.User.Any(char.IsControl))
            throw new ArgumentException(L10n.T("native.checkSshAddressPortAndUsername"));
        var target = route?.ToString() ?? profile.Host;
        Device = profile with { AddressHint = HostAddresses.IsName(profile.Host)||target!=profile.Host ? route?.ToString() : null };
        if (profile.KeyPath.Length > 0)
            key = new PrivateKeyFile(profile.KeyPath, string.IsNullOrEmpty(passphrase) ? null : passphrase);
        else if (password.Length == 0)
            throw new ArgumentException(L10n.T("native.enterAPasswordOrSelectA"));
        ConnectionInfo Info() => new(target, profile.Port, profile.User,
            key == null ? new PasswordAuthenticationMethod(profile.User, password) :
                new PrivateKeyAuthenticationMethod(profile.User, key)) { Timeout = TimeSpan.FromSeconds(12) };
        ssh = new SshClient(Info()) { KeepAliveInterval = TimeSpan.FromSeconds(15) };
        sftp = new SftpClient(Info()) { KeepAliveInterval = TimeSpan.FromSeconds(15), OperationTimeout = TimeSpan.FromSeconds(30) };
    }

    public static Session Open(Profile profile, byte[] password, string? passphrase, Func<string, bool> confirm,
        IEnumerable<IPAddress> addresses)
    {
        Exception? failure = null;
        var attempted = new List<string>();
        foreach (var address in addresses.Take(4))
        {
            attempted.Add(address.ToString());
            var candidate = new Session(profile, password, passphrase, address);
            try
            {
                candidate.Connect(confirm);
                return candidate;
            }
            // Never go on to another address after host verification or authentication has started.
            catch (Exception ex) when (!candidate.receivedHostKey &&
                ex is SocketException or SshOperationTimeoutException or SshConnectionException)
            {
                failure = ex;
                candidate.Dispose();
            }
            catch { candidate.Dispose(); throw; }
        }
        var issue = failure is SocketException { SocketErrorCode: SocketError.ConnectionRefused }
            ? L10n.T("native.connectionRefusedCheckDeveloperModeAnd")
            : L10n.T("native.sshIsNotRespondingWakeThe");
        throw new IOException(issue+" "+L10n.T("native.address")+" "+string.Join(", ", attempted)+", "+L10n.T("native.port")+" "+profile.Port+".", failure);
    }

    public void Connect(Func<string, bool> confirm)
    {
        Exception? refusal = null;
        void Check(object? sender, HostKeyEventArgs e)
        {
            receivedHostKey = true;
            e.CanTrust = false;
            var fingerprint = "SHA256:" + e.FingerPrintSHA256;
            if (Device.Fingerprint == "")
            {
                if (!confirm(fingerprint))
                {
                    refusal = new OperationCanceledException(L10n.T("native.connectionCanceled"));
                    return;
                }
                Device = Device with { Fingerprint = fingerprint };
            }
            if (Device.Fingerprint != fingerprint)
            {
                refusal = new InvalidOperationException(L10n.T("native.sshKeyChangedConnectionBlockedVerify") + "\n" + fingerprint);
                return;
            }
            e.CanTrust = true;
        }
        ssh.HostKeyReceived += Check;
        sftp.HostKeyReceived += Check;
        try
        {
            ssh.Connect();
            sftp.Connect();
        }
        catch (Exception) when (refusal != null) { throw refusal; }
        catch (SshAuthenticationException ex) { throw new Exception(L10n.T("native.steamFrameRejectedSignInCheck"),ex); }
        finally
        {
            // Keep verification enabled for SSH key re-exchange, without retaining UI callbacks.
            ssh.HostKeyReceived += VerifyAgain;
            sftp.HostKeyReceived += VerifyAgain;
            ssh.HostKeyReceived -= Check;
            sftp.HostKeyReceived -= Check;
        }
    }

    void VerifyAgain(object? sender, HostKeyEventArgs e) => e.CanTrust = Device.Fingerprint == "SHA256:" + e.FingerPrintSHA256;

    // Only Base64 tokens follow the fixed interpreter expression for embedded scripts.
    static string Encode(string data) => Convert.ToBase64String(Encoding.UTF8.GetBytes(data));
    static string CompressScript(string source)
    {
        using var buffer=new MemoryStream();
        using(var z=new ZLibStream(buffer,CompressionLevel.SmallestSize,true))z.Write(Encoding.UTF8.GetBytes(source));
        return Convert.ToBase64String(buffer.ToArray());
    }

    // Only the embedded worker is compiled. It reads the request and helpers from line two.
    const string CommunityCommand = "python3 -I -u -c 'import sys,base64,zlib;exec(compile(zlib.decompress(base64.b64decode(sys.stdin.readline())),\"fcc\",\"exec\"))'";
    static readonly Lazy<string> CommunityWorker = new(() =>
        CompressScript(Resources.Read("community_inventory.py")+"\n"+Resources.Read("community.py")));

    static string Python(string file, params string[] args)
    {
        var source=Resources.Read(file);
        if(file is "input.py" or "screen.py") source=Resources.Read("display_targets.py")+"\n"+source;
        if(file=="monitor.py") source=Resources.Read("wifi.py")+"\n"+source;
        if(file is "fp_install.py" or "screen.py" or "quest_shortcut.py" or "monitor.py" or "companion.py"){
            // The SSH exec request must fit one SSH.NET packet, including the inventory and helpers.
            if(file=="quest_shortcut.py"){
                source="SHORTCUT_SOURCES="+JsonSerializer.Serialize(args.Select(Encode))+"\nimport sys\nsys.argv[1:]=SHORTCUT_SOURCES\n"+source;
                args=[];
            }else if(file is not ("monitor.py" or "companion.py")) source=file=="screen.py"?"MIRROR_SOURCE="+JsonSerializer.Serialize(Resources.Read("mirror.py"))+"\n"+
                    Resources.Read("iris.py")+"\n"+source:
                "ASSET_SOURCE="+JsonSerializer.Serialize(Resources.Read("fp_assets.py"))+"\n"+
                "DEVKIT_SOURCES="+JsonSerializer.Serialize(new[]{Resources.Read("devkit.py"),
                    Resources.Read("devkit_utils.py"),Resources.Read("steam-client-create-shortcut")})+"\n"+source;
            return "python3 -I -u -c 'import sys,base64,zlib;exec(compile(zlib.decompress(base64.b64decode(sys.argv.pop(1))),\"fcc\",\"exec\"))' " +
                CompressScript(source)+" "+string.Join(" ",args.Select(Encode));
        }
        return "python3 -I -u -c 'import sys,base64;exec(compile(base64.b64decode(sys.argv.pop(1)),\"fcc\",\"exec\"))' " +
            string.Join(" ", new[] { source }.Concat(args).Select(Encode));
    }

    // Keep one sampler alive so CPU, network and disk deltas survive view changes.
    // Only the most recent view matters, even while SSH is still connecting.
    readonly Channel<byte> monitorModes = Channel.CreateBounded<byte>(new BoundedChannelOptions(1) {
        FullMode=BoundedChannelFullMode.DropOldest, SingleReader=true
    });
    char monitorMode='F';
    public void SetMonitoring(bool light,bool graphs,bool hidden)
    {
        var mode=!light?'F':hidden?'M':graphs?'G':'H';
        if(mode==monitorMode)return;
        monitorMode=mode;
        monitorModes.Writer.TryWrite((byte)mode);
    }

    public async Task Monitor(Action<JsonElement> sample, Action<string> stopped)
    {
        var ct = lifetime.Token;
        try
        {
            using var cmd = ssh.CreateCommand(Python("monitor.py")+" --interactive");
            var work = cmd.ExecuteAsync(ct);
            using var input = cmd.CreateInputStream();
            using var reader = new StreamReader(cmd.OutputStream, Encoding.UTF8);
            var change = monitorModes.Reader.ReadAsync(ct).AsTask();
            while (!ct.IsCancellationRequested)
            {
                var next = reader.ReadLineAsync(ct).AsTask();
                while (await Task.WhenAny(next,change)==change && !work.IsCompleted)
                {
                    input.WriteByte(await change);
                    input.Flush();
                    change=monitorModes.Reader.ReadAsync(ct).AsTask();
                }
                if (await next is not {} line) break;
                if (line.Length > 2_000_000) throw new InvalidDataException(L10n.T("native.sensorPacketTooLarge"));
                using var doc = JsonDocument.Parse(line);
                sample(doc.RootElement.Clone());
            }
            await work;
            if (!ct.IsCancellationRequested)
                stopped(L10n.T("native.pollingStoppedCheckPython3And") + " " + cmd.Error.Trim());
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) stopped(ex.Message); }
    }

    public JsonElement Utility(object request,string module="utilities.py",int timeout=40,params string[] helpers)
    {
        string payload=JsonSerializer.Serialize(request);
        // SSH exec must fit one packet. Stream both the module worker and its arguments.
        bool streamArgs=module=="community.py";
        if(payload.Length>(streamArgs?524288:60000))throw new IOException(L10n.T("native.requestTooLarge"));
        string[] args=[payload, .. helpers.Select(Resources.Read)];
        using var cmd=ssh.CreateCommand(streamArgs?CommunityCommand:Python(module,args));
        cmd.CommandTimeout=TimeSpan.FromSeconds(timeout);
        string result;
        if(streamArgs){
            var input=Encoding.ASCII.GetBytes(CommunityWorker.Value+"\n"+string.Join(" ",args.Select(Encode)));
            ExecuteWithInput(cmd,input,timeout).GetAwaiter().GetResult();
            result=cmd.Result;
        }else result=cmd.Execute();
        if(cmd.ExitStatus!=0)throw new IOException(L10n.T("native.headsetOperationFailed") + " "+cmd.Error.Trim()[..Math.Min(380,cmd.Error.Trim().Length)]);
        using var doc=JsonDocument.Parse(result);
        if(doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.TryGetProperty("error",out var error))
            throw new IOException(error.GetString());
        return doc.RootElement.Clone();
    }

    public JsonElement Controls(object request)
    {
        using var cmd = ssh.CreateCommand(Python("controls.py", JsonSerializer.Serialize(request)));
        cmd.CommandTimeout = TimeSpan.FromSeconds(28);
        var output = cmd.Execute();
        var reply = output.Split('\n').LastOrDefault(line => line.StartsWith("@FCC@",StringComparison.Ordinal));
        if (cmd.ExitStatus != 0 || reply == null)
            throw new IOException(L10n.T("native.steamosDidNotReturnSettings") + " " + cmd.Error[..Math.Min(300,cmd.Error.Length)]);
        using var data = JsonDocument.Parse(reply[5..]);
        if (data.RootElement.TryGetProperty("error",out var error)) throw new IOException(error.GetString());
        return data.RootElement.Clone();
    }

    public async Task<JsonElement> RemoteAccess(object request, bool elevated, byte[] login)
    {
        var payload=JsonSerializer.Serialize(request);
        if(payload.Length>32000)throw new IOException(L10n.T("native.requestTooLarge"));
        // Elevation is per explicit edit. Never use a shell path, script or command from the UI.
        var text=Python("file_access.py",payload);
        if(elevated)text=(login.Length>0 ? "/usr/bin/sudo -k -S -p ''" : "/usr/bin/sudo -k -n")+" -- /usr/bin/"+text;
        using var command=ssh.CreateCommand(text);
        await ExecuteWithInput(command,login);
        if(command.ExitStatus!=0)
            throw new IOException(L10n.T(elevated?"files.sudoFailed":"files.accessFailed"));
        using var doc=JsonDocument.Parse(command.Result);
        if(doc.RootElement.TryGetProperty("error",out var error))
            throw new IOException(L10n.T("files."+error.GetString()));
        return doc.RootElement.Clone();
    }

    public async Task Power(string action, byte[] login)
    {
        if (action == "steamvr")
        {
            // SteamOS owns the VR session. Let the user service run its normal
            // stop/start hooks. Never start an inactive VR stack, kill processes
            // or fall back to restarting Steam, the desktop or the headset.
            using var restart=ssh.CreateCommand(
                "systemctl --user is-active --quiet steamvr.service && " +
                "systemctl --user --no-ask-password try-restart steamvr.service && " +
                "systemctl --user is-active --quiet steamvr.service");
            restart.CommandTimeout=TimeSpan.FromSeconds(75);
            await restart.ExecuteAsync(lifetime.Token);
            if(restart.ExitStatus!=0)throw new IOException(L10n.T("native.steamvrRestartFailed"));
            return;
        }
        string text=action switch
        {
            "desktop" => "steamosctl switch-to-desktop-mode",
            "game" => "steamosctl switch-to-game-mode",
            "poweroff" or "reboot" or "suspend" => "sudo -S -p '' -- systemctl " + action,
            _ => throw new ArgumentException(L10n.T("native.unknownPowerCommand"))
        };
        using var command=ssh.CreateCommand(text);
        await ExecuteWithInput(command,login);
        if(command.ExitStatus!=0)
            throw new IOException(L10n.T("native.steamosRejectedTheCommandCheckPermissions") + " "+command.Error[..Math.Min(300,command.Error.Length)]);
    }

    async Task ExecuteWithInput(SshCommand command,byte[] data,int timeout=25)
    {
        command.CommandTimeout=TimeSpan.FromSeconds(timeout);
        var completion=command.ExecuteAsync(lifetime.Token);
        if (data.Length>0 && !completion.IsCompleted)
        {
            using var input=command.CreateInputStream();
            input.Write(data);
            input.WriteByte(10);
        }
        await completion.ConfigureAwait(false);
    }

    public JsonElement Library()
    {
        using var cmd = ssh.CreateCommand(Python("library.py"));
        cmd.CommandTimeout = TimeSpan.FromSeconds(30);
        var result = cmd.Execute();
        if (cmd.ExitStatus != 0)
            throw new IOException(L10n.T("native.couldNotReadTheLibraryCheck") + " " +
                cmd.Error[..Math.Min(800, cmd.Error.Length)]);
        using var doc = JsonDocument.Parse(result);
        return doc.RootElement.Clone();
    }

    public async Task<JsonElement> QuestShortcut(string id, string folder, MetaStore.StoreCard card, bool launchOnly=false)
    {
        // Artwork can be several MB. Keep it out of the command line and pass only public metadata.
        using var cmd = ssh.CreateCommand(Python("quest_shortcut.py", Resources.Read("library.py"), Resources.Read("steam_library.py")));
        cmd.CommandTimeout = TimeSpan.FromSeconds(launchOnly?35:24);
        var completion = cmd.ExecuteAsync(lifetime.Token);
        using (var input = cmd.CreateInputStream())
        {
            await JsonSerializer.SerializeAsync(input, new { id, folder, title=card.Name, cover=card.Cover, launchOnly },
                cancellationToken:lifetime.Token);
            input.WriteByte(10);
        }
        await completion;
        if (cmd.ExitStatus != 0) throw new IOException(L10n.T("native.steamDidNotConfirmGameArtwork"));
        using var doc = JsonDocument.Parse(cmd.Result);
        return doc.RootElement.Clone();
    }

    public void LaunchGame(JsonElement game)
    {
        if(!game.TryGetProperty("launchId",out var value) || value.GetString() is not {Length:>0} id)
            throw new IOException(L10n.T("native.launchShortcutUnavailableRefreshGames"));
        if(!uint.TryParse(id,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var appId))
        {
            LocalGame("launch",id,game.GetProperty("name").GetString()!);
            return;
        }
        if(appId is 0 or 250820 or 1009850 || game.GetProperty("source").GetString()=="Среды Steam")
            throw new IOException(L10n.T("native.thisComponentCannotRunAsA"));
        // Steam's non-store shortcuts need the 64-bit GameID, even though
        // SteamLaunch and shortcuts.vdf both report the 32-bit AppID.
        ulong gameId=appId>=0x80000000 ? ((ulong)appId<<32)|0x02000000UL : appId;
        using var cmd=ssh.CreateCommand($"steam steam://rungameid/{gameId}");
        cmd.CommandTimeout=TimeSpan.FromSeconds(15);
        cmd.Execute();
        if(cmd.ExitStatus!=0) throw new IOException(L10n.T("native.couldNotSendRequestCheckSteam"));
    }

    public JsonElement LocalGame(string op="", string id="", string name="")
    {
        var text=op==""?Python("play.py"):Python("play.py",JsonSerializer.Serialize(new{op,ident=id,name}),
            id.StartsWith("devkit:",StringComparison.Ordinal)?Resources.Read("devkit_utils.py"):" ");
        using var cmd=ssh.CreateCommand(text);
        cmd.CommandTimeout=TimeSpan.FromSeconds(35);
        var output=cmd.Execute();
        if(cmd.ExitStatus!=0)throw new IOException(L10n.T("native.appControlCommandFailed"));
        using var doc=JsonDocument.Parse(output);
        if(doc.RootElement.ValueKind==JsonValueKind.Object && doc.RootElement.TryGetProperty("error",out var err))
            throw new IOException(err.GetString());
        return doc.RootElement.Clone();
    }

    public JsonElement RemoveGame(string token)
    {
        if (token.Length != 64 || !token.All(char.IsAsciiHexDigit))
            throw new ArgumentException(L10n.T("native.invalidGameId"));
        using var cmd = ssh.CreateCommand(Python("remove.py", token,
            Resources.Read("library.py"), Resources.Read("devkit_utils.py")));
        cmd.CommandTimeout = TimeSpan.FromSeconds(110);
        var result = cmd.Execute();
        if (cmd.ExitStatus != 0) throw new IOException(L10n.T("native.steamosDidNotConfirmRemovalRefresh"));
        using var doc = JsonDocument.Parse(result);
        if (doc.RootElement.TryGetProperty("error", out var error)) throw new IOException(error.GetString());
        return doc.RootElement.Clone();
    }

    // Only the explicit SSH console sends shell input. Never run this text on Windows.
    public async Task<int?> RunCommand(string text, Action<string, bool> output, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8192 || text.Contains('\0'))
            throw new ArgumentException(L10n.T("native.enterACommandUpTo8192"));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        var ct = cancel.Token;
        using var cmd = ssh.CreateCommand(text);
        var work = cmd.ExecuteAsync(ct);
        try { if (!work.IsCompleted) cmd.CreateInputStream().Dispose(); }
        catch (Exception) when (work.IsCompleted) { }
        // Drain both streams concurrently. Batch small reads to avoid flooding WebView2.
        var queue = new Queue<(string Text, bool Error)>();
        var queued = 0;
        bool clipped = false;
        async Task Drain(Stream stream, bool error)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
            var buffer = new char[16384];
            int n;
            while ((n = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
            {
                lock (queue)
                {
                    if (queued >= 65536 || queue.Count >= 512) { clipped = true; continue; }
                    queue.Enqueue((new string(buffer, 0, n), error));
                    queued += n;
                }
            }
        }
        void Flush()
        {
            lock (queue)
            {
                foreach (var group in queue.GroupBy(x => x.Error))
                    output(string.Concat(group.Select(x => x.Text)), group.Key);
                if (clipped) output("\n[" + L10n.T("native.outputTruncatedDueToSize") + "]\n", true);
                queue.Clear();
                queued = 0;
                clipped = false;
            }
        }
        var stdout = Task.Run(() => Drain(cmd.OutputStream, false));
        var stderr = Task.Run(() => Drain(cmd.ExtendedOutputStream, true));
        var finished = Task.WhenAll(work, stdout, stderr);
        try
        {
            while (!finished.IsCompleted)
            {
                await Task.WhenAny(finished, Task.Delay(60, ct));
                ct.ThrowIfCancellationRequested();
                Flush();
            }
            await finished;
            Flush();
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        return cmd.ExitStatus;
    }

    public JsonElement Devkit(object request)
    {
        string command = Python("devkit.py", JsonSerializer.Serialize(request),
            Resources.Read("devkit_utils.py"), Resources.Read("steam-client-create-shortcut"));
        using var cmd = ssh.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(25);
        var output = cmd.Execute();
        if (cmd.ExitStatus != 0)
            throw new IOException("SteamOS Devkit: " + cmd.Error.Trim()[..Math.Min(800, cmd.Error.Trim().Length)]);
        using var doc = JsonDocument.Parse(output);
        if (doc.RootElement.TryGetProperty("error", out var error)) throw new IOException(error.GetString());
        return doc.RootElement.Clone();
    }

    public void RequestSteamGame(string id)
    {
        if (!uint.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out var appId) || appId == 0)
            throw new ArgumentException(L10n.T("native.enterANumericSteamAppid"));
        using var command = ssh.CreateCommand($"steam steam://install/{appId}");
        command.CommandTimeout = TimeSpan.FromSeconds(15);
        command.Execute();
        if (command.ExitStatus != 0)
            throw new IOException(L10n.T("native.steamRejectedTheRequestCheckThat"));
    }

    public void Dispose()
    {
#if !LINUX_DESKTOP
        linkLogin = null;
#endif
        lifetime.Cancel();
        sftp.Dispose();
        ssh.Dispose();
        key?.Dispose();
        lifetime.Dispose();
    }
}
