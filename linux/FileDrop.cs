using System.Runtime.InteropServices;
using static FrameControlCenter.Native;

namespace FrameControlCenter;

internal sealed partial class MainForm
{
    // Only the GTK target receives paths. Web content never gets to supply
    // names for a native drop. Ignore internal drags between the two panels.
    internal static string? DroppedPath(string raw)
    {
        if(!raw.StartsWith("file://",StringComparison.OrdinalIgnoreCase) ||
           !Uri.TryCreate(raw,UriKind.Absolute,out var uri) || !uri.IsFile ||
           uri.Host is not ("" or "localhost") || uri.UserInfo.Length!=0 ||
           uri.Query.Length!=0 || uri.Fragment.Length!=0)return null;
        var path=Uri.UnescapeDataString(uri.AbsolutePath);
        return path.StartsWith('/') && !path.Contains('\0') ? path : null;
    }
    void EnableFileDrops()
    {
        const int Copy=2;
        var target=gdk_atom_intern("text/uri-list",0);
        nint pending=0;
        bool hovering=false;
        bool Files(nint context)
        {
            if(gtk_drag_get_source_widget(context)!=0 || (gdk_drag_context_get_actions(context)&Copy)==0)return false;
            for(var p=gdk_drag_context_list_targets(context);p!=0;p=Marshal.ReadIntPtr(p,IntPtr.Size))
                if(Marshal.ReadIntPtr(p)==target)return true;
            return false;
        }
        void Hover(bool active)
        {
            if(hovering==active)return;
            hovering=active;
            Event("dropHover",active);
        }
        On(webView,"drag-motion",(Drag)((_,ctx,_,_,time,_)=>{
            if(!Files(ctx))return 0;
            bool allow=!shuttingDown && job==null && pendingCopy==null && !inspecting;
            gdk_drag_status(ctx,allow?Copy:0,time);
            Hover(allow);
            return 1;
        }));
        On(webView,"drag-leave",(DragLeave)((_,_,_,_)=>Hover(false)));
        On(webView,"drag-drop",(Drag)((widget,ctx,_,_,time,_)=>{
            if(!Files(ctx))return 0;
            Hover(false);
            pending=ctx;
            gtk_drag_get_data(widget,ctx,target,time);
            return 1;
        }));
        On(webView,"drag-data-received",(DragResult)((widget,ctx,_,_,selection,_,time,_)=>{
            if(pending!=ctx || gtk_selection_data_get_target(selection)!=target)return;
            pending=0;
            g_signal_stop_emission_by_name(widget,"drag-data-received");
            var uris=gtk_selection_data_get_uris(selection);
            bool accepted=false;
            try
            {
                if(inspecting||job!=null||pendingCopy!=null||shuttingDown)return;
                List<string> paths=[];
                if(uris!=0)for(int i=0;;i++){
                    var raw=Text(Marshal.ReadIntPtr(uris,i*IntPtr.Size));
                    if(raw==null)break;
                    if(i>=4096 || DroppedPath(raw) is not {} path || !Directory.Exists(path)&&!File.Exists(path))
                        throw new IOException(L10n.T("linux.drop"));
                    paths.Add(Filesystem.Local(path));
                }
                if(paths.Count==0)throw new IOException(L10n.T("linux.drop"));
                dropped=paths.Distinct(StringComparer.Ordinal).ToArray();
                Event("drop",dropped);
                accepted=true;
            }
            catch(Exception e){Event("notice",e.Message);}
            finally{g_strfreev(uris);gtk_drag_finish(ctx,accepted?1:0,0,time);}
        }));
    }
}
