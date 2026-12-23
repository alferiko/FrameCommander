using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Renci.SshNet;

namespace FrameControlCenter;

internal sealed partial class DeviceTools
{
    internal sealed record MediaFile(string Id,string Kind,string Name,string Path,long Size,long Time,bool Convert);
    internal sealed record MediaProgress(string Stage,string Current="",long Done=0,long Total=0,int Index=0,int Count=0);
    internal event Action<MediaProgress>? MediaProgressChanged;
    internal MediaProgress? CurrentMediaProgress {get;private set;}
    sealed class MediaBytes(Action<long> progress) : IProgress<DownloadFileProgressReport>
    {
        public void Report(DownloadFileProgressReport p)=>progress(checked((long)p.TotalBytesDownloaded));
    }
    void ReportMedia(MediaProgress p)
    {
        CurrentMediaProgress=p.Stage=="idle"?null:p;
        MediaProgressChanged?.Invoke(p);
    }
    sealed record Preferences(bool Shots,bool Videos,long ShotsSince=0,long VideosSince=0);
    readonly SemaphoreSlim mediaLock=new(1,1);
    volatile Dictionary<string,MediaFile> gallery=new();
    Preferences preferences=new(false,false);
    string SettingsDir=>dataRoot??Profiles.Folder;
    string DeviceKey=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.Device.Endpoint+"|"+device.Device.Fingerprint)))[..16];
    string PreferencesFile=>Path.Combine(SettingsDir,"media-"+DeviceKey+".json");
    static string Destination(string? root,bool video)=>Path.Combine(root??Profiles.AppFolder,video?"Videos":"Pictures");
    string Destination(bool video)=>Destination(dataRoot,video);
    internal static string CheckMediaPath(string? root,string path)
    {
        var ext=Path.GetExtension(path).ToLowerInvariant();
        if(ext is not (".png" or ".jpg" or ".jpeg" or ".mp4"))
            throw new IOException(L10n.T("native.invalidRecordingFormat"));
        var dir=Destination(root,ext==".mp4");
        var local=Filesystem.Child(dir,Path.GetFileName(path),true);
        if(!string.Equals(path,local,StringComparison.OrdinalIgnoreCase)||!File.Exists(local)||
            File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)||File.GetAttributes(local).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(L10n.T("native.fileNotFoundInTheApp"));
        return local;
    }
    async Task<MediaFile[]> Inventory()=> (await Task.Run(()=>device.Utility(new{action="media"}),ct)).Deserialize<MediaFile[]>(Json)??[];
    async Task<object> Media(){
        var items=await Inventory();
        gallery=items.ToDictionary(m=>m.Id);
        return items.Select(m=>new{m.Id,m.Name,m.Kind,m.Size,m.Time,segmented=Path.GetExtension(m.Path).ToLowerInvariant() is ".mpd" or ".m3u8",local=Downloaded(m)?LocalMedia(m):null}).ToArray();
    }
    string LocalMedia(MediaFile m)
    {
        var video=m.Kind=="video";
        var ext=video?".mp4":Path.GetExtension(m.Name).ToLowerInvariant();
        if(ext is not (".png" or ".jpg" or ".jpeg" or ".mp4")||m.Id.Length!=64||!m.Id.All(char.IsAsciiHexDigit))
            throw new IOException(L10n.T("native.invalidRecordingFormat"));
        var title=new string(Path.GetFileNameWithoutExtension(m.Name).Where(c=>char.IsLetterOrDigit(c)||c=='-'||c=='_').Take(72).ToArray());
        return Filesystem.Child(Destination(video),$"{title}_{m.Id[..12]}{ext}",true);
    }
    bool Downloaded(MediaFile m)=>File.Exists(LocalMedia(m));
    async Task<object> Preview(string id,bool tile)
    {
        if(!gallery.TryGetValue(id,out var item))throw new IOException(L10n.T("native.refreshScreenshotsAndRecordings"));
        if(item.Kind=="video"){
            var jpeg=(await Task.Run(()=>device.Utility(new{action="videoPreview",id,small=tile},timeout:22),ct)).GetString();
            if(jpeg==null||jpeg.Length>4500000||!jpeg.StartsWith("/9j/"))throw new IOException(L10n.T("native.couldNotReadFrame"));
            return "data:image/jpeg;base64,"+jpeg;
        }
        return await WithFiles(()=>{
            ct.ThrowIfCancellationRequested();
            if(item.Size>32*1024*1024)throw new IOException(L10n.T("native.saveTheLargeFileToView"));
            var info=device.Files.Get(item.Path);
            if(!info.IsRegularFile||info.IsSymbolicLink||info.Length!=item.Size)
                throw new IOException(L10n.T("native.screenshotChangedRefreshTheList"));
            using var input=new MemoryStream((int)item.Size);
            device.Files.DownloadFile(item.Path,input,bytes=>{
                ct.ThrowIfCancellationRequested();
                if(bytes>(ulong)item.Size)throw new IOException(L10n.T("native.screenshotChanged"));
            });
#if LINUX_DESKTOP
            return LinuxFiles.Thumbnail(input.ToArray(),tile?480:1920);
#else
            input.Position=0;
            using var bitmap=Image.FromStream(input);
            double scale=Math.Min(1,(tile?480d:1920d)/Math.Max(bitmap.Width,bitmap.Height));
            using var thumb=new Bitmap(bitmap,Math.Max(1,(int)(bitmap.Width*scale)),Math.Max(1,(int)(bitmap.Height*scale)));
            using var bytes=new MemoryStream();
            thumb.Save(bytes,System.Drawing.Imaging.ImageFormat.Jpeg);
            return "data:image/jpeg;base64,"+Convert.ToBase64String(bytes.ToArray());
#endif
        });
    }
    async Task<object> DeleteMedia(string id,bool confirmed)
    {
        if(!confirmed || !gallery.ContainsKey(id))throw new IOException(L10n.T("native.refreshScreenshotsAndRecordings"));
        if(!await mediaLock.WaitAsync(0,ct))throw new IOException(L10n.T("native.finishTheCurrentFileOperationFirst"));
        try{
            return await WithFiles(()=>{
                ct.ThrowIfCancellationRequested();
                if(!gallery.ContainsKey(id) || device.Utility(new{action="deleteMedia",id,confirmed}).ValueKind!=JsonValueKind.True)
                    throw new IOException(L10n.T("native.refreshScreenshotsAndRecordings"));
                var remaining=new Dictionary<string,MediaFile>(gallery);
                remaining.Remove(id);
                gallery=remaining;
                return true;
            });
        }finally{mediaLock.Release();}
    }
    async Task<object> SaveMedia(string[]? ids)
    {
        await mediaLock.WaitAsync(ct);
        try{
            var results=new List<string>();
            var failures=new List<string>();
            if(ids!=null)ReportMedia(new("prepare"));
            var all=await Inventory();
            var options=preferences;
            var pending=new List<(MediaFile Item,string Dest)>();
            var known=new HashSet<string>(ids??[]);
            var selected=all.Where(m=>ids==null?(m.Kind=="shot"?options.Shots:options.Videos):known.Contains(m.Id));
            foreach(var item in selected){
                ct.ThrowIfCancellationRequested();
                if(ids==null&&(item.Time<(item.Kind=="shot"?options.ShotsSince:options.VideosSince)||
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds()-item.Time<10))continue;
                try{
                    var dest=LocalMedia(item);
                    if(!File.Exists(dest))pending.Add((item,dest));
                }catch(Exception e)when(!ct.IsCancellationRequested){failures.Add(item.Name+" — "+e.Message);}
            }
            // An exported MP4's size is unknown until conversion. For these batches
            // report bytes per file and the position in the queue, not playlist sizes.
            bool perFile=pending.Any(m=>m.Item.Convert);
            long total=perFile?0:pending.Sum(m=>m.Item.Size), completed=0;
            for(int i=0;i<pending.Count;i++){
                ct.ThrowIfCancellationRequested();
                var (item,dest)=pending[i];
                try{
                    if(item.Convert)ReportMedia(new("export",item.Name,Index:i+1,Count:pending.Count));
                    var source=item.Convert?(await Task.Run(()=>device.Utility(new{action="convert",id=item.Id},timeout:7300),ct)).GetString()!:item.Path;
                    await WithFiles(()=>{
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        var temp=dest+"."+Guid.NewGuid().ToString("N")+".part";
                        try{
                            var remote=device.Files.Get(source);
                            if(!remote.IsRegularFile||remote.IsSymbolicLink||remote.Length<=0||!item.Convert&&remote.Length!=item.Size)
                                throw new IOException(L10n.T("native.recordingChangedRefreshTheList"));
                            var status=new MediaProgress("copy",item.Name,perFile?0:completed,perFile?remote.Length:total,i+1,pending.Count);
                            ReportMedia(status);
                            long lastUpdate=Environment.TickCount64;
                            var progress=new MediaBytes(bytes=>{
                                var now=Environment.TickCount64;
                                if(bytes>=remote.Length||now-lastUpdate<100)return;
                                lastUpdate=now;
                                ReportMedia(status with{Done=status.Done+bytes});
                            });
                            using(var file=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                                device.Files.DownloadFileAsync(source,file,progress,ct).GetAwaiter().GetResult();
                                ct.ThrowIfCancellationRequested();
                                if(file.Length!=remote.Length)throw new IOException(L10n.T("native.incompleteRecordingTransfer"));
                            }
                            File.Move(temp,dest);
                            completed+=remote.Length;
                            ReportMedia(status with{Done=status.Done+remote.Length});
                            if(item.Convert&&source==device.Home.TrimEnd('/')+"/.cache/fcc/"+item.Id+".mp4")device.Files.DeleteFile(source);
                            return true;
                        }finally{File.Delete(temp);}
                    });
                    results.Add(dest);
                }catch(Exception e)when(!ct.IsCancellationRequested){failures.Add(item.Name+" — "+e.Message);}
            }
            return new{results,failures};
        }finally{
            try{if(CurrentMediaProgress!=null)ReportMedia(new("idle"));}
            finally{mediaLock.Release();}
        }
    }
    internal Action<Exception?>? MediaError { get; set; }
    public async Task StartSync()
    {
        try{
            if(File.Exists(PreferencesFile))preferences=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferencesFile),Json)??preferences;
            while(!ct.IsCancellationRequested){
                if(preferences.Shots||preferences.Videos){
                    try{
                        var result=JsonSerializer.SerializeToElement(await SaveMedia(null));
                        int count=result.GetProperty("results").GetArrayLength();
                        if(count>0)notice(new {text=L10n.T("native.newScreenshotsAndRecordingsSaved") + " "+count,
                            path=result.GetProperty("results")[0].GetString(),folder=count>1});
                        if(result.GetProperty("failures").GetArrayLength()>0){
                            MediaError?.Invoke(null);
                            notice(result.GetProperty("failures")[0].GetString()!);
                        }
                    }catch(Exception e)when(!ct.IsCancellationRequested){MediaError?.Invoke(e);notice(L10n.T("native.autoCopy") + " "+e.Message);}
                }
                await Task.Delay(TimeSpan.FromSeconds(45),ct);
            }
        }catch(OperationCanceledException){}
        catch(Exception e){if(!ct.IsCancellationRequested){MediaError?.Invoke(e);notice(e.Message);}}
    }
    async Task<object> Sync(JsonElement d)
    {
        if(d.TryGetProperty("shots",out var shots)){
            bool videos=d.GetProperty("videos").GetBoolean();
            var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var next=new Preferences(shots.GetBoolean(),videos,
                preferences.Shots?preferences.ShotsSince:now,preferences.Videos?preferences.VideosSince:now);
            Directory.CreateDirectory(SettingsDir);
            var temp=PreferencesFile+"."+Guid.NewGuid().ToString("N")+".part";
            try{
                await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(next,Json),ct);
                File.Move(temp,PreferencesFile,true);
            }finally{File.Delete(temp);}
            preferences=next;
        }
        return new{preferences.Shots,preferences.Videos,pictures=Destination(false),movies=Destination(true)};
    }
    public async Task<string> Record(string source,int seconds,CancellationToken cancel)
    {
        var folder=Directory.CreateDirectory(Destination(true)).FullName;
        var path=Path.Combine(folder,"Frame_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+".mp4");
        var temp=path+".part";
        try{
            await device.Record(source,seconds,temp,cancel);
            File.Move(temp,path);
            return path;
        }finally{File.Delete(temp);}
    }
}

internal sealed partial class Session
{
    readonly object frameLock=new();
    string mode="";
    long lastFrameRequest;
    long frameIndex;
    byte[]? frame;
    CancellationTokenSource? video;
    TaskCompletionSource<bool>? firstFrame;
    public async Task<object> FramePacket(string source,CancellationToken ct)
    {
        Task ready;
        lock(frameLock){
            lastFrameRequest=Environment.TickCount64;
            if(source!=mode||video==null){
                video?.Cancel();
                video=CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
                mode=source;
                frame=null;
                firstFrame=new(TaskCreationOptions.RunContinuationsAsynchronously);
                var stream=video;
                var first=firstFrame;
                _=Task.Run(()=>ReadFrames(source,stream,first));
            }
            ready=firstFrame!.Task;
        }
        try{await ready.WaitAsync(TimeSpan.FromSeconds(12),ct);}
        catch(Exception)when(!ct.IsCancellationRequested){throw new IOException(SourceMessage(source));}
        lock(frameLock){
            if(source!=mode||frame==null||video==null)throw new IOException(SourceMessage(source));
            return new{image="data:image/jpeg;base64,"+Convert.ToBase64String(frame),index=frameIndex};
        }
    }
    internal static string SourceMessage(string source)=>source switch{
        "desktop"=>L10n.T("native.desktopUnavailableSwitchTheHeadsetTo"),
        "app"=>L10n.T("native.appWindowUnavailableLaunchTheApp"),
        _=>L10n.T("native.steamvrMirrorUnavailableWakeTheHeadset")
    };
    async Task ReadFrames(string source,CancellationTokenSource stream,TaskCompletionSource<bool> ready)
    {
        try{
            using var cmd=ssh.CreateCommand(Python("screen.py",JsonSerializer.Serialize(new{source})));
            var running=cmd.ExecuteAsync(stream.Token);
            var buffer=new byte[65536];
            using var image=new MemoryStream();
            int n,prev=-1;
            stream.CancelAfter(12500);
            while((n=await cmd.OutputStream.ReadAsync(buffer,stream.Token))>0){
                int start=0;
                for(int i=0;i<n;i++){
                    if(prev==255&&buffer[i]==217){
                        image.Write(buffer,start,i+1-start);
                        lock(frameLock){
                            if(video!=stream||frame!=null&&Environment.TickCount64-lastFrameRequest>2400){stream.Cancel();return;}
                            frame=image.ToArray();
                            frameIndex++;
                            ready.TrySetResult(true);
                        }
                        stream.CancelAfter(6500);
                        image.SetLength(0);
                        start=i+1;
                    }
                    prev=buffer[i];
                }
                image.Write(buffer,start,n-start);
                if(image.Length>10_000_000)throw new IOException(L10n.T("native.couldNotReadVideoStream"));
            }
            await running;
            throw new IOException(L10n.T("native.imageUnavailable") + " "+cmd.Error.Trim()[..Math.Min(260,cmd.Error.Trim().Length)]);
        }catch(Exception ex){ready.TrySetException(ex);}
        finally{
            lock(frameLock){if(video==stream)video=null;}
            stream.Dispose();
        }
    }
    public async Task Record(string source,int seconds,string path,CancellationToken ct)
    {
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct,Lifetime);
        cancel.CancelAfter(TimeSpan.FromSeconds(seconds+40));
        using var cmd=ssh.CreateCommand(Python("screen.py",JsonSerializer.Serialize(new{source,record=true,seconds,encoder=CommanderLanguage.Streaming.Encoder})));
        var work=cmd.ExecuteAsync(cancel.Token);
        await using var target=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await cmd.OutputStream.CopyToAsync(target,cancel.Token);
        await work;
        if(cmd.ExitStatus==72)throw new IrisUnavailableException();
        if(cmd.ExitStatus!=0||target.Length<1024)throw new IOException(L10n.T("native.recordingFailed") + " "+(target.Length==0?SourceMessage(source):cmd.Error.Trim()[..Math.Min(255,cmd.Error.Trim().Length)]));
    }
}
