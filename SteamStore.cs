using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal sealed record StoreCard(uint AppId, string Name, string Description, string? Cover);

// Keep remote markup and external URLs out of the privileged WebView. Only Steam
// Store IDs and (when requested) short game titles leave the PC.
internal sealed class SteamStore(string cache, HttpClient? client = null)
{
    static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All
    }) { MaxResponseContentBufferSize = 2 << 20, Timeout = TimeSpan.FromSeconds(9) };
    readonly HttpClient http = client ?? Http;
    readonly ConcurrentDictionary<string, uint> matches = new();
    readonly SemaphoreSlim slots = new(3);
    const string Api = "https://store.steampowered.com/api/";
    static string Text(JsonElement data, string key) =>
        data.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString()! : "";
    static string Clean(string text) => Regex.Replace(WebUtility.HtmlDecode(
        Regex.Replace(text, @"<[^>]{0,512}>", " ")), @"\s+", " ").Trim();
    static string Title(string name) =>
        Regex.Replace(name.Replace("™","").Replace("®","").Replace('_',' '), @"\s+", " ").Trim();

    internal sealed record Listing(string Id,string Name,string? Image,int? Cents,string Currency,string Category,string? Rating=null);
    // Request only the IDs already returned by the public store, never a user's library.
    async Task RateListings(Listing[] rows)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        foreach(var batch in rows.Select((g,i)=>(Id:uint.Parse(g.Id),i)).Chunk(48)){
            try{
                var ids=batch.ToDictionary(e=>e.Id,e=>e.i);
                var input=new{ids=ids.Keys.Select(appid=>new{appid}),context=new{country_code="US",language=CommanderLanguage.Current.Steam},
                    data_request=new{include_platforms=true}};
                var url="https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json="+Uri.EscapeDataString(JsonSerializer.Serialize(input));
                using var doc=JsonDocument.Parse(await http.GetByteArrayAsync(url,deadline.Token));
                foreach(var item in doc.RootElement.GetProperty("response").GetProperty("store_items").EnumerateArray()){
                    if(item.TryGetProperty("appid",out var id)&&id.TryGetUInt32(out var app)&&ids.TryGetValue(app,out var index)&&
                        item.TryGetProperty("platforms",out var p)&&p.TryGetProperty("steam_frame_compat_category",out var field)&&
                        field.ToString() is "0" or "1" or "2" or "3")
                        rows[index]=rows[index] with{Rating=field.ToString()};
                }
            }catch(Exception e)when(e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException){return;}
        }
    }
    internal static Listing[] ParseListing(JsonElement root,bool search)
    {
        var result=new List<Listing>();
        var seen=new HashSet<uint>();
        foreach(var section in search?new[]{""}:new[]{"top_sellers","specials","new_releases","coming_soon"}){
            var group=root;
            if(section.Length>0&&!root.TryGetProperty(section,out group))continue;
            if(!group.TryGetProperty("items",out var items)||items.ValueKind!=JsonValueKind.Array)continue;
            foreach(var item in items.EnumerateArray()){
                if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty("id",out var app)||
                    !uint.TryParse(app.ToString(),out var id)||id==0||!item.TryGetProperty("type",out var t)||
                    t.ToString() is not ("0" or "app") || !seen.Add(id))continue;
                var name=Clean(Text(item,"name"));
                if(name.Length==0)continue;
                var detail=item.TryGetProperty("price",out var price)&&price.ValueKind==JsonValueKind.Object?price:item;
                var currency=Text(detail,"currency").ToUpperInvariant();
                int? cents=detail.TryGetProperty(search?"final":"final_price",out var value)&&
                    int.TryParse(value.ToString(),out var amount)&&amount>=0&&Regex.IsMatch(currency,"^[A-Z]{3}$")?amount:null;
                if(item.TryGetProperty("is_free",out var free)&&free.ValueKind==JsonValueKind.True)cents=0;
                string? image=null;
                foreach(var field in new[]{"header_image","large_capsule_image","small_capsule_image","tiny_image"}){
                    var src=Text(item,field);
                    if(Uri.TryCreate(src,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo.Length==0&&
                        uri.IdnHost.EndsWith(".steamstatic.com",StringComparison.OrdinalIgnoreCase)&&uri.AbsolutePath.Contains($"/steam/apps/{id}/")){
                        image=uri.AbsoluteUri;break;
                    }
                }
                result.Add(new(id.ToString(),name,image,cents,currency,section));
            }
        }
        return result.ToArray();
    }

    public async Task<(Listing[] Items,bool Cached)> Browse(string query)
    {
        query=query.Trim();
        if(query.Length>160)throw new IOException(L10n.T("native.shortenYourQueryTo160Characters"));
        var search=query.Length>0;
        var path=Path.Combine(cache,CommanderLanguage.Current.Code=="ru"?"featured.json":"featured.en.json");
        try{
            var url=Api+(search?"storesearch/?l="+CommanderLanguage.Current.Steam+"&cc=us&term="+Uri.EscapeDataString(query):"featuredcategories/?l="+CommanderLanguage.Current.Steam+"&cc=us");
            var bytes=await http.GetByteArrayAsync(url);
            using var doc=JsonDocument.Parse(bytes);
            var rows=ParseListing(doc.RootElement,search);
            await RateListings(rows);
            if(!search){
                if(rows.Length==0)throw new JsonException();
                try{
                    Directory.CreateDirectory(cache);
                    var temp=path+"."+Guid.NewGuid().ToString("N")+".part";
                    try{await File.WriteAllBytesAsync(temp,bytes);File.Move(temp,path,true);}
                    finally{File.Delete(temp);}
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            }
            return (rows,false);
        }catch(Exception e)when(e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException){
            if(!search)try{
                if(File.Exists(path)&&new FileInfo(path).Length<2<<20){
                    using var saved=JsonDocument.Parse(await File.ReadAllBytesAsync(path));
                    var rows=ParseListing(saved.RootElement,false);
                    if(rows.Length>0)return (rows,true);
                }
            }catch(Exception x)when(x is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException){}
            throw new IOException(L10n.T("native.steamStoreDidNotRespondCheck"));
        }
    }

    async Task<uint> Search(string name, CancellationToken ct)
    {
        var title = Title(name);
        if (title.Length is < 2 or > 100 || title.Any(char.IsControl) || title.IndexOfAny(['/', '\\', '@']) >= 0)
            return 0;
        if (matches.TryGetValue(title, out var known)) return known;
        using var doc = JsonDocument.Parse(await http.GetByteArrayAsync(Api + "storesearch/?term=" +
            Uri.EscapeDataString(title) + "&l="+CommanderLanguage.Current.Steam+"&cc=us", ct));
        var ids = doc.RootElement.GetProperty("items").EnumerateArray()
            .Where(item => Text(item,"type") == "app" &&
                Title(Text(item,"name")).Equals(title, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.GetProperty("id").GetUInt32()).Distinct().Take(2).ToArray();
        return matches[title] = ids.Length == 1 ? ids[0] : 0;
    }

    async Task<string?> Cover(string link, uint id, CancellationToken ct)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            !uri.IdnHost.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Contains($"/steam/apps/{id}/", StringComparison.Ordinal)) return null;
        var image = await http.GetByteArrayAsync(uri, ct);
        var type = image switch
        {
            [0xff,0xd8,0xff,..] => "jpeg",
            [137,80,78,71,13,10,26,10,..] => "png",
            [82,73,70,70,_,_,_,_,87,69,66,80,..] => "webp",
            _ => null
        };
        return type == null ? null : $"data:image/{type};base64," + Convert.ToBase64String(image);
    }

    async Task<StoreCard?> Fetch(uint id, CancellationToken ct)
    {
        var file = Path.Combine(cache, id + "." + CommanderLanguage.Current.Code + ".json");
        StoreCard? old = null;
        try
        {
            var info = new FileInfo(file);
            if (info.Exists && info.Length < 4 << 20)
            {
                old = JsonSerializer.Deserialize<StoreCard>(await File.ReadAllTextAsync(file, ct));
                if (old?.AppId != id) old = null;
                if (old != null && DateTime.UtcNow - info.LastWriteTimeUtc < TimeSpan.FromDays(7)) return old;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }

        StoreCard card;
        try
        {
            using var doc = JsonDocument.Parse(await http.GetByteArrayAsync(
                $"{Api}appdetails?appids={id}&l={CommanderLanguage.Current.Steam}&filters=basic", ct));
            var item = doc.RootElement.GetProperty(id.ToString());
            if (!item.GetProperty("success").GetBoolean()) return old;
            var data = item.GetProperty("data");
            if (data.GetProperty("steam_appid").GetUInt32() != id) return old;
            var summary = Clean(Text(data, "short_description"));
            if (summary.Length > 720) summary = summary[..719] + "…";
            string? cover = null;
            try { cover = await Cover(Text(data,"header_image"), id, ct); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
            card = new(id, Clean(Text(data, "name")), summary, cover ?? old?.Cover);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or
            InvalidOperationException or KeyNotFoundException or FormatException && !ct.IsCancellationRequested)
        {
            if (old != null) return old;
            throw new IOException(L10n.T("native.noResponseFromTheSteamStore"));
        }

        if (card.Cover != null)
        {
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(cache);
                try
                {
                    await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(card), ct);
                    File.Move(temp, file, true);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return card;
    }

    public async Task<StoreCard?> Get(string appId, string title, CancellationToken ct)
    {
        await slots.WaitAsync(ct);
        try
        {
            uint id;
            if (appId.Length == 0) id = await Search(title, ct);
            else if (!uint.TryParse(appId, out id)) return null;
            return id == 0 ? null : await Fetch(id, ct);
        }
        finally { slots.Release(); }
    }
}
