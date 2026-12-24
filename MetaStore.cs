using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

// Account access is independent of SSH. No URLs, credentials or account responses
// are included in the installation payload or in application error messages.
internal sealed partial class MetaStore : IDisposable
{
    const string LibraryQuery="4850747515044496", BuildQuery="4734929166632773";
    const string Service="https://graph.oculus.com/graphql";
    const long MaxFile=96L<<30;
    readonly string settings,cache;
    readonly FramePort patcher;
    readonly bool checkUpdates;
    readonly HttpClient client;
    readonly SemaphoreSlim gate=new(1,1);
    readonly CancellationTokenSource stop=new();
    const int TokenVersion=2;
    static readonly byte[] LegacyPurpose="Frame Control Center / Meta / 1"u8.ToArray();
    static readonly byte[] TokenPurpose=Encoding.UTF8.GetBytes($"FrameCommander/Meta/token/v{TokenVersion}");
    static readonly LocalSecretProtector TokenProtection=new(TokenPurpose);
    sealed record TokenFile(int Version,string WrappedKey,string Payload);
    string? credential;
    string restoreNotice="";
    Task startup=Task.CompletedTask;
    Dictionary<string,Game> games=new();
    internal sealed record Game(string Id,string Title,string Build,string Version,long Size,string Package,long Code,string? Image,string Description);
    internal sealed record Part(string Id,string Name,long Size,string Fingerprint);
    internal sealed record Plan(Game Game,string Directory,List<Part> Files);
    public MetaStore(string? root=null,HttpMessageHandler? transport=null,FramePort? worker=null)
    {
        checkUpdates=transport==null;
        settings=Path.Combine(root??Profiles.Folder,"meta.protected");
        cache=Path.Combine(root??Profiles.Cache,"Packages");
        cardCache=Path.Combine(root??Profiles.Cache,"Meta");
        patcher=worker??new FramePort(Path.Combine(root??Profiles.Cache,"FramePort"),Path.Combine(root??Profiles.Folder,"FramePort"));
        client=new HttpClient(transport??new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,
            AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate}){Timeout=TimeSpan.FromSeconds(55)};
    }
    public void StartSaved(){
        if(File.Exists(settings))startup=ConnectSaved();
    }
    async Task ConnectSaved(){
        try{await Account("restore");}
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(IOException e){restoreNotice=e.Message;}
        catch(Exception){restoreNotice=L10n.T("native.automaticMetaSignInFailedSign");}
    }
    public void Dispose(){
        stop.Cancel();
        client.Dispose();
        credential=null;
    }
    static string Validate(string value){
        value=value.Trim();
        if(value.Length is <20 or >8192||!(value.StartsWith("OC",StringComparison.Ordinal)||value.StartsWith("FRL",StringComparison.Ordinal))
            ||value.Any(c=>c<'!'||c>'~'||c=='|'))
            throw new IOException(L10n.T("native.enterAFullMetaUserToken"));
        return value;
    }
    void Remember(string token,byte[]? previous=null){
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        var temp=settings+"."+Guid.NewGuid().ToString("N")+".part";
        var bytes=Encoding.UTF8.GetBytes(token);
        try{
            // Meta never needs SSH credentials. Generate an independent key on each save.
            var saved=TokenProtection.Seal(bytes,TokenPurpose);
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(output,new TokenFile(TokenVersion,saved.WrappedKey,saved.Payload));
                output.Flush(true);
            }
            if(previous==null)File.Move(temp,settings,true);
            // A second instance may have disconnected or replaced the account during sign-in.
            else if(File.Exists(settings)&&ReadTokenFile().AsSpan().SequenceEqual(previous))
                File.Replace(temp,settings,null);
        }finally{CryptographicOperations.ZeroMemory(bytes);File.Delete(temp);}
    }
    byte[] ReadTokenFile(){
        using var input=File.OpenRead(settings);
        if(input.Length is 0 or >65536)throw new IOException(L10n.T("native.damagedMetaTokenFileEnterThe"));
        var data=new byte[(int)input.Length];
        input.ReadExactly(data);
        return data;
    }
    string Restore(out byte[]? legacy){
        legacy=null;
        try{
            var data=ReadTokenFile();
            byte[] plain;
            if(data[0]=='{'){
                var saved=JsonSerializer.Deserialize<TokenFile>(data);
                if(saved is not {Version:TokenVersion})throw new IOException(L10n.T("native.unknownMetaTokenFormatUpdateThe"));
                plain=TokenProtection.Open(saved.WrappedKey,saved.Payload,TokenPurpose);
            }else{
#if LINUX_DESKTOP
                throw new CryptographicException();
#else
                // The original file is a raw DPAPI blob. Upgrade only after Meta accepts it.
                var user=ProtectedData.Unprotect(data,LegacyPurpose,DataProtectionScope.LocalMachine);
                plain=ProtectedData.Unprotect(user,LegacyPurpose,DataProtectionScope.CurrentUser);
                legacy=data;
#endif
            }
            try{return Validate(Encoding.UTF8.GetString(plain));}
            finally{CryptographicOperations.ZeroMemory(plain);}
        }catch(Exception e)when(e is CryptographicException or JsonException or FormatException){
            throw new IOException(L10n.T("native.metaTokenUnavailableForThisWindows"));
        }
    }
    static JsonElement Field(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var v)?v:default;
    static string Text(JsonElement obj,string key){
        var v=Field(obj,key);
        return v.ValueKind is JsonValueKind.String or JsonValueKind.Number?v.ToString().Trim():"";
    }
    static long Number(JsonElement obj,string key)=>long.TryParse(Text(obj,key),out long n)&&n>=0?n:0;
    static bool IsId(string id)=>id.Length is >0 and <=22&&id[0]!='0'&&id.All(char.IsAsciiDigit);
    static string Pick(string a,string b)=>a.Length>0?a:b;
    static IEnumerable<JsonElement> Rows(JsonElement connection){
        if(connection.ValueKind==JsonValueKind.Array)return connection.EnumerateArray();
        var rows=Field(connection,"nodes");
        if(rows.ValueKind==JsonValueKind.Array)return rows.EnumerateArray();
        rows=Field(connection,"edges");
        if(rows.ValueKind==JsonValueKind.Array)return rows.EnumerateArray().Select(e=>Field(e,"node"));
        throw new IOException(L10n.T("native.noPurchaseListFromMetaCheck"));
    }
    static bool Allowed(Uri uri){
        if(!uri.IsAbsoluteUri||uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length!=0)return false;
        return new[]{"oculus.com","oculuscdn.com","fbcdn.net","meta.com","facebook.com"}.Any(
            suffix=>uri.IdnHost==suffix||uri.IdnHost.EndsWith("."+suffix,StringComparison.OrdinalIgnoreCase));
    }
    static string? ImageUrl(JsonElement app){
        foreach(var name in new[]{"cover_landscape_image","hero_image","cover_image","cover_square_image","cover_portrait_image","icon_image"}){
            var field=Field(app,name);
            var url=Pick(Text(field,"uri"),Pick(Text(field,"url"),Text(app,name)));
            if(CoverAddress(url) is { } uri)return uri.AbsoluteUri;
        }
        return null;
    }
    static IOException Denied()=>new(L10n.T("native.metaDeclinedAccessGetANew"));
    static void Check(HttpResponseMessage response){
        if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)throw Denied();
        if(response.StatusCode==HttpStatusCode.TooManyRequests)throw new IOException(L10n.T("native.tooManyRequestsToMetaTry"));
        if(!response.IsSuccessStatusCode)throw new IOException(L10n.T("native.metaReturnedHttpError") + " "+(int)response.StatusCode+".");
    }
    async Task<JsonElement> Query(string token,string id,object variables,CancellationToken cancel){
        using var form=new FormUrlEncodedContent(new Dictionary<string,string>{
            ["access_token"]=token,["doc_id"]=id,["variables"]=JsonSerializer.Serialize(variables)});
        using var req=new HttpRequestMessage(HttpMethod.Post,Service){Content=form};
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(50));
        using var response=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        Check(response);
        await response.Content.LoadIntoBufferAsync(32*1024*1024).WaitAsync(timeout.Token).ConfigureAwait(false);
        var bytes=await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        using var doc=JsonDocument.Parse(bytes);
        var root=doc.RootElement;
        var error=Field(root,"error");
        var errors=Field(root,"errors");
        if(errors.ValueKind==JsonValueKind.Array&&errors.GetArrayLength()>0)error=errors[0];
        if(error.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)){
            if(Number(error,"code") is 102 or 190||Text(error,"type")=="OAuthException")throw Denied();
            throw new IOException(L10n.T("native.metaRejectedTheRequestLibraryOr"));
        }
        var data=Field(root,"data");
        if(data.ValueKind!=JsonValueKind.Object)
            throw new IOException(L10n.T("native.metaReturnedNoDataCheckToken"));
        return data.Clone();
    }
    async Task<Dictionary<string,Game>> Entitlements(string token,CancellationToken cancel){
        var data=await Query(token,LibraryQuery,new{},cancel);
        var viewer=Field(data,"viewer");
        var user=Field(viewer,"user");
        var connection=Field(user,"active_entitlements");
        if(connection.ValueKind==JsonValueKind.Undefined)connection=Field(viewer,"active_entitlements");
        var answer=new Dictionary<string,Game>();
        foreach(var grant in Rows(connection)){
            var state=Text(grant,"active_state");
            if(state is not ("ACTIVE" or "PERMANENT"))continue;
            var until=Text(grant,"expiration_time");
            if(until.Length>0&&until!="0"&&until!="-1"){
                if(long.TryParse(until,out var end)){
                    if(end>99999999999)end/=1000;
                    if(end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())continue;
                }else if(!DateTimeOffset.TryParse(until,out var date)||date<=DateTimeOffset.UtcNow)continue;
            }
            var app=Field(grant,"item");
            var id=Text(app,"id");
            if(!IsId(id)||Text(app,"platform")!="ANDROID_6DOF")continue;
            var binary=Field(app,"latest_supported_binary");
            var title=Pick(Text(app,"display_name"),Pick(Text(app,"name"),"Quest "+id));
            title=Regex.Replace(title,@"[\p{Cc}\s]+"," ").Trim();
            if(title.Length==0||Encoding.UTF8.GetByteCount(title)>512||title.Contains(token,StringComparison.Ordinal))
                title="Quest "+id;
            var build=Text(binary,"id");
            var game=new Game(id,title,IsId(build)?build:"",Text(binary,"version"),Number(binary,"size"),
                Pick(Text(binary,"package_name"),Text(app,"package_name")),Number(binary,"version_code"),ImageUrl(app),Description(app));
            if(!answer.TryGetValue(id,out var previous)||game.Code>previous.Code||previous.Build=="")answer[id]=game;
        }
        return answer;
    }
    internal FramePortCatalog Catalog=>patcher.Catalog;
    public Task<FramePortCatalog.Result> CatalogAction(string action,string tree)=>
        Task.Run(()=>Catalog.Update(action,tree,stop.Token),stop.Token);
    object State()=>new{
        connected=credential!=null,remembered=File.Exists(settings),restoreNotice,checkUpdates,framePort=FramePort.Version,catalogCount=Catalog.Count,catalogRevision=Catalog.Revision,
        items=games.Values.OrderBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase).Select(x=>new{
            x.Id,x.Title,x.Version,x.Size,x.Package,available=x.Build.Length>0,
            compatibility=Catalog.Find(x.Package,x.Title)
        }).ToArray()
    };
    public async Task<object> Account(string action,string token="",bool remember=false,bool consent=false,string id=""){
        await startup;
        var ct=stop.Token;
        await gate.WaitAsync(ct);
        try{
            if(action=="disconnect"){
                credential=null;games.Clear();restoreNotice="";File.Delete(settings);
            }else if(action is "connect" or "refresh" or "restore"){
                if(action=="connect"&&!consent)throw new IOException(L10n.T("native.confirmUseOfYourToken"));
                byte[]? legacy=null;
                var next=action switch{"connect"=>Validate(token),"restore"=>Restore(out legacy),_=>credential??throw Denied()};
                var library=await Entitlements(next,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(action=="connect"){
                    if(remember)Remember(next);else File.Delete(settings);
                }else if(legacy!=null)Remember(next,legacy);
                credential=next;
                games=library;
                restoreNotice="";
            }else if(action=="details"){
                var p=await Describe(id,ct);
                return new{p.Game.Title,p.Game.Version,p.Game.Build,p.Game.Package,folder=p.Directory,
                    bytes=p.Files.Sum(f=>f.Size),parts=p.Files.Count,verified=p.Files.All(f=>f.Fingerprint.Length==64),
                    apkVerified=p.Files[0].Fingerprint.Length==64,
                    compatibility=Catalog.Find(p.Game.Package,p.Game.Title)};
            }else if(action!="state")throw new IOException(L10n.T("native.unknownLibraryCommand"));
            return State();
        }catch(HttpRequestException){throw new IOException(L10n.T("native.cannotReachMetaCheckYourInternet"));}
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new IOException(L10n.T("native.metaRequestTimedOut"));}
        catch(JsonException){throw new IOException(L10n.T("native.unexpectedMetaResponseFormat"));}
        finally{gate.Release();}
    }
    static string Hash(JsonElement entry){
        var sha=Pick(Text(entry,"sha256"),Text(entry,"sha256_hash"));
        if(sha.Length==0)return "";
        if(sha.Length==64&&sha.All(char.IsAsciiHexDigit))return sha;
        if(sha.Length is 43 or 44){
            try{
                var decoded=Convert.FromBase64String(sha.Replace('-','+').Replace('_','/').PadRight(44,'='));
                if(decoded.Length==32)return Convert.ToHexString(decoded);
            }catch(FormatException){}
        }
        throw new IOException(L10n.T("native.unknownChecksumFormatFromMeta"));
    }
    async Task<Plan> Describe(string id,CancellationToken cancel){
        if(credential==null||!games.TryGetValue(id,out var row)||row.Build=="")throw new IOException(L10n.T("native.selectAnAvailableGameFromYour"));
        var response=await Query(credential,BuildQuery,new{binaryID=row.Build},cancel);
        var binary=Field(response,"node");
        if(Text(binary,"id")!=row.Build)throw new IOException(L10n.T("native.metaDidNotConfirmTheSelected"));
        string package=Pick(Text(binary,"package_name"),row.Package);
        long version=Number(binary,"version_code");
        if(version==0)version=row.Code;
        if(package.Length>0&&!Regex.IsMatch(package,@"\A[a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]+)+\z"))
            throw new IOException(L10n.T("native.invalidAndroidId"));
        var app=row with{Version=Pick(Text(binary,"version"),row.Version),Code=version,Package=package};
        var size=Number(binary,"size");
        var files=new List<Part>{new(row.Build,"base.apk",size==0?row.Size:size,Hash(binary))};
        void Include(JsonElement entry,bool obb){
            if(!obb&&Field(entry,"is_required").ValueKind==JsonValueKind.False)return;
            var binaryId=Text(entry,"id");
            if(files.Any(x=>x.Id==binaryId))return;
            var name=Text(entry,"file_name");
            if(obb&&name.Length==0&&version>0)name=$"main.{version}.{package}.obb";
            if(!IsId(binaryId)||package.Length==0||files.Count>=500||!Regex.IsMatch(name,@"\A[A-Za-z0-9_][a-zA-Z0-9_. +()-]{0,216}\z")
                ||name.EndsWith('.')||name.EndsWith(' ')||files.Any(f=>string.Equals(f.Name,name,StringComparison.OrdinalIgnoreCase)))
                throw new IOException(L10n.T("native.couldNotVerifyTheMetaData"));
            files.Add(new(binaryId,name,Number(entry,"size"),Hash(entry)));
        }
        var obb=Field(binary,"obb_binary");
        if(obb.ValueKind==JsonValueKind.Object)Include(obb,true);
        var assets=Field(binary,"asset_files");
        if(assets.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
            foreach(var asset in Rows(assets))Include(asset,false);
        if(files.Any(f=>f.Size<0||f.Size>MaxFile)||files.Sum(f=>f.Size)>MaxFile)throw new IOException(L10n.T("native.packageTooLargeText"));
        // A CDN Content-Length is not independent verification of the bytes it serves.
        if(files.Any(f=>f.Size==0&&f.Fingerprint.Length==0))throw new IOException(L10n.T("native.fileSizeOrSha256Required"));
        var slug=Regex.Replace(row.Title,"[^a-zA-Z0-9]+","_").Trim('_');
        var folder="Meta_"+slug[..Math.Min(slug.Length,32)]+"_"+id;
        return new Plan(app,folder,files);
    }
    async Task Download(Part part,string path,string token,Action<long> progress,CancellationToken cancel){
        Uri url=new("https://securecdn.oculus.com/binaries/download/?id="+part.Id+"&access_token="+Uri.EscapeDataString(token));
        for(int hops=0;hops<6;hops++){
            using var req=new HttpRequestMessage(HttpMethod.Get,url);
            using var response=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,cancel);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308){
                var next=response.Headers.Location;
                if(next==null||!Uri.TryCreate(url,next,out var dest)||!Allowed(dest)||
                    dest.AbsoluteUri.Contains("access_token",StringComparison.OrdinalIgnoreCase)||
                    Uri.UnescapeDataString(dest.AbsoluteUri).Contains(token,StringComparison.Ordinal))
                    throw new IOException(L10n.T("native.invalidRedirectDuringMetaDownload"));
                url=dest;
                continue;
            }
            Check(response);
            var type=response.Content.Headers.ContentType?.MediaType;
            var length=response.Content.Headers.ContentLength;
            if(response.StatusCode!=HttpStatusCode.OK||type is "text/html" or "application/json"||length is >MaxFile or 0
                ||part.Size>0&&length.HasValue&&length!=part.Size)throw new IOException(L10n.T("native.metaDidNotReturnTheExpected"));
            long expected=part.Size!=0?part.Size:length??0;
            await using var target=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await using var source=await response.Content.ReadAsStreamAsync(cancel);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer=new byte[128*1024];
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            while(true){
                timeout.CancelAfter(TimeSpan.FromSeconds(70));
                int n=await source.ReadAsync(buffer,timeout.Token);
                if(n==0)break;
                if(target.Position+n>(expected>0?expected:MaxFile))throw new IOException(L10n.T("native.metaFileSizeExceeded"));
                hash.AppendData(buffer,0,n);
                await target.WriteAsync(buffer.AsMemory(0,n),cancel);
                progress(target.Position);
            }
            if(target.Length==0||expected>0&&target.Length!=expected)throw new IOException(L10n.T("native.gameDownloadIncomplete"));
            if(part.Fingerprint.Length>0&&!string.Equals(Convert.ToHexString(hash.GetHashAndReset()),part.Fingerprint,StringComparison.OrdinalIgnoreCase))
                throw new IOException(L10n.T("native.metaFileFailedSha256Verification"));
            return;
        }
        throw new IOException(L10n.T("native.tooManyDownloadRedirects"));
    }
    // Steam writes Devkit entries asynchronously. Keep an installed game repairable
    // even when the Steam UI is unavailable or has custom launch options.
    static async Task<JsonElement?> ConfigureLauncher(Session session,string id,string folder,string title){
        try{
            return await session.QuestShortcut(id,folder,new StoreCard(title,"",null),launchOnly:true);
        }catch(Exception e)when(OptionalFailure(e)||e is Renci.SshNet.Common.SshException or ObjectDisposedException){
            return null;
        }
    }

    public async Task<object> Repair(Session session,JsonElement installed,bool repairLaunch=false){
        var id=installed.GetProperty("metaId").GetString()!;
        var folder=installed.GetProperty("metaFolder").GetString()!;
        bool legacy=installed.GetProperty("metaLegacy").GetBoolean();
        bool decorate=installed.GetProperty("metaNeedsShortcut").GetBoolean();
        if(repairLaunch){
            if(legacy||!installed.TryGetProperty("metaProfile",out var profile)||string.IsNullOrEmpty(profile.GetString()))
                throw new IOException(L10n.T("native.refreshGamesAndConfirmProfileChanges"));
            var launchId=installed.GetProperty("launchId").GetString();
            if(!uint.TryParse(launchId,out var value)||value<0x80000000)
                throw new IOException(L10n.T("native.waitForSteamToRegisterThe"));
            var check=session.Utility(new{op="repair",id,folder,launchId,update=true,
                build=installed.GetProperty("metaBuild").GetString(),package=installed.GetProperty("metaPackage").GetString()},
                "fp_install.py",timeout:60);
            var title=check.GetProperty("title").GetString()!;
            return new{launch=await ConfigureLauncher(session,id,folder,title),count=check.GetProperty("count").GetInt32()};
        }
        if(!legacy&&!decorate)throw new IOException(L10n.T("native.artworkAndDataAlreadyInPlace"));
        var count=0;
        if(legacy){
            var launchId=installed.GetProperty("launchId").GetString();
            if(!uint.TryParse(launchId,out var value)||value<0x80000000)
                throw new IOException(L10n.T("native.waitForSteamToRegisterThe"));
            count=session.Utility(new{action="questAssets",id,folder,launchId}).GetInt32();
        }
        JsonElement? shortcut=null;
        if(decorate){
            try{
                if(await Card(id) is {} card)shortcut=await session.QuestShortcut(id,folder,card);
            }catch(Exception e)when(OptionalFailure(e)||e is Renci.SshNet.Common.SshException or ObjectDisposedException){}
        }
        return new{count,decorate,shortcut};
    }

    public async Task<object> Install(Session session,string id,string build,Action<object> progress,CancellationToken cancel,bool patch=false,JsonElement? installed=null){
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancel,session.Lifetime,stop.Token);
        var ct=lifetime.Token;
        await gate.WaitAsync(ct);
        try{
            var token=credential??throw Denied();
            if(!games.ContainsKey(id))throw new IOException(L10n.T("native.refreshYourMetaLibrary"));
            games=await Entitlements(token,ct);
            if(!games.TryGetValue(id,out var entitled)||entitled.Build!=build||!IsId(build))
                throw new IOException(L10n.T("native.ownershipOfThisVersionCouldNot"));
            var plan=await Describe(id,ct);
            var name=plan.Directory;
            var package=plan.Game.Package;
            var launchId="";
            var previousSha="";
            bool resign=false;
            if(installed is {} old){
                if(!patch||old.GetProperty("metaId").GetString()!=id||old.GetProperty("metaBuild").GetString()!=build)
                    throw new IOException(L10n.T("native.metaNowOffersADifferentVersion"));
                var previous=old.GetProperty("metaPackage").GetString()!;
                if(!Regex.IsMatch(previous,@"\A[a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]+)+\z")||package.Length>0&&previous!=package)
                    throw new IOException(L10n.T("native.metaPackageDoesNotMatchInstalled"));
                package=previous;
                name=old.GetProperty("metaFolder").GetString()!;
                launchId=old.GetProperty("launchId").GetString()!;
                resign=old.GetProperty("metaPatched").GetBoolean();
                if(old.TryGetProperty("metaApk",out var saved))previousSha=saved.GetString()??"";
                FramePort.CheckInstall(session,id,build,name,package,launchId,true);
            }else if(session.Files.Exists(Filesystem.Child(session.Home,"devkit-game",false)+"/"+name))
                throw new IOException(L10n.T("native.gameAlreadyOnHeadsetRefreshThe"));
            var download=installed==null?plan.Files:plan.Files.Take(1).ToList();
            var total=download.Sum(x=>x.Size);
            Directory.CreateDirectory(cache);
            var dir=Directory.CreateDirectory(Path.Combine(cache,"Quest_"+Guid.NewGuid().ToString("N"))).FullName;
            try{
                var stage=Path.Combine(dir,"fcc-profile-"+Guid.NewGuid().ToString("N"));
                var prepared=previousSha.Length==0?null:await patcher.Prepare(Path.Combine(dir,"base.apk"),package,stage,progress,ct,resign,previousSha);
                if(prepared==null&&new DriveInfo(Path.GetPathRoot(cache)!).AvailableFreeSpace<total+(patch?plan.Files[0].Size*4+(2L<<30):128L<<20))
                    throw new IOException(L10n.T("native.insufficientSpaceOnPcForDownload"));
                long completed=0,last=0;
                if(prepared!=null)download.Clear();
                foreach(var file in download){
                    // Lepton mounts the whole obb directory beside the APK, including loose Unity data and movies.
                    var folder=file==plan.Files[0]?dir:Directory.CreateDirectory(Path.Combine(dir,"obb")).FullName;
                    var path=Filesystem.Child(folder,file.Name,true);
                    await Download(file,path,token,n=>{
                        if(Environment.TickCount64-last<135)return;
                        progress(new{current="Meta · "+file.Name,done=completed+n,total});
                        last=Environment.TickCount64;
                    },ct);
                    completed+=new FileInfo(path).Length;
                }
                if(patch&&prepared==null)prepared=await patcher.Prepare(Path.Combine(dir,"base.apk"),package,stage,progress,ct,resign)
                    ??throw new IOException(L10n.T("native.couldNotPrepareFrameportProfile"));
                bool patched=prepared?.Patched??false;
                package=prepared?.Package??package;
                var assets=Directory.Exists(Path.Combine(dir,"obb"))
                    ?Directory.GetFiles(Path.Combine(dir,"obb")).Select(Path.GetFileName).Order().ToArray():[];
                if(installed==null){
                    var manifest=new{appId=id,title=plan.Game.Title,build,package,patched,assets};
                    File.WriteAllText(Path.Combine(dir,"fcc-quest.json"),JsonSerializer.Serialize(manifest));
                }
                ct.ThrowIfCancellationRequested();
                var result=prepared==null
                    ?Games.Install(session,Games.Inspect(dir),name,"base.apk","lepton",false,progress,ct)
                    :FramePort.Deploy(session,prepared,dir,stage,id,build,plan.Game.Title,name,launchId,installed!=null,progress,ct);
                // Configure the actual Steam shortcut before optional artwork or store calls.
                JsonElement? launch=null;
                if(prepared!=null){
                    progress(new{current=L10n.T("native.configuringFramePortLaunch"),done=total,total,registering=true});
                    launch=await ConfigureLauncher(session,id,name,plan.Game.Title);
                }
                progress(new{current=L10n.T("native.updatingSteamArtwork"),done=total,total,registering=true});
                JsonElement? shortcut=null;
                try{
                    var card=await StoreDetails(plan.Game,token,ct)??new StoreCard(plan.Game.Title,"",null);
                    shortcut=await session.QuestShortcut(id,name,card);
                }catch(Exception e)when(OptionalFailure(e)||e is Renci.SshNet.Common.SshException or ObjectDisposedException){}
                return new{path=result,extras=assets.Length,patched,shortcut,launch,profile=prepared?.Profile,updated=installed!=null,configureOnly=prepared?.ConfigureOnly??false};
            }finally{
                try{Directory.Delete(dir,true);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
            }
        }catch(HttpRequestException){throw new IOException(L10n.T("native.metaDownloadFailedCheckConnectionAnd"));}
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new IOException(L10n.T("native.timedOutWaitingForMetaData"));}
        catch(JsonException){throw new IOException(L10n.T("native.unexpectedMetaDataFormat"));}
        finally{gate.Release();}
    }
}
