using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

// A language switch swaps one immutable snapshot. The SSH session and ongoing
// headset services belong to the native window, not the WebView document.
internal sealed class CommanderLanguage
{
    static readonly Lazy<Dictionary<string,string>> Original = new(() => BuiltIn("ru"));
    static Dictionary<string,string> BuiltIn(string code) =>
        JsonSerializer.Deserialize<Dictionary<string,string>>(Resources.Read($"language.{code}.json"))!;
    static readonly Regex Slot = new(@"\{\{([a-zA-Z0-9.]+)\}\}", RegexOptions.CultureInvariant);
    static readonly Regex Placeholder = new(@"\{\d+(?::[0.#]+)?\}", RegexOptions.CultureInvariant);
    // Only the embedded protocol templates define the shape of incoming messages.
    static readonly Lazy<(string Key,Regex Pattern)[]> Responses=new(()=>Original.Value
        .Where(p=>p.Key.StartsWith("remote.") && p.Value.Contains("{0}"))
        .Select(p=>(p.Key,new Regex(@"\A"+string.Join("(.*?)",Placeholder.Split(p.Value).Select(Regex.Escape))+@"\z",
            RegexOptions.NonBacktracking|RegexOptions.Singleline))).ToArray());
    static bool SameSlots(string original,string translated)
    {
        if(translated.Contains('|'))return false;
        var remaining=Placeholder.Replace(translated,"");
        return !remaining.Contains('{') && !remaining.Contains('}') &&
            Placeholder.Matches(original).Select(m=>m.Value).Order()
            .SequenceEqual(Placeholder.Matches(translated).Select(m=>m.Value).Order());
    }
    static readonly char[] Markup = ['<','>','"','\'','&','\0'];
    static string SystemLanguage => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="ru" ? "ru" : "en";
    static readonly Lazy<CommanderLanguage> SystemDefault = new(() => new(SystemLanguage));
    static CommanderLanguage? active;
    public static CommanderLanguage Current { get=>active??SystemDefault.Value; private set=>active=value; }
    public static bool HasPreference { get; private set; }
    public static string[]? Shortcuts { get; private set; }
    public static bool LightMonitoring { get; private set; }
    public static bool CompanionSharing { get; private set; } = true;
    public static bool CompanionAutoStart { get; private set; } = true;
    public static StreamQuality Streaming { get; private set; }=new();
    public string Code { get; }
    public string Steam => Code == "en" ? "english" : "russian";
    readonly Dictionary<string,string> strings;
    readonly Dictionary<string,string> sourceLabels;
    readonly KeyValuePair<string,string>[] prefixes;
    public string Script { get; }
    public string Text(string key) => strings.GetValueOrDefault(key,key);

    internal CommanderLanguage(string code, string? baseDirectory=null)
    {
        Code = code == "en" ? "en" : "ru";
        strings = new(Original.Value);
        if(Code!="ru")
            foreach(var pair in BuiltIn(Code)) strings[pair.Key]=pair.Value;
        var path = Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "Languages", Code+".json");
        try
        {
            // Editable language packs are plain text. Some labels are also used in
            // HTML attributes. Unknown keys and markup never become part of the UI.
            if(new FileInfo(path) is { Exists:true, Length:<2097152 } &&
               JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(path)) is {} overrides)
                foreach(var (key,value) in overrides)
                    if(strings.TryGetValue(key,out var builtIn) && value!=builtIn && !string.IsNullOrWhiteSpace(value) && value.Length<=8192 &&
                       value.IndexOfAny(Markup)<0 && SameSlots(builtIn,value) && value.All(c=>!char.IsControl(c)||c=='\n'))
                        strings[key]=value;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) { }
#if LINUX_DESKTOP
        strings["index.yourPasswordWillBeEncryptedFor"]=Text("linux.encryption");
        strings["app.independentSteamFrameManagerForWindows"]=Text("linux.about");
        strings["app.sshAndSftpViaSshNet"]=Text("linux.web");
        strings["tools.windowsLinkSpeed"]=Text("linux.speed");
        strings["native.metaTokenUnavailableForThisWindows"]=Text("linux.keyring");
        strings["native.passwordUnavailableOnThisPcOr"]=Text("linux.keyring");
        const string linuxPrefix="linux.override.";
        foreach(var (key,value) in strings.Where(p=>p.Key.StartsWith(linuxPrefix,StringComparison.Ordinal)).ToArray())
            strings[key[linuxPrefix.Length..]]=value;
#endif
        sourceLabels=new(StringComparer.Ordinal);
        var webStrings=strings.Where(p=>!p.Key.StartsWith("native.")&&!p.Key.StartsWith("remote.")&&!p.Key.StartsWith("device."))
            .ToDictionary();
        var wireNames=new Dictionary<string,string>();
        foreach(var (key,value) in Original.Value)
        {
            sourceLabels.TryAdd(value,Text(key));
            if(key.StartsWith("device.") || key.StartsWith("controls.") || key.StartsWith("metrics.") ||
               key.StartsWith("format.") || key.StartsWith("app.") || key.StartsWith("surface.") || key.StartsWith("tools.") ||
               key is "index.system" or "index.battery")
                wireNames.TryAdd(value,Text(key));
        }
        prefixes=Original.Value.Where(p=>p.Key.StartsWith("remote.") && p.Value.Length>=14)
            .Select(p=>new KeyValuePair<string,string>(p.Value,Text(p.Key)))
            .OrderByDescending(p=>p.Key.Length).ToArray();
        // Default JSON escaping also protects inline scripts in the local media viewers.
        Script="const appVersion="+JsonSerializer.Serialize(Program.Version)+";\nconst uiLocale="+JsonSerializer.Serialize(Code=="en"?"en-US":"ru-RU")+
            ";\nconst terminalLimit="+MainForm.TerminalLimit+
            ";\nconst uiText="+JsonSerializer.Serialize(webStrings)+
            ";\nfunction tr(key){return uiText[key]??key}\n"+
            "const deviceLabels="+JsonSerializer.Serialize(wireNames)+";\n"+
            "function displayLabel(value){return Object.hasOwn(deviceLabels,value)?deviceLabels[value]:value}\n";
    }

    public string Page(string html) => Slot.Replace(html,m=>{
        var key=m.Groups[1].Value;
        return key=="language"?Code:WebUtility.HtmlEncode(Text(key));
    }).Replace("/*LANGUAGE*/",Script);

    public string Components()
    {
        // Only localize text nodes in the embedded credits. Links and markup stay fixed.
        var html=Resources.Read("README.md").Split("<!-- components -->")[1].Trim();
        return Regex.Replace(html,@"(?<=>)[^<>]+(?=<)",match=>{
            var text=match.Value.Trim();
            if(text.Length==0 || !sourceLabels.TryGetValue(text,out var translated))return match.Value;
            return match.Value.Replace(text,WebUtility.HtmlEncode(translated));
        });
    }

    // Each synthetic WebView request crosses the process boundary. Read the fixed,
    // embedded sources in dependency order and reuse them when switching languages.
    static readonly Lazy<byte[]> Styles = new(()=>Join("\n", "theme.css", "style.css", "workspace.css", "community.css", "about.css"));
    static readonly Lazy<byte[]> Scripts = new(()=>Join("\n;\n",
        "about.js", "metrics.js", "format.js", "navigation.js", "app.js", "updates.js", "diagnostics.js", "file-actions.js", "controls.js",
        "surface.js", "catalog.js", "meta.js", "ai-icons.js", "community.js", "steam.js", "video.js", "tools.js", "terminal.js", "home.js", "speed.js"));
    static byte[] Join(string separator, params string[] files) =>
        Encoding.UTF8.GetBytes(string.Join(separator,files.Select(Resources.Read)));

    public Stream Open(string name) => name switch {
        "shell.css" => new MemoryStream(Styles.Value,writable:false),
        "shell.js" => new MemoryStream(Scripts.Value,writable:false),
        "index.html" => new MemoryStream(Encoding.UTF8.GetBytes(Page(Resources.Read(name)))),
        "language.js" => new MemoryStream(Encoding.UTF8.GetBytes(Script)),
        _ => Resources.Open(name)
    };

    // Use this only for labels supplied by the device protocol. Never translate
    // file names, command output, game titles or other user data.
    public string Label(string text)
    {
        if(string.IsNullOrEmpty(text))return text;
        if(sourceLabels.TryGetValue(text,out var translated))return translated;
        if(text.Length>8192)return text;
        foreach(var (key,pattern) in Responses.Value)
        {
            var match=pattern.Match(text);
            if(match.Success)return string.Format(Text(key),match.Groups.Cast<Group>().Skip(1).Select(g=>(object)g.Value).ToArray());
        }
        // A few device messages append an unlocalized path or a tool name.
        foreach(var (prefix,label) in prefixes)
            if(text.StartsWith(prefix,StringComparison.Ordinal) && text.Length>prefix.Length &&
               (char.IsWhiteSpace(text[prefix.Length]) || prefix.EndsWith('/')))
            {
                var tail=text[prefix.Length..];
                if(prefix==Original.Value["remote.incompleteInstallation"] ||
                   prefix==Original.Value["remote.operationCanceledPreviousFilesPreserved"])
                    return label+" "+Label(tail.TrimStart());
                return label+tail;
            }
        return text;
    }

    static JsonObject ReadSettings(string path)
    {
        if(!File.Exists(path))return new();
        return JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException();
    }

    public static void Initialize(string folder)
    {
        string? code=null;
        Shortcuts=null;
        LightMonitoring=false;
        CompanionAutoStart=true;
        CompanionSharing=true;
        Streaming=new();
        try
        {
            var data=ReadSettings(Path.Combine(folder,"commander.json"));
            LightMonitoring=data["lightMonitoring"] is JsonValue flag && flag.TryGetValue<bool>(out var enabled) && enabled;
            if(data["companionAutoStart"] is JsonValue auto && auto.TryGetValue<bool>(out var launch))
                CompanionAutoStart=launch;
            if(data["companionSharing"] is JsonValue sharing && sharing.TryGetValue<bool>(out var allow))
                CompanionSharing=allow;
            if(data["language"] is JsonValue language)language.TryGetValue<string>(out code);
            if(data["shortcuts"] is JsonArray links)Shortcuts=links.Deserialize<string[]>();
            if(data["streaming"] is JsonObject quality)Streaming=StreamQuality.Read(JsonSerializer.SerializeToElement(quality));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        HasPreference=code is "ru" or "en";
        Current=new(HasPreference ? code! : SystemLanguage);
    }

    public static void Save(string folder,string? code,string[]? shortcuts=null,bool? lightMonitoring=null,StreamQuality? streaming=null,bool? companionAutoStart=null,bool? companionSharing=null)
    {
        if(code!=null && code is not ("ru" or "en"))throw new IOException(Current.Text("settings.unsupported"));
        var next=code==null?Current:new CommanderLanguage(code);
        var path=Path.Combine(folder,"commander.json");
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            var data=ReadSettings(path);
            // Unrelated changes must not pin the automatically detected language.
            if(code!=null)data["language"]=code;
            if(shortcuts!=null)data["shortcuts"]=JsonSerializer.SerializeToNode(shortcuts);
            if(lightMonitoring.HasValue)data["lightMonitoring"]=lightMonitoring.Value;
            if(companionSharing.HasValue)data["companionSharing"]=companionSharing.Value;
            if(companionAutoStart.HasValue)data["companionAutoStart"]=companionAutoStart.Value;
            if(streaming!=null)data["streaming"]=JsonSerializer.SerializeToNode(streaming,new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Directory.CreateDirectory(folder);
            File.WriteAllText(tmp,data.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
            File.Move(tmp,path,true);
            Current=next;
            if(code!=null)HasPreference=true;
            if(shortcuts!=null)Shortcuts=shortcuts;
            if(lightMonitoring.HasValue)LightMonitoring=lightMonitoring.Value;
            if(companionSharing.HasValue)CompanionSharing=companionSharing.Value;
            if(companionAutoStart.HasValue)CompanionAutoStart=companionAutoStart.Value;
            if(streaming!=null)Streaming=streaming;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new IOException(Current.Text("settings.saveFailed"),ex);
        }
        finally { if(File.Exists(tmp))File.Delete(tmp); }
    }
}

internal static class L10n
{
    internal static string T(string key) => CommanderLanguage.Current.Text(key);
    internal static string T(string key,params object?[] values) =>
        string.Format(System.Globalization.CultureInfo.GetCultureInfo(CommanderLanguage.Current.Code),T(key),values);
}
