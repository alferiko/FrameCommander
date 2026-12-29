using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace FrameControlCenter;

internal sealed record DisplayPreferences(string[]? Pins, Dictionary<string,bool> Software)
{
    public sealed record PlayedGame(string Id,long At);
    public PlayedGame? LastGame { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CompanionDeclined { get; init; }

    internal static string DeviceKey(Profile device) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.User+"|"+device.Fingerprint)))[..16];

    internal static string PathFor(string? root,Profile device) =>
        Path.Combine(root??Profiles.Folder,"display-"+DeviceKey(device)+".json");

    internal static DisplayPreferences SetCompanionDeclined(string? root,Profile device,bool value) =>
        Write(root,device,Read(root,device) with {CompanionDeclined=value});

    public static DisplayPreferences Read(string? root,Profile device)
    {
        try{
            var file=PathFor(root,device);
            if(File.Exists(file)&&new FileInfo(file).Length<=2<<20 &&
                JsonSerializer.Deserialize<DisplayPreferences>(File.ReadAllText(file)) is {Software:not null} value)return value;
        }catch(Exception e)when(e is JsonException or IOException or UnauthorizedAccessException){}
        return new(null,new());
    }

    public static DisplayPreferences Save(string? root,Profile device,JsonElement d)
    {
        var next=Read(root,device);
        if(d.TryGetProperty("pins",out var array)){
            var ids=array.Deserialize<string[]>();
            if(ids!=null&&(ids.Length>2048||ids.Any(id=>string.IsNullOrEmpty(id)||id.Length>1024)))
                throw new IOException(L10n.T("native.invalidSensorList"));
            next=next with{Pins=ids?.Distinct().ToArray()};
        }else{
            var id=d.GetProperty("entry").GetString();
            if(string.IsNullOrWhiteSpace(id)||id.Length>4096)throw new IOException(L10n.T("native.selectAnApp"));
            next.Software[id]=d.GetProperty("software").GetBoolean();
        }
        return Write(root,device,next);
    }

    internal static void RememberGame(string? root,Profile device,PlayedGame game) =>
        Write(root,device,Read(root,device) with {LastGame=game});

    static DisplayPreferences Write(string? root,Profile device,DisplayPreferences next)
    {
        var file=PathFor(root,device);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        try{
            var bytes=JsonSerializer.SerializeToUtf8Bytes(next);
            if(bytes.Length>2<<20)throw new IOException(L10n.T("native.settingsFileTooLarge"));
            File.WriteAllBytes(temp,bytes);
            File.Move(temp,file,true);
        }finally{File.Delete(temp);}
        return next;
    }
}
