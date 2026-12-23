using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace FrameControlCenter;

// The UI and the patcher read the same immutable snapshot. The checker has no access to Meta or SSH.
internal sealed class FramePortCatalog
{
    internal sealed record Entry(string Title,string Status,string Version,string Date,string Notes,bool Original,string Minimum){
        public bool Newer=>Minimum.Length>0&&System.Version.Parse(Minimum)>System.Version.Parse(FramePort.Version);
        public string Package {get;init;}="";
        public string Profile {get;init;}="";
        public string[] Features {get;init;}=[];
    }
    internal sealed record Change(string Package,string Title,string Kind);
    internal sealed record Result(string Revision,string Tree,int Count,int Changes,int Removed,int Skipped,bool Updated){
        public Change[] Profiles { get;init; }=[];
    }
    sealed record Index(string Revision,string Tree,Dictionary<string,Entry> Games);
    sealed record Snapshot(Index Index,Dictionary<string,byte[]> Files){
        public int Skipped=>Index.Games.Values.Count(x=>x.Newer);
    }
    sealed record Saved(string Base,string Revision,string Tree,Dictionary<string,byte[]> Files);
    sealed record Blob(string Path,string Sha,string Type,int Size=0);
    sealed record Listing(string Sha,Blob[] Tree,bool Truncated);
    const string Repo="spoopyghosty0/frameport";
    const string Prefix="catalog/games/";
    const int MaxRecipe=65536;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static readonly Lazy<Snapshot> BuiltIn=new(ReadEmbedded);
    static readonly HttpClient Public=new(new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false,
        AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate}){Timeout=TimeSpan.FromSeconds(30)};
    readonly string file;
    readonly HttpClient client;
    readonly SemaphoreSlim gate=new(1,1);
    volatile Snapshot current;
    // A verified, read-only preview can be committed after the user confirms the same tree.
    Snapshot? preview;
    public FramePortCatalog(string cache,HttpClient? transport=null){
        file=Path.Combine(cache,"catalog.json");
        client=transport??Public;
        current=Load();
    }
    public int Count=>current.Index.Games.Count;
    public string Revision=>current.Index.Revision;
    public Entry? Find(string package,string title){
        var games=current.Index.Games;
        if(package.Length>0)return games.GetValueOrDefault(package);
        var matches=games.Values.Where(x=>x.Title.Equals(title,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    public string WriteRecipes(string home){
        var dest=Directory.CreateDirectory(Path.Combine(home,"catalog","games")).FullName;
        // Only called inside a new, private extraction of the CLI. Remove its older recipes too.
        foreach(var old in Directory.EnumerateFiles(dest,"*.yaml"))File.Delete(old);
        var snapshot=current;
        foreach(var pair in snapshot.Files)
            if(!snapshot.Index.Games[pair.Key].Newer)File.WriteAllBytes(Path.Combine(dest,pair.Key+".yaml"),pair.Value);
        return snapshot.Index.Revision;
    }
    static Snapshot ReadEmbedded(){
        using var archive=new ZipArchive(Resources.Open("FramePort-Catalog.zip"));
        using var stream=archive.GetEntry("index.json")!.Open();
        var index=JsonSerializer.Deserialize<Index>(stream,Json)!;
        var files=new Dictionary<string,byte[]>();
        foreach(var package in index.Games.Keys.ToArray()){
            using var input=archive.GetEntry("games/"+package+".yaml")!.Open();
            using var data=new MemoryStream();
            input.CopyTo(data);
            files.Add(package,data.ToArray());
            index.Games[package]=Parse(package,files[package]);
        }
        return new(index,files);
    }
    static bool HashId(string? s)=>s!=null&&Regex.IsMatch(s,@"\A[a-f0-9]{40}\z");
    static bool Package(string s)=>s.Length<=210&&Regex.IsMatch(s,@"\A[A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)+\z")
        &&!Regex.IsMatch(s,@"\A(?:con|prn|aux|nul|com\d|lpt\d)\.",RegexOptions.IgnoreCase);
    // Git's blob identifier, as returned by the public Trees API.
    internal static string BlobId(byte[] data){
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes("blob "+data.Length+"\0"));
        hash.AppendData(data);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
    static Entry Parse(string name,byte[] data){
        if(!Package(name)||data.Length is 0 or >MaxRecipe)throw new InvalidDataException();
        var text=new UTF8Encoding(false,true).GetString(data);
        var reader=new Parser(new StringReader(text));
        int depth=0;
        while(reader.MoveNext()){
            if(reader.Current is AnchorAlias||reader.Current is NodeEvent node&&(!node.Anchor.IsEmpty||!node.Tag.IsEmpty))
                throw new InvalidDataException();
            depth+=reader.Current!.NestingIncrease;
            if(depth>16)throw new InvalidDataException();
        }
        var yaml=new YamlStream();
        yaml.Load(new StringReader(text));
        if(yaml.Documents.Count!=1||yaml.Documents[0].RootNode is not YamlMappingNode doc)
            throw new InvalidDataException();
        static string Read(YamlMappingNode map,string key,string fallback="")=>
            !map.Children.TryGetValue(key,out var item)?fallback:
            item is YamlScalarNode scalar?scalar.Value??fallback:throw new InvalidDataException();
        var status=Read(doc,"status","unknown");
        if(Read(doc,"package")!=name||Read(doc,"kind","quest")!="quest"||
            status is not ("unknown" or "unsupported" or "issues" or "works"))throw new InvalidDataException();
        var minimum=Read(doc,"min_app");
        if(minimum.Length>0&&!System.Version.TryParse(minimum,out _))throw new InvalidDataException();
        var date=doc.Children.TryGetValue("verified",out var verified)&&verified is YamlMappingNode v?Read(v,"date"):"";
        // A rating, a translated note or a YAML formatting change must not require a reinstall.
        static object? Value(YamlNode node)=>node switch{
            YamlScalarNode scalar=>scalar.Value,
            YamlSequenceNode seq=>seq.Children.Select(Value).ToArray(),
            YamlMappingNode map=>map.Children.OrderBy(p=>p.Key.ToString(),StringComparer.Ordinal)
                .ToDictionary(p=>p.Key.ToString(),p=>Value(p.Value)),
            _=>throw new InvalidDataException()
        };
        var fields=doc.Children.Where(p=>p.Key.ToString() is not ("title" or "notes" or "status" or "details" or
                "verified" or "updated" or "source_hint" or "tested_version" or "pcvr_alternative" or "engine" or "xr"))
            .OrderBy(p=>p.Key.ToString(),StringComparer.Ordinal).ToDictionary(p=>p.Key.ToString(),p=>Value(p.Value));
        var features=new List<string>();
        if(fields.ContainsKey("adapter"))features.Add(L10n.T("native.framebridgeSettings"));
        if(fields.ContainsKey("device")||fields.ContainsKey("lepton_env"))features.Add(L10n.T("native.leptonLaunch"));
        if(fields.ContainsKey("device_files")||fields.ContainsKey("config_sync"))features.Add(L10n.T("native.configurationFiles"));
        if(fields.ContainsKey("shared_folder"))features.Add(L10n.T("native.sharedFolder"));
        if(Read(doc,"use_alt","false")=="true")features.Add(L10n.T("native.alternateBuild"));
        return new(Read(doc,"title",name),status,Read(doc,"tested_version"),date,Read(doc,"notes"),
            bool.Parse(Read(doc,"as_is","false")),minimum){
            Package=name,Profile=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fields))).ToLowerInvariant(),
            Features=features.ToArray()
        };
    }
    Snapshot Load(){
        var built=BuiltIn.Value;
        try{
            if(!File.Exists(file)||new FileInfo(file).Length>12<<20)return built;
            var saved=JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(file),Json)!;
            if(saved.Base!=built.Index.Tree||!HashId(saved.Tree)||!HashId(saved.Revision)||
                saved.Files.Count is 0 or >5000)return built;
            var games=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
            foreach(var (name,bytes) in saved.Files)games.Add(name,Parse(name,bytes));
            return new(new(saved.Revision,saved.Tree,new(games)),saved.Files);
        }catch(Exception){return built;}
    }
    async Task<byte[]> Get(string url,int limit,CancellationToken cancel){
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd("FrameCommander/"+Program.Version);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
        if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new IOException(L10n.T("native.githubTemporarilyLimitedRequestsTryAgain"));
        response.EnsureSuccessStatusCode();
        await using var input=await response.Content.ReadAsStreamAsync(cancel);
        using var output=new MemoryStream();
        var buf=new byte[16384];
        int n;
        while((n=await input.ReadAsync(buf,cancel))!=0){
            if(output.Length+n>limit)throw new InvalidDataException();
            output.Write(buf,0,n);
        }
        return output.ToArray();
    }
    public async Task<Result> Update(string action,string expectedTree,CancellationToken cancel){
        if(action is not ("check" or "preview" or "update"))throw new IOException(L10n.T("native.unknownFrameportDatabaseOperation"));
        await gate.WaitAsync(cancel);
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var ct=timeout.Token;
            var bytes=await Get($"https://api.github.com/repos/{Repo}/git/trees/main?recursive=1",8<<20,ct);
            var listing=JsonSerializer.Deserialize<Listing>(bytes,Json)!;
            var tree=listing.Tree.Single(t=>t.Path=="catalog/games"&&t.Type=="tree").Sha;
            if(listing.Truncated||!HashId(tree)||!HashId(listing.Sha))throw new InvalidDataException();
            var old=current;
            if(tree==old.Index.Tree)return new(Revision,tree,Count,0,0,old.Skipped,false);
            var files=new Dictionary<string,Blob>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in listing.Tree){
                if(!item.Path.StartsWith(Prefix,StringComparison.Ordinal)||!item.Path.EndsWith(".yaml",StringComparison.Ordinal))continue;
                string name=item.Path[Prefix.Length..^5];
                if(name.StartsWith("rift.",StringComparison.Ordinal))continue;
                if(item.Type!="blob"||!Package(name)||!HashId(item.Sha)||item.Size is <=0 or >MaxRecipe)
                    throw new InvalidDataException();
                files.Add(name,item);
            }
            if(files.Count is 0 or >5000||files.Values.Sum(x=>x.Size)>8<<20)throw new InvalidDataException();
            bool Unchanged(string name)=>old.Files.TryGetValue(name,out var original)&&BlobId(original)==files[name].Sha;
            int changed=files.Keys.Count(k=>!Unchanged(k)),removed=old.Files.Keys.Count(k=>!files.ContainsKey(k));
            if(action=="check")return new(listing.Sha,tree,Count,changed,removed,old.Skipped,false){
                Profiles=files.Keys.Where(k=>!Unchanged(k)).Select(k=>new Change(k,old.Index.Games.GetValueOrDefault(k)?.Title??k,"candidate")).ToArray()
            };
            if(action=="update"&&tree!=expectedTree)throw new IOException(L10n.T("native.githubDatabaseChangedCheckAgain"));
            var next=new Dictionary<string,byte[]>();
            var games=new Dictionary<string,Entry>();
            foreach(var (name,item) in files){
                ct.ThrowIfCancellationRequested();
                if(Unchanged(name)){
                    next.Add(name,old.Files[name]);
                    games.Add(name,old.Index.Games[name]);
                }else if(preview?.Index.Tree==tree&&preview.Files.TryGetValue(name,out var cached)&&BlobId(cached)==item.Sha){
                    next.Add(name,cached);
                    games.Add(name,preview.Index.Games[name]);
                }else{
                    var content=await Get($"https://raw.githubusercontent.com/{Repo}/{listing.Sha}/{item.Path}",MaxRecipe,ct);
                    if(content.Length!=item.Size||BlobId(content)!=item.Sha)throw new InvalidDataException();
                    games.Add(name,Parse(name,content));
                    next.Add(name,content);
                }
            }
            if(next.Count==0)throw new InvalidDataException();
            var candidate=new Snapshot(new(listing.Sha,tree,games),next);
            var affected=games.Values.Where(g=>!old.Index.Games.TryGetValue(g.Package,out var prev)||prev.Profile!=g.Profile)
                .Select(g=>new Change(g.Package,g.Title,old.Files.ContainsKey(g.Package)?"changed":"added"))
                .Concat(old.Index.Games.Values.Where(g=>!games.ContainsKey(g.Package)).Select(g=>new Change(g.Package,g.Title,"removed")))
                .OrderBy(p=>p.Title).ToArray();
            if(action=="preview"){
                preview=candidate;
                return new(listing.Sha,tree,games.Count,changed,removed,candidate.Skipped,false){Profiles=affected};
            }
            var saved=new Saved(BuiltIn.Value.Index.Tree,listing.Sha,tree,next);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
            try{
                await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(saved,Json),ct);
                ct.ThrowIfCancellationRequested();
                File.Move(temp,file,true);
            }finally{File.Delete(temp);}
            current=candidate;
            preview=null;
            return new(Revision,tree,Count,changed,removed,current.Skipped,true){Profiles=affected};
        }catch(OperationCanceledException)when(cancel.IsCancellationRequested){throw;}
        catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException){
            throw new IOException(L10n.T("native.noGithubResponseCheckYourInternet"),ex);
        }catch(IOException){throw;}
        catch(Exception ex){throw new IOException(L10n.T("native.frameportDataVerificationFailedCurrentDatabase"),ex);}
        finally{gate.Release();}
    }
}
