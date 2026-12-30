using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

// Only embedded or signed releases authorize installs. The discovery index
// and statistics cache can supply counters and links only.
internal sealed partial class CommunityCatalog : IDisposable
{
    internal sealed record Removal(string Method, string[] Paths, string[] Services, string? Driver = null, string? Shortcut = null);
    internal sealed record PackageInfo(string Tag, string File, long Bytes, string Sha256,
        string Folder, string Entry, string Notice, string? Helper = null,
        string Kind = "steam", string[]? Args = null, string? Keep = null, string? Check = null,
        string? Build = null, string? Source = null, string? Interpreter = null,
        Removal? Uninstall = null, string? Launcher = null, bool RemovalOnly = false, string? HelperSha256 = null,
        string[]? PreviousHelperSha256 = null);
    internal sealed record QuickGuide(string[] Steps, string Note, string Document = "README.md");
    internal sealed record AiSource(string? Tool = null, bool Artwork = false);
    internal sealed record Module(string Repo, string Name, string Summary, string Category,
        int Stars, long? Downloads, bool Approximate = false, PackageInfo? Package = null,
        DateTimeOffset? Checked = null, string? Manual = null, string[]? Detect = null, QuickGuide? Guide = null,
        bool? AiAssisted = null, AiSource[]? AiSources = null, string? PreviousRepo = null);
    internal sealed record Snapshot(DateTimeOffset Updated, Module[] Items, long Revision);
    sealed record Counters(int Stars, long Downloads, DateTimeOffset Checked);
    sealed record Cache(DateTimeOffset Updated, Dictionary<string,int> Stars,
        Dictionary<string,Counters> Counts, string[] Discovered);

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly Lazy<Snapshot> Seed = new(() =>
        JsonSerializer.Deserialize<Snapshot>(Resources.Read("community.json"),Json)!);
    static readonly Regex Repository = new(@"\A[a-zA-Z0-9][a-zA-Z0-9-]{0,38}/[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,99}\z");
    const string Index = "https://raw.githubusercontent.com/frame-commons/catalog/main/catalog.json";
    Dictionary<string,Module> bundled => feed.Active.Rows;
    readonly HttpClient client;
    readonly string file;
    readonly SemaphoreSlim gate = new(1,1);
    readonly CancellationTokenSource stop = new();
    Cache cache;

    public CommunityCatalog(string folder, HttpMessageHandler? transport = null, string? resourceDirectory = null, string? signingKey = null)
    {
        edits = ReadDescriptions(resourceDirectory ?? AppContext.BaseDirectory);
        this.signingKey = signingKey ?? Resources.Read("catalog.signing.pub");
        file = Path.Combine(folder,"Community","statistics.json");
        feed=LoadFeed();
        client = new HttpClient(transport ?? new HttpClientHandler {
            AllowAutoRedirect=false, UseCookies=false, AutomaticDecompression=DecompressionMethods.All
        }) { Timeout=TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FrameCommander/"+Program.Version);
        cache = new(DateTimeOffset.MinValue, new(), new(), []);
        try {
            if (new FileInfo(file) is { Exists:true, Length:<2097152 } &&
                JsonSerializer.Deserialize<Cache>(File.ReadAllBytes(file),Json) is
                { Stars:not null, Counts:not null, Discovered:not null } saved)
                cache = saved;
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public void Dispose() { stop.Cancel(); client.Dispose(); }

    static bool Valid(string? repo) => repo != null && Repository.IsMatch(repo) && !repo.Contains("..");
    public Snapshot View() => View(CommanderLanguage.Current);
    internal Snapshot View(CommanderLanguage language)
    {
        var snapshot=feed.Active;
        var bundled=snapshot.Rows;
        var previousRepos=snapshot.Aliases;
        var saved=cache;
        var extra=saved.Discovered.Where(Valid).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(repo=>!bundled.ContainsKey(repo) && !previousRepos.Contains(repo)).Take(500)
            .Select(repo=>new Module(repo,repo.Split('/')[1],language.Text("community.external"),
                language.Text("community.discovered"),0,null));
        var items=bundled.Values.Select(m=>Describe(m,language.Code,snapshot)).Concat(extra).Select(item=>{
            var updated=saved.Updated>snapshot.Source.Updated || !bundled.ContainsKey(item.Repo);
            var stars=updated ? saved.Stars.GetValueOrDefault(item.Repo,item.Stars) : item.Stars;
            if(saved.Counts.GetValueOrDefault(item.Repo) is {Stars:>=0,Downloads:>=0} stats &&
                (stats.Checked>=snapshot.Source.Updated || !bundled.ContainsKey(item.Repo)))
                return item with { Stars=stats.Checked>=saved.Updated || !saved.Stars.ContainsKey(item.Repo) ? stats.Stars : stars,
                    Downloads=stats.Downloads, Approximate=false, Checked=stats.Checked };
            return item with {Stars=stars};
        }).ToArray();
        return new(snapshot.Source.Updated,items,snapshot.Revision);
    }

    void Save(Cache next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        try{
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(next,Json));
            File.Move(temp,file,true);
            cache=next;
        }finally{File.Delete(temp);}
    }

    sealed record Entry(string Repo, int Stars, [property:JsonPropertyName("runs_on")]string? RunsOn, bool Archived);
    sealed record DirectoryIndex(Entry[] Projects, DateTimeOffset Generated);
    sealed record Metadata([property:JsonRequired,JsonPropertyName("stargazers_count")]int Stars);
    sealed record Release([property:JsonRequired]bool Draft, Asset[] Assets);
    sealed record Asset([property:JsonRequired,JsonPropertyName("download_count")]long Downloads);
    int remaining=int.MaxValue;
    async Task<T> Read<T>(string url,CancellationToken cancel) where T:class
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
        if(response.Headers.TryGetValues("X-RateLimit-Remaining",out var values) &&
            int.TryParse(values.FirstOrDefault(),out var left))remaining=left;
        if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new IOException(L10n.T("native.githubRequestLimitReachedSavedData"));
        if(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.MovedPermanently)
            throw new FileNotFoundException(L10n.T("native.repositoryUnavailableOrMoved"));
        if(!response.IsSuccessStatusCode)throw new IOException(L10n.T("native.githubReturnedHttp0", (int)response.StatusCode));
        await response.Content.LoadIntoBufferAsync(16*1024*1024).WaitAsync(cancel);
        return JsonSerializer.Deserialize<T>(await response.Content.ReadAsByteArrayAsync(cancel),Json) ?? throw new JsonException();
    }

    public async Task<object> Update(string repo)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct=timeout.Token;
        if(!await gate.WaitAsync(0,ct))throw new IOException(L10n.T("native.updateInProgress"));
        try{
            if(repo.Length==0){
                var index=await Read<DirectoryIndex>(Index,ct);
                if(index.Projects is not {Length:>0} || index.Generated==default)throw new JsonException();
                var stars=new Dictionary<string,int>();
                var extra=new List<string>();
                var snapshot=feed.Active;
                var bundled=snapshot.Rows;
                var previousRepos=snapshot.Aliases;
                foreach(var row in index.Projects){
                    if(row==null||!Valid(row.Repo)||row.Archived||row.Stars<0||previousRepos.Contains(row.Repo))continue;
                    if(bundled.TryGetValue(row.Repo,out var known))stars[known.Repo]=row.Stars;
                    else if(row.RunsOn is "headset" or "both" && row.Repo!="frame-commons/frame-starter"){
                        extra.Add(row.Repo);
                        stars[row.Repo]=row.Stars;
                    }
                }
                if(index.Generated>=cache.Updated)
                    Save(cache with { Updated=index.Generated, Stars=stars, Discovered=extra.ToArray() });
                return View();
            }
            if(!Valid(repo)||!View().Items.Any(x=>x.Repo==repo))throw new IOException(L10n.T("native.unknownModule"));
            var address="https://api.github.com/repos/"+repo;
            var metadata=await Read<Metadata>(address,ct);
            if(metadata.Stars<0)throw new JsonException();
            long total=0;
            for(int page=1;;page++){
                if(page>20)throw new IOException(L10n.T("native.tooManyReleasesPreviousCountPreserved"));
                var releases=await Read<Release[]>($"{address}/releases?per_page=100&page={page}",ct);
                foreach(var release in releases){
                    if(release?.Assets==null)throw new JsonException();
                    if(release.Draft)continue;
                    foreach(var asset in release.Assets){
                        if(asset==null||asset.Downloads<0)throw new JsonException();
                        total=checked(total+asset.Downloads);
                    }
                }
                if(releases.Length<100)break;
            }
            var counts=new Dictionary<string,Counters>(cache.Counts){
                [repo]=new(metadata.Stars,total,DateTimeOffset.UtcNow)
            };
            Save(cache with {Counts=counts});
            return new { item=View().Items.Single(m=>m.Repo==repo), limited=remaining<6 };
        }catch(FileNotFoundException)when(repo.Length>0){
            return new { unavailable=true, limited=remaining<6 };
        }catch(Exception e)when(e is JsonException or OverflowException){
            throw new IOException(L10n.T("native.couldNotReadGithubDataPrevious"));
        }catch(Exception e)when(e is HttpRequestException or OperationCanceledException){
            throw new IOException(L10n.T("native.githubUnavailableTryAgainLater"));
        }finally{gate.Release();}
    }
}
