using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal sealed partial class CommunityCatalog
{
    // One signed release supplies both clients. Its installer protocol is versioned
    // independently of the desktop and VR binaries. No scripts come from this URL.
    const string ChannelUrl = "https://raw.githubusercontent.com/alferiko/FrameCommander/main/catalog/channel.json";
    const int MaxChannelBytes = 4 << 20;
    internal const int CatalogEngine = 1;
    sealed record Notes(string[] Ru, string[] En);
    sealed record Publication(int Schema, int Engine, long Revision, DateTimeOffset Published, Notes Changes,
        Snapshot Catalog, Dictionary<string,Translations> Descriptions, JsonElement Companion);
    internal sealed record FeedInfo(long Revision, DateTimeOffset Published, int Total, int Automatic, string[] Changes,
        long? PreviousRevision, bool Paused, string Status, string Sync, DateTimeOffset? Checked, bool LocalOnly);
    internal sealed record HeadsetFeed(long Revision, byte[]? Bytes, string Digest, long RollbackFrom, string RollbackDigest);
    sealed record Table(Snapshot Source, Dictionary<string,Translations> Labels, Notes Notes,
        DateTimeOffset Published, byte[]? Bytes, string Digest)
    {
        public long Revision => Source.Revision;
        public readonly Dictionary<string,Module> Rows = Source.Items.ToDictionary(x=>x.Repo,StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Aliases = Source.Items.Select(m=>m.PreviousRepo).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        public readonly int Auto = Source.Items.Count(x=>Automatic(x.Package));
    }
    sealed record Storage(long Highest, string Digest, bool Paused, long Target = 0, string? ETag = null);
    sealed record LocalFeed(Table Active, Table? Previous, Storage State, string Status, DateTimeOffset? Checked = null);
    static readonly Lazy<Table> BaseTable = new(CreateBase);
    static Table CreateBase() => new(Seed.Value, Descriptions.Value, new([],[]),
        Seed.Value.Updated, null, "");
    readonly SemaphoreSlim feedGate = new(1,1);
    // Installation and removal can span several requests and confirmations.
    // Download/verification run concurrently, only the swap requires this gate.
    readonly SemaphoreSlim recipeGate = new(1,1);
    readonly string signingKey;
    volatile LocalFeed feed;
    string ChannelPath(string name) => Path.Combine(Path.GetDirectoryName(file)!, "catalog-"+name+".json");
    static bool Automatic(PackageInfo? pin) => pin is { RemovalOnly:false } && !pin.Kind.StartsWith("wizard",StringComparison.Ordinal);

    internal static readonly bool LocalFeedMode=Environment.GetCommandLineArgs().Contains("--local-module-feed");

    internal FeedInfo FeedStatus()
    {
        var local=feed;
        var active=local.Active;
        return new(active.Revision,active.Published,active.Rows.Count,active.Auto,
            CommanderLanguage.Current.Code=="en"?active.Notes.En:active.Notes.Ru,
            local.Previous?.Revision,local.State.Paused,local.Status,"idle",local.Checked,LocalFeedMode);
    }

    internal HeadsetFeed ForHeadset()
    {
        var (active,_,state,_,_)=feed;
        return new(active.Revision,active.Bytes,active.Digest,state.Paused?state.Highest:0,state.Paused?state.Digest:"");
    }

    static void Require(bool valid)
    {
        if(!valid)throw new InvalidDataException("Invalid module catalog");
    }
    static bool Text(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length<=4096 && !value.Contains('\0');
    static bool LocalPath(string? path) => Text(path) && !path!.Contains('\\') && !path.Contains(':') &&
        path.Split('/').All(x=>x is not ("" or "." or "..") && !x.Any(char.IsControl));
    static bool Hex(string? value,int length) => value?.Length==length && value.All(char.IsAsciiHexDigit);
    static bool FileToken(string? value) => value is {Length: >0 and <=255} &&
        Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9._+-]*\z");
    static void ValidatePin(PackageInfo pin)
    {
        Require(pin.Kind is "steam" or "framey" or "frameorec" or "wizard" or "recorder" or "bsmanager" or
            "terminal" or "wizard-flatpak" or "flatpak" or "equalizer" or "script" or "videoframevr" or "desktop" or "plugin");
        Require(FileToken(pin.File) && FileToken(pin.Tag) && Text(pin.Folder) &&
            Regex.IsMatch(pin.Folder,@"\A[A-Za-z0-9_-]+\z") && LocalPath(pin.Entry) &&
            pin.Bytes>0 && pin.Bytes<=(Automatic(pin)?300L<<20:2L<<30) && Hex(pin.Sha256,64) &&
            (pin.Source==null || Hex(pin.Source,40)) && (pin.HelperSha256==null || Hex(pin.HelperSha256,64)) &&
            (pin.PreviousHelperSha256==null || pin.PreviousHelperSha256.All(x=>Hex(x,64))) &&
            pin.Interpreter is null or "sh" or "bash" or "python3" && pin.Build is null or "cmake" &&
            new[]{pin.Helper,pin.Keep,pin.Launcher,pin.Check}.All(x=>x==null||LocalPath(x)) &&
            (pin.Args==null || pin.Args.All(x=>x!=null && !x.Contains('\0'))));
        Require(pin.Uninstall is {Paths:not null, Services:not null} plan && plan.Method is "files" or "wizard" or "steam" or "flatpak" &&
            (plan.Method=="flatpak" || plan.Paths.Length>0) && plan.Paths.All(LocalPath) &&
            plan.Services.All(s=>Text(s)&&!s.StartsWith('-')&&!s.Contains('/')&&!s.Any(char.IsControl)));
    }

    static void ValidateRows(Publication publication,JsonElement raw)
    {
        var catalog=publication.Catalog;
        Require(catalog.Revision==publication.Revision && catalog.Updated!=default &&
            catalog.Items is {Length:>0 and <=2000} && publication.Descriptions.Count==catalog.Items.Length);
        var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var auto=new Dictionary<string,JsonObject>();
        int index=0;
        var source=raw.GetProperty("catalog").GetProperty("items");
        foreach(var m in catalog.Items){
            var original=source[index++];
            Require(Valid(m.Repo) && Text(m.Name) && m.Stars>=0 && m.Downloads>=0 &&
                (m.PreviousRepo==null||Valid(m.PreviousRepo)));
            var labels=publication.Descriptions[m.Repo];
            foreach(var text in new[]{labels.Ru,labels.En}){
                Require(Text(text.Name) && Text(text.Summary) && Text(text.Category) &&
                    (m.Package==null ? Text(text.Manual) : Text(text.Notice)));
                if(Automatic(m.Package))Require(text.Guide is {Steps.Length:>0 and <=8} guide &&
                    guide.Steps.All(Text) && Text(guide.Note) && LocalPath(guide.Document) && guide.Document.EndsWith(".md",StringComparison.Ordinal));
            }
            if(m.Package is not {} p)continue;
            ValidatePin(p);
            Require(folders.Add(p.Folder));
            if(!Automatic(p))continue;
            var expected=JsonNode.Parse(original.GetProperty("package").GetRawText())!.AsObject();
            expected["kind"]=p.Kind;
            if(p.Uninstall!.Driver is {} driver){
                var siblings=catalog.Items.Where(x=>Automatic(x.Package) && x.Package!.Uninstall?.Driver==driver &&
                    x.Package.Folder!=p.Folder).Select(x=>x.Package!.Folder).ToArray();
                if(siblings.Length>0)expected["siblings"]=JsonSerializer.SerializeToNode(siblings);
            }
            auto.Add(m.Repo,expected);
        }
        // Validate every field, including service names, uninstall paths and sibling drivers.
        foreach(var entry in publication.Companion.EnumerateArray()){
            var repo=entry.GetProperty("repo").GetString()!;
            Require(auto.Remove(repo,out var expected) && JsonNode.DeepEquals(expected,
                JsonNode.Parse(entry.GetProperty("package").GetRawText())));
            foreach(var locale in new[]{entry,entry.GetProperty("en"),entry.GetProperty("de")})
                foreach(var field in new[]{"name","category","summary","notice","guide"})
                    Require(Text(locale.GetProperty(field).GetString()));
        }
        Require(auto.Count==0);
    }

    sealed class IncompatibleFeed : Exception { }
    Table Verify(byte[] data)
    {
        Require(data.Length is >0 and <=MaxChannelBytes);
        using var packet=JsonDocument.Parse(data);
        Require(packet.RootElement.EnumerateObject().Count()==2);
        var payload=packet.RootElement.GetProperty("payload").GetBytesFromBase64();
        var signature=packet.RootElement.GetProperty("signature").GetBytesFromBase64();
        using var verifier=RSA.Create();
        verifier.ImportFromPem(signingKey);
        Require(verifier.KeySize>=3072 && verifier.VerifyData(payload,signature,
            HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
        using var doc=JsonDocument.Parse(payload);
        var root=doc.RootElement;
        if(root.GetProperty("schema").GetInt32()!=1 || root.GetProperty("engine").GetInt32()!=CatalogEngine)
            throw new IncompatibleFeed();
        var publication=root.Deserialize<Publication>(Json)!;
        // YYYYMMDDNN sorts chronologically including repeated publications on one UTC date.
        var published=root.GetProperty("published").GetString();
        var day=publication.Published.UtcDateTime;
        Require(published!=null && Regex.IsMatch(published,@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|\+00:00)\z") &&
            root.GetProperty("revision").GetInt64()==publication.Revision &&
            root.GetProperty("catalog").GetProperty("revision").GetInt64()==publication.Revision &&
            publication.Revision is >=1000010101 and <=9999123199 && publication.Revision%100!=0 &&
            publication.Revision/100==day.Year*10000+day.Month*100+day.Day &&
            publication.Published==root.GetProperty("published").GetDateTimeOffset() &&
            publication.Changes.Ru is {Length:>0 and <=40} && publication.Changes.En is {Length:>0 and <=40} &&
            publication.Changes.Ru.All(Text) && publication.Changes.En.All(Text));
        ValidateRows(publication,root);
        var result=new Table(publication.Catalog,publication.Descriptions,publication.Changes,
            publication.Published,data,Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
        Require(!result.Aliases.Overlaps(result.Rows.Keys));
        return result;
    }

    static bool BadData(Exception ex) => ex is InvalidDataException or FormatException or JsonException or CryptographicException
        or InvalidOperationException or ArgumentException or NullReferenceException or KeyNotFoundException or IndexOutOfRangeException
        or OverflowException or NotSupportedException;

    // Nothing on disk is trusted for a recipe, even after a successful update.
    T? FromCache<T>(string name,Func<byte[],T> parse) where T:class
    {
        try{
            var path=ChannelPath(name);
            if(new FileInfo(path) is {Exists:true, Length:>0 and <=MaxChannelBytes})
                return parse(File.ReadAllBytes(path));
        }catch(Exception e) when(BadData(e) || e is IOException or UnauthorizedAccessException or IncompatibleFeed){ }
        return null;
    }
    LocalFeed LoadFeed()
    {
        var seed=BaseTable.Value;
        var current=FromCache("current",Verify);
        var previous=FromCache("previous",Verify);
        var state=FromCache("state",b=>JsonSerializer.Deserialize<Storage>(b,Json)!) ?? new(seed.Revision,"",false);
        if(state.Highest<=seed.Revision || !Hex(state.Digest,64))state=new(seed.Revision,"",false);
        if(current!=null && current.Revision>state.Highest)state=new(current.Revision,current.Digest,false);
        if(previous==null || previous.Revision<=seed.Revision || previous.Revision>=state.Highest)previous=seed;
        if(state.Paused && state.Target==previous.Revision && state.Target>=seed.Revision)
            return new(previous,null,state,"paused");
        state=state with {Paused=false,Target=0};
        if(current!=null && current.Revision>seed.Revision && current.Revision==state.Highest && current.Digest==state.Digest)
            return new(current,previous,state,"current");
        return new(previous,null,state,state.Highest>seed.Revision?"invalid":"bundled");
    }
    void SaveFeedFile(string slot,byte[] buffer)
    {
        var path=ChannelPath(slot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".part";
        try{
            using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                output.Write(buffer);
                output.Flush(true);
            }
            File.Move(temporary,path,true);
        }finally{ File.Delete(temporary); }
    }
    void SaveState(Storage state) => SaveFeedFile("state",JsonSerializer.SerializeToUtf8Bytes(state,Json));

    internal Task<FeedInfo> RollbackFeed(long? revision=null,long? previousRevision=null)
    {
        if(!feedGate.Wait(0))return Task.FromResult(FeedStatus() with {Status="busy"});
        try{
            var local=feed;
            if(local.Previous is not {} previous || local.State.Highest!=local.Active.Revision || (revision!=null && revision!=local.Active.Revision) ||
                (previousRevision!=null && previousRevision!=previous.Revision) || !recipeGate.Wait(0))
                return Task.FromResult(FeedStatus() with {Status="busy"});
            try{
                var state=new Storage(local.Active.Revision,local.Active.Digest,true,previous.Revision);
                SaveState(state);
                feed=new(previous,null,state,"rollback",local.Checked);
                return Task.FromResult(FeedStatus());
            }finally{ recipeGate.Release(); }
        }finally{feedGate.Release();}
    }

    static async Task<byte[]> ReadBounded(Stream stream,CancellationToken token)
    {
        using var buffer=new MemoryStream();
        var chunk=new byte[65536];
        while(true){
            int count=await stream.ReadAsync(chunk,token);
            if(count==0)break;
            if(buffer.Length+count>MaxChannelBytes)throw new InvalidDataException();
            buffer.Write(chunk,0,count);
        }
        return buffer.ToArray();
    }

    async Task<(byte[]? Data,string? ETag)> ChannelContent(LocalFeed local,CancellationToken token)
    {
        // Explicit offline mode uses the identical verification path. The web view cannot set a path.
        if(LocalFeedMode){
            var path=Path.Combine(AppContext.BaseDirectory,"Modules","channel.json");
            await using var input=File.OpenRead(path);
            return (await ReadBounded(input,token),null);
        }
        using var request=new HttpRequestMessage(HttpMethod.Get,ChannelUrl);
        if(!local.State.Paused && local.Active.Revision==local.State.Highest && local.Active.Digest!="" &&
            System.Net.Http.Headers.EntityTagHeaderValue.TryParse(local.State.ETag,out var tag) && tag.Tag!="*")
            request.Headers.IfNoneMatch.Add(tag);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        if(response.StatusCode==HttpStatusCode.NotModified && request.Headers.IfNoneMatch.Count>0)return (null,null);
        if(response.StatusCode!=HttpStatusCode.OK)throw new HttpRequestException();
        Require(response.Content.Headers.ContentLength is not >MaxChannelBytes);
        await using var stream=await response.Content.ReadAsStreamAsync(token);
        return (await ReadBounded(stream,token),response.Headers.ETag?.ToString());
    }

    internal Task<FeedInfo> CheckFeed() => ReadChannel(false,null);
    internal Task<FeedInfo> ResumeFeed(long? revision=null) => ReadChannel(true,revision);
    async Task<FeedInfo> ReadChannel(bool resume,long? revision)
    {
        if(!feedGate.Wait(0))return FeedStatus() with {Status="busy"};
        FeedInfo Result(string status)
        {
            feed=feed with {Status=status,Checked=DateTimeOffset.UtcNow};
            return FeedStatus();
        }
        try{
            var local=feed;
            if(local.State.Paused && !resume)return FeedStatus() with {Status="paused"};
            if(resume && (!local.State.Paused || revision!=null && revision!=local.Active.Revision))
                return FeedStatus() with {Status="busy"};
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var (data,etag)=await ChannelContent(local,timeout.Token);
            if(data==null)return Result("current");
            var next=Verify(data);
            if(next.Revision<local.State.Highest ||
                next.Revision==local.State.Highest && local.State.Digest!="" && local.State.Digest!=next.Digest)
                return Result("invalid");
            if(next.Revision==local.Active.Revision){
                // The installed binary may already ship this revision.
                if(local.Active.Bytes==null)feed=local with {Active=local.Active with {Notes=next.Notes,Published=next.Published}};
                return Result("current");
            }
            if(!recipeGate.Wait(0))return Result("busy");
            try{
                timeout.Token.ThrowIfCancellationRequested();
                var state=new Storage(next.Revision,next.Digest,false,ETag:etag);
                if(local.Active.Bytes is {} previous)SaveFeedFile("previous",previous);
                else if(File.Exists(ChannelPath("previous")))File.Delete(ChannelPath("previous"));
                SaveFeedFile("current",next.Bytes!);
                SaveState(state);
                feed=new(next,local.Active,state,"updated",DateTimeOffset.UtcNow);
                return FeedStatus();
            }finally{recipeGate.Release();}
        }catch(IncompatibleFeed){return Result("incompatible");}
        catch(Exception e) when(BadData(e)){return Result("invalid");}
        catch(Exception e) when(e is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException){
            return Result("offline");
        }finally{feedGate.Release();}
    }

    internal IDisposable BeginModuleOperation(long? revision)
    {
        recipeGate.Wait();
        if(revision==null || revision==feed.Active.Revision)return new Lease(recipeGate);
        recipeGate.Release();
        throw new IOException(L10n.T("native.scanInstalledModulesOnYourHeadset"));
    }
    sealed class Lease(SemaphoreSlim semaphore):IDisposable
    {
        public void Dispose()=>semaphore.Release();
    }
}
