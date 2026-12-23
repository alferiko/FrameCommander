using System.Diagnostics;
using System.Runtime.InteropServices;
using static FrameControlCenter.Native;

namespace FrameControlCenter;

// Separate top-level window for sharing the stream without sharing Commander.
// The player runs in an ephemeral WebKit context with no native message bridge.
internal sealed class LinuxBroadcast(string player)
{
    const string Gtk="libgtk-3.so.0";
    [DllImport(Gtk)] static extern void gtk_window_present(nint window);
    [DllImport(Gtk)] static extern nint gtk_header_bar_new();
    [DllImport(Gtk)] static extern void gtk_header_bar_set_show_close_button(nint bar,int enabled);
    [DllImport(Gtk)] static extern void gtk_header_bar_pack_start(nint bar,nint child);
    [DllImport(Gtk)] static extern void gtk_window_set_titlebar(nint window,nint bar);
    [DllImport(Gtk)] static extern nint gtk_button_new_with_label(string label);
    [DllImport(Gtk)] static extern void gtk_button_set_label(nint button,string label);
    [DllImport("libgobject-2.0.so.0")] static extern nuint g_signal_connect_data(nint obj,string name,nint cb,nint data,Signal destroy,int flags);
    delegate void Signal(nint widget,nint data);
    static readonly Signal Release=(data,closure)=>GCHandle.FromIntPtr(data).Free();
    static void Listen(nint widget,string name,Delegate action)
    {
        // Unlike the main UI, these widgets can be recreated many times per process.
        var handle=GCHandle.Alloc(action);
        if(g_signal_connect_data(widget,name,Marshal.GetFunctionPointerForDelegate(action),GCHandle.ToIntPtr(handle),Release,0)==0)
        {
            handle.Free();
            throw new InvalidOperationException(name);
        }
    }

    nint window;
    internal void Close()
    {
        if(window!=0)gtk_widget_destroy(window);
    }

    internal void Show()
    {
        if(window!=0){gtk_window_present(window);return;}
        window=gtk_window_new(0);
        Listen(window,"destroy",(Signal)((_,_)=>window=0));
        gtk_window_set_default_size(window,960,580);
        gtk_window_set_icon_from_file(window,Path.Combine(AppContext.BaseDirectory,"app-icon.png"),0);
        var bar=gtk_header_bar_new();
        gtk_header_bar_set_show_close_button(bar,1);
        gtk_window_set_titlebar(window,bar);
        gtk_window_set_title(window,L10n.T("player.steamFrameBroadcast"));
        var external=gtk_button_new_with_label(L10n.T("linux.externalPlayer"));
        gtk_header_bar_pack_start(bar,external);
        Listen(external,"clicked",(Signal)((button,_)=>{
            try
            {
                Process.Start(new ProcessStartInfo(player){UseShellExecute=true})?.Dispose();
                Close(); // avoid two active players, audio and decoders
            }
            catch(Exception){gtk_button_set_label(button,L10n.T("native.couldNotOpenLocalPlayerIn"));}
        }));
        var context=webkit_web_context_new_ephemeral();
        var view=webkit_web_view_new_with_context(context);
        g_object_unref(context);
        Listen(view,"decide-policy",(Policy)((_,decision,type,_)=>{
            if(type!=0 && type!=1)return 0;
            var action=webkit_navigation_policy_decision_get_navigation_action(decision);
            var request=webkit_navigation_action_get_request(action);
            if(type==0 && Text(webkit_uri_request_get_uri(request))==player)return 0;
            webkit_policy_decision_ignore(decision);
            return 1;
        }));
        Listen(view,"permission-request",(Delete)((_,request,_)=>{webkit_permission_request_deny(request);return 1;}));
        Listen(view,"context-menu",(ContextMenu)((_,_,_,_,_)=>1));
        gtk_container_add(window,view);
        gtk_widget_show_all(window);
        webkit_web_view_load_uri(view,player);
    }
}
