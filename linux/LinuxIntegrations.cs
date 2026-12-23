using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FrameControlCenter;

// Local launchers only. Never pass a browser-supplied executable, a shell command or SSH credentials.
internal static class LinuxIntegrations
{
    [DllImport("libc", EntryPoint="access")]
    static extern int Access(string path,int mode);

    static string? Find(string binary)
    {
        var path=Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
        foreach(var dir in path.Split(':'))
        {
            if(!Path.IsPathFullyQualified(dir))continue;
            var file=Path.Combine(dir,binary);
            if(File.Exists(file) && Access(file,1)==0)return file;
        }
        return null;
    }

    static ProcessStartInfo Command(string file,params string[] args)
    {
        var info=new ProcessStartInfo(file){UseShellExecute=false};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        return info;
    }

    static async Task<bool> Launch(ProcessStartInfo info)
    {
        using var app=Process.Start(info);
        if(app==null)return false;
        // A missing library or an invalid launcher often fails immediately. Single-instance
        // clients can also exit successfully after forwarding the request to another process.
        using var timeout=new CancellationTokenSource(650);
        try{await app.WaitForExitAsync(timeout.Token);return app.ExitCode==0;}
        catch(OperationCanceledException){return true;}
    }

    static async Task<ProcessStartInfo?> Flatpak(string id,params string[] args)
    {
        var flatpak=Find("flatpak");
        if(flatpak==null)return null;
        var check=Command(flatpak,"info","--show-ref",id);
        check.RedirectStandardOutput=check.RedirectStandardError=true;
        using var probe=Process.Start(check);
        if(probe==null)return null;
        using var timeout=new CancellationTokenSource(3500);
        try{await probe.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException)
        {
            if(!probe.HasExited)probe.Kill();
            return null;
        }
        return probe.ExitCode==0 ? Command(flatpak,["run",id,..args]) : null;
    }

    internal static async Task SteamLink()
    {
        const string id="com.valvesoftware.SteamLink";
        var app=Find("steamlink") is {} binary ? Command(binary) : await Flatpak(id);
        if(app==null || !await Launch(app))
            Process.Start(new ProcessStartInfo("https://flathub.org/apps/"+id){UseShellExecute=true})?.Dispose();
    }

    internal static async Task RemoteDesktop(IPAddress address)
    {
        string host=address.AddressFamily==AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
        string uri="rdp://"+host.Replace("%","%25");
        var app=Find("remmina") is {} client ? Command(client,"-c",uri) : await Flatpak("org.remmina.Remmina","-c",uri);
        if(app!=null && await Launch(app))return;
        if((Find("xfreerdp3")??Find("xfreerdp")) is {} binary)
        {
            // FreeRDP may prompt for a username, password and certificate in a terminal.
            var server="/v:"+host;
            var terminal=Find("x-terminal-emulator")??Find("konsole")??Find("xterm");
            var command=terminal!=null ? Command(terminal,"-e",binary,server) :
                Find("gnome-terminal") is {} gnome ? Command(gnome,"--",binary,server) :
                Command(binary,server);
            if(await Launch(command))return;
        }
        throw new IOException(L10n.T("linux.rdpMissing"));
    }

    internal static async Task<bool> Miracast(string action)
    {
        switch(action)
        {
            case "receiver":
                // Pengucast performs the Wi-Fi Direct, NetworkManager and codec checks.
                // Its own GUI controls visibility. Never call its privileged helper directly.
                return Find("pengucast") is {} receiver && await Launch(Command(receiver));
            case "receiverInstall":
                Process.Start(new ProcessStartInfo("https://github.com/hTulu07/pengucast#requirements"){UseShellExecute=true})?.Dispose();
                return true;
            case "receiverSettings":
                if(Find("gnome-control-center") is {} gnome && await Launch(Command(gnome,"wifi")))return true;
                if(Find("systemsettings") is {} kde && await Launch(Command(kde,"kcm_networkmanagement")))return true;
                if(Find("nm-connection-editor") is {} nm && await Launch(Command(nm)))return true;
                throw new IOException(L10n.T("linux.wifiSettings"));
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }
}
