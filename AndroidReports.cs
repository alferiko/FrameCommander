using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal sealed partial class DeviceTools
{
    internal sealed record Verdict(string Status,string Notes,DateTimeOffset Time);
    internal static Dictionary<string,Verdict> AndroidReports(string? folder,JsonElement request)
    {
        var file=Path.Combine(folder??Profiles.Folder,"android-compatibility.json");
        Dictionary<string,Verdict> reports=File.Exists(file)
            ? JsonSerializer.Deserialize<Dictionary<string,Verdict>>(File.ReadAllText(file),Json)??new() :new();
        if(!request.TryGetProperty("status",out var field))return reports;
        var status=field.GetString()??"";
        var id=request.GetProperty("id").GetString()??"";
        var hash=request.GetProperty("hash").GetString()??"";
        var notes=request.GetProperty("notes").GetString()?.Trim()??"";
        if(!Regex.IsMatch(id,@"^[a-zA-Z0-9._]{1,255}\z")||!Regex.IsMatch(hash,@"^[a-fA-F0-9]{64}\z")||
            status is not ("ok" or "limited" or "failed" or "clear")||notes.Length>400)
            throw new IOException(L10n.T("native.checkTheAppDetailsAndNote"));
        var key=id+"/"+hash;
        if(status=="clear")reports.Remove(key);
        else reports[key]=new(status,notes,DateTimeOffset.UtcNow);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        try{
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(reports,Json));
            File.Move(temp,file,true);
        }finally{File.Delete(temp);}
        return reports;
    }
}
