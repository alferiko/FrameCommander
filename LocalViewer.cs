using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FrameControlCenter;

// PC VR is a regular browser WebXR application. No native driver, direct
// compositor access or script execution in the headset's browser is required.
internal sealed class LocalViewer
{
    readonly CancellationTokenSource stop=new();
    readonly string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    readonly WebApplication web;
    long access=Environment.TickCount64;
    string origin="";
    public string Address=>origin+"/"+token+"/";
    public bool Active=>!stop.IsCancellationRequested;
    public string Mode{get;}
    public LocalViewer(string? file,int angle,string stereo,bool sound,int fov){
        Mode=file==null?"desktop":"upload";
        var config=JsonSerializer.Serialize(new{desktop=file==null,angle,stereo,sound,fov});
        var page=CommanderLanguage.Current.Page(Resources.Read("immersive.html")).Replace("/*CONFIG*/null",config);
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>{
            k.AddServerHeader=false;k.Limits.MaxConcurrentConnections=12;k.Limits.MaxRequestBodySize=0;
            k.Listen(IPAddress.Loopback,0);
        });
        web=builder.Build();
        web.Run(async h=>{
            var r=h.Request;
            var res=h.Response;
            if(!Active||r.Host.Host!="127.0.0.1"||"http://"+r.Host.Value!=origin||
               r.Method is not ("GET" or "HEAD")||
               (r.Headers.Origin.Count>0&&r.Headers.Origin.ToString()!=origin)||
               r.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site"){
                res.StatusCode=404;
                return;
            }
            res.Headers.CacheControl="no-store";
            res.Headers["X-Content-Type-Options"]="nosniff";
            res.Headers["Referrer-Policy"]="no-referrer";
            res.Headers["Cross-Origin-Resource-Policy"]="same-origin";
            res.Headers["Content-Security-Policy"]="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; media-src 'self' blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            if(r.Path=="/"+token+"/"){
                res.ContentType="text/html; charset=utf-8";
                await res.WriteAsync(page);
            }else if(r.Path=="/"+token+"/alive"){
                res.ContentType="text/event-stream";
                using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,h.RequestAborted);
                try{
                    while(!lifetime.IsCancellationRequested){
                        Interlocked.Exchange(ref access,Environment.TickCount64);
                        await res.WriteAsync("data: live\n\n",lifetime.Token);
                        await res.Body.FlushAsync(lifetime.Token);
                        await Task.Delay(4000,lifetime.Token);
                    }
                }catch(OperationCanceledException){}
                finally{Stop();}
            }else if(r.Path=="/"+token+"/video"&&file!=null){
                var mime=Path.GetExtension(file).ToLowerInvariant() switch{
                    ".webm"=>"video/webm",".mkv"=>"video/x-matroska",".mov"=>"video/quicktime",_=>"video/mp4"
                };
                using var abort=stop.Token.Register(h.Abort);
                await Results.File(file,mime,enableRangeProcessing:true).ExecuteAsync(h);
            }else res.StatusCode=404;
        });
    }

    public async Task Start(){
        try{
            await web.StartAsync(stop.Token);
            origin=web.Urls.Single().TrimEnd('/');
            _=Lifetime();
        }catch{Stop();await web.DisposeAsync();throw;}
    }
    public void Stop()=>stop.Cancel();
    async Task Lifetime(){
        try{
            while(Environment.TickCount64-Interlocked.Read(ref access)<120000)await Task.Delay(5000,stop.Token);
        }catch(OperationCanceledException){}
        finally{
            Stop();
            using var timeout=new CancellationTokenSource(2500);
            try{await web.StopAsync(timeout.Token);}catch(OperationCanceledException){}
            await web.DisposeAsync();
        }
    }
}
