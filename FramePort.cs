using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

// Keep the official CLI in a separate process. Only the local APK, never the Meta
// credential, SSH access or the headset address, is available in its arguments.
internal sealed partial class FramePort(string cache,string settings,FramePortCatalog? catalog=null)
{
    readonly Lazy<FramePortCatalog> database = new(() => catalog ?? new(cache));
    internal FramePortCatalog Catalog => database.Value;
    internal const string Version="1.4.2";
    internal record Bundle(string Url,string Hash);
#if LINUX_DESKTOP
    internal static readonly Bundle Distribution=new(
        "https://github.com/spoopyghosty0/frameport/releases/download/v1.4.2/FramePort-linux-x64.tar.gz",
        "0d5529a2699b81788eb1cbe467cea5b71771c7b190532299d021bd841110c225");
#else
    internal static readonly Bundle Distribution=new(
        "https://github.com/spoopyghosty0/frameport/releases/download/v1.4.2/FramePort-windows-x64.zip",
        "42d9658fe4d02ec95e98d243a536cff7275373cb222ab4458c3aaa07dd4102c9");
    internal static readonly Bundle Python=new(
        "https://www.python.org/ftp/python/3.14.8/python-3.14.8-embed-amd64.zip",
        "a93abe456ab01bd96d7a085b3cdb6566b3063f4241360d114142fbdb07f0a310");
#endif
    static readonly HttpClient Downloads=new(new HttpClientHandler{UseCookies=false}){Timeout=TimeSpan.FromMinutes(15)};
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static async Task Verify(Stream file,string expected,CancellationToken cancel){
        var digest=Convert.ToHexString(await SHA256.HashDataAsync(file,cancel));
        if(!digest.Equals(expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L10n.T("native.sha256VerificationFailed"));
        file.Position=0;
    }
    async Task Extract(Bundle bundle,string path,Action<object> progress,CancellationToken cancel){
        var archive=Path.Combine(cache,bundle.Hash+(bundle.Url.EndsWith(".tar.gz")?".tar.gz":".zip"));
        if(!File.Exists(archive)){
            var part=archive+"."+Guid.NewGuid().ToString("N")+".part";
            try{
                using var response=await Downloads.GetAsync(bundle.Url,HttpCompletionOption.ResponseHeadersRead,cancel);
                response.EnsureSuccessStatusCode();
                await using var source=await response.Content.ReadAsStreamAsync(cancel);
                await using(var temp=new FileStream(part,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                    byte[] buf=new byte[128*1024];
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    long last=0;
                    while(true){
                        timeout.CancelAfter(TimeSpan.FromSeconds(75));
                        var n=await source.ReadAsync(buf,timeout.Token);
                        if(n==0)break;
                        if(temp.Position+n>160L<<20)throw new InvalidDataException();
                        await temp.WriteAsync(buf.AsMemory(0,n),cancel);
                        if(Environment.TickCount64-last<200)continue;
                        progress(new{current="FramePort · "+Path.GetFileName(bundle.Url),done=temp.Position,total=response.Content.Headers.ContentLength??0});
                        last=Environment.TickCount64;
                    }
                    temp.Position=0;
                    await Verify(temp,bundle.Hash,cancel);
                }
                File.Move(part,archive);
            }finally{File.Delete(part);}
        }
        // Verify cached archives too. Extract only the CLI and its runtime to a fresh directory.
        try{
            await using var file=File.OpenRead(archive);
            await Verify(file,bundle.Hash,cancel);
#if LINUX_DESKTOP
            await UnpackLinux(file,path,cancel);
#else
            using var zip=new ZipArchive(file,ZipArchiveMode.Read);
            string root=Directory.CreateDirectory(path).FullName+Path.DirectorySeparatorChar;
            foreach(var entry in zip.Entries){
                cancel.ThrowIfCancellationRequested();
                if(entry.Name.Length==0)continue;
                if(bundle==Distribution&&!entry.FullName.StartsWith("app/frameport/",StringComparison.Ordinal)
                    &&!entry.FullName.StartsWith("site-packages/",StringComparison.Ordinal))continue;
                var output=Path.GetFullPath(Path.Combine(root,entry.FullName));
                if(!output.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                entry.ExtractToFile(output);
            }
#endif
        }catch(InvalidDataException){File.Delete(archive);throw;}
    }

    static async Task Run(string root,string home,string step,CancellationToken cancel,params string[] args){
#if LINUX_DESKTOP
        var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"frame-commander")){
#else
        var start=new ProcessStartInfo(Path.Combine(root,"runtime","python.exe")){
#endif
            WorkingDirectory=root,CreateNoWindow=true,UseShellExecute=false,
            RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true
        };
        foreach(var key in start.Environment.Keys.Where(k=>k.StartsWith("FRAMEPORT_",StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["FRAMEPORT_HOME"]=home;
        start.Environment["FRAMEPORT_NO_UPDATE_CHECK"]="1";
        start.Environment["FRAMEPORT_NO_CATALOG_UPDATE"]="1";
        start.Environment["NO_COLOR"]="1";
#if LINUX_DESKTOP
        start.ArgumentList.Add("--frameport-worker");
        foreach(var arg in args)start.ArgumentList.Add(arg);
#else
        bool exporting=args[0]=="--fcc-export";
        string[] launcher=["-I","-S","-B","-X","utf8","-c",
            "import sys; sys.path[:0]=sys.argv[1:3]; del sys.argv[1:3]\n"+
            (exporting?Resources.Read("fp_export.py"):"from frameport.cli import main; main()"),
            Path.Combine(root,"app"),Path.Combine(root,"site-packages")];
        foreach(var arg in launcher.Concat(exporting?args.Skip(1):args))start.ArgumentList.Add(arg);
#endif
        using var process=Process.Start(start)??throw new IOException(L10n.T("native.couldNotStartFrameport"));
        process.StandardInput.Close();
        var output=process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        try{
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(output,errors);
        }catch(OperationCanceledException){
            if(!process.HasExited)process.Kill(entireProcessTree:true);
            await process.WaitForExitAsync();
            cancel.ThrowIfCancellationRequested();
            throw new IOException(L10n.T("native.frameportTimedOutAfter30Minutes"));
        }
        if(process.ExitCode!=0)throw new IOException(L10n.T("native.frameport0Code1InstallationStopped", step, process.ExitCode));
    }
    static (string Package,JsonElement Game) Selected(string home,string input,string expected){
        using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(home,"library.json")));
        var rows=doc.RootElement.GetProperty("games").EnumerateObject().ToArray();
        if(rows.Length!=1||!Regex.IsMatch(rows[0].Name,@"\A[A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)+\z")
            ||expected.Length>0&&expected!=rows[0].Name||rows[0].Name!=rows[0].Value.GetProperty("analysis").GetProperty("package").GetString()
            ||!input.Equals(rows[0].Value.GetProperty("apk").GetString(),StringComparison.OrdinalIgnoreCase))
            throw new IOException(L10n.T("native.frameportPackageDoesNotMatchThe"));
        return (rows[0].Name,rows[0].Value.Clone());
    }

    internal sealed record Prepared(string Package,bool Patched,string Revision,string Profile,string Configuration,bool Alternate,string Sha,bool ConfigureOnly);
    public async Task<Prepared?> Prepare(string apk,string package,string stage,Action<object> progress,CancellationToken cancel,
        bool resign=false,string previousSha="")
    {
        void Report(string current)=>progress(new{current="FramePort · "+current,done=0,total=0});
        var scans=Path.Combine(cache,"scans-"+Version);
        bool reuse=previousSha.Length>0;
        var previous=Path.Combine(scans,previousSha+".json");
        if(reuse&&(!Regex.IsMatch(previousSha,@"\A[A-F0-9]{64}\z")||!File.Exists(previous)||new FileInfo(previous).Length>8<<20))
            return null;
        apk=Path.GetFullPath(apk);
        Directory.CreateDirectory(cache);
        using var exclusive=File.Open(Path.Combine(cache,".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var root=Directory.CreateDirectory(Path.Combine(cache,"job-"+Guid.NewGuid().ToString("N"))).FullName;
        var home=Directory.CreateDirectory(Path.Combine(cache,"private")).FullName;
        var library=Path.Combine(home,"library.json");
        try{
            Report(L10n.T("native.preparingComponents"));
            await Extract(Distribution,root,progress,cancel);
#if !LINUX_DESKTOP
            await Extract(Python,Path.Combine(root,"runtime"),progress,cancel);
#endif
            // The private CLI catalog belongs to Frame Commander. Isolate successive
            // scans so an old entry, alternate APK or cached output cannot win.
            File.Delete(library);
            var revision=Catalog.WriteRecipes(Path.Combine(root,"app","frameport","_data"));
            if(reuse){
                Report(L10n.T("native.checkingInstalledApkCompatibility"));
                var current=Catalog.Find(package,"");
                if(current==null||current.Newer||revision!=Catalog.Revision)return null;
                await Run(root,home,L10n.T("native.couldNotVerifySavedApkSettings"),cancel,
                    "--fcc-export",package,stage,"reuse",previousSha,previous);
                var cfg=Path.Combine(stage,"configuration.json");
                if(!File.Exists(cfg))return null;
                var content=File.ReadAllBytes(cfg);
                using var config=JsonDocument.Parse(content);
                return new(package,resign,revision,current.Profile,Convert.ToHexString(SHA256.HashData(content)),
                    config.RootElement.GetProperty("recipe").GetProperty("alt").GetBoolean(),previousSha,true);
            }
            Report(L10n.T("native.checkingJavaOvrportAndApksigner"));
            await Run(root,home,L10n.T("native.couldNotPrepareToolsCheckYour"),cancel,"tools","install");
            Report(L10n.T("native.analyzingApkAndSelectingSettings"));
            await Run(root,home,L10n.T("native.couldNotReadApk"),cancel,"scan",apk);
            var (id,info)=Selected(home,apk,package);
            var entry=Catalog.Find(id,"");
            if(Catalog.Revision!=revision)throw new IOException(L10n.T("native.databaseChangedDuringInstallationSelectThe"));
            if(entry?.Newer==true)throw new IOException(L10n.T("native.profileRequiresFrameport0InstalledVersion", entry.Minimum, Version));
            var recipe=info.GetProperty("recipe");
            bool original=recipe.GetProperty("as_is").GetBoolean();
            bool alternate=!original&&recipe.TryGetProperty("use_alt",out var useAlt)&&useAlt.GetBoolean();
            async Task<Prepared> Export(string path){
                Report(L10n.T("native.launchOptionsAndCompatibilityFiles"));
                await using var input=File.OpenRead(path);
                var sha=Convert.ToHexString(await SHA256.HashDataAsync(input,cancel));
                await Run(root,home,L10n.T("native.couldNotDetermineIndividualSettings"),cancel,"--fcc-export",id,stage,"scan",sha);
                Directory.CreateDirectory(scans);
                File.Move(Path.Combine(root,"scan.json"),Path.Combine(scans,sha+".json"),true);
                var config=Path.Combine(stage,"configuration.json");
                var profile=entry?.Profile??"auto";
                return new(id,!original,revision,profile,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(config))),alternate,sha,false);
            }
            if(original)return await Export(apk);
            var signature=id+".keystore";
            var key=Path.Combine(Directory.CreateDirectory(Path.Combine(home,"overport-workspace","signatures")).FullName,signature);
            var saved=Path.Combine(settings,signature);
            if(resign&&!File.Exists(saved)&&!File.Exists(key))
                throw new IOException(L10n.T("native.originalSigningKeyMissingRestoreThe"));
            if(File.Exists(saved)){
                if(File.Exists(key)&&!File.ReadAllBytes(saved).SequenceEqual(File.ReadAllBytes(key)))
                    throw new IOException(L10n.T("native.cachedSigningKeyDiffersFromThe"));
                if(!File.Exists(key))File.Copy(saved,key);
            }
            var dest=Directory.CreateDirectory(Path.Combine(root,"out")).FullName;
            Report(L10n.T("native.convertingToOpenxrSigningAndVerifying"));
            await Run(root,home,L10n.T("native.apkBuildOrVerificationFailedCheck"),cancel,
                "build",id,"--outdir",dest);
            var build=Selected(home,apk,id).Game.GetProperty("build");
            var result=Path.Combine(dest,id+(alternate?".alt-noforcequit.apk":".apk"));
            if(!build.GetProperty("ok").GetBoolean()||!result.Equals(build.GetProperty(alternate?"alt_apk":"apk").GetString(),StringComparison.OrdinalIgnoreCase)
                ||!File.Exists(result)||!File.Exists(key))throw new InvalidDataException();
            await using(var source=File.OpenRead(apk))
                await Verify(source,build.GetProperty("source_sha256").GetString()??"",cancel);
            await using(var stream=File.OpenRead(result)){
                await Verify(stream,build.GetProperty(alternate?"alt_sha256":"sha256").GetString()??"",cancel);
                using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
                if(zip.GetEntry("AndroidManifest.xml")==null)throw new InvalidDataException();
            }
            Directory.CreateDirectory(settings);
            if(!File.Exists(saved))File.Copy(key,saved);
            cancel.ThrowIfCancellationRequested();
            var prepared=await Export(result);
            File.Move(result,apk,true);
            return prepared;
        }catch(HttpRequestException){throw new IOException(L10n.T("native.couldNotDownloadFrameportComponentsCheck"));}
        catch(Exception e)when(e is InvalidDataException or KeyNotFoundException or JsonException or InvalidOperationException){
            throw new IOException(L10n.T("native.couldNotVerifyFrameportComponentsOr"));
        }finally{
            try{File.Delete(library);Directory.Delete(root,true);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
    }
}
