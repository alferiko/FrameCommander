using System.Text.Json;

namespace FrameControlCenter;

internal sealed partial class MainForm
{
    internal sealed record Radio(string Name,bool Ap,string Ip,int? Channel,int? Frequency,int? Width);
    bool adapterBusy;
    volatile object? latestSample;
    object Attach(Session next){
        var old=session;
        var tools=utilities;
        CloseTerminals();
        pendingLaunch=null;
        BindLink(null);
        session=next;
        UpdateMonitoring();
        latestSample=null;
        catalog=null;
        utilities=new DeviceTools(next,remoteGate,customRoot,reason=>{
            if(session==next)Event("notice",reason);
        });
        utilities.MediaError=error=>diagnostics.Background("media",error);
        Event("mediaProgress",new DeviceTools.MediaProgress("idle"));
        utilities.MediaProgressChanged+=progress=>{
            if(shuttingDown||IsDisposed)return;
            BeginInvoke(()=>{
                if(session==next && !shuttingDown)Event("mediaProgress",progress);
            });
        };
        tools?.Dispose();
        if(old!=null)_=Task.Run(old.Dispose);
        _=utilities.StartSync();
        var radio=new ValveTelemetry();
        int previousInterval=2;
        _=Task.Run(()=>next.Monitor(
            sample=>{
                if(next!=session)return;
                var valve=radio.Read(next.Device.AddressHint??next.Device.Host,previousInterval);
                if(next!=session)return;
                int interval=sample.TryGetProperty("interval",out var seconds)?seconds.GetInt32():2;
                previousInterval=interval;
                var packet=new { info=sample.GetProperty("info"),metrics=sample.GetProperty("metrics"),valve,interval };
                var at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if(!shuttingDown && !IsDisposed) BeginInvoke(()=>{
                    if(next!=session || shuttingDown)return;
                    latestSample=new {at,packet};
                    Event("sample",packet);
                });
            },
            error=>{
                if(next!=session)return;
                var connected=next.Connected;
                if(!connected && !shuttingDown && !IsDisposed) BeginInvoke(()=>{
                    if(next==session)BindLink(null);
                });
                diagnostics.Background(connected?"monitor":"lost");
                Event(connected?"monitorError":"lost",error);
            }));
        return new{home=next.Home,profiles=profiles.ForUi(),layout=DisplayPreferences.Read(customRoot,next.Device)};
    }
    internal static Radio[] Radios(Session? device){
        if(device==null)return [];
        try{return device.Utility(new{action="radios"},timeout:10).Deserialize<Radio[]>(Json)??[];}
        catch(Exception){return [];}
    }
    async Task<object?> AdapterAction(string action,string id,string endpoint,string secret){
        var current=session;
        var connected=current?.Device.AddressHint??current?.Device.Host;
        if(action=="status"){
            var detected=Task.Run(ValveAdapter.Discover);
            var cable=Task.Run(FrameUsb.Discover);
            var rf=await Task.Run(()=>Radios(current));
            var list=await detected;
            return new{adapters=list,usb=await cable,radios=rf,connected,region=ValveRadio.Region()};
        }
        if(adapterBusy||connecting||LinkBusy||job!=null||pendingCopy!=null||editingFiles||removingGame||repairingGame||backingUp||consoleCommand!=null)
            throw new IOException(L10n.T("settings.busy"));
        adapterBusy=true;
        try{
            if(action is "restart" or "enable" or "disable" or "applyRegion" or "readRegion"){
                var link=ValveAdapter.Find(id);
                if(action=="readRegion")return await ValveRadio.Request(id,false);
                if(connected!=null&&connected==link.Peer)
                    throw new IOException(L10n.T("native.switchToHomeWiFiOr"));
#if LINUX_DESKTOP
                // Linux's regulatory hint is global and can drop a second Wi-Fi interface too.
                if(action=="applyRegion"){
                    if(current!=null&&connected!=FrameUsb.Headset)throw new IOException(L10n.T("linux.regionDisconnect"));
                    return await ValveRadio.Request(id,true,endpoint);
                }
#else
                if(action=="applyRegion")return await ValveRadio.Request(id,true);
#endif
                await link.Control(action);
                return true;
            }
            if(action is not ("direct" or "wifi" or "usb"))throw new IOException(L10n.T("native.unknownConnectionMode"));
            if(current!=null&&endpoint!=current.Device.Endpoint)
                throw new IOException(L10n.T("native.anotherProfileWasSelectedRefreshThe"));
            connecting=true;
            await remoteGate.WaitAsync();
            try{
                if(shuttingDown||current!=session)throw new IOException(L10n.T("native.connectionChanged"));
                // USB and Valve are resolved locally just before opening SSH.
                // Wi-Fi can be reached from either one, without a dongle in the PC.
                string? address=null;
                if(action=="wifi"){
                    var radios=await Task.Run(()=>Radios(current));
                    address=radios.FirstOrDefault(r=>!r.Ap&&r.Ip!=connected&&r.Ip!=FrameUsb.Headset)?.Ip??
                        throw new IOException(L10n.T("native.connectYourHeadsetToYourHome"));
                }
                var next=await Task.Run(()=>profiles.ChangeLink(endpoint,address,action=="direct"?id:null,secret,action=="usb"));
                if(shuttingDown){next.Dispose();return null;}
                return Attach(next);
            }
            finally{remoteGate.Release();connecting=false;}
        }finally{adapterBusy=false;}
    }
}
