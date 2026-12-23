using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

// Realtek 8832CU for Valve only. The radio configuration is volatile. No changes
// to the Windows region, system services, SteamOS, drivers or firmware.
internal static class ValveRadio
{
    const uint Country=0xff81521f,Command=0xff818040,Done=0xff818041,Result=0xff818042;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern int GetUserDefaultGeoName(StringBuilder text,int count);
    [DllImport("wlanapi.dll")]
    static extern uint WlanOpenHandle(uint ver,IntPtr reserved,out uint negotiated,out IntPtr client);
    [DllImport("wlanapi.dll")]
    static extern uint WlanCloseHandle(IntPtr client,IntPtr reserved);
    [DllImport("wlanapi.dll")]
    static extern uint WlanIhvControl(IntPtr client,ref Guid instance,int target,uint length,byte[] buffer,
        uint capacity,[In,Out]byte[] reply,out uint returned);
    public static string? Region(){
        var name=new StringBuilder(16);
        return GetUserDefaultGeoName(name,name.Capacity)>0&&Regex.IsMatch(name.ToString(),"^[A-Z]{2}$")?name.ToString():null;
    }
    static void Check(uint error){
        if(error!=0)throw new Win32Exception((int)error);
    }
    internal static byte[] Packet(uint oid,byte[] body){
        var packet=new byte[40+body.Length];
        uint size=(uint)body.Length;
        uint[] header=[size+36,0x814ce000,4,1,7,size+40,oid,size+24,size+24,size];
        Buffer.BlockCopy(header,0,packet,0,40);
        body.CopyTo(packet,40);
        return packet;
    }
    internal static byte[] Parse(byte[] request,byte[] reply,uint returned){
        if(returned<40||returned>reply.Length||!request.AsSpan(0,28).SequenceEqual(reply.AsSpan(0,28))||
            BitConverter.ToUInt32(reply,32)!=0)throw new InvalidDataException();
        var count=BitConverter.ToUInt32(reply,28);
        if(count>returned-40||count>BitConverter.ToUInt32(reply,36))throw new InvalidDataException();
        return reply.AsSpan(40,(int)count).ToArray();
    }
    internal static string ReadOrApply(string id,string? apply){
        var adapter=ValveAdapter.Find(id);
        if(!adapter.Supported||!adapter.Enabled||!Guid.TryParse(adapter.Id,out var guid))
            throw new IOException(L10n.T("native.regionSettingsRequireTheActiveRealtek"));
        if(apply!=null&&(apply!=Region()||!Regex.IsMatch(apply,"^[A-Z]{2}$")))throw new InvalidDataException();
        using var access=new Mutex(true,@"Global\SteamFrameLabOriginalDriverDiagnosticV1",out var created);
        if(!created)throw new IOException(L10n.T("native.closeOtherAdapterDiagnosticTools"));
        Check(WlanOpenHandle(2,IntPtr.Zero,out _,out var wlan));
        try{
            byte[] Request(uint op,byte[]? data=null){
                var request=Packet(op,data??new byte[300]);
                var reply=request.ToArray();
                Check(WlanIhvControl(wlan,ref guid,1,(uint)request.Length,request,(uint)reply.Length,reply,out var length));
                return Parse(request,reply,length);
            }
            string Current(){
                var value=Request(Country);
                if(value.Length!=2)throw new InvalidDataException();
                var country=Encoding.ASCII.GetString(value);
                if(country=="\0\0")return "00";
                return Regex.IsMatch(country,"^[A-Z0-9]{2}$")?country:throw new InvalidDataException();
            }
            var before=Current();
            if(apply==null||before==apply)return before;
            var payload=new byte[336];
            payload[8]=29;payload[12]=3;
            "67"u8.CopyTo(payload.AsSpan(16));
            Encoding.ASCII.GetBytes(apply).CopyTo(payload,32);
            _=Request(Done);
            _=Request(Command,payload);
            for(int i=0;i<30;i++){
                Thread.Sleep(100);
                var state=Request(Done);
                if(state.Length!=4)throw new InvalidDataException();
                if(BitConverter.ToUInt32(state)==0)continue;
                for(int j=0;j<64;j++){
                    var chunk=Request(Result);
                    if(chunk.Length is <16 or >216||BitConverter.ToUInt32(chunk,12)!=chunk.Length-16)
                        throw new InvalidDataException();
                    if(BitConverter.ToUInt32(chunk,4)==0)break;
                }
                return Current();
            }
            throw new TimeoutException();
        }finally{WlanCloseHandle(wlan,IntPtr.Zero);}
    }
    // Restricted one-shot UAC entry point. The child checks the USB instance
    // and Windows country again and never opens a profile or the WebView.
    internal static int Elevated(string id,string mode){
        try{
            if(!Guid.TryParse(id,out _))return 1;
            var region=mode=="read"?null:Region();
            if(mode!="read"){
                if(region==null||region!=mode)return 2;
                if(MessageBox.Show(L10n.T("native.confirmYouAreInTheCountry") + " "+region+
                    L10n.T("native.thisRegionWillBeAppliedTo"),
                    L10n.T("native.frameCommanderAdapterRegion"),MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 3;
            }
            var actual=ReadOrApply(id,region);
            return 0x10000+actual[0]*256+actual[1];
        }catch{return 4;}
    }
    internal static async Task<string> Request(string id,bool apply){
        if(!ValveAdapter.Find(id).Supported||!Guid.TryParse(id,out _))throw new IOException(L10n.T("native.realtekDriverForValveRequired"));
        var mode=apply?Region()??throw new IOException(L10n.T("native.checkTheCountryInWindowsSettings")):"read";
        if(!apply)try{return await Task.Run(()=>ReadOrApply(id,null));}
        catch(Win32Exception e)when(e.NativeErrorCode==5){}
        catch(Exception e)when(e is InvalidDataException or Win32Exception){throw new IOException(L10n.T("native.driverDidNotConfirmRegionData"));}
        var info=new ProcessStartInfo(Application.ExecutablePath){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
        info.ArgumentList.Add("--valve-radio");
        info.ArgumentList.Add(id);
        info.ArgumentList.Add(mode);
        var code=await ValveAdapter.Run(info);
        if(code==3)throw new IOException(L10n.T("native.changeCanceled"));
        if(code is <0x10000 or >0x1ffff)throw new IOException(L10n.T("native.driverDidNotConfirmTheRegion"));
        var actual=new string([(char)((code>>8)&255),(char)(code&255)]);
        if(apply&&actual!=mode)throw new IOException(L10n.T("native.changeUnconfirmedCurrentRegionCode") + " "+actual+".");
        return actual;
    }
}
