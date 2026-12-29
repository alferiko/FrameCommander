using System.Text;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FrameControlCenter;

static class Program
{
    // Match the older standalone helper too. Only one owner may write pc.tsv.
    const string MutexName = @"Local\FrameCommander.CompanionPC.Test";
    static readonly ManualResetEvent Shutdown = new(false);
    static bool Stop => Shutdown.WaitOne(0);
    static string? lastStatus;

    static void Status(string status)
    {
        if (lastStatus == status || Stop) return;
        lastStatus = status;
        Console.WriteLine(status);
    }

    static int Main(string[] args)
    {
        if (args is not ["--session"] || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            // Read the parent's envelope before responding, even if a helper
            // already exists. This keeps the parent from writing to a closed pipe.
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
            if (input.ReadLine() is not { Length: > 0 and <= 65536 } line) return 2;
            var profile = JsonSerializer.Deserialize<Connection>(line) ?? throw new InvalidDataException();
            profile.Validate();
            using var unique = new Mutex(false, MutexName);
            try
            {
                if (!unique.WaitOne(0)) { Status("conflict"); return 3; }
            }
            catch (AbandonedMutexException) { } // Recovered ownership.
            try
            {
                // Closing the anonymous pipe also stops us if Commander crashes.
                new Thread(() =>
                {
                    try { input.Read(); }
                    catch (Exception ex) when (ex is IOException or DecoderFallbackException) { }
                    finally { Shutdown.Set(); }
                }) { IsBackground = true, Name = "Commander lifetime" }.Start();
                while (!Stop)
                {
                    try { Monitor(profile); }
                    catch (Exception)
                    {
                        Status("retry");
                        Shutdown.WaitOne(5000);
                    }
                }
                return 0;
            }
            finally { unique.ReleaseMutex(); }
        }
        catch (Exception) { return 1; }
    }

    // The overlay writes session.status every four seconds. Require its stamp
    // to change: a stale file can survive a reboot and host clocks can differ.
    sealed class Heartbeat(SftpClient s, string path)
    {
        DateTime? previous;
        long expires, next;
        public bool Active()
        {
            long now = Environment.TickCount64;
            if (now >= next)
            {
                next = now + 2000;
                try
                {
                    var status = s.Get(path);
                    if (status.IsRegularFile && !status.IsSymbolicLink && status.FullName == path &&
                        status.Length is > 0 and <= 4096)
                    {
                        if (previous != null && previous != status.LastWriteTimeUtc) expires = now + 10000;
                        previous = status.LastWriteTimeUtc;
                    }
                }
                catch (SftpPathNotFoundException) { }
            }
            return now < expires;
        }
    }

    static void Monitor(Connection profile)
    {
        using var s = profile.Connect();
        string home = s.WorkingDirectory.TrimEnd('/');
        var heartbeat = new Heartbeat(s, home + "/.local/share/frame-commander-companion/session.status");
        while (!Stop && s.IsConnected)
        {
            if (!heartbeat.Active())
            {
                Status("waiting");
                Shutdown.WaitOne(2000);
                continue;
            }
            string share = FolderPicker.DefaultShare();
            Files.CheckShare(share, true);
            try { Run(s, profile.Connect, home + Files.Link, share, heartbeat); }
            finally { Sensors.closeSensors(); }
        }
        if (!Stop) throw new IOException();
    }

    static void Run(SftpClient s, Func<SftpClient> connect, string dir, string share, Heartbeat heartbeat)
    {
        using var session=new FolderSession(share,(initial,ct)=>{
            // Read only when the user explicitly requests the Windows picker.
            var prefs=Files.Read(s,s.WorkingDirectory.TrimEnd('/')+"/.local/share/frame-commander-companion/recording/recorder.conf");
            return FolderPicker.Show(initial,ct,FolderPicker.Title(prefs));
        });
        Files.CheckRemoteFolder(s,dir);
        string request=dir+"request.tsv",cancel=dir+"cancel",progress=dir+"progress.tsv";
        Transfer? active=null;
        Task? worker=null;
        // An existing command may predate this verified connection. It must not be replayed.
        if(Files.Read(s,request) is {} prior) {
            Files.DeleteRemote(s,request);
            if(Request.Parse(prior) is {} r){
                if(r.IsTransfer)Files.Atomic(s,progress,$"{r.Id}\terror\t0\t0\t0\tПовторите передачу после подключения\n");
                else session.Stale(r.Id);
            }
        }
        try {
            bool ready=false;
            long next=0;
            while(!Stop && s.IsConnected){
                if(!heartbeat.Active() && active==null)return;
                bool Cancelled(string id) {
                    if(Files.Read(s,cancel)?.Trim()!=id)return false;
                    Files.DeleteRemote(s,cancel);
                    return true;
                }
                if(session.Picking) {
                    if(session.Poll(Cancelled(session.RequestId)))next=0;
                }else if(active==null && Files.Read(s,request) is {} raw) {
                    var r=Request.Parse(raw);
                    Files.DeleteRemote(s,request);
                    if(r!=null) {
                        if(!r.IsTransfer) {
                            session.Browse(r,Cancelled(r.Id));
                            next=0;
                        }else if(!session.CanTransfer(r)) {
                            Files.Atomic(s,progress,$"{r.Id}\terror\t0\t0\t0\tФайл или папка недоступны\n");
                        }else{
                            Status("busy");
                            ready=false;
                            active=new Transfer(r,session.Current){Cancel=Cancelled(r.Id)};
                            Files.Atomic(s,progress,active.Progress());
                            var job=active;
                            worker=Task.Run(()=>job.Run(connect));
                        }
                    }
                }
                if(active!=null) {
                    bool completed=worker!.IsCompleted;
                    if(Cancelled(active.Job.Id))active.Cancel=true;
                    Files.Atomic(s,progress,active.Progress());
                    if(completed){active=null;worker=null;next=0;}
                }
                if(Environment.TickCount64>=next){
                    next=Environment.TickCount64+1000;
                    Files.Atomic(s,dir+"pc.tsv",session.Snapshot(Sensors.Sample()));
                }
                if(!ready && active==null){Status("ready");ready=true;}
                Shutdown.WaitOne(active==null?350:180);
            }
            if(!Stop)throw new IOException();
        }finally{
            if(active!=null){
                active.Cancel=true;
                worker?.Wait(TimeSpan.FromSeconds(15));
                if(s.IsConnected)Files.Atomic(s,progress,active.Progress());
            }
            if(s.IsConnected)Files.DeleteRemote(s,dir+"pc.tsv");
        }
    }

}
