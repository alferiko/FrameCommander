using Microsoft.Win32;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace FrameControlCenter;

internal sealed record ValveAdapter(
    string Id,string Name,string Model,string Driver,bool Enabled,bool Online,uint Problem,
    string? Local,string? Peer,long Speed,bool Supported,[property:JsonIgnore]string Instance)
{
    internal const string Usb=@"USB\VID_28DE&PID_2432";
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    static extern uint CM_Locate_DevNodeW(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll")]
    static extern uint CM_Get_DevNode_Status(out uint flags,out uint problem,uint node,uint reserved);
    [DllImport("iphlpapi.dll")]
    static extern uint GetBestInterface(uint address,out uint index);
    internal static IPAddress? AccessPoint(IPAddress local,int prefix){
        if(local.AddressFamily!=AddressFamily.InterNetwork || prefix is <16 or >30)return null;
        var bytes=local.GetAddressBytes();
        if(!(bytes[0]==10||bytes[0]==192&&bytes[1]==168||bytes[0]==172&&bytes[1] is >=16 and <=31))return null;
        var mask=(uint.MaxValue<<(32-prefix));
        var host=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes);
        var target=(host&mask)+1;
        if(target==host)return null;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes,target);
        return new IPAddress(bytes);
    }
    // Match the present PnP device to its own interface GUID. Friendly names
    // also occur on stale interfaces and on Windows network filter drivers.
    internal sealed record NetworkNode(string Instance,string Id,string Service,uint Problem,
        NetworkInterface? Nic,string? Description,string? Version);
    internal static IEnumerable<NetworkNode> NetworkNodes(string hardware)
    {
#if LINUX_DESKTOP
        return LinuxNetwork.Nodes(hardware==Usb);
#else
        using var root=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\"+hardware);
        if(root==null)yield break;
        NetworkInterface[]? interfaces=null;
        foreach(var key in root.GetSubKeyNames()){
            string instance=hardware+@"\"+key;
            if(CM_Locate_DevNodeW(out var node,instance,0)!=0 ||
                CM_Get_DevNode_Status(out _,out var problem,node,0)!=0)continue;
            using var entry=root.OpenSubKey(key);
            var service=entry?.GetValue("Service") as string;
            var driver=entry?.GetValue("Driver") as string;
            using var config=driver==null?null:Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\"+driver);
            var id=config?.GetValue("NetCfgInstanceId")?.ToString()??"";
            interfaces??=NetworkInterface.GetAllNetworkInterfaces();
            var nic=interfaces.FirstOrDefault(n=>n.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
            yield return new(instance,id.Length>0?id:node.ToString(),service??"",problem,nic,
                config?.GetValue("DriverDesc") as string,config?.GetValue("DriverVersion") as string);
        }
#endif
    }
    internal static bool RoutesThrough(IPAddress peer,IPInterfaceProperties ip) =>
#if LINUX_DESKTOP
        LinuxNetwork.RoutesThrough(peer,ip);
#else
        GetBestInterface(BitConverter.ToUInt32(peer.GetAddressBytes()),out var index)==0 &&
        index==ip.GetIPv4Properties().Index;
#endif

    public static List<ValveAdapter> Discover()
    {
        var devices=new List<ValveAdapter>();
        foreach(var (instance,id,service,problem,nic,description,version) in NetworkNodes(Usb)){
            string? local=null,peer=null;
            bool up=nic?.OperationalStatus==OperationalStatus.Up;
            if(up&&nic!=null){
                try{
                    var ip=nic.GetIPProperties();
                    foreach(var addr in ip.UnicastAddresses){
                        var gateway=AccessPoint(addr.Address,addr.PrefixLength);
                        if(gateway==null)continue;
                        local=addr.Address.ToString();
                        if(RoutesThrough(gateway,ip))peer=gateway.ToString();
                        break;
                    }
                }catch(NetworkInformationException){}
            }
#if LINUX_DESKTOP
            bool supported=nic!=null && LinuxNetwork.Phy(nic.Name)!=null;
            long speed=0;
            try{if(up)speed=Math.Max(0,nic!.Speed/1000000);}
            catch(Exception e) when(e is NetworkInformationException or IOException or PlatformNotSupportedException){}
#else
            bool supported=service=="rtwlanuval"&&Guid.TryParse(id,out _);
            long speed=up?Math.Max(0,nic!.Speed/1000000):0;
#endif
            devices.Add(new(id,nic?.Name??"Steam Frame",
                description??L10n.T("native.valveWirelessAdapter"),
                version??L10n.T("native.notInstalled"),problem!=22,up,problem,local,peer,
                speed,supported,instance));
        }
        return devices;
    }
    public static ValveAdapter Find(string id)=>Discover().SingleOrDefault(a=>a.Id==id)??
        throw new IOException(L10n.T("native.valveAdapterDisconnectedRefreshTheList"));
    public Task<bool> Reachable(int port)=>Reachable(Local,Peer,port);
    internal static async Task<bool> Reachable(string? local,string? peer,int port){
        if(peer==null||local==null)return false;
        try{
            using var timeout=new CancellationTokenSource(1700);
            using var socket=new TcpClient(new IPEndPoint(IPAddress.Parse(local),0));
            await socket.ConnectAsync(IPAddress.Parse(peer),port,timeout.Token);
            return socket.Connected;
        }catch(Exception e)when(e is SocketException or OperationCanceledException){return false;}
    }
#if LINUX_DESKTOP
    public Task Control(string action) => LinuxNetwork.Control(this,action);
#else
    public async Task Control(string action){
        var verb=action switch {
            "restart"=>"/restart-device","enable"=>"/enable-device","disable"=>"/disable-device",
            _=>throw new IOException(L10n.T("native.unknownAdapterCommand"))};
        var tool=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe")){
            UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
        tool.ArgumentList.Add(verb);tool.ArgumentList.Add(Instance);
        int code=await Run(tool);
        if(code!=0)throw new IOException(L10n.T("native.windowsDidNotConfirmAdapterStatus") + " "+code+".");
    }
    internal static async Task<int> Run(ProcessStartInfo tool){
        try{
            using var process=Process.Start(tool)??throw new IOException(L10n.T("native.actionFailed"));
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            return process.ExitCode;
        }catch(System.ComponentModel.Win32Exception e)when(e.NativeErrorCode==1223){
            throw new IOException(L10n.T("native.windowsConfirmationCanceled"));
        }catch(TimeoutException){throw new IOException(L10n.T("native.windowsResponseTimedOutRefreshStatus"));}
    }
#endif
}
