using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FrameControlCenter;

// Steam Frame exposes NCM and ADB as different functions of the same USB device.
// Only the NCM function is a route, and only while Windows routes its peer there.
internal sealed record FrameUsb(string State,string? Peer=null,string? Name=null)
{
    const string Hardware=@"USB\VID_28DE&PID_2460&MI_00";
    internal const string Host="10.86.200.234", Headset="10.86.200.233";
    static readonly IPAddress Target=IPAddress.Parse(Headset);

    internal static FrameUsb Detect(uint problem,string service,string? name,bool up,bool assigned,bool routed)
    {
        if(problem==22)return new("disabled");
        if(problem!=0||!service.Equals("UsbNcm",StringComparison.OrdinalIgnoreCase))return new("driver");
        if(!up||!assigned)return new("address");
        return routed?new("ready",Headset,name):new("conflict");
    }

    internal static FrameUsb Discover()
    {
        FrameUsb status=new("missing");
        try{
            foreach(var node in ValveAdapter.NetworkNodes(Hardware)){
                var nic=node.Nic;
                bool up=nic?.OperationalStatus==OperationalStatus.Up;
                var ip=up?nic!.GetIPProperties():null;
                bool assigned=ip?.UnicastAddresses.Any(a=>a.Address.ToString()==Host &&
                    (!OperatingSystem.IsWindows() || a.DuplicateAddressDetectionState==DuplicateAddressDetectionState.Preferred))==true;
                status=Detect(node.Problem,node.Service,nic?.Name,up,assigned,
                    assigned&&ValveAdapter.RoutesThrough(Target,ip!));
                if(status.Peer!=null)return status;
            }
        }catch(Exception e)when(e is NetworkInformationException or IOException or SocketException
            or UnauthorizedAccessException or System.Security.SecurityException){return new("unavailable");}
        return status;
    }

    internal static string Require()
    {
        var link=Discover();
        return link.Peer??throw new IOException(L10n.T("usb."+link.State));
    }

    internal static string? IfReachable(int port)
    {
        var peer=Discover().Peer;
        return peer!=null && ValveAdapter.Reachable(Host,peer,port).GetAwaiter().GetResult()?peer:null;
    }
}
