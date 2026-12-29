using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal static class CommanderUpdates
{
    internal enum Package { Setup, Windows, Portable, Linux }
    internal sealed record Release(string Version, string File, long Size, string Digest, Package Kind);
    internal sealed record Result(string Page, string? Version, bool Newer, Release? Asset, bool Installer, string? Notes=null);

    internal static readonly string Repository = typeof(Program).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(x=>x.Key=="CommanderRepository").Value!;
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false }) {
        Timeout=TimeSpan.FromSeconds(25), DefaultRequestHeaders = {
            { "User-Agent", "FrameCommander/" + Program.Version },
            { "Accept", "application/vnd.github+json" }
        }
    };
    static string Page => "https://github.com/" + Repository + "/releases";
    internal static Package PackageFor(string root,bool linux)
    {
        if(linux)return Package.Linux;
        // Inno Setup can allocate a different number if an earlier uninstall file remains.
        // An orphaned .dat must not convert an unpacked ZIP into an installed application.
        foreach(string log in Directory.EnumerateFiles(root,"unins???.dat"))
            if(Regex.IsMatch(Path.GetFileName(log),@"\Aunins[0-9]{3}\.dat\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
                && File.Exists(Path.ChangeExtension(log,".exe")))return Package.Setup;
        return File.Exists(Path.Combine(root,"resources","coreclr.dll")) ? Package.Portable : Package.Windows;
    }

    internal static string Name(string version, Package kind) => $"FrameCommander-{version}-" + (kind switch {
        Package.Setup => "Setup-x64.exe",
        Package.Windows => "win-x64.zip",
        Package.Portable => "Portable-win-x64.zip",
        Package.Linux => "linux-x64-preview.tar.gz",
        _ => throw new InvalidDataException()
    });

    internal static Result Parse(JsonElement data, Version current, Package kind)
    {
        string tag=data.GetProperty("tag_name").GetString()??"";
        if (data.GetProperty("draft").GetBoolean() || data.GetProperty("prerelease").GetBoolean() ||
            !Regex.IsMatch(tag,@"\Av[0-9]+\.[0-9]+\.[0-9]+\z") || !Version.TryParse(tag[1..],out var ver) ||
            "v"+ver!=tag) throw new InvalidDataException();
        var version=ver.ToString();
        var page=Page+"/tag/"+tag;
        // Release notes are optional and have no bearing on the verified package.
        var notes=data.TryGetProperty("body",out var body) && body.ValueKind==JsonValueKind.String
            ? body.GetString()?.Trim() : null;
        if(notes is { Length: >65536 })notes=notes[..65536]+"…";
        if(ver<=current)return new(page,version,false,null,false,notes);
        string name=Name(version,kind);
        var assets=data.GetProperty("assets").EnumerateArray().Where(a=>a.GetProperty("name").GetString()==name).ToArray();
        if(assets.Length==1 &&
            (!assets[0].TryGetProperty("state",out var state) || state.GetString()=="uploaded") &&
            assets[0].GetProperty("size").TryGetInt64(out long size) && size is >0 and <=536870912 &&
            assets[0].TryGetProperty("digest",out var field) && field.GetString() is string hash &&
            Regex.IsMatch(hash,@"\Asha256:[a-f0-9]{64}\z"))
            return new(page,version,true,new(version,name,size,hash[7..],kind),kind==Package.Setup,notes);
        return new(page,version,true,null,false,notes);
    }

    internal static async Task<Result> Check(CancellationToken cancel=default)
    {
        if(!Regex.IsMatch(Repository,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/(?!\.{1,2}\z)[A-Za-z0-9_.-]{1,100}\z"))
            throw new InvalidDataException();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var r=await Client.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest",
            HttpCompletionOption.ResponseHeadersRead,limit.Token);
        if(r.StatusCode==HttpStatusCode.NotFound)return new(Page,null,false,null,false);
        r.EnsureSuccessStatusCode();
        await r.Content.LoadIntoBufferAsync(2*1024*1024).WaitAsync(limit.Token);
        using var json=JsonDocument.Parse(await r.Content.ReadAsByteArrayAsync(limit.Token));
        var result=Parse(json.RootElement,new Version(Program.Version),PackageFor(Profiles.AppFolder,OperatingSystem.IsLinux()));
        // Never install into a source tree, dotnet run or an architecture we don't distribute.
        return new DirectoryInfo(AppContext.BaseDirectory).Name=="resources" &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture==System.Runtime.InteropServices.Architecture.X64
            ? result : result with { Asset=null };
    }

    internal static bool AssetHost(Uri uri) => uri.IsAbsoluteUri && uri.Scheme=="https" && uri.IsDefaultPort &&
        uri.UserInfo.Length==0 && uri.Host is "github.com" or "release-assets.githubusercontent.com" or
            "objects.githubusercontent.com" or "github-releases.githubusercontent.com";

    internal static async Task Download(Release release,string path,CancellationToken cancel)
    {
        var url=new Uri($"{Page}/download/v{release.Version}/{release.File}");
        for(int i=0;i<5 && AssetHost(url);i++){
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.Accept.ParseAdd("application/octet-stream");
            using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is {} redirect){
                url=new Uri(url,redirect);
                continue;
            }
            if(response.StatusCode!=HttpStatusCode.OK ||
               response.Content.Headers.ContentLength is long length && length!=release.Size)
                throw new InvalidDataException();
            await using var input=await response.Content.ReadAsStreamAsync(cancel);
            await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true);
            await Verify(input,output,release,cancel);
            return;
        }
        throw new InvalidDataException();
    }

    internal static async Task Verify(Stream input,Stream output,Release release,CancellationToken cancel)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[81920];
        long read=0;
        int n;
        while((n=await input.ReadAsync(buffer,cancel))>0){
            if((read+=n)>release.Size)throw new InvalidDataException();
            hash.AppendData(buffer,0,n);
            await output.WriteAsync(buffer.AsMemory(0,n),cancel);
        }
        if(read!=release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Digest,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
    }
}

internal sealed partial class MainForm
{
    CancellationTokenSource? updateDownload;
    bool CanUpdate => customRoot==null && !LinkBusy && !shuttingDown && job==null && pendingCopy==null && !editingFiles &&
        !backingUp && !removingGame && !repairingGame && !inspecting && !connecting && consoleCommand==null;

    async Task<object?> InstallRelease(string version,string digest)
    {
        if(!CanUpdate || updateDownload!=null)throw new IOException(L10n.T("release.busy"));
        using var cancel=updateDownload=new CancellationTokenSource(TimeSpan.FromMinutes(10));
        string? folder=null;
        try{
            var asset=(await CommanderUpdates.Check(cancel.Token)).Asset;
            if(asset==null || asset.Version!=version || asset.Digest!=digest)throw new InvalidDataException();
            folder=ReleaseInstall.CreateFolder(Profiles.AppFolder);
            var file=Path.Combine(folder,asset.File);
            await CommanderUpdates.Download(asset,file,cancel.Token);
            if(asset.Kind!=CommanderUpdates.Package.Setup)
                await Task.Run(()=>ReleaseInstall.Prepare(file,folder,asset.Kind,cancel.Token));
            cancel.Token.ThrowIfCancellationRequested();
            if(!CanUpdate)throw new IOException(L10n.T("release.busy"));
            ReleaseInstall.Start(folder,file,asset.Kind);
            folder=null;
            BeginInvoke(new Action(Close));
            return null;
        }
        finally{
            updateDownload=null;
            if(folder!=null)ReleaseInstall.Cleanup(folder);
        }
    }
}
