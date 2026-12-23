using System.Diagnostics;
#if !LINUX_DESKTOP
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
#endif
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace FrameControlCenter;

internal sealed partial class Session
{
    internal SshCommand PanelCommand(object request)=>ssh.CreateCommand(Python("vr_panel.py",JsonSerializer.Serialize(request)));
}

internal sealed class HeadsetVideo(Session device)
{
    readonly CancellationTokenSource stop=CancellationTokenSource.CreateLinkedTokenSource(device.Lifetime);
    readonly TaskCompletionSource started=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object writeLock=new();
    Stream? input;
    volatile string status=L10n.T("video.preparing"),error="",mode="";
    volatile int progress,position,duration,yaw,pitch,decoded;
    volatile bool playing,paused,done,pattern,black=false;
    public bool Active=>!done;
    public object State()=>new{active=Active,mode,status,error,progress,playing,duration,position,paused,yaw,pitch,pattern,decoded};
    public void Stop()=>stop.Cancel();
    public void Control(string key){
        if(key.Length!=1||!"pslrudc<>".Contains(key))throw new IOException(L10n.T("native.playbackCommandUnavailable"));
        lock(writeLock){
            if(input==null||!playing||mode=="desktop"||done)throw new IOException(L10n.T("native.startAVideoFirst"));
            input.WriteByte((byte)key[0]);
            input.Flush();
        }
    }
    public Task Start(string source,string path,int angle,string stereo,bool sound,string display,int fov,bool testPattern=false){
        mode=source;
        pattern=testPattern;
        _=Task.Run(()=>Run(path,angle,stereo,sound,display,fov));
        return started.Task;
    }
    async Task Run(string path,int angle,string stereo,bool sound,string display,int fov){
        var ct=stop.Token;
        try{
            using var video=mode=="upload"?new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read):null;
            var size=video?.Length??0;
#if LINUX_DESKTOP
            // The desktop portal can stay open while the user chooses a window.
            // Do not open anything on the headset until a local frame is ready.
            if(mode=="desktop")started.TrySetResult();
            using var screen=mode=="desktop"?await LinuxScreen.Start(pattern?"pattern":display,ct):null;
            ct.ThrowIfCancellationRequested();
#endif
            using var cmd=device.PanelCommand(new{source=mode,angle,stereo,sound,fov,size,pattern,remote=mode=="file"?path:""});
            var work=cmd.ExecuteAsync(ct);
            using var pipe=cmd.CreateInputStream();
            using var writes=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sending=Task.Run(async()=>{
                try{
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(15),writes.Token);
                    if(mode=="desktop"){
                        status=L10n.T("native.waitingForTheFirstFramesOn");
                        if(pattern)stop.CancelAfter(TimeSpan.FromSeconds(15));
#if LINUX_DESKTOP
                        await screen!.Send(pipe,()=>decoded,writes.Token);
#else
                        await SendDesktop(pipe,display,writes.Token);
#endif
                    }else{
                        if(video!=null){
                            status=L10n.T("native.transferringTemporaryCopyToHeadset");
                            byte[] buffer=new byte[128*1024];
                            int length;
                            while((length=await video.ReadAsync(buffer,writes.Token))>0){
                                await pipe.WriteAsync(buffer.AsMemory(0,length),writes.Token);
                                progress=(int)(video.Position*100L/size);
                            }
                            pipe.Flush();
                        }
                        status=L10n.T("native.openingVideo");
                        lock(writeLock)input=pipe;
                    }
                }catch(Exception)when(writes.IsCancellationRequested||work.IsCompleted){}
                catch(Exception e){
                    if(error=="")error=e is IOException?e.Message:e is TimeoutException?L10n.T("native.steamosDisplayDidNotRespond"):L10n.T("native.transferToHeadsetFailed");
                    stop.Cancel();
                }
            });
            started.TrySetResult();
            try{
                using var reader=new StreamReader(cmd.OutputStream,Encoding.UTF8);
                while(await reader.ReadLineAsync(ct) is { } line){
                    if(!line.StartsWith("FCC ",StringComparison.Ordinal))continue;
                    using var data=JsonDocument.Parse(line[4..]);
                    var message=data.RootElement;
                    if(message.TryGetProperty("error",out var failure)){error=CommanderLanguage.Current.Label(failure.GetString()!);break;}
                    if(message.TryGetProperty("duration",out var durationValue))duration=(int)durationValue.GetDouble();
                    if(message.TryGetProperty("paused",out var pause))paused=pause.GetBoolean();
                    if(message.TryGetProperty("ready",out _))ready.TrySetResult();
                    if(message.TryGetProperty("position",out var pos))position=pos.GetInt32();
                    if(message.TryGetProperty("yaw",out var x))yaw=x.GetInt32();
                    if(message.TryGetProperty("pitch",out var y))pitch=y.GetInt32();
                    if(message.TryGetProperty("playing",out var showing)&&showing.GetBoolean()){
                        if(mode=="desktop"){
                            if(!message.TryGetProperty("frames",out var frames)||frames.GetInt32()<=decoded)continue;
                            decoded=frames.GetInt32();
                            status=DesktopStatus(message,pattern,black);
                        }else status=paused?L10n.T("index.pause"):L10n.T("native.playingInSteamosWindow");
                        playing=true;
                    }
                    if(message.TryGetProperty("ended",out _)){status=L10n.T("native.playbackFinished");break;}
                }
            }finally{
                writes.Cancel();
                lock(writeLock)input=null;
                if(!work.IsCompleted&&(ct.IsCancellationRequested||error!=""))cmd.CancelAsync();
                await sending;
            }
            await work.WaitAsync(TimeSpan.FromSeconds(6),ct);
            if((cmd.ExitStatus!=0||!playing)&&error=="")error=L10n.T("native.couldNotOpenSteamosWindowCheck");
        }catch(Exception)when(ct.IsCancellationRequested){status=pattern?L10n.T("native.testComplete"):L10n.T("native.playbackStopped");}
#if LINUX_DESKTOP
        catch(LinuxScreen.CaptureError e){error=e.Message;}
#endif
        catch(Exception e){if(error=="")error=e is FileNotFoundException?L10n.T("native.videoFileMissing"):L10n.T("native.couldNotStartPlaybackCheckConnection");}
        finally{playing=false;done=true;started.TrySetResult();}
    }

    internal static string DesktopStatus(JsonElement message,bool pattern,bool black)
    {
        var title=pattern?L10n.T("native.colorBars"):L10n.T("video.pcScreen");
        var fps=message.GetProperty("fps").GetDouble();
        if(fps>0)title+=" " + L10n.T("native.00Fps", fps);
        if(black)return title+" " + L10n.T("native.windowsIsSendingBlackFramesCheck");
        if(message.GetProperty("gamescope").GetBoolean()){
            if(!message.GetProperty("registered").GetBoolean())
                return title+" " + L10n.T("native.gamingModeHasNotDetectedThe");
            if(message.GetProperty("focused").ValueKind==JsonValueKind.False)
                return title+" " + L10n.T("native.selectTheFrameCommanderWindowIn");
        }
        return title+" " + L10n.T("native.headsetReceivingFrames");
    }

#if !LINUX_DESKTOP
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window,IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dest,int x,int y,int w,int h,IntPtr src,int sx,int sy,uint flags);

    internal static bool CopyPixels(Graphics target,Rectangle bounds,IntPtr src)
    {
        const uint sourceCopy=0x00CC0020,captureBlt=0x40000000;
        var dst=target.GetHdc();
        try{return BitBlt(dst,0,0,bounds.Width,bounds.Height,src,bounds.Left,bounds.Top,sourceCopy|captureBlt);}
        finally{target.ReleaseHdc(dst);}
    }

    static void GrabDisplay(Graphics target,Rectangle bounds,bool includeLayered)
    {
        var src=includeLayered?GetDC(IntPtr.Zero):IntPtr.Zero;
        if(src!=IntPtr.Zero){
            try{if(CopyPixels(target,bounds,src))return;}
            finally{ReleaseDC(IntPtr.Zero,src);}
        }
        target.CopyFromScreen(bounds.Location,Point.Empty,bounds.Size,CopyPixelOperation.SourceCopy);
    }

    internal static bool IsBlack(Bitmap frame)
    {
        for(int y=15;y<frame.Height;y+=30)
            for(int x=20;x<frame.Width;x+=40)
                if((frame.GetPixel(x,y).ToArgb()&0xf8f8f8)!=0)return false;
        return true;
    }

    static readonly Color[] Bars=[Color.White,Color.Yellow,Color.Cyan,Color.Lime,Color.Magenta,Color.Red,Color.Blue,Color.Black];
    internal static void TestPicture(Graphics draw,int n)
    {
        for(int i=0;i<Bars.Length;i++){
            using var brush=new SolidBrush(Bars[i]);
            draw.FillRectangle(brush,i*160,0,160,720);
        }
        draw.FillRectangle(Brushes.Black,0,278,1280,164);
        using var font=new Font("Segoe UI",39,FontStyle.Bold);
        draw.DrawString(L10n.T("native.frameCommanderDisplayTest"),font,Brushes.White,110,319);
        draw.FillRectangle(Brushes.DeepSkyBlue,n*16%1200,420,80,10);
    }

    async Task SendDesktop(Stream pipe,string display,CancellationToken cancel)
    {
        // The diagnostic source has no access to the desktop.
        var bounds=pattern?new Rectangle(0,0,1280,720):
            Screen.AllScreens.FirstOrDefault(x=>x.DeviceName==display)?.Bounds??throw new IOException(L10n.T("native.selectedDisplayDisconnected"));
        using var desktop=pattern?null:new Bitmap(bounds.Width,bounds.Height,PixelFormat.Format32bppRgb);
        using var grab=desktop==null?null:Graphics.FromImage(desktop);
        using var frame=new Bitmap(1280,720,PixelFormat.Format24bppRgb);
        using var draw=Graphics.FromImage(frame);
        draw.InterpolationMode=InterpolationMode.Bilinear;
        draw.Clear(Color.Black);
        var scale=Math.Min(1280.0/bounds.Width,720.0/bounds.Height);
        int w=(int)(bounds.Width*scale),h=(int)(bounds.Height*scale);
        using var encoded=new MemoryStream();
        int sent=0,empty=0;
        bool includeLayered=true;
        long lastFeedback=Environment.TickCount64;
        int lastDecoded=0;
        while(!cancel.IsCancellationRequested){
            long before=Environment.TickCount64;
            if(lastDecoded!=decoded){lastDecoded=decoded;lastFeedback=before;}
            if(before-lastFeedback>13000)throw new IOException(L10n.T("native.headsetStoppedAcknowledgingFrames"));
            // Avoid queuing a backlog of stale desktop images on a slow link.
            if(sent-lastDecoded>=18){await Task.Delay(35,cancel);continue;}
            if(pattern)TestPicture(draw,sent);
            else{
                if(!Screen.AllScreens.Any(x=>x.DeviceName==display&&x.Bounds==bounds))throw new IOException(L10n.T("native.displayChangedRestartCasting"));
                GrabDisplay(grab!,bounds,includeLayered);
                grab!.Flush(FlushIntention.Sync);
                draw.DrawImage(desktop!,(1280-w)/2,(720-h)/2,w,h);
                draw.Flush(FlushIntention.Sync);
                if(sent%6==0){
                    empty=IsBlack(frame)?empty+1:0;
                    // Some drivers report success but return black. Switch paths
                    // after three empty samples and keep the first one that works.
                    if(empty>0&&empty%3==0)includeLayered=!includeLayered;
                    black=empty>3;
                }
            }
            encoded.SetLength(0);
            frame.Save(encoded,ImageFormat.Jpeg);
            await pipe.WriteAsync(encoded.GetBuffer().AsMemory(0,(int)encoded.Length),cancel);
            sent++;
            await Task.Delay((int)Math.Max(1,83-(Environment.TickCount64-before)),cancel);
        }
    }
#endif
}

internal sealed partial class DeviceTools
{
    HeadsetVideo? panelVideo;
    LocalViewer? localViewer;
    string? chosenVideo;
    static readonly string[] VideoTypes=[".mp4",".m4v",".mov",".webm",".mkv"];
#if !LINUX_DESKTOP
    static async Task<bool> Miracast(string action)
    {
        if(action!="receiver"){
            var page=action=="receiverSettings"?"ms-settings:project":"ms-settings:optionalfeatures";
            Process.Start(new ProcessStartInfo(page){UseShellExecute=true});
            return true;
        }
        // Only launch Microsoft's packaged receiver, never an app supplied by the page.
        const string pattern=@"^Microsoft\.(WirelessDisplay\.Connect|PPIProjection)_cw5n1h2txyewy![a-zA-Z0-9._-]+$";
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("Get-StartApps | Where-Object AppID -Match '"+pattern+"' | Select-Object -ExpandProperty AppID -First 1");
        using var search=Process.Start(start)??throw new IOException(L10n.T("native.couldNotCheckWindowsFeatures"));
        using var timeout=new CancellationTokenSource(6000);
        try{await search.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){
            if(!search.HasExited)search.Kill();
            throw new IOException(L10n.T("native.windowsDidNotRespondOpenProjection"));
        }
        var app=(await search.StandardOutput.ReadToEndAsync()).Trim();
        if(!Regex.IsMatch(app,pattern,RegexOptions.IgnoreCase))return false;
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){
            UseShellExecute=false,ArgumentList={@"shell:AppsFolder\"+app}
        });
        return true;
    }
#endif
    public object VideoState()=>localViewer is {Active:true} v
        ? new{active=true,mode=v.Mode,pcVr=true,status=L10n.T("native.playerOpenInPcBrowser")}
        : panelVideo?.State()??new{active=false};
    public async Task<object?> Video(MainForm owner,JsonElement d)
    {
        string Read(string k)=>d.TryGetProperty(k,out var val)?val.GetString()??"":"";
        var action=Read("action");
#if LINUX_DESKTOP
        if(action=="displays")return LinuxScreen.Displays();
        if(action=="pick"){
            var file=owner.ChooseFile(L10n.T("native.openPanoramicVideo"));
            if(file==null)return null;
            chosenVideo=file;
            return Path.GetFileName(chosenVideo);
        }
        if(action is "receiver" or "receiverSettings" or "receiverInstall")return await LinuxIntegrations.Miracast(action);
        if(action=="start" && Read("source")=="desktop" && !LinuxScreen.Displays().Any(x=>x.id==Read("display")))
            throw new IOException(L10n.T("native.displayChangedRestartCasting"));
#else
        if(action=="displays")return Screen.AllScreens.Select((screen,index)=>new{id=screen.DeviceName,
            name=L10n.T("native.display012", index+1, screen.Bounds.Width, screen.Bounds.Height)+(screen.Primary?" " + L10n.T("native.primary"):"")}).ToArray();
        if(action=="pick"){
            using var picker=new OpenFileDialog{Title=L10n.T("native.openPanoramicVideo"),Filter=L10n.T("tools.video")+ "|*.mp4;*.m4v;*.mov;*.webm;*.mkv"};
            if(picker.ShowDialog(owner)!=DialogResult.OK)return null;
            chosenVideo=picker.FileName;
            return Path.GetFileName(chosenVideo);
        }
        if(action is "receiver" or "receiverSettings" or "receiverInstall")return await Miracast(action);
#endif
        if(action=="chosen")return Path.GetFileName(chosenVideo);
        if(action=="stop"){panelVideo?.Stop();localViewer?.Stop();}
        if(action=="control")panelVideo?.Control(Read("key"));
        if(action is "start" or "web" or "pattern"){
            if(panelVideo?.Active==true||localViewer?.Active==true)throw new IOException(L10n.T("native.stopCurrentPlaybackFirst"));
            string source=Read("source"),stereo=Read("stereo");
            if(action=="pattern"&&source!="desktop")throw new IOException(L10n.T("native.testingIsOnlyAvailableForThe"));
            if(stereo is not ("sbs" or "tb" or "mono")||source is not ("desktop" or "file" or "upload"))throw new IOException(L10n.T("native.chooseAPlaybackFormat"));
            var angle=d.GetProperty("angle").GetInt32();
            var fov=d.GetProperty("fov").GetInt32();
            if(angle is not (180 or 360)||fov is <60 or >120)throw new IOException(L10n.T("native.checkImageSettings"));
            var path=source=="upload"?chosenVideo??"":Read("remote");
            if(source!="desktop"&&(!VideoTypes.Contains(Path.GetExtension(path).ToLowerInvariant())||
                source=="file"&&!path.StartsWith('/')))throw new IOException(L10n.T("native.chooseAVideoOnPcOr"));
            if(action=="web"){
                if(source=="file")throw new IOException(L10n.T("native.forPcVrChooseAFile"));
                if(source=="upload"&&!File.Exists(path))throw new IOException(L10n.T("native.videoFileMissing"));
                panelVideo=null;
                var viewer=new LocalViewer(source=="desktop"?null:path,angle,stereo,d.GetProperty("sound").GetBoolean(),fov);
                localViewer=viewer;
                try{
                    await viewer.Start();
                    if(viewer.Active)Process.Start(new ProcessStartInfo(viewer.Address){UseShellExecute=true});
                }catch{viewer.Stop();throw new IOException(L10n.T("native.couldNotOpenLocalPlayerIn"));}
                return VideoState();
            }
            panelVideo=new(device);
            await panelVideo.Start(source,path,angle,stereo,d.GetProperty("sound").GetBoolean(),Read("display"),fov,action=="pattern");
        }
        return VideoState();
    }
}
