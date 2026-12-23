using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Renci.SshNet;

namespace FrameControlCenter;

// Keep the interactive connection and its saved preferences intact. The UI can
// select known transports only, never an arbitrary SSH target or filesystem path.
internal static partial class TransferBenchmark
{
    internal sealed record Route(string Mode, string? Peer, string? Local=null, string? Adapter=null);
    // Keep individual observations so the UI can pool verified runs, including
    // short transfers. A missing ICMP reply is never a zero millisecond RTT.
    internal sealed record Pings(double[] Ms, int Missed);
    internal sealed record Sample(string Mode, int Round, long UploadBytes, long DownloadBytes, double UploadSeconds, double DownloadSeconds,
        Pings IdlePing, Pings UploadPing, Pings DownloadPing)
    {
        public double Upload => UploadBytes / 1048576d / UploadSeconds;
        public double Download => DownloadBytes / 1048576d / DownloadSeconds;
    }
    internal sealed record Update(string Mode, int Round, string Phase, long Done=0, double Seconds=0,
        Sample? Sample=null, string? Error=null, string? Peer=null);

    internal static Route[] Discover(Session device)
    {
        var usb=FrameUsb.Discover();
        var radios=MainForm.Radios(device);
        var adapters=ValveAdapter.Discover();
        var adapter=adapters.FirstOrDefault(a=>a.Peer!=null && a.Peer==(device.Device.AddressHint??device.Device.Host))
            ?? adapters.FirstOrDefault(a=>a.Peer!=null && radios.Any(r=>r.Ap && r.Ip==a.Peer))
            ?? adapters.FirstOrDefault(a=>a.Peer!=null);
        var wifi=radios.FirstOrDefault(r=>!r.Ap && !string.IsNullOrEmpty(r.Ip) && r.Ip!=FrameUsb.Headset &&
            !adapters.Any(a=>a.Peer==r.Ip));
        return [new("usb",usb.Peer,FrameUsb.Host), new("wifi",wifi?.Ip),
            new("direct",adapter?.Peer,adapter?.Local,adapter?.Id)];
    }

    internal static void Validate(string[] modes,int size,int rounds,int? seconds=null,int streams=1)
    {
        if((seconds==null ? size is not (16 or 64 or 128 or 256) || streams!=1 :
                seconds is not (3 or 5 or 10 or 15 or 30) || streams is not (1 or 2 or 4)) ||
            rounds is not (1 or 3 or 5) ||
            modes.Length is <1 or >3 || modes.Distinct().Count()!=modes.Length ||
            modes.Any(m=>m is not ("usb" or "wifi" or "direct")))
            throw new ArgumentException(L10n.T("speed.invalid"));
    }

    static string Generate(string path,int size,CancellationToken token)
    {
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block=new byte[1<<20];
        for(int i=0;i<size;i++){
            token.ThrowIfCancellationRequested();
            RandomNumberGenerator.Fill(block);
            stream.Write(block);
            sha.AppendData(block);
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    static Route CheckRoute(Session session,Route route,int size)
    {
        var info=session.Utility(new{},"benchmark.py",10);
        var client=info.GetProperty("client").GetString();
        if(info.GetProperty("server").GetString()!=route.Peer || !IPAddress.TryParse(client,out _) ||
            route.Local!=null && client!=route.Local || route.Mode=="wifi" && client==FrameUsb.Host)
            throw new IOException(L10n.T("speed.wrongRoute"));
        if(size>0 && info.GetProperty("free").GetInt64()<((size+32L)<<20))
            throw new IOException(L10n.T("speed.noSpace"));
        return route with { Local=client };
    }

    static async Task<Pings> Probe(IPAddress peer,bool idle,CancellationToken stop)
    {
        var times=new List<double>();
        int missed=0;
        try
        {
            using var ping=new Ping();
            // End the loaded series when the file finishes. Allow the last
            // in-flight reply to arrive outside the timed copy interval.
            while(!stop.IsCancellationRequested)
            {
                if(!idle || times.Count+missed>0)
                    await Task.Delay(25,stop).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                var start=Stopwatch.GetTimestamp();
                var reply=await ping.SendPingAsync(peer,500).ConfigureAwait(false);
                var ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if(reply.Status==IPStatus.Success && peer.Equals(reply.Address))
                    times.Add(Math.Round(ms,3));
                else missed++;
                if(idle && (times.Count+missed>=12 || missed>=3))break;
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        catch(Exception ex) when(ex is PingException or SocketException or NetworkInformationException
            or UnauthorizedAccessException or NotSupportedException)
        {
            // ICMP may be unavailable even on a working SFTP route.
        }
        return new(times.ToArray(),missed);
    }

    static Sample Measure(Session session,Route route,int round,int size,string folder,string name,Pings idle,
        string hash,Action<Update> report,CancellationToken token)
    {
        var mode=route.Mode;
        var peer=IPAddress.Parse(route.Peer!); // already verified against SSH_CONNECTION
        var remote=Filesystem.Child(session.Home,name,false);
        var localCopy=Path.Combine(folder,"received.bin");
        (double Seconds,Pings Ping) Send(bool upload)
        {
            var phase=upload?"upload":"download";
            var timer=new Stopwatch();
            report(new(mode,round,phase));
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<Pings>? probe=null;
            var transfer=new Transfer(session.Files,upload,p=>{
                // First progress callback is immediately before the file I/O,
                // after the directory and collision checks.
                probe??=Probe(peer,false,stop.Token);
                report(new(mode,round,phase,p.Done,timer.Elapsed.TotalSeconds));
            },token);
            transfer.Add(upload?Path.Combine(folder,"source.bin"):remote+"/sample.bin");
            if(transfer.Size!=((long)size<<20))throw new IOException(L10n.T("native.fileSizesDiffer"));
            var batch=new CopyBatch(_=>throw new IOException(L10n.T("native.nameAlreadyExists")));
            // Same timed boundary as the file manager, including final rename and size checks.
            timer.Start();
            Pings latency;
            try { transfer.Merge(upload?remote:folder,upload?"sample.bin":"received.bin",batch); }
            finally
            {
                timer.Stop();
                stop.Cancel();
                latency=probe?.GetAwaiter().GetResult()??new Pings([],0);
            }
            return (timer.Elapsed.TotalSeconds,latency);
        }
        token.ThrowIfCancellationRequested();
        var up=Send(true);
        report(new(mode,round,"checkUpload"));
        token.ThrowIfCancellationRequested();
        var uploaded=session.Utility(new{file=name+"/sample.bin"},"benchmark.py",30).GetProperty("hash").GetString();
        if(!hash.Equals(uploaded,StringComparison.OrdinalIgnoreCase))throw new IOException(L10n.T("speed.corrupt"));
        var down=Send(false);
        report(new(mode,round,"checkDownload"));
        token.ThrowIfCancellationRequested();
        using(var stream=File.OpenRead(localCopy))
            if(Convert.ToHexString(SHA256.HashData(stream))!=hash)throw new IOException(L10n.T("speed.corrupt"));
        return new(mode,round,(long)size<<20,(long)size<<20,up.Seconds,down.Seconds,idle,up.Ping,down.Ping);
    }

    // The scratch directory was created exclusively for this run. An interrupted
    // SFTP upload can leave its staging file behind when the socket goes away.
    static void Clean(SftpClient files,string dir)
    {
        if(!files.IsConnected)throw new IOException();
        if(!files.Exists(dir))return;
        Filesystem.CheckFolder(files,dir);
        foreach(var f in files.ListDirectory(dir))
            if(f.IsRegularFile && !f.IsSymbolicLink && (f.Name=="sample.bin" ||
                f.Name.StartsWith(".frame-",StringComparison.Ordinal) && f.Name.EndsWith(".part",StringComparison.Ordinal)
                && f.Name.Length==44 && Guid.TryParseExact(f.Name[7..^5],"N",out _)))
                files.DeleteFile(dir+"/"+f.Name);
        files.DeleteDirectory(dir);
    }

    static void CleanRemote(string dir,Session link,Session device,IEnumerable<Session> sessions)
    {
        // After a cable pull a second, already authenticated route may still be up.
        foreach(var candidate in sessions.Prepend(device).Prepend(link).Distinct())
        {
            if(!candidate.Files.IsConnected)continue;
            try { Clean(candidate.Files,dir); return; }
            catch(Exception) { /* Try the other verified paths to the same headset. */ }
        }
        throw new IOException(L10n.T("speed.cleanup",dir));
    }

    internal static void Run(Profiles profiles,Session device,string secret,string[] modes,int size,int rounds,
        Action<Update> report,CancellationToken token,int? seconds=null,int streams=1)
    {
        Validate(modes,size,rounds,seconds,streams);
        var home=device.Home;
        var routes=Discover(device).Where(r=>modes.Contains(r.Mode)).ToArray();
        var sessions=new Dictionary<string,Session>();
        var local=seconds.HasValue?null:Directory.CreateTempSubdirectory("frame-bench-");
        var source=local==null?null:Path.Combine(local.FullName,"source.bin");
        try
        {
            for(int i=0;i<routes.Length;i++)
            {
                var route=routes[i];
                token.ThrowIfCancellationRequested();
                report(new(route.Mode,0,"connect"));
                try
                {
                    if(route.Peer==null)throw new IOException(L10n.T("speed.unavailable"));
                    var link=profiles.ChangeLink(device.Device.Endpoint,route.Peer,route.Adapter,secret,
                        usb:route.Mode=="usb",temporary:true);
                    try
                    {
                        if(link.Device.Fingerprint!=device.Device.Fingerprint || link.Home!=home)
                            throw new IOException(L10n.T("speed.wrongRoute"));
                        routes[i]=CheckRoute(link,route,seconds.HasValue?0:size);
                        sessions.Add(route.Mode,link);
                    }
                    catch { link.Dispose(); throw; }
                    report(new(route.Mode,0,"ready",Peer:route.Peer));
                }
                // One login is shared by the paths. Don't try a rejected password again.
                catch(Exception e) when(e.InnerException is Renci.SshNet.Common.SshAuthenticationException) { throw; }
                catch(Exception e) when(!token.IsCancellationRequested)
                {
                    report(new(route.Mode,0,"failed",Error:e.Message));
                }
            }
            token.ThrowIfCancellationRequested();
            if(sessions.Count==0)return;
            string? hash=null;
            if(local!=null)
            {
                if(new DriveInfo(local.Root.FullName).AvailableFreeSpace<((size*2L+32)<<20))
                    throw new IOException(L10n.T("speed.noSpace"));
                report(new("",0,"prepare"));
                hash=Generate(source!,size,token);
            }
            // Rotate the starting path to spread changes in radio conditions across the runs.
            for(int round=1;round<=rounds;round++)
            for(int i=0;i<routes.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                var route=routes[(round-1+i)%routes.Length];
                var mode=route.Mode;
                if(!sessions.TryGetValue(mode,out var link))continue;
                var name=".frame-bench-"+Guid.NewGuid().ToString("N");
                var dir=Filesystem.Child(home,name,false);
                bool created=false;
                try
                {
                    report(new(mode,round,"idlePing"));
                    var idle=Probe(IPAddress.Parse(route.Peer!),true,token).GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    Sample data;
                    if(seconds is int duration)
                        data=MeasureTcp(link,route,round,duration,streams,idle,report,token).GetAwaiter().GetResult();
                    else
                    {
                        link.Files.CreateDirectory(dir);
                        created=true;
                        data=Measure(link,route,round,size,local!.FullName,name,idle,hash!,report,token);
                    }
                    report(new(mode,round,"measured",Sample:data));
                }
                catch(Exception e) when(!token.IsCancellationRequested)
                {
                    report(new(mode,round,"failed",Error:e.Message));
                    sessions.Remove(mode);
                }
                finally
                {
                    try { if(created)CleanRemote(dir,link,device,sessions.Values); }
                    finally
                    {
                        if(!sessions.ContainsKey(mode))link.Dispose();
                        if(local!=null)File.Delete(Path.Combine(local.FullName,"received.bin"));
                    }
                }
            }
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            foreach(var link in sessions.Values)link.Dispose();
            if(source!=null)File.Delete(source);
            local?.Delete();
        }
    }
}
