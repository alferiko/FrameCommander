using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FrameControlCenter;

internal sealed class PhoneAccess(Session device):IDisposable
{
    readonly ScreenPreview preview=new(device);
    readonly SemaphoreSlim lifecycle=new(1,1);
    readonly object pairing=new();
    WebApplication? app;
    X509Certificate2? cert;
    IPAddress? peer;
    string code="",secret="",url="";
    int attempts;
    DateTime expiry;
    readonly CancellationTokenSource stop=new();
    static (IPAddress,int) Local(IPAddress headset)
    {
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up))
        foreach(var addr in nic.GetIPProperties().UnicastAddresses){
            if(addr.Address.AddressFamily!=AddressFamily.InterNetwork||addr.PrefixLength<8||addr.PrefixLength>30)continue;
            var bytes=addr.Address.GetAddressBytes();
            if(!(bytes[0]==10||bytes[0]==172&&bytes[1] is >=16 and <=31||bytes[0]==192&&bytes[1]==168))continue;
            if(new System.Net.IPNetwork(addr.Address.MapToIPv4().GetNetworkAddress(addr.IPv4Mask),addr.PrefixLength).Contains(headset))return(addr.Address,addr.PrefixLength);
        }
        throw new IOException(L10n.T("native.connectPhonePcAndHeadsetTo"));
    }
    public async Task<JsonElement> Manage(string action,IPAddress? bindAddress=null)
    {
        await lifecycle.WaitAsync(stop.Token);
        try{
            if(action=="stop"||action=="start"||DateTime.UtcNow>=expiry)await Close();
            if(action=="start"){
                var (ip,bits)=bindAddress!=null?(bindAddress,32):Local(IPAddress.Parse(device.Device.AddressHint??device.Device.Host));
                using var rsa=RSA.Create(2048);
                var request=new CertificateRequest("CN=Frame Commander",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                var alt=new SubjectAlternativeNameBuilder();alt.AddIpAddress(ip);request.CertificateExtensions.Add(alt.Build());
                using var source=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3),DateTimeOffset.UtcNow.AddHours(1));
                cert=new X509Certificate2(source.Export(X509ContentType.Pfx));
                var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(k=>{
                    k.AddServerHeader=false;
                    k.Limits.MaxRequestBodySize=65536;
                    k.Limits.MaxConcurrentConnections=12;
                    k.Listen(ip,0,listen=>listen.UseHttps(cert));
                });
                var web=builder.Build();
                app=web;
                var network=new System.Net.IPNetwork(ip.GetNetworkAddress(bits),bits);
                code=RandomNumberGenerator.GetInt32(10000000,100000000).ToString();
                secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                peer=null;attempts=0;expiry=DateTime.UtcNow.AddMinutes(2);
                web.Run(context=>Handle(context,web,network));
                await web.StartAsync(stop.Token);
                url=web.Urls.Single().TrimEnd('/');
                _=Expire(web);
            }
            lock(pairing)return JsonSerializer.SerializeToElement(new{active=app!=null,url,code,peer=peer?.ToString(),
                seconds=Math.Max(0,(int)(expiry-DateTime.UtcNow).TotalSeconds),fingerprint=cert?.GetCertHashString(HashAlgorithmName.SHA256)});
        }finally{lifecycle.Release();}
    }
    async Task Expire(WebApplication instance)
    {
        try{
            while(instance==app){
                await Task.Delay(1500,stop.Token);
                if(instance==app&&DateTime.UtcNow>=expiry)await Manage("state");
            }
        }catch(OperationCanceledException){}
    }
    async Task Handle(HttpContext c, WebApplication instance,System.Net.IPNetwork network)
    {
        var request=c.Request;
        var response=c.Response;
        var remote=c.Connection.RemoteIpAddress;
        response.Headers.CacheControl="no-store";
        response.Headers.ContentSecurityPolicy="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:; media-src blob:; connect-src 'self'; frame-ancestors 'none'";
        if(remote==null||!network.Contains(remote)||instance!=app||"https://"+request.Host!=url||
           request.Headers.Origin.Count>0&&request.Headers.Origin!=url||DateTime.UtcNow>=expiry){
            response.StatusCode=403;return;
        }
        if(request.Path=="/"&&request.Method=="GET"){
            response.ContentType="text/html; charset=utf-8";
            await response.WriteAsync(CommanderLanguage.Current.Page(Resources.Read("phone.html")).Replace("/*SHARED_INPUT*/",Resources.Read("surface.js")));return;
        }
        if(request.Path=="/pair"&&request.Method=="POST"){
            var payload=await request.ReadFromJsonAsync<JsonElement>();
            string token;
            lock(pairing){
                if(peer!=null||++attempts>8||!payload.TryGetProperty("code",out var field)||field.GetString()!=code||instance!=app||DateTime.UtcNow>=expiry){
                    response.StatusCode=403;return;
                }
                peer=remote;code="";expiry=DateTime.UtcNow.AddMinutes(30);token=secret;
            }
            await response.WriteAsJsonAsync(new{token});return;
        }
        lock(pairing)if(!remote.Equals(peer)||request.Headers["X-Frame-UI"]!=secret||instance!=app){
            response.StatusCode=403;return;
        }
        if(request.Path!="/api/input"){response.StatusCode=403;return;}
        if(request.Method=="GET"){await response.WriteAsJsonAsync(new{ready=true});return;}
        if(request.Method!="POST"){response.StatusCode=405;return;}
        try{
            var payload=await request.ReadFromJsonAsync<JsonElement>();
            var action=payload.GetProperty("action").GetString();
            if(action=="screen")await response.WriteAsJsonAsync(await device.FramePacket(payload.GetProperty("source").GetString()!,c.RequestAborted));
            else if(action is "streamStart" or "streamNext" or "streamStop")
                await response.WriteAsJsonAsync(await preview.Handle(payload,c.RequestAborted));
            else if(action=="sources")await response.WriteAsJsonAsync(await Task.Run(()=>device.Utility(payload,"screen.py",10)));
            else if(action is "key" or "type" or "pointer" or "read" or "write")
                await response.WriteAsJsonAsync(await Task.Run(()=>device.Utility(payload,"input.py",65)));
            else response.StatusCode=403;
        }catch(Exception){if(!response.HasStarted)response.StatusCode=400;}
    }
    async Task Close()
    {
        var old=app;app=null;secret=code="";peer=null;
        preview.Stop();
        if(old!=null)await old.DisposeAsync();
        cert?.Dispose();cert=null;
    }
    public void Dispose(){stop.Cancel();_=Close();}
}
internal static class AddressMask
{
    public static IPAddress GetNetworkAddress(this IPAddress ip,IPAddress mask)=>new(ip.GetAddressBytes().Zip(mask.GetAddressBytes(),(a,b)=>(byte)(a&b)).ToArray());
    public static IPAddress GetNetworkAddress(this IPAddress ip,int bits)=>ip.GetNetworkAddress(new IPAddress(Enumerable.Range(0,4)
        .Select(i=>(byte)(255<<(8-Math.Clamp(bits-8*i,0,8)))).ToArray()));
}
