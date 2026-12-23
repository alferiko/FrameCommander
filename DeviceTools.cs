using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace FrameControlCenter;

internal sealed partial class DeviceTools : IDisposable
{
    readonly Session device;
    readonly string? dataRoot;
    readonly SemaphoreSlim files;
    readonly CancellationTokenSource stop;
    readonly CancellationToken ct;
    readonly SemaphoreSlim gamesLock=new(1,1);
    readonly Action<object> notice;
    readonly PhoneAccess phone;
    readonly ScreenPreview screenPreview;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static readonly HttpClient http=new(new HttpClientHandler{AutomaticDecompression=DecompressionMethods.All})
        { Timeout=TimeSpan.FromMinutes(8) };
    public DeviceTools(Session session,SemaphoreSlim gate,string? root=null,Action<object>? message=null)
    {
        device=session;
        dataRoot=root;
        notice=message??(_=>{});
        files=gate;
        stop=CancellationTokenSource.CreateLinkedTokenSource(device.Lifetime);
        ct=stop.Token;
        phone=new PhoneAccess(session);
        screenPreview=new ScreenPreview(session);
    }
    public Task<JsonElement> Phone(string action,IPAddress? bindAddress=null)=>phone.Manage(action,bindAddress);
    public void Dispose()
    {
        stop.Cancel();
        feed?.Stop();
        screenPreview.Stop();
        panelVideo?.Stop();
        localViewer?.Stop();
        CloseViewer();
        phone.Dispose();
        stop.Dispose();
    }
    public sealed record RunningGame(string AppId,string Name,string Source,string Runtime,string? DevkitId=null);
    RunningGame[] active=[];
    public RunningGame? FindRunning(string id)=>active.FirstOrDefault(x=>x.AppId==id);
    public async Task<RunningGame[]> RunningGames(JsonElement? installed=null)
    {
        await gamesLock.WaitAsync(ct);
        try{
            var steam=await Task.Run(()=>device.Utility(new{action="running"}),ct);
            var results=steam.Deserialize<List<RunningGame>>(Json)??[];
            try{results.AddRange((await Task.Run(()=>device.LocalGame(),ct)).Deserialize<RunningGame[]>(Json)??[]);}
            catch(IOException){ }
            if(results.Any(x=>uint.TryParse(x.AppId,out _)))
            {
                var known=installed??await Task.Run(()=>device.Library().GetProperty("games"),ct);
                foreach(var g in known.EnumerateArray())
                {
                    if(!g.TryGetProperty("launchId",out var ident))continue;
                    var idx=results.FindIndex(x=>x.AppId==ident.GetString());
                    if(idx<0)continue;
                    var title=g.GetProperty("name").GetString()!;
                    var source=g.GetProperty("source").GetString()!;
                    var devkitId=g.TryGetProperty("metaFolder",out var folder)?folder.GetString():title;
                    results[idx]=results[idx] with {Name=title,Source=source,DevkitId=source=="Devkit"?devkitId:null};
                }
            }
            return active=results.DistinctBy(x=>x.AppId).ToArray();
        }catch{active=[];throw;}
        finally{gamesLock.Release();}
    }
    public async Task QuitGame(string id)
    {
        await gamesLock.WaitAsync(ct);
        try{
            if(FindRunning(id)==null)throw new IOException(L10n.T("native.refreshRunningGames"));
            await Task.Run(()=>id.StartsWith("desktop:")||id.StartsWith("flatpak:")?
                device.LocalGame("quit",id):device.Utility(new{action="quit",id}),ct);
            active=active.Where(g=>g.AppId!=id).ToArray();
        }finally{gamesLock.Release();}
    }
    static JsonElement ReadCatalogue(string file)
    {
        using var data=new GZipStream(Resources.Open(file),CompressionMode.Decompress);
        using var doc=JsonDocument.Parse(data);
        return doc.RootElement.Clone();
    }
    static readonly Lazy<JsonElement> russianCatalog=new(()=>ReadCatalogue("fdroid.gz"));
    static readonly Lazy<JsonElement> englishCatalog=new(()=>ReadCatalogue("fdroid.en.gz"));
    static Lazy<JsonElement> catalog=>CommanderLanguage.Current.Code=="en"?englishCatalog:russianCatalog;
    public static object Catalog()=>catalog.Value;
    async Task<object> WithFiles(Func<object> work)
    {
        await files.WaitAsync(ct);
        try{return await Task.Run(work,ct);}
        finally{files.Release();}
    }
    public async Task<string> InstallAndroid(string id,Action<object> progress,CancellationToken cancel)
    {
        var row=catalog.Value.GetProperty("apps").EnumerateArray().Single(x=>x.GetProperty("id").GetString()==id);
        var dir=Directory.CreateDirectory(Path.Combine(dataRoot??Profiles.Cache,"Packages")).FullName;
        var file=Filesystem.Child(dir,row.GetProperty("file").GetString()!.TrimStart('/'),true);
        var total=row.GetProperty("size").GetInt64();
        var expected=row.GetProperty("sha256").GetString();
        bool Verified(string path)
        {
            if(!File.Exists(path)||new FileInfo(path).Length!=total)return false;
            using var stream=File.OpenRead(path);
            return string.Equals(Convert.ToHexString(SHA256.HashData(stream)),expected,StringComparison.OrdinalIgnoreCase);
        }
        if(!Verified(file)){
            var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
            try{
                using var response=await http.GetAsync("https://f-droid.org/repo/"+Uri.EscapeDataString(Path.GetFileName(file)),HttpCompletionOption.ResponseHeadersRead,cancel);
                response.EnsureSuccessStatusCode();
                using(var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    using var input=await response.Content.ReadAsStreamAsync(cancel);
                    byte[] buffer=new byte[131072];
                    int count;long last=0;
                    while((count=await input.ReadAsync(buffer,cancel))>0){
                        if(output.Position+count>total)throw new IOException(L10n.T("native.apkSizeDiffersFromCatalog"));
                        await output.WriteAsync(buffer.AsMemory(0,count),cancel);
                        if(Environment.TickCount64-last>150){
                            progress(new{current=L10n.T("native.downloadingApk"),done=output.Position,total});last=Environment.TickCount64;
                        }
                    }
                }
                if(!Verified(temp))throw new IOException(L10n.T("native.apkChecksumMismatchInstallationCanceled"));
                File.Move(temp,file,true);
            }finally{File.Delete(temp);}
        }
        var pkg=Games.Inspect(file);
        var name="APK_"+new string(id.Select(c=>char.IsAsciiLetterOrDigit(c)?c:'_').Take(49).ToArray())+"_"+expected![..6];
        return Games.Install(device,pkg,name,pkg.Choices.Single().Entry,"lepton",true,progress,cancel);
    }

    public async Task<object> Request(JsonElement d)
    {
        string Read(string k)=>d.TryGetProperty(k,out var v)?v.GetString()??"":"";
        switch(Read("action")){
            case "owned":return await Task.Run(()=>device.Utility(new{},"steam_library.py",15),ct);
            case "media":return await Media();
            case "preview":return await Preview(Read("id"),d.TryGetProperty("small",out var small)&&small.GetBoolean());
            case "deleteMedia":return await DeleteMedia(Read("id"),d.TryGetProperty("confirmed",out var confirmed)&&confirmed.ValueKind==JsonValueKind.True);
            case "saveMedia":return await SaveMedia(d.GetProperty("ids").EnumerateArray().Select(i=>i.GetString()!).ToArray());
            case "sync":return await Sync(d);
            case "backups":case "backupGames":case "backupContents":case "estimateBackup":case "createBackup":case "verifyBackup":case "restoreBackup":
                return await WithFiles(()=>Backup(d));
            case "sources":return await Task.Run(()=>device.Utility(d,"screen.py",10),ct);
            case "screen":return await device.FramePacket(Read("source"),ct);
            case "streamStart":case "streamNext":case "streamStop":return await screenPreview.Handle(d,ct);
            case "pointer":case "type":case "read":case "write":case "key":return await Task.Run(()=>device.Utility(d,"input.py",65),ct);
            case "storage":case "flatpaks":case "androidDisplay":case "steamCache":case "downloads":case "androidFiles":case "androidChecks":
                return await Task.Run(()=>device.Utility(d,timeout:Read("action") is "flatpaks" or "androidFiles"?1860:40),ct);
            default:throw new IOException(L10n.T("native.actionUnavailable"));
        }
    }
}
