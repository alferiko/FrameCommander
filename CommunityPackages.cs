using System.Net;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal sealed partial class CommunityCatalog
{
    static JsonElement Recipe(PackageInfo pin) => JsonSerializer.SerializeToElement(pin,Json);

    internal async Task Download(Module module, string path, Action<object> status, CancellationToken cancel)
    {
        var pin=module.Package!;
        if(!Valid(module.Repo) || pin.Source!=null && !Regex.IsMatch(pin.Source,@"\A[a-f0-9]{40}\z") ||
           !Regex.IsMatch(pin.File,@"\A[A-Za-z0-9][A-Za-z0-9._+-]*\z") ||
           !Regex.IsMatch(pin.Tag,@"\A[A-Za-z0-9][A-Za-z0-9._+-]*\z"))
            throw new InvalidDataException(L10n.T("native.checkTheCatalogPackageDescription"));
        var uri=pin.Source!=null ? new Uri($"https://codeload.github.com/{module.Repo}/zip/{pin.Source}") :
            new Uri($"https://github.com/{module.Repo}/releases/download/{pin.Tag}/{pin.File}");
        for(int hops=0;hops<5;hops++){
            using var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,cancel);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308){
                if(response.Headers.Location is not { } link || !Uri.TryCreate(uri,link,out var next) ||
                    next.Scheme!="https" || !next.IsDefaultPort || next.UserInfo.Length!=0 ||
                    next.IdnHost is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "codeload.github.com"))
                    throw new IOException(L10n.T("native.packageLinkLeadsOutsideGithub"));
                uri=next;
                continue;
            }
            if(response.StatusCode!=HttpStatusCode.OK)
                throw new IOException(L10n.T("native.githubCouldNotDeliverThePackage", (int)response.StatusCode));
            if(response.Content.Headers.ContentLength is long length && length!=pin.Bytes)
                throw new IOException(L10n.T("native.releaseSizeChangedInstallationStopped"));
            await using var input=await response.Content.ReadAsStreamAsync(cancel);
            await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[128*1024];
            long last=0;
            while(true){
                var count=await input.ReadAsync(buffer,cancel);
                if(count==0)break;
                if(output.Position+count>pin.Bytes)throw new IOException(L10n.T("native.packageTooLarge"));
                hash.AppendData(buffer,0,count);
                await output.WriteAsync(buffer.AsMemory(0,count),cancel);
                if(Environment.TickCount64-last>=140||output.Position==pin.Bytes){
                    status(new {current=L10n.T("native.downloadingFromGithub"),done=output.Position,total=pin.Bytes});
                    last=Environment.TickCount64;
                }
            }
            if(output.Position!=pin.Bytes || !hash.GetHashAndReset().AsSpan().SequenceEqual(Convert.FromHexString(pin.Sha256)))
                throw new IOException(L10n.T("native.sizeOrSha256MismatchThe"));
            return;
        }
        throw new IOException(L10n.T("native.tooManyGithubRedirects"));
    }

    internal static Package Inspect(DroppedGame archive, string path, PackageInfo pin)
    {
        var package=archive.Inspect(path);
        var runtime=pin.File.EndsWith(".apk",StringComparison.Ordinal)?"lepton":"SteamLinuxRuntime_4-arm64";
        // Some Devkit packages use a Python launcher to coordinate a companion ARM64 binary.
        // This is restricted to pinned recipes, never general drag-and-drop imports.
        if(pin.Interpreter=="python3" && pin.Helper!=null && package.IsDirectory &&
           Regex.IsMatch(pin.Entry,@"\A[A-Za-z0-9][A-Za-z0-9_.-]*\z") &&
           package.Choices.Any(x=>x.Entry==pin.Helper && x.Runtime=="SteamLinuxRuntime_4-arm64")){
            using var script=File.OpenRead(Path.Combine(package.Path,pin.Entry));
            ReadOnlySpan<byte> shebang="#!/usr/bin/env python3\n"u8;
            Span<byte> header=stackalloc byte[shebang.Length];
            script.ReadExactly(header);
            if(header.SequenceEqual(shebang))
                package=package with { Choices=[..package.Choices,new Launcher(pin.Entry,runtime)] };
        }
        if(!package.Choices.Any(x=>x.Entry==pin.Entry && x.Runtime==runtime) ||
           pin.Helper!=null && !package.Choices.Any(x=>x.Entry==pin.Helper && x.Runtime==runtime))
            throw new IOException(L10n.T("native.expectedSteamFrameExecutableMissingFrom"));
        return package;
    }

    // Nothing from the web view, the discovery index or the writable cache is used as a command.
    // The remote side verifies the upload again before extracting it as the headset user.
    internal static JsonElement SubmitModuleChange(Module module, Func<string?,JsonElement> submit, Action<string,bool,string[]>? askClose)
    {
        var response=submit(null);
        if(!response.TryGetProperty("needsClose",out var prompt))return response;
        var token=prompt.GetString();
        if(askClose==null || token?.Length!=64 || !token.All(char.IsAsciiHexDigit) ||
           module.Package is not {Uninstall:not null} pin || pin.Kind is "wizard" or "plugin")
            throw new OperationCanceledException();
        var services=response.TryGetProperty("services",out var units)?units.Deserialize<string[]>()??[]:[];
        if(services.Length>pin.Uninstall.Services.Length ||
           services.Any(name=>!pin.Uninstall.Services.Contains(name,StringComparer.Ordinal)))
            throw new OperationCanceledException();
        // Keep the validated upload. Only the worker gets the instance token, never the web view.
        askClose(module.Name,pin.Folder=="FullKeyboard" && response.GetProperty("resume").GetBoolean(),services);
        response=submit(token);
        if(response.TryGetProperty("needsClose",out _))throw new OperationCanceledException();
        return response;
    }

    string InstallOnFrame(Session device, Module module, string path, Action<object> status, CancellationToken token,
                          string? stamp, Action<string,bool,string[]>? askClose)
    {
        var pin=module.Package!;
        var leaf=".fc-module-"+Guid.NewGuid().ToString("N");
        var upload=new Transfer(device.Files,true,status,token);
        upload.Add(path,"");
        var remote=upload.Copy(device.Home,leaf,false,false);
        try {
            token.ThrowIfCancellationRequested();
            status(new {current=stamp!=null?L10n.T("native.updatingHeadset"):pin.Kind.StartsWith("wizard")?L10n.T("native.preparingWizard"):L10n.T("native.installingOnHeadset"),
                done=pin.Bytes,total=pin.Bytes,registering=true});
            var result=SubmitModuleChange(module,closeToken=>{
                token.ThrowIfCancellationRequested();
                return device.Utility(new {op=stamp==null?"install":"upgrade",leaf,stamp,closeToken,siblings=Siblings(pin),
                    title=module.Name,package=Recipe(pin)},"community.py",960);
            },askClose);
            if(!result.TryGetProperty("result",out var output)||output.ValueKind!=JsonValueKind.String)
                throw new IOException(L10n.T("native.theHeadsetDidNotConfirmInstallation"));
            return CommanderLanguage.Current.Label(output.GetString()!);
        } finally {
            try { device.Files.DeleteFile(remote); }
            catch(Exception) { /* Disconnection must not hide the install result. */ }
        }
    }

    // Send only definitions from the verified snapshot. The statistics cache cannot add a path or a command.
    string[] Siblings(PackageInfo? pin) => pin?.Uninstall?.Driver is not string driver ? [] :
        bundled.Values.Where(m=>m.Package?.Uninstall?.Driver==driver && m.Package.Folder!=pin.Folder)
            .Select(m=>m.Package!.Folder).ToArray();

    internal string InventoryData()
    {
        using var buffer = new MemoryStream();
        using(var compressor = new ZLibStream(buffer, CompressionLevel.Fastest, true)){
            var definitions=bundled.Values.Where(m=>m.Package!=null||m.Detect!=null).Select(m=>new {
                m.Repo,m.Detect,siblings=Siblings(m.Package),package=m.Package is {} p ? p with {Notice=""} : null
            });
            JsonSerializer.Serialize(compressor,definitions,Json);
        }
        return Convert.ToBase64String(buffer.ToArray());
    }

    public JsonElement Installed(Session device) =>
        device.Utility(new {op="scan",catalog=InventoryData()}, "community.py",60).GetProperty("installed");

    static void CheckStamp(string? stamp)
    {
        if(stamp?.Length!=64||!stamp.All(char.IsAsciiHexDigit))
            throw new IOException(L10n.T("native.scanInstalledModulesOnYourHeadset"));
    }

    public string RepairSteamShortcut(Session device, string repo, string sha256, string stamp)
    {
        CheckStamp(stamp);
        if(!bundled.TryGetValue(repo,out var module) || module.Package is not {Kind:"videoframevr",Uninstall:not null} pin
            || pin.Sha256!=sha256 || pin.RemovalOnly)
            throw new IOException(L10n.T("native.automaticInstallationIsUnavailableForThis"));
        var result=device.Utility(new {op="repairSteam",stamp,package=Recipe(pin)},"community.py",180);
        return result.GetProperty("result").GetString()!;
    }

    public string Uninstall(Session device, string repo, string sha256, string stamp, Action<object> status, Action<string,bool,string[]>? askClose=null)
    {
        CheckStamp(stamp);
        if(!bundled.TryGetValue(repo,out var module) || module.Package is not {Uninstall:not null} pin || pin.Sha256!=sha256)
            throw new IOException(L10n.T("native.removalUnavailableRefreshTheModuleList"));
        status(new {current=L10n.T("native.checkingAndRemovingModule"),done=0,total=0,registering=true});
        var response=SubmitModuleChange(module,closeToken=>device.Utility(
            new {op="remove",stamp,closeToken,siblings=Siblings(pin),package=Recipe(pin)},
            "community.py",240,"remove.py","devkit_utils.py"),askClose);
        return CommanderLanguage.Current.Label(response.GetProperty("result").GetString()!);
    }

    public async Task<string> Install(Session device,string repo,string sha256,Action<object> status,CancellationToken cancel,string? stamp=null,Action<string,bool,string[]>? askClose=null)
    {
        if(stamp!=null)CheckStamp(stamp);
        if(!bundled.TryGetValue(repo,out var module) || module.Package is not {Uninstall:not null} pin || pin.RemovalOnly || pin.Sha256!=sha256)
            throw new IOException(L10n.T("native.automaticInstallationIsUnavailableForThis"));
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancel,device.Lifetime,stop.Token);
        var folder=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(file)!,"Packages",Guid.NewGuid().ToString("N")));
        var path=Path.Combine(folder.FullName,pin.File);
        try{
            status(new {current=L10n.T("native.checkingHeadset"),done=0,total=pin.Bytes});
            var preflight=device.Utility(new {op="check",stamp,siblings=Siblings(pin),package=Recipe(pin)},"community.py");
            if(preflight.GetProperty("home").GetString()!=device.Home)
                throw new IOException(L10n.T("native.sshAndSftpHomeFoldersDiffer"));
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token)){
                timeout.CancelAfter(TimeSpan.FromMinutes(8));
                await Download(module,path,status,timeout.Token);
            }
            lifetime.Token.ThrowIfCancellationRequested();
            if(pin.Kind!="steam"||stamp!=null)return InstallOnFrame(device,module,path,status,lifetime.Token,stamp,askClose);
            using var archive=new DroppedGame();
            var package=Inspect(archive,path,pin);
            var entry=package.Choices.Single(x=>x.Entry==pin.Entry);
            lifetime.Token.ThrowIfCancellationRequested();
            var target=Games.Install(device,package,pin.Folder,pin.Entry,entry.Runtime,false,status,lifetime.Token,pin.Helper);
            device.Utility(new {op="trackSteam",package=Recipe(pin)},"community.py",180);
            return target;
        }catch(HttpRequestException){
            throw new IOException(L10n.T("native.couldNotDownloadFromGithubCheck"));
        }finally{
            try{File.Delete(path);folder.Delete();}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
    }
}
