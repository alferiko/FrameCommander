using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal sealed class ValveTelemetry
{
    internal sealed record Snapshot(bool Present,bool Online,List<object[]> Metrics);
    sealed record Counters(string Interface,string Station,int Frequency,double Time,double? Active,
        double? Busy,double? Retry,double? Failed);
    Counters? previous;

    static double? Number(string text) => double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,
        out double value) && double.IsFinite(value)?value:null;
    static double? Field(string data,string key) =>
        Number(Regex.Match(data,@"(?m)^[ \t]*"+Regex.Escape(key)+@":[ \t]*(-?\d+(?:\.\d+)?)\b").Groups[1].Value);
    static double? Dbm(double? value)=>value is >=-127 and <0 ? value:null;
    static async Task<string> Passive(params string[] args)
    {
        try{return await LinuxNetwork.Run("iw",false,500,args).ConfigureAwait(false);}
        catch(IOException){return "";}
    }

    internal Snapshot Read(string? target,int previousInterval)
    {
        var metrics=new List<object[]>();
        var status=new Snapshot(false,false,metrics);
        try
        {
            var adapters=ValveAdapter.Discover();
            var device=adapters.FirstOrDefault(a=>a.Peer!=null && a.Peer==target)
                ?? adapters.FirstOrDefault(a=>a.Online) ?? adapters.FirstOrDefault();
            status=new(device!=null,device?.Online==true,metrics);
            if(device==null||!device.Online){previous=null;return status;}
            var name=device.Name;
            string info="",station="",survey="",link="";
            // Bound the wall time to one command timeout. Never rescan or request privileges.
            if(device.Supported && LinuxNetwork.ProgramPath("iw")!=null)
            {
                var data=Task.WhenAll(Passive("dev",name,"info"),Passive("dev",name,"station","dump"),
                    Passive("dev",name,"survey","dump"),Passive("dev",name,"link")).GetAwaiter().GetResult();
                info=data[0];station=data[1];survey=data[2];link=data[3];
            }
            Sample(metrics,device,info,station,survey,LinuxNetwork.ReadFile("/proc/net/wireless")??"",
                Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency,previousInterval,link);
        }
        catch(Exception){previous=null;} // Local diagnostics must not interrupt SSH monitoring.
        return status;
    }

    internal void Sample(List<object[]> metrics,ValveAdapter device,string info,string stations,string survey,
        string wireless,double now,int previousInterval,string link="")
    {
        void Add(string key,string unit,double? value,string source)
        {
            if(value is {} number)metrics.Add(["wifi.valve."+key,"Адаптер Valve",unit,Math.Round(number,3),
                "wifi","Linux · "+source+" · "+device.Name]);
        }
        var channel=Regex.Match(info,@"(?m)^[ \t]*channel \d+ \((\d+) MHz\)(?:, width: (\d+) MHz)?");
        int.TryParse(channel.Groups[1].Value,out int frequency);
        if(Field(link,"freq") is >0 and <100000 and double mhz&&frequency!=(int)mhz)
        {
            frequency=(int)mhz;
            Add("frequency","МГц",frequency,"iw link");
        }
        else if(frequency>0)
        {
            Add("frequency","МГц",frequency,"iw dev info");
            Add("width","МГц",Number(channel.Groups[2].Value),"iw dev info");
        }
        var peers=Regex.Matches(stations,@"(?m)^Station ([\da-fA-F:]+) ");
        var station=peers.Count==1?stations:"";
        var peer=peers.Count==1?peers[0].Groups[1].Value:"";
        var activeSurvey=Regex.Split(survey,@"(?m)^[ \t]*frequency:[ \t]*").Skip(1).FirstOrDefault(
            s=>s.StartsWith(frequency+" MHz ")&&s.Split('\n')[0].Contains("[in use]"))??"";
        var fallback=wireless.Split('\n').Select(l=>l.Trim()).FirstOrDefault(l=>l.StartsWith(device.Name+":",StringComparison.Ordinal));
        var columns=fallback?[(device.Name.Length+1)..].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        var signal=Dbm(Field(link,"signal"))??Dbm(Field(station,"signal"));
        var noise=Dbm(Field(activeSurvey,"noise"));
        var rssi=signal??(columns is {Length:>=4}?Dbm(Number(columns[2])):null);
        var floor=noise??(columns is {Length:>=4}?Dbm(Number(columns[3])):null);
        Add("signal","дБм",rssi,signal!=null?"iw":"/proc/net/wireless");
        Add("average","дБм",Dbm(Field(station,"signal avg")),"iw station dump");
        Add("noise","дБм",floor,noise!=null?"iw survey dump":"/proc/net/wireless");
        Add("snr","дБ",rssi-floor,"RSSI − noise");
        var rx=Field(link,"rx bitrate")??Field(station,"rx bitrate");
        var tx=Field(link,"tx bitrate")??Field(station,"tx bitrate");
        if(rx>0)Add("rx","Мбит/с",rx,"iw");
        if(tx>0)Add("tx","Мбит/с",tx,"iw");
        if(!(rx>0||tx>0)&&device.Speed>0)Add("rate","Мбит/с",device.Speed,"NetworkInterface.Speed");

        var old=previous;
        var current=new Counters(device.Id,peer,frequency,now,Field(activeSurvey,"channel active time"),
            Field(activeSurvey,"channel busy time"),Field(station,"tx retries"),Field(station,"tx failed"));
        previous=current;
        if(old==null||old.Interface!=current.Interface||old.Station!=peer||old.Frequency!=frequency)return;
        var elapsed=now-old.Time;
        if(elapsed<=0||elapsed>=Math.Max(8,previousInterval+5))return;
        var active=current.Active-old.Active;
        var busy=current.Busy-old.Busy;
        if(active>0&&busy>=0&&busy<=active)Add("busy","%",100*busy/active,"iw survey dump");
        if(current.Retry>=old.Retry)Add("retry","кадр/с",(current.Retry-old.Retry)/elapsed,"iw station dump");
        if(current.Failed>=old.Failed)Add("failed","кадр/с",(current.Failed-old.Failed)/elapsed,"iw station dump");
    }
}
