using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal static class LinuxNetwork
{
    internal static string? ReadFile(string path)
    {
        try{return File.ReadAllText(path).Trim();}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
    }
    static DirectoryInfo? Resolve(string path)
    {
        try{return new DirectoryInfo(path).ResolveLinkTarget(true) as DirectoryInfo;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
    }
    internal static int? Phy(string name) =>
        int.TryParse(ReadFile("/sys/class/net/"+name+"/phy80211/index"),out var phy) && phy>=0 ? phy:null;

    static bool IsValve(string path,bool wireless) =>
        string.Equals(ReadFile(path+"/idVendor"),"28de",StringComparison.OrdinalIgnoreCase) &&
        ReadFile(path+"/idProduct")==(wireless?"2432":"2460");

    static bool? IsEnabled(string name)
    {
        var flags=ReadFile("/sys/class/net/"+name+"/flags");
        return flags?.StartsWith("0x")==true && uint.TryParse(flags.AsSpan(2),NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,out var mask) ? (mask&1)!=0 : null; // IFF_UP is independent of carrier.
    }
    internal static IEnumerable<ValveAdapter.NetworkNode> Nodes(bool wireless)
    {
        var bound=new HashSet<string>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(Resolve("/sys/class/net/"+nic.Name+"/device") is not {} function)continue;
            var parent=function.Parent;
            while(parent!=null&&!File.Exists(parent.FullName+"/idVendor"))parent=parent.Parent;
            if(parent==null||!IsValve(parent.FullName,wireless))continue;
            var driver=Resolve(function.FullName+"/driver")?.Name;
            if(!wireless && driver!="cdc_ncm")continue;
            bound.Add(parent.FullName);
            yield return new(function.FullName,nic.Id,wireless?driver??"":"UsbNcm",
                IsEnabled(nic.Name)==false?22u:0u,nic,null,driver);
        }
        // Distinguish a missing driver from an unplugged device, including USB-C with only ADB.
        const string bus="/sys/bus/usb/devices";
        if(!Directory.Exists(bus))yield break;
        foreach(var path in Directory.EnumerateDirectories(bus))
        {
            if(Path.GetFileName(path).Contains(':')||Resolve(path) is not {} usb||
               bound.Contains(usb.FullName)||!IsValve(usb.FullName,wireless))continue;
            yield return new(usb.FullName,"usb:"+usb.Name,"",28,null,null,null);
        }
    }
    internal static string? ProgramPath(string tool) =>
        new[]{"/usr/bin/","/usr/sbin/","/sbin/","/bin/"}.Select(dir=>dir+tool).FirstOrDefault(File.Exists);

    internal static async Task<string> Run(string tool,bool privileged,int timeout,params string[] args)
    {
        string message=L10n.T(tool=="iw"?"linux.iw":"linux.ipTools");
        var path=ProgramPath(tool)??throw new IOException(message);
        var start=new ProcessStartInfo(privileged?ProgramPath("pkexec")??throw new IOException(message):path)
            {UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        start.Environment["LC_ALL"]="C";
        if(privileged){start.ArgumentList.Add("--disable-internal-agent");start.ArgumentList.Add(path);}
        foreach(var arg in args)start.ArgumentList.Add(arg);
        try
        {
            using var process=Process.Start(start)??throw new IOException(message);
            using var limit=new CancellationTokenSource(timeout);
            try
            {
                var output=process.StandardOutput.ReadToEndAsync(limit.Token);
                var error=process.StandardError.ReadToEndAsync(limit.Token);
                await Task.WhenAll(output,error,process.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
                if(process.ExitCode!=0)throw new IOException(privileged?L10n.T("linux.linkError"):message);
                return await output.ConfigureAwait(false);
            }
            catch(OperationCanceledException)
            {
                try{process.Kill();}catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
                throw new IOException(L10n.T("linux.linkError"));
            }
        }
        catch(System.ComponentModel.Win32Exception ex){throw new IOException(message,ex);}
    }

    internal static async Task Control(ValveAdapter device,string action)
    {
        if(action is not ("restart" or "disable" or "enable"))
            throw new IOException(L10n.T("native.unknownAdapterCommand"));
        async Task Set(bool enabled)
        {
            var node=Nodes(true).SingleOrDefault(n=>n.Id==device.Id && n.Instance==device.Instance);
            if(node?.Nic==null||node.Nic.Name!=device.Name||!Regex.IsMatch(device.Name,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,14}\z"))
                throw new IOException(L10n.T("native.valveAdapterDisconnectedRefreshTheList"));
            await Run("ip",true,60000,"link","set","dev",device.Name,enabled?"up":"down");
            if(IsEnabled(device.Name)!=enabled)throw new IOException(L10n.T("linux.linkError"));
        }
        if(action!="enable")await Set(false);
        if(action!="disable")await Set(true);
    }
    internal static bool RoutesThrough(IPAddress peer,IPInterfaceProperties ip)
    {
        try
        {
            using var route=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            route.Connect(peer,22); // Kernel route lookup, no datagram is sent.
            return route.LocalEndPoint is IPEndPoint local && ip.UnicastAddresses.Any(a=>a.Address.Equals(local.Address));
        }
        catch(SocketException){return false;}
    }
}

internal static class ValveRadio
{
    public static string? Region()
    {
        var culture=CultureInfo.CurrentCulture;
        if(culture.IsNeutralCulture||culture.Name.Length==0)return null;
        try
        {
            var code=new RegionInfo(culture.Name).TwoLetterISORegionName;
            return Regex.IsMatch(code,@"\A[A-Z]{2}\z")&&code!="IV"?code:null;
        }
        catch(ArgumentException){return null;}
    }
    internal sealed record Domain(string Code,bool Managed);
    internal static Domain Parse(string output,int phy)
    {
        string? global=null;
        int? current=null;
        bool own=false;
        foreach(var line in output.Split('\n').Select(s=>s.Trim()))
        {
            if(line=="global"){current=null;continue;}
            if(line.StartsWith("phy#"))
            {
                current=int.TryParse(line[4..].Split(' ')[0],out int n)?n:-1;
                own|=current==phy;
                continue;
            }
            var match=Regex.Match(line,@"^country ([A-Z0-9]{2}):");
            if(!match.Success)continue;
            if(current==phy)return new(match.Groups[1].Value,true);
            if(current==null)global=match.Groups[1].Value;
        }
        if(!own&&global!=null)return new(global,false);
        throw new IOException(L10n.T("native.driverDidNotConfirmRegionData"));
    }

    public static async Task<Domain> Request(string id,bool apply,string? confirmed=null)
    {
        var link=ValveAdapter.Find(id);
        if(!link.Enabled || !link.Supported || LinuxNetwork.Phy(link.Name) is not int phy)
            throw new IOException(L10n.T("native.valveAdapterDisconnectedRefreshTheList"));
        async Task<Domain> Read()=>Parse(await LinuxNetwork.Run("iw",false,3000,"reg","get"),phy);
        var domain=await Read();
        if(!apply)return domain;
        if(domain.Managed)throw new IOException(L10n.T("linux.selfManaged"));
        if(Region() is not string country||confirmed!=country)
            throw new IOException(L10n.T("native.driverDidNotConfirmRegionData"));
        if(domain.Code==country)return domain;
        await LinuxNetwork.Run("iw",true,60000,"reg","set",country);
        for(int i=0;i<5;i++)
        {
            await Task.Delay(250);
            if(LinuxNetwork.Phy(link.Name)!=phy)break;
            domain=await Read();
            if(domain.Code==country)return domain;
        }
        throw new IOException(L10n.T("native.driverDidNotConfirmTheRegion"));
    }
}
