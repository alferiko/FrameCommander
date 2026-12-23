using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
#if !LINUX_DESKTOP
using Microsoft.Web.WebView2.WinForms;
#endif

namespace FrameControlCenter;

internal sealed record StreamQuality(int Fps=60,int Width=1920,int Bitrate=10000,string Encoder="auto")
{
    public static StreamQuality Read(JsonElement data)
    {
        int Value(string key)=>data.ValueKind==JsonValueKind.Object && data.TryGetProperty(key,out var v)
            && v.ValueKind==JsonValueKind.Number && v.TryGetInt32(out var n)?n:0;
        var encoder=data.ValueKind==JsonValueKind.Object && data.TryGetProperty("encoder",out var e)
            ? e.ValueKind==JsonValueKind.String ? e.GetString() : null : "auto";
        if(encoder is not ("auto" or "iris" or "cpu"))throw new IOException(L10n.T("surface.invalidQuality"));
        var q=new StreamQuality(Value("fps"),Value("width"),Value("bitrate"),encoder);
        if(q.Fps is not (15 or 30 or 45 or 60) || q.Width is not (960 or 1280 or 1920) ||
            q.Bitrate is not (2400 or 5000 or 10000))throw new IOException(L10n.T("surface.invalidQuality"));
        return q;
    }

    public static bool ValidSource(string source)=>source is "eye" or "eyeLeft" or "eyeRight" or "app" or "desktop";
}

internal sealed partial class Session
{
    internal async Task SendVideo(string source,Func<Stream,Task> receive,CancellationToken cancel,
        StreamQuality? quality=null,bool silent=false)
    {
        var q=quality??new();
        using var cmd=ssh.CreateCommand(Python("screen.py",JsonSerializer.Serialize(new{
            source,broadcast=true,silent,fps=q.Fps,width=q.Width,bitrate=q.Bitrate,encoder=q.Encoder
        })));
        var work=cmd.ExecuteAsync(cancel);
        try{await receive(cmd.OutputStream);}
        catch(EndOfStreamException){
            await work;
            if(cmd.ExitStatus==72)throw new IrisUnavailableException();
            throw new IOException(L10n.T("native.theHeadsetStoppedStreamingCheckThe"));
        }
    }
}

internal sealed class IrisUnavailableException() : IOException(L10n.T("surface.irisUnavailable"));

// One encoder for all local consumers. Clients join at a fresh keyframe.
// A slow or disconnected consumer cannot block the encoder or other viewers.
internal sealed class Broadcast(Session device,string source,StreamQuality? quality=null)
{
    readonly Dictionary<Guid,Channel<byte[]>> clients=[];
    readonly CancellationTokenSource stop=CancellationTokenSource.CreateLinkedTokenSource(device.Lifetime);
    readonly TaskCompletionSource ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    byte[]? header;
    long lastClient;
    volatile string problem="";
    string address="";
    public string Url=>address+"/"+token+"/frame.mp4";
    public string Player=>address+"/"+token+"/";
    public bool Active=>!stop.IsCancellationRequested;
    public object State(){
        lock(clients)return new{active=Active,viewers=clients.Count,error=problem,source,quality,
            encoder=header==null?null:VideoEncoder(header)};
    }
    public void Stop()=>stop.Cancel();
    public async Task Start(){
        _=Task.Run(Run);
        try{await ready.Task.WaitAsync(TimeSpan.FromSeconds(18),stop.Token);}
        catch(Exception){Stop();throw new IOException(problem.Length>0?problem:L10n.T("native.couldNotStartStreamingCheckThe"));}
    }
    async Task Run(){
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>{
            k.AddServerHeader=false;k.Limits.MaxConcurrentConnections=12;k.Limits.MaxRequestBodySize=0;
            k.Listen(IPAddress.Loopback,0);
        });
        await using var web=builder.Build();
        try{
            web.Run(Serve);
            await web.StartAsync(stop.Token);
            address=web.Urls.Single().TrimEnd('/');
            lastClient=Environment.TickCount64;
            await device.SendVideo(source,Read,stop.Token,quality);
        }catch(Exception e)when(!stop.IsCancellationRequested){
            problem=e is IrisUnavailableException || e is IOException && e.Message.StartsWith(L10n.T("index.headset"))?e.Message:
                L10n.T("native.sourceUnavailableWakeTheHeadsetAnd");
        }catch(Exception)when(stop.IsCancellationRequested){}
        finally{
            Stop();
            ready.TrySetCanceled();
            lock(clients)foreach(var c in clients.Values)c.Writer.TryComplete();
            using var timeout=new CancellationTokenSource(2500);
            try{await web.StopAsync(timeout.Token);}catch(OperationCanceledException){}
        }
    }
    internal static async Task<(string Type,byte[] Data)> Box(Stream input,CancellationToken ct)
    {
        var head=new byte[8];
        await input.ReadExactlyAsync(head,ct);
        int size=BinaryPrimitives.ReadInt32BigEndian(head);
        if(size is <8 or >8*1024*1024)throw new InvalidDataException(L10n.T("native.invalidMp4BlockLength"));
        var data=new byte[size];
        head.CopyTo(data,0);
        await input.ReadExactlyAsync(data.AsMemory(8),ct);
        return (Encoding.ASCII.GetString(head,4,4),data);
    }
    internal static async Task ReadFragments(Stream input,CancellationToken ct,Action<byte[],byte[]> emit)
    {
        byte[]? init=null;
        using var chunk=new MemoryStream();
        while(!ct.IsCancellationRequested){
            var (kind,data)=await Box(input,ct);
            if(chunk.Length+data.Length>10<<20)throw new InvalidDataException();
            chunk.Write(data);
            if(kind=="moov"&&init==null){
                init=chunk.ToArray();chunk.SetLength(0);
            }else if(kind=="mdat"&&init!=null){
                emit(init,chunk.ToArray());chunk.SetLength(0);
            }
        }
    }
    Task Read(Stream input)
    {
        stop.CancelAfter(14000);
        return ReadFragments(input,stop.Token,(init,fragment)=>{
            stop.CancelAfter(14000);
            header??=init;
            ready.TrySetResult();
            lock(clients){
                if(clients.Count>0)lastClient=Environment.TickCount64;
                if(Environment.TickCount64-lastClient>180000){
                    problem=L10n.T("native.broadcastStoppedAfterThreeMinutesWithout");Stop();return;
                }
                foreach(var c in clients.Values)c.Writer.TryWrite(fragment);
            }
        });
    }
    async Task Serve(HttpContext h)
    {
        var r=h.Request;
        if(!Active||header==null||r.Host.Host!="127.0.0.1"||r.Method is not ("GET" or "HEAD")||
           (r.Headers.Origin.Count>0&&r.Headers.Origin.ToString()!=address)){
            h.Response.StatusCode=404;return;
        }
        h.Response.Headers.CacheControl="no-store";
        h.Response.Headers["Referrer-Policy"]="no-referrer";
        h.Response.Headers["Cross-Origin-Resource-Policy"]="same-origin";
        if(r.Path=="/"+token+"/"){
            h.Response.ContentType="text/html; charset=utf-8";
            h.Response.Headers["Content-Security-Policy"]="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; media-src blob:; connect-src 'self'; frame-ancestors 'none'";
            await h.Response.WriteAsync(CommanderLanguage.Current.Page(Resources.Read("player.html"))
                .Replace("AVC_CODEC",VideoCodec(header)));return;
        }
        if(r.Path!="/"+token+"/frame.mp4"){h.Response.StatusCode=404;return;}
        h.Response.ContentType="video/mp4";
        if(r.Method=="HEAD")return;
        var id=Guid.NewGuid();
        var c=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4){FullMode=BoundedChannelFullMode.DropOldest,SingleReader=true});
        lock(clients)clients.Add(id,c);
        using var until=CancellationTokenSource.CreateLinkedTokenSource(h.RequestAborted,stop.Token);
        try{
            await h.Response.Body.WriteAsync(header,until.Token);
            await foreach(var data in c.Reader.ReadAllAsync(until.Token)){
                await h.Response.Body.WriteAsync(data,until.Token);
                await h.Response.Body.FlushAsync(until.Token);
            }
        }finally{lock(clients)clients.Remove(id);}
    }

    internal static string VideoEncoder(byte[] init)=>init.AsSpan().IndexOf("Qualcomm Iris"u8)>=0?"iris":"cpu";
    internal static string VideoCodec(byte[] init)
    {
        // The stream's AVC configuration record contains the actual profile and level.
        int index=init.AsSpan().IndexOf("avcC"u8);
        if(index<0||index+8>init.Length)throw new InvalidDataException();
        return "avc1."+Convert.ToHexString(init.AsSpan(index+5,3));
    }
}

// One private preview per surface (desktop or paired phone). No listening port.
// Each fragment starts at an IDR, so backpressure only discards whole GOPs.
internal sealed class ScreenPreview(Session device)
{
    sealed class Feed(Guid id,string source,CancellationToken lifetime)
    {
        public readonly Guid Id=id;
        public readonly string Source=source;
        public readonly CancellationTokenSource Stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        public readonly Channel<(byte[] Init,byte[] Data)> Chunks=Channel.CreateBounded<(byte[],byte[])>(
            new BoundedChannelOptions(2){FullMode=BoundedChannelFullMode.DropOldest,SingleWriter=true});
    }

    readonly object gate=new();
    Feed? active;
    public void Stop(){
        lock(gate){active?.Stop.Cancel();active=null;}
    }
    async Task Produce(Feed feed,StreamQuality quality)
    {
        var ct=feed.Stop.Token;
        try{
            await device.SendVideo(feed.Source,input=>Broadcast.ReadFragments(input,ct,
                (init,data)=>feed.Chunks.Writer.TryWrite((init,data))),ct,quality,silent:true);
        }catch(IrisUnavailableException e){feed.Chunks.Writer.TryComplete(e);}
        catch(Exception){ /* Report source-specific errors to the waiting viewer. */ }
        finally{
            feed.Chunks.Writer.TryComplete();
            lock(gate){
                if(active==feed)active=null;
                feed.Stop.Cancel();
                feed.Stop.Dispose();
            }
        }
    }
    public async Task<object> Handle(JsonElement request,CancellationToken ct)
    {
        var id=request.GetProperty("streamId").GetGuid();
        var action=request.GetProperty("action").GetString();
        bool start=action=="streamStart";
        Feed feed;
        lock(gate){
            ct.ThrowIfCancellationRequested();
            if(action=="streamStop"){
                if(active?.Id==id)Stop();
                return new{stopped=true};
            }
            if(start){
                var source=request.GetProperty("source").GetString()??"";
                if(!StreamQuality.ValidSource(source))throw new IOException(L10n.T("native.selectASource"));
                var quality=StreamQuality.Read(request.GetProperty("quality"));
                Stop();
                active=feed=new Feed(id,source,device.Lifetime);
                _=Task.Run(()=>Produce(feed,quality));
            }else if(active?.Id==id)feed=active;
            else throw new IOException(L10n.T("surface.streamStopped"));
            // Also stop the remote encoder if a page closes without sending streamStop.
            feed.Stop.CancelAfter(start?14000:8000);
        }
        try{
            var chunk=await feed.Chunks.Reader.ReadAsync(ct);
            return new{init=start?chunk.Init:null,codec=start?Broadcast.VideoCodec(chunk.Init):null,
                encoder=start?Broadcast.VideoEncoder(chunk.Init):null,data=chunk.Data};
        }catch(ChannelClosedException e){throw e.InnerException as IrisUnavailableException ?? new IOException(Session.SourceMessage(feed.Source));}
    }
}

internal sealed partial class DeviceTools
{
    Broadcast? feed;
#if !LINUX_DESKTOP
    Form? viewer;
    void CloseViewer()=>viewer?.Close();
#else
    LinuxBroadcast? viewer;
    void CloseViewer(){viewer?.Close();viewer=null;}
#endif
    public async Task<object> Share(string action,string source,StreamQuality? quality=null){
        if(action=="start"){
            if(feed?.Active==true)throw new IOException(L10n.T("native.alreadyStreaming"));
            if(!StreamQuality.ValidSource(source))throw new IOException(L10n.T("native.selectASource"));
            CloseViewer();
            feed=new(device,source,quality??new());
            await feed.Start();
        }
        if(action=="stop"){feed?.Stop();CloseViewer();feed=null;}
        if(action is "copy" or "viewer"){
            if(feed?.Active!=true)throw new IOException(L10n.T("native.startStreaming"));
            if(action=="copy")Clipboard.SetText(feed.Url);
#if LINUX_DESKTOP
            else (viewer??=new LinuxBroadcast(feed.Player)).Show();
#else
            else if(viewer!=null&&!viewer.IsDisposed)viewer.Activate();
            else{
                var active=feed;
                var browser=new WebView2{Dock=DockStyle.Fill};
                var window=new Form{Text=L10n.T("player.steamFrameBroadcast"),BackColor=Color.Black,Size=new Size(960,580),MinimumSize=new Size(400,270),StartPosition=FormStartPosition.CenterScreen};
                viewer=window;
                window.Controls.Add(browser);
                window.Show();
                try{
                    var env=await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null,Path.Combine(Profiles.Cache,"WebView"));
                    await browser.EnsureCoreWebView2Async(env);
                    browser.CoreWebView2.Settings.IsWebMessageEnabled=false;
                    browser.CoreWebView2.Settings.AreDevToolsEnabled=false;
                    browser.CoreWebView2.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=active.Player;
                    browser.CoreWebView2.NewWindowRequested+=(_,e)=>e.Handled=true;
                    browser.CoreWebView2.Navigate(active.Player);
                }catch{window.Close();throw;}
            }
#endif
        }
        return feed?.State()??new{active=false};
    }
}
