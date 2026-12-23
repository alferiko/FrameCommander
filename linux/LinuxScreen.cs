using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FrameControlCenter;

// GTK owns the monitor list. Inspect it only on the UI thread, not in the
// background producer. On Wayland the portal owns selection and authorization.
internal sealed class LinuxScreen : IDisposable
{
    const string Gdk="libgdk-3.so.0";
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int x,y,width,height; }
    [DllImport(Gdk)] static extern nint gdk_display_get_default();
    [DllImport(Gdk)] static extern int gdk_display_get_n_monitors(nint display);
    [DllImport(Gdk)] static extern nint gdk_display_get_monitor(nint display,int index);
    [DllImport(Gdk)] static extern void gdk_monitor_get_geometry(nint monitor,out Bounds bounds);
    [DllImport(Gdk)] static extern int gdk_monitor_get_scale_factor(nint monitor);
    [DllImport(Gdk)] static extern int gdk_monitor_is_primary(nint monitor);

    internal record Monitor(string id,string name);
    internal static List<Monitor> Displays()
    {
        if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")=="wayland")
            return [new("portal",L10n.T("linux.portal"))];
        var display=gdk_display_get_default();
        List<Monitor> result=[];
        for(int i=0;display!=0 && i<gdk_display_get_n_monitors(display);i++)
        {
            var monitor=gdk_display_get_monitor(display,i);
            if(monitor==0)continue;
            gdk_monitor_get_geometry(monitor,out var rect);
            int scale=gdk_monitor_get_scale_factor(monitor);
            int width=rect.width*scale,height=rect.height*scale;
            string id=FormattableString.Invariant($"x11:{rect.x*scale}:{rect.y*scale}:{width}:{height}");
            var title=L10n.T("native.display012",i+1,width,height);
            if(gdk_monitor_is_primary(monitor)!=0)title+=" "+L10n.T("native.primary");
            result.Add(new(id,title));
        }
        if(result.Count==0)throw new IOException(L10n.T("linux.display"));
        return result;
    }

    internal sealed class CaptureError(string key) : IOException(L10n.T(key)) {}
    readonly Process process;
    readonly Stream frames;
    readonly byte[] header=new byte[4];
    byte[] jpeg=[];
    int pending;
    LinuxScreen(Process child)
    {
        process=child;
        frames=child.StandardOutput.BaseStream;
    }

    internal static async Task<LinuxScreen> Start(string source,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        LinuxScreen? screen=null;
        try
        {
            var start=new ProcessStartInfo("/usr/bin/python3")
            {
                UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,
                ArgumentList={"-I","-B","-c",Resources.Read("capture.py"),source}
            };
            var child=Process.Start(start)??throw new CaptureError("linux.capture");
            screen=new LinuxScreen(child);
            // Never forward diagnostic text from system plugins to the WebView.
            child.BeginErrorReadLine();
            await screen.ReadFrame(source=="portal"?120:20,cancel);
            return screen;
        }
        catch(Exception e)
        {
            screen?.Dispose();
            cancel.ThrowIfCancellationRequested();
            if(e is CaptureError)throw;
            throw new CaptureError("linux.capture");
        }
    }

    // The local framing prefix is not part of the MJPEG stream on the wire.
    async Task ReadFrame(int seconds,CancellationToken cancel)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var interrupt=limit.Token.Register(Stop);
        try
        {
            await frames.ReadExactlyAsync(header,limit.Token);
            int size=BinaryPrimitives.ReadInt32LittleEndian(header);
            if(size is <4 or >4*1024*1024)throw new InvalidDataException();
            if(jpeg.Length<size)jpeg=new byte[Math.Max(size,256*1024)];
            await frames.ReadExactlyAsync(jpeg.AsMemory(0,size),limit.Token);
            if(jpeg[0]!=255||jpeg[1]!=216||jpeg[size-2]!=255||jpeg[size-1]!=217)
                throw new InvalidDataException();
            pending=size;
        }
        catch(Exception e)when(e is IOException or OperationCanceledException or InvalidDataException)
        {
            cancel.ThrowIfCancellationRequested();
            int exit=process.WaitForExit(500)?process.ExitCode:-1;
            throw new CaptureError(exit switch
            {
                10=>"linux.portalCancelled",
                11=>"linux.pipewire",
                12=>"native.displayChangedRestartCasting",
                _=>"linux.capture"
            });
        }
    }

    internal async Task WriteFrame(Stream pipe,CancellationToken cancel)
    {
        if(pending==0)await ReadFrame(10,cancel);
        await pipe.WriteAsync(jpeg.AsMemory(0,pending),cancel);
        pending=0;
    }

    internal async Task Send(Stream pipe,Func<int> decoded,CancellationToken cancel)
    {
        int sent=0,lastDecoded=0;
        long lastFeedback=Environment.TickCount64;
        while(true)
        {
            cancel.ThrowIfCancellationRequested();
            int count=decoded();
            if(count!=lastDecoded){lastDecoded=count;lastFeedback=Environment.TickCount64;}
            if(Environment.TickCount64-lastFeedback>13000)
                throw new IOException(L10n.T("native.headsetStoppedAcknowledgingFrames"));
            if(sent-lastDecoded>=18){await Task.Delay(35,cancel);continue;}
            await WriteFrame(pipe,cancel);
            sent++;
        }
    }

    void Stop()
    {
        try{if(!process.HasExited)process.Kill();}
        catch(InvalidOperationException){}
    }
    public void Dispose()
    {
        Stop();
        process.WaitForExit(1000);
        process.Dispose();
    }
}
