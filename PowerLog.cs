using System.Net;
using System.Text;
using System.Text.Json;

namespace FrameControlCenter;

internal static class PowerLog
{
    internal static string? Save(MainForm owner,string type,JsonElement items)
    {
        if(type is not ("html" or "json" or "csv"))throw new IOException(L10n.T("native.invalidReportFormat"));
        var suggested="SteamFrame-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"."+type;
#if LINUX_DESKTOP
        var path=owner.ChooseFile(L10n.T("native.report"),suggested);
        if(path==null)return null;
#else
        using var picker=new SaveFileDialog { Filter=L10n.T("native.report")+$" {type.ToUpperInvariant()}|*.{type}",DefaultExt=type,FileName=suggested };
        if(picker.ShowDialog(owner)!=DialogResult.OK)return null;
        var path=picker.FileName;
#endif
        File.WriteAllText(path,Render(type,items),new UTF8Encoding(true));
        return path;
    }
    internal static string Render(string type,JsonElement items)
    {
        if(type=="json")return JsonSerializer.Serialize(items,new JsonSerializerOptions{WriteIndented=true});
        bool html=type=="html";
        var text=new StringBuilder();
        if(html)text.Append("<!doctype html><meta charset=utf-8><title>"+WebUtility.HtmlEncode(L10n.T("native.steamFrameMeasurements"))+"</title><style>body{background:#1d2735;color:white;font:16px Segoe UI;padding:2em}td,th{padding:7px 18px;text-align:left}tr:nth-child(even){background:#ffffff10}</style><h1>"+WebUtility.HtmlEncode(L10n.T("native.steamFrameMeasurements"))+"</h1><table>");
        void Row(params string[] values)
        {
            static string Quote(string s)=>"\""+("=+-@\t\r".Contains(s.FirstOrDefault())&&!double.TryParse(s,System.Globalization.CultureInfo.InvariantCulture,out _)?"'":"")+s.Replace("\"","\"\"")+"\"";
            if(html)text.Append("<tr>"+string.Concat(values.Select(v=>"<td>"+WebUtility.HtmlEncode(v)+"</td>"))+"</tr>");
            else text.AppendLine(string.Join(';',values.Select(Quote)));
        }
        Row(L10n.T("native.utcTime"),L10n.T("native.sensor"),L10n.T("native.value"),L10n.T("native.unit"));
        foreach(var sample in items.EnumerateArray())
            foreach(var m in sample.GetProperty("values").EnumerateArray())
                Row(sample.GetProperty("time").ToString(),m[0].ToString(),m[1].ToString(),m[2].ToString());
        if(html)text.Append("</table>");
        return text.ToString();
    }
}
