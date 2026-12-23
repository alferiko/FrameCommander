using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace FrameControlCenter;

// The profile stores a random identifier, never the AES key. Scope the lookup
// to this OS installation as well as the user's unlocked Secret Service.
internal static class SecretService
{
    const string Prefix="secret-service-v1:";
    internal static string Store(byte[] purpose,byte[] key)
    {
        var id=Guid.NewGuid();
        Run(purpose,id,key);
        return Prefix+id.ToString("N");
    }
    internal static byte[] Read(byte[] purpose,string wrapped)
    {
        if(!wrapped.StartsWith(Prefix,StringComparison.Ordinal) ||
            !Guid.TryParseExact(wrapped[Prefix.Length..],"N",out var id))throw new CryptographicException();
        var key=Convert.FromBase64String(Run(purpose,id,null));
        if(key.Length==32)return key;
        CryptographicOperations.ZeroMemory(key);
        throw new CryptographicException();
    }

    static string Run(byte[] purpose,Guid id,byte[]? key)
    {
        try
        {
            var machine=File.ReadAllText("/etc/machine-id").Trim();
            if(!Guid.TryParseExact(machine,"N",out var machineId) || machineId==Guid.Empty)throw new IOException();
            var scope=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Frame Commander/"+machine+"/"+Convert.ToBase64String(purpose))));
            var start=new ProcessStartInfo("/usr/bin/secret-tool"){
                UseShellExecute=false,RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true
            };
            start.ArgumentList.Add(key==null?"lookup":"store");
            if(key!=null)start.ArgumentList.Add("--label=Frame Commander");
            foreach(string attr in new[]{"application","frame-commander","scope",scope,"key",id.ToString("N")})
                start.ArgumentList.Add(attr);
            using var tool=Process.Start(start)??throw new IOException();
            var output=tool.StandardOutput.ReadToEndAsync();
            var errors=tool.StandardError.ReadToEndAsync();
            if(key!=null)tool.StandardInput.Write(Convert.ToBase64String(key));
            tool.StandardInput.Close();
            if(!tool.WaitForExit(20000)){tool.Kill();throw new IOException();}
            if(tool.ExitCode!=0)throw new IOException();
            errors.GetAwaiter().GetResult();
            return output.GetAwaiter().GetResult().Trim();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new CryptographicException(L10n.T("linux.keyring"),ex);
        }
    }
}
