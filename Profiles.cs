using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FrameControlCenter;

internal record Profile(string Host, int Port, string User, string KeyPath, string Fingerprint = "",
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SavedPassword? EncryptedPassword = null)
{
    public string Endpoint => $"{Host.ToLowerInvariant()}:{Port}";
    public bool AutoConnect { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AddressHint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ValveId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Link { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WifiHint { get; init; }
    [JsonIgnore]
    internal string? LastWifi => ValveId!=null||Link=="usb" ? WifiHint : AddressHint;
}

internal sealed class Profiles
{
    sealed record FileData(List<Profile> Devices);
    static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    // Published DLLs live in resources. Keep profiles and captures beside the launcher.
    internal static readonly string AppFolder =
        new DirectoryInfo(AppContext.BaseDirectory) is { Name: "resources", Parent: { } parent }
        ? parent.FullName : AppContext.BaseDirectory;
    public static readonly string Folder = Path.Combine(AppFolder, "Settings");
    public static readonly string Cache = Path.Combine(AppFolder, "Cache");
    readonly string fileName;
    List<Profile> devices;
    string? localKey;

    Profiles(string path, List<Profile> loaded)
    {
        fileName = path;
        devices = loaded;
        localKey = loaded.Select(p => p.EncryptedPassword?.WrappedKey).OfType<string>()
            .Distinct().FirstOrDefault(SavedPassword.IsLocal);
    }

    internal static void PreparePortable(string settings, string cache, string legacy)
    {
        Directory.CreateDirectory(settings);
        Directory.CreateDirectory(cache);
        var target = Path.Combine(settings,"devices.json");
        var marker = Path.Combine(settings,".initialized");
        if (File.Exists(marker)) return;
        // Copy existing encrypted records byte for byte. Never overwrite portable data.
        foreach (var old in new[] {"FrameControlCenter", "FrameManager"})
        {
            var source = Path.Combine(legacy,old,"devices.json");
            if (!File.Exists(target) && File.Exists(source))
            {
                var tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.Copy(source,tmp); File.Move(tmp,target); }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
        }
        var oldCache = Path.Combine(legacy,"FrameControlCenter","Store");
        if (Directory.Exists(oldCache))
        {
            var store = Directory.CreateDirectory(Path.Combine(cache,"Store"));
            foreach (var card in Directory.EnumerateFiles(oldCache,"*.ru.json"))
            {
                if (!uint.TryParse(Path.GetFileName(card).Split('.')[0], out _)) continue;
                var dst = Path.Combine(store.FullName,Path.GetFileName(card));
                try { if (!File.Exists(dst)) File.Copy(card,dst); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        File.WriteAllText(marker,"Frame Commander");
    }

    public static Profiles Load(string? directory = null)
    {
        if (directory == null)
        {
            try { PreparePortable(Folder,Cache,LocalData); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException(L10n.T("native.couldNotCreateSettingsAndCache") + " " + ex.Message, ex);
            }
        }
        var path = Path.Combine(directory ?? Folder, "devices.json");
        var saved = File.Exists(path) ? JsonSerializer.Deserialize<FileData>(File.ReadAllText(path)) : null;
        return new Profiles(path, saved?.Devices ?? []);
    }

    bool CanUsePassword(Profile p) =>
        p.EncryptedPassword?.WrappedKey is { } wrapped && wrapped == localKey;

    public bool CanAutoConnect => devices.FirstOrDefault() is
        { AutoConnect: true, KeyPath.Length: 0, Fingerprint.Length: > 0 } p && CanUsePassword(p);

    public bool MatchGames
    {
        get => File.Exists(Path.ChangeExtension(fileName,"match-titles"));
        set
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
            var file=Path.ChangeExtension(fileName,"match-titles");
            if(value) File.WriteAllText(file,"enabled");
            else File.Delete(file);
        }
    }

    public byte[] LoginForSudo(Profile profile)
    {
        var saved=devices.FirstOrDefault(x=>x.Endpoint==profile.Endpoint && x.User==profile.User && x.Fingerprint==profile.Fingerprint);
        return saved?.EncryptedPassword?.Open(profile) ?? throw new IOException(L10n.T("native.enterTheHeadsetUserPassword"));
    }

    public Session ConnectOnStartup()
    {
        if (!CanAutoConnect) throw new InvalidOperationException(L10n.T("native.automaticConnectionUnavailableForThisProfile"));
        return Connect(devices[0], "", true, true, _ => false);
    }

    public Session ChangeLink(string endpoint,string? address,string? adapter,string input,bool usb=false,bool temporary=false)
    {
        var saved=devices.FirstOrDefault(d=>d.Endpoint==endpoint&&d.Fingerprint.Length>0)??
            throw new IOException(L10n.T("native.connectAndVerifyTheHeadsetKey"));
        var useSaved=saved.KeyPath.Length==0&&CanUsePassword(saved)&&input.Length==0;
        return Connect(saved,input,useSaved,useSaved,_=>false,verifiedRoute:address,adapter:adapter,
            mode:usb?"usb":adapter!=null?"direct":"wifi",temporary:temporary);
    }

    public void SetAutoConnect(string endpoint, bool enabled)
    {
        var next = devices.ToList();
        int index = next.FindIndex(p => p.Endpoint == endpoint);
        if (index < 0 || !CanUsePassword(next[index]))
            throw new InvalidOperationException(L10n.T("native.saveAPasswordOnThisPc"));
        next[index] = next[index] with { AutoConnect = enabled };
        Write(next);
    }

    // Do not expose encrypted records or keys to the WebView.
    public object[] ForUi() => devices.Select(p => new
    {
        p.Host, p.Port, p.User, p.KeyPath, p.Fingerprint, p.Endpoint, p.AutoConnect, p.AddressHint,
        canRoute = !string.IsNullOrEmpty(p.Fingerprint) && HostAddresses.IsName(p.Host),
        hasPassword = p.EncryptedPassword != null,
        canUsePassword = CanUsePassword(p), viaValve = p.ValveId != null,
        viaUsb=p.Link=="usb", preferWifi=p.Link=="wifi", wifiHint=p.LastWifi
    }).ToArray();

    void Write(List<Profile> next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
        var temp = fileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(new FileData(next)));
            File.Move(temp, fileName, true);
            devices = next;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public void Forget(string endpoint, bool passwordOnly)
    {
        var next = devices.ToList();
        int index = next.FindIndex(p => p.Endpoint == endpoint);
        if (index < 0) throw new InvalidOperationException(L10n.T("native.profileNotFound"));
        if (passwordOnly) next[index] = next[index] with { EncryptedPassword = null };
        else next.RemoveAt(index);
        Write(next);
    }

    public Session Connect(Profile request, string input, bool remember, bool useSaved, Func<string, bool> confirm,
        string directIp = "", bool byName = false,string? verifiedRoute=null,string? adapter=null,string mode="",bool temporary=false)
    {
        var previous = devices.FirstOrDefault(x => x.Endpoint == request.Endpoint);
        if(verifiedRoute!=null&&string.IsNullOrEmpty(previous?.Fingerprint))
            throw new IOException(L10n.T("native.switchingRequiresAVerifiedHeadsetKey"));
        if(mode is not ("" or "usb" or "direct" or "wifi"))throw new IOException(L10n.T("native.unknownConnectionMode"));
        string? selected=null;
        bool automaticRoute=verifiedRoute==null&&directIp==""&&!byName&&mode=="";
        if(mode=="direct"){
            var link=ValveAdapter.Find(adapter??"");
            verifiedRoute=link.Peer??throw new IOException(L10n.T("native.noDirectConnectionCheckPairingIn"));
            selected=link.Id;
        }else if(automaticRoute&&previous?.ValveId is { } preferred){
            var link=ValveAdapter.Discover().FirstOrDefault(d=>d.Id==preferred&&d.Peer!=null);
            if(link!=null&&link.Reachable(request.Port).GetAwaiter().GetResult()){
                selected=preferred;
                verifiedRoute=link.Peer;
            }
        }
        var wifi=previous?.LastWifi;
        // A one-off IP override or DNS lookup does not select a new preference.
        bool preferWifi=mode=="wifi"||mode==""&&previous?.Link=="wifi";
        // A deliberate switch must succeed on that transport. For automatic
        // login the absence of a USB link should allow the normal LAN fallback.
        if(mode=="usb"||directIp==FrameUsb.Headset||verifiedRoute==FrameUsb.Headset)
            verifiedRoute=FrameUsb.Require();
        else if(automaticRoute && selected==null && !preferWifi && previous is {Fingerprint.Length:>0} &&
                (previous.Link=="usb"||request.Port==22))
            verifiedRoute=FrameUsb.IfReachable(request.Port);
        if(verifiedRoute==null && request.Host==FrameUsb.Headset)
            verifiedRoute=preferWifi||wifi!=null ? wifi??throw new IOException(L10n.T("native.connectYourHeadsetToYourHome"))
                : FrameUsb.Require();
        bool usb=verifiedRoute==FrameUsb.Headset;
        var login = request with { Fingerprint = previous?.Fingerprint ?? "", EncryptedPassword = null,
            AddressHint=wifi, ValveId=selected, WifiHint=usb||selected!=null?wifi:null,
            Link=usb?"usb":preferWifi?"wifi":null };
        var saved = previous?.User == login.User ? previous.EncryptedPassword : null;
        bool keyAuth = login.KeyPath.Length > 0;
        if (useSaved && (keyAuth || saved == null || input.Length != 0 || !remember))
            throw new InvalidOperationException(L10n.T("native.aPasswordIsRequiredForThis"));
        byte[] password = useSaved ? saved!.Open(login) : keyAuth ? [] : Encoding.UTF8.GetBytes(input);
        Session? session = null;
        try
        {
            session = Session.Open(login, password, keyAuth ? input : null, confirm,
                verifiedRoute!=null?[HostAddresses.Parse(verifiedRoute)]:HostAddresses.Candidates(login, directIp.Trim(), byName));
            // Probing a second path must not alter the preferred route, login or profile order.
            if (temporary) return session;
            // Only persist after both SSH and SFTP accepted the credentials.
            if (!keyAuth && !useSaved)
                saved = remember ? SavedPassword.Seal(session.Device, password, localKey) : null;
#if !LINUX_DESKTOP
            session.PrepareLinkLogin(password, keyAuth ? input : null, saved);
#endif
            var next = devices.Where(p => p.Endpoint != login.Endpoint).ToList();
            next.Insert(0, session.Device with { EncryptedPassword = saved });
            if (!devices.SequenceEqual(next)) Write(next);
            if (remember && !keyAuth) localKey = saved!.WrappedKey;
            return session;
        }
        catch { session?.Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(password); }
    }
}
