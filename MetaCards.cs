using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal sealed partial class MetaStore
{
    const string ProductQuery="8571881679548867";
    const int MaxCover=3<<20;
    readonly string cardCache;
    readonly SemaphoreSlim readingCards=new(4,4);
    internal sealed record StoreCard(string Name,string Description,string? Cover);
    static string Description(JsonElement app){
        foreach(var name in new[]{"display_short_description","short_description","description","display_long_description","long_description"}){
            var value=Pick(Text(app,name),Text(Field(app,name),"text"));
            if(value.Length==0)continue;
            value=WebUtility.HtmlDecode(Regex.Replace(value[..Math.Min(value.Length,8000)],@"<[^>]{0,256}>"," "));
            value=Regex.Replace(value,@"\s+"," ").Trim();
            if(value.Length>0)return value.Length>1300?value[..1299]+"…":value;
        }
        return "";
    }
    static Uri? CoverAddress(string url){
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||!Allowed(uri))return null;
        if(Uri.UnescapeDataString(url).Contains("access_token",StringComparison.OrdinalIgnoreCase))return null;
        return uri;
    }
    static IEnumerable<JsonElement> NodesOf(JsonElement obj,string name){
        var rows=Field(obj,name);
        if(rows.ValueKind==JsonValueKind.Object)rows=Field(rows,"nodes");
        return rows.ValueKind==JsonValueKind.Array?rows.EnumerateArray():[];
    }
    static IEnumerable<JsonElement> Translations(JsonElement app){
        foreach(var version in new[]{"lastRevision","firstRevision"}){
            foreach(var revision in NodesOf(app,version))
                foreach(var row in NodesOf(Field(revision,"pdp_metadata"),"translations"))yield return row;
        }
    }
    static string? ImageFromStore(JsonElement app,JsonElement[] translations){
        foreach(var type in new[]{"APP_IMG_COVER_LANDSCAPE","APP_IMG_HERO","APP_IMG_SMALL_LANDSCAPE","APP_IMG_COVER_SQUARE"}){
            foreach(var language in translations){
                foreach(var image in NodesOf(language,"images"))
                    if(Text(image,"image_type")==type&&CoverAddress(Text(image,"uri")) is {} uri)return uri.AbsoluteUri;
            }
        }
        return ImageUrl(app);
    }
    async Task<string?> FetchCover(string? address,string token,CancellationToken cancel){
        if(address==null||CoverAddress(address) is not {} uri)return null;
        for(var i=0;i<4;i++){
            if(Uri.UnescapeDataString(uri.AbsoluteUri).Contains(token,StringComparison.Ordinal))return null;
            using var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,cancel);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308){
                if(response.Headers.Location is not {} next||!Uri.TryCreate(uri,next,out var dest)
                    ||CoverAddress(dest.AbsoluteUri) is not {} safe)return null;
                uri=safe;
                continue;
            }
            if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentLength is >MaxCover or 0)return null;
            await using var stream=await response.Content.ReadAsStreamAsync(cancel);
            using var output=new MemoryStream();
            byte[] buf=new byte[32768];
            int count;
            while((count=await stream.ReadAsync(buf,cancel))>0){
                if(output.Length+count>MaxCover)return null;
                output.Write(buf,0,count);
            }
            var b=output.ToArray();
            if(b.Length<16)return null;
            var type=b[0]==255&&b[1]==216&&b[2]==255?"jpeg":
                b[0]==137&&b.AsSpan(1,7).SequenceEqual("PNG\r\n\x1a\n"u8)?"png":
                b.AsSpan(0,4).SequenceEqual("RIFF"u8)&&b.AsSpan(8,4).SequenceEqual("WEBP"u8)?"webp":null;
            return type==null?null:"data:image/"+type+";base64,"+Convert.ToBase64String(b);
        }
        return null;
    }
    static bool OptionalFailure(Exception e)=>e is HttpRequestException or IOException or OperationCanceledException or JsonException or UnauthorizedAccessException;
    public async Task<StoreCard?> Card(string id){
        await startup;
        var ct=stop.Token;
        await readingCards.WaitAsync(ct);
        try{
            Game game;
            string token;
            await gate.WaitAsync(ct);
            try{
                if(credential==null||!games.TryGetValue(id,out var owned))return null;
                game=owned;
                token=credential;
            }finally{gate.Release();}
            return await StoreDetails(game,token,ct);
        }finally{readingCards.Release();}
    }

    // Installation already owns gate. Never wait for another Card request under it.
    async Task<StoreCard?> StoreDetails(Game game,string token,CancellationToken ct){
        var id=game.Id;
        var language=CommanderLanguage.Current.Code;
        var path=Path.Combine(cardCache,id+(language=="en"?".en.json":".json"));
        StoreCard? old=null;
        try{
            var file=new FileInfo(path);
            if(file.Exists&&file.Length<5<<20){
                old=JsonSerializer.Deserialize<StoreCard>(await File.ReadAllBytesAsync(path,ct));
                if(old is {Description.Length:>0,Cover:not null}&&file.LastWriteTimeUtc>DateTime.UtcNow.AddDays(-7))
                    return old with {Name=game.Title};
            }
        }catch(Exception e)when(OptionalFailure(e)){}
        var description=game.Description;
        var image=game.Image;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        if(language=="en"||description.Length==0||image==null){
            try{
                var data=await Query(token,ProductQuery,new{applicationID=id},timeout.Token);
                var app=Field(data,"node");
                if(Text(app,"id")==id){
                    var translations=Translations(app).OrderBy(row=>{
                        var locale=Text(row,"locale").Split('_','-')[0];
                        return locale==language ? 0 : locale=="en" ? 1 : 2;
                    }).ToArray();
                    var localized=translations.Select(Description).FirstOrDefault(s=>s.Length>0);
                    description=localized??Pick(Description(app),description);
                    image=ImageFromStore(app,translations)??image;
                }
            }catch(Exception e)when(OptionalFailure(e)){}
        }
        if(description.Contains(token,StringComparison.Ordinal))description="";
        string? cover=null;
        try{
            cover=await FetchCover(image,token,timeout.Token);
            if(cover==null&&image!=game.Image)cover=await FetchCover(game.Image,token,timeout.Token);
        }catch(Exception e)when(OptionalFailure(e)){}
        if(ct.IsCancellationRequested||credential!=token)return null;
        var card=new StoreCard(game.Title,Pick(description,old?.Description??""),cover??old?.Cover);
        // Persist only public text and image bytes. Signed URLs and account responses never enter the cache.
        if(cover!=null){
            var temp=path+"."+Guid.NewGuid().ToString("N")+".part";
            try{
                Directory.CreateDirectory(cardCache);
                try{
                    await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(card),ct);
                    File.Move(temp,path,true);
                }finally{File.Delete(temp);}
            }catch(Exception e)when(OptionalFailure(e)){}
        }
        return card;
    }
}
