using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FrameControlCenter;

// Only query the USB interface identified by ValveAdapter. No network scans,
// location-dependent SSIDs, proprietary commands or changes to the driver.
internal sealed class ValveTelemetry
{
    const int RealtimeQuality=19, Statistics=0x10000101, Rssi=0x10000102;
    [DllImport("wlanapi.dll")]
    static extern uint WlanOpenHandle(uint version,nint reserved,out uint negotiated,out nint client);
    [DllImport("wlanapi.dll")]
    static extern uint WlanCloseHandle(nint client,nint reserved);
    [DllImport("wlanapi.dll")]
    static extern uint WlanQueryInterface(nint client,ref Guid id,int opcode,nint reserved,out uint size,out nint data,nint type);
    [DllImport("wlanapi.dll")]
    static extern void WlanFreeMemory(nint data);

    static int[] Query(nint client,Guid id,int opcode)
    {
        if(WlanQueryInterface(client,ref id,opcode,0,out var size,out var ptr,0)!=0 || ptr==0)return [];
        try{
            if(size>65536||size%4!=0)return [];
            var words=new int[size/4];
            Marshal.Copy(ptr,words,0,words.Length);
            return words;
        }finally{WlanFreeMemory(ptr);}
    }

    // wlanapi.h: three 64-bit counters, two WLAN_MAC_FRAME_STATISTICS (12 each),
    // DWORD dwNumberOfPhys + alignment, then 18 64-bit counters per PHY.
    internal static long[]? Counters(int[] words)
    {
        const int start=56, stride=36;
        if(words.Length<start||words[54]<1||words[54]>(words.Length-start)/stride)return null;
        var totals=new long[3];
        var counters=MemoryMarshal.Cast<int,long>(words.AsSpan(start));
        for(int i=0;i<words[54];i++){
            int phy=i*18;
            if(counters[phy+3]<0||counters[phy+2]<0||counters[phy+17]<0)return null;
            totals[0]+=counters[phy+3];  // frames sent after a retry
            totals[1]+=counters[phy+2];  // failed transmissions
            totals[2]+=counters[phy+17]; // FCS errors
        }
        return totals;
    }

    // The SDK calls this field ulChannelCenterFrequencyMhz, but the
    // WLAN_REALTIME_CONNECTION_QUALITY_LINK_INFO documentation specifies kHz.
    internal static int? FrequencyMHz(int raw) => raw switch {
        >=2300 and <=7200 => raw,
        >=2300000 and <=7200000 when raw%1000==0 => raw/1000,
        _ => null
    };

    long[]? previous;
    long timestamp;
    string? adapter;
    internal sealed record Snapshot(bool Present,bool Online,List<object[]> Metrics);
    internal Snapshot Read(string? target, int previousInterval=2)
    {
        var metrics=new List<object[]>();
        var status=new Snapshot(false,false,metrics);
        try{
            var devices=ValveAdapter.Discover();
            var device=devices.FirstOrDefault(d=>d.Peer!=null&&d.Peer==target)
                ??devices.FirstOrDefault(d=>d.Online)??devices.FirstOrDefault();
            status=new(device!=null,device?.Online==true,metrics);
            if(device==null||!device.Online||!Guid.TryParse(device.Id,out var id)||
                WlanOpenHandle(2,0,out _,out var client)!=0){previous=null;return status;}
            try{
                void Add(string key,string unit,double value,string source="WLAN_REALTIME_CONNECTION_QUALITY"){
                    metrics.Add(["wifi.valve."+key,"Адаптер Valve",unit,Math.Round(value,3),"wifi","Windows · "+source]);
                }
                var quality=Query(client,id,RealtimeQuality);
                if(quality.Length>=6){
                    if(quality[1] is >=0 and <=100)Add("quality","%",quality[1]);
                    if(quality[2]>0)Add("rx","Мбит/с",quality[2]/1000.0);
                    if(quality[3]>0)Add("tx","Мбит/с",quality[3]/1000.0);
                }else if(device.Speed>0)Add("rate","Мбит/с",device.Speed,"NetworkInterface.Speed");
                // Report per-link values only when the driver identifies a single link.
                if(quality.Length>=10&&quality[5]==1){
                    if(FrequencyMHz(quality[7]) is int mhz)Add("frequency","МГц",mhz);
                    if(quality[8] is 20 or 40 or 80 or 160 or 320)Add("width","МГц",quality[8]);
                    if(quality[9] is >=-127 and <0)Add("signal","дБм",quality[9]);
                }
                if(!metrics.Any(m=>(string)m[0]=="wifi.valve.signal")&&Query(client,id,Rssi) is [>=-127 and <0] strength)
                    Add("signal","дБм",strength[0],"wlan_intf_opcode_rssi");
                var current=Counters(Query(client,id,Statistics));
                var now=Stopwatch.GetTimestamp();
                var seconds=Stopwatch.GetElapsedTime(timestamp,now).TotalSeconds;
                if(current!=null&&previous!=null&&adapter==device.Id&&seconds>0&&seconds<Math.Max(8,previousInterval+5)){
                    string[] keys=["retry","failed","fcs"];
                    for(int i=0;i<keys.Length;i++)
                        if(current[i]>=previous[i])Add(keys[i],"кадр/с",(current[i]-previous[i])/seconds,"WLAN_PHY_FRAME_STATISTICS");
                }
                previous=current;
                timestamp=now;
                adapter=device.Id;
            }finally{WlanCloseHandle(client,0);}
        }catch(Exception){previous=null;} // Missing WLAN service must not interrupt SSH telemetry.
        return status;
    }
}
