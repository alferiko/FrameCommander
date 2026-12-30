using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal sealed partial class CommunityCatalog
{
    // Per-repository copy for display only. Do not feed translated names, commands
    // or other user-editable fields back into the installer or removal plan.
    sealed record Copy(string Name, string Category, string Summary, string? Manual, string? Notice, QuickGuide? Guide);
    sealed record Translations(Copy Ru, Copy En);
    static readonly Lazy<Dictionary<string,Translations>> Descriptions=new(() =>
        JsonSerializer.Deserialize<Dictionary<string,Translations>>(Resources.Read("modules.json"),Json)!);
    readonly Dictionary<string,Translations> edits;

    static Dictionary<string,Translations> ReadDescriptions(string directory)
    {
        var path=Path.Combine(directory,"Modules","community.json");
        try
        {
            if(new FileInfo(path) is {Exists:true,Length:<4194304})
                return JsonSerializer.Deserialize<Dictionary<string,Translations>>(File.ReadAllText(path),Json)??new();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    static IEnumerable<string> Snippets(string text) =>
        Regex.Matches(text,@"\x60[^\x60]*\x60").Select(match=>match.Value);

    static bool ValidCopy(Copy? text,Copy original)
    {
        static bool Valid(string? s)=>!string.IsNullOrWhiteSpace(s) && s.Length<=4096;
        if(text==null || !Valid(text.Name) || !Valid(text.Summary) || !Valid(text.Category) ||
            original.Notice!=null&&!Valid(text.Notice) || original.Manual!=null&&!Valid(text.Manual))return false;
        if(original.Guide is not {} required)return text.Guide==null;
        if(text.Guide is not {Steps:not null} g || g.Document!=required.Document ||
            g.Steps.Length!=required.Steps.Length || !g.Steps.All(Valid) || !Valid(g.Note))return false;
        return g.Steps.Append(g.Note).Zip(required.Steps.Append(required.Note))
            .All(pair=>Snippets(pair.First).SequenceEqual(Snippets(pair.Second)));
    }

    Module Describe(Module module,string language,Table snapshot)
    {
        if(!snapshot.Labels.TryGetValue(module.Repo,out var builtIn))return module;
        Copy Select(Translations item)=>language=="en"?item.En:item.Ru;
        var original=Select(builtIn);
        // The loose translation file ships with the binary and can predate downloaded instructions.
        var text=snapshot.Bytes==null && edits.GetValueOrDefault(module.Repo) is {} local && ValidCopy(Select(local),original)
            ? Select(local) : original;
        return module with {
            Name=text.Name, Category=text.Category, Summary=text.Summary, Manual=text.Manual, Guide=text.Guide,
            Package=module.Package is {} p ? p with { Notice=text.Notice! } : null
        };
    }
}
