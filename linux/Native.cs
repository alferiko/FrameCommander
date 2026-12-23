using System.Runtime.InteropServices;

namespace FrameControlCenter;

// GTK 3 + WebKitGTK API 4.1 (libsoup 3). Strings are UTF-8 on Unix.
// Keep callbacks alive for the lifetime of the GTK main loop.
internal static class Native
{
    const string Gtk="libgtk-3.so.0", Gdk="libgdk-3.so.0", Pix="libgdk_pixbuf-2.0.so.0";
    const string Glib="libglib-2.0.so.0", Gobject="libgobject-2.0.so.0", Gio="libgio-2.0.so.0";
    const string Web="libwebkit2gtk-4.1.so.0", Js="libjavascriptcoregtk-4.1.so.0";
    static readonly List<Delegate> Handlers=[];
    internal static string? Text(nint p)=>Marshal.PtrToStringUTF8(p);
    internal static string? Take(nint p) { try{return Text(p);} finally{g_free(p);} }
    internal static void On(nint target,string signal,Delegate callback)
    {
        Handlers.Add(callback);
        if(g_signal_connect_data(target,signal,Marshal.GetFunctionPointerForDelegate(callback),0,0,0)==0)
            throw new InvalidOperationException(signal);
    }
    internal delegate int Source(nint data);
    internal delegate void Request(nint request,nint data);
    internal delegate void Message(nint manager,nint result,nint data);
    internal delegate int Delete(nint window,nint ev,nint data);
    internal delegate int Policy(nint view,nint decision,int type,nint data);
    internal delegate int ContextMenu(nint view,nint menu,nint ev,nint hitTest,nint data);
    internal delegate int Drag(nint widget,nint context,int x,int y,uint time,nint data);
    internal delegate void DragLeave(nint widget,nint context,uint time,nint data);
    internal delegate void DragResult(nint widget,nint context,int x,int y,nint selection,uint info,uint time,nint data);
    [DllImport(Gtk)] internal static extern nint gtk_drag_get_source_widget(nint context);
    [DllImport(Gtk)] internal static extern void gtk_drag_get_data(nint widget,nint context,nint target,uint time);
    [DllImport(Gtk)] internal static extern nint gtk_selection_data_get_target(nint selection);
    [DllImport(Gtk)] internal static extern nint gtk_selection_data_get_uris(nint selection);
    [DllImport(Gtk)] internal static extern void gtk_drag_finish(nint context,int success,int delete,uint time);
    [DllImport(Gdk)] internal static extern nint gdk_drag_context_list_targets(nint context);
    [DllImport(Gdk)] internal static extern int gdk_drag_context_get_actions(nint context);
    [DllImport(Gdk)] internal static extern void gdk_drag_status(nint context,int action,uint time);
    [DllImport(Glib)] internal static extern void g_strfreev(nint vector);
    [DllImport(Gobject)] internal static extern void g_signal_stop_emission_by_name(nint obj,string name);

    [DllImport(Gobject)] static extern nuint g_signal_connect_data(nint obj,string name,nint cb,nint data,nint destroy,int flags);
    [DllImport(Gobject)] internal static extern void g_object_unref(nint obj);
    [DllImport(Glib)] internal static extern void g_free(nint data);
    [DllImport(Glib)] internal static extern void g_slist_free(nint list);
    [DllImport(Glib)] internal static extern uint g_idle_add(Source cb,nint data);
    [DllImport(Glib)] static extern nint g_bytes_new(byte[] data,nuint size);
    [DllImport(Glib)] static extern void g_bytes_unref(nint data);
    [DllImport(Gio)] static extern nint g_memory_input_stream_new_from_bytes(nint bytes);
    internal static nint Input(byte[] data)
    {
        var bytes=g_bytes_new(data,(nuint)data.Length);
        try{return g_memory_input_stream_new_from_bytes(bytes);}
        finally{g_bytes_unref(bytes);}
    }

    [DllImport(Pix)] internal static extern nint gdk_pixbuf_new_from_stream_at_scale(nint stream,int width,int height,int preserve,nint cancel,nint error);
    [DllImport(Pix)] internal static extern int gdk_pixbuf_save_to_bufferv(nint pix,out nint data,out nuint length,string format,nint keys,nint values,nint error);
    [DllImport(Gtk)] internal static extern int gtk_init_check(nint argc,nint argv);
    [DllImport(Gtk)] internal static extern void gtk_main();
    [DllImport(Gtk)] internal static extern void gtk_main_quit();
    [DllImport(Gtk)] internal static extern nint gtk_window_new(int type);
    [DllImport(Gtk)] internal static extern void gtk_window_set_title(nint window,string title);
    [DllImport(Gtk)] internal static extern void gtk_window_set_default_size(nint window,int width,int height);
    [DllImport(Gtk)] internal static extern int gtk_window_set_icon_from_file(nint window,string path,nint error);
    [DllImport(Gtk)] internal static extern void gtk_widget_set_size_request(nint widget,int width,int height);
    [DllImport(Gtk)] internal static extern void gtk_container_add(nint window,nint child);
    [DllImport(Gtk)] internal static extern void gtk_widget_show_all(nint widget);
    [DllImport(Gtk)] internal static extern void gtk_widget_destroy(nint widget);
    [DllImport(Gtk)] internal static extern int gtk_window_is_active(nint window);
    [DllImport(Gtk)] internal static extern nint gtk_message_dialog_new(nint parent,int flags,int type,int buttons,string format,string text);
    [DllImport(Gtk)] internal static extern void gtk_dialog_set_default_response(nint dialog,int response);
    [DllImport(Gtk)] internal static extern int gtk_dialog_run(nint dialog);
    [DllImport(Gtk)] internal static extern nint gtk_file_chooser_native_new(string title,nint parent,int action,nint accept,nint cancel);
    [DllImport(Gtk)] internal static extern void gtk_file_chooser_set_select_multiple(nint chooser,int multiple);
    [DllImport(Gtk)] internal static extern void gtk_file_chooser_set_current_name(nint chooser,string name);
    [DllImport(Gtk)] internal static extern void gtk_file_chooser_set_do_overwrite_confirmation(nint chooser,int confirm);
    [DllImport(Gtk)] internal static extern int gtk_native_dialog_run(nint dialog);
    [DllImport(Gtk)] internal static extern nint gtk_file_chooser_get_filenames(nint chooser);
    [DllImport(Gdk)] internal static extern nint gdk_atom_intern(string name,int onlyIfExists);
    [DllImport(Gtk)] internal static extern nint gtk_clipboard_get(nint selection);
    [DllImport(Gtk)] internal static extern void gtk_clipboard_set_text(nint clipboard,string text,int bytes);
    [DllImport(Gtk)] internal static extern nint gtk_clipboard_wait_for_text(nint clipboard);

    [DllImport(Web)] internal static extern uint webkit_get_major_version();
    [DllImport(Web)] internal static extern uint webkit_get_minor_version();
    [DllImport(Web)] internal static extern nint webkit_web_context_new_ephemeral();
    [DllImport(Web)] internal static extern nint webkit_web_context_get_security_manager(nint context);
    [DllImport(Web)] internal static extern void webkit_security_manager_register_uri_scheme_as_secure(nint security,string scheme);
    [DllImport(Web)] internal static extern void webkit_security_manager_register_uri_scheme_as_cors_enabled(nint security,string scheme);
    [DllImport(Web)] internal static extern void webkit_web_context_register_uri_scheme(nint context,string scheme,Request cb,nint data,nint destroy);
    [DllImport(Web)] internal static extern nint webkit_uri_scheme_request_get_uri(nint request);
    [DllImport(Web)] internal static extern void webkit_uri_scheme_request_finish(nint request,nint stream,long length,string contentType);
    [DllImport(Web)] internal static extern nint webkit_web_view_new_with_context(nint context);
    [DllImport(Web)] internal static extern nint webkit_web_view_get_user_content_manager(nint view);
    [DllImport(Web)] internal static extern int webkit_user_content_manager_register_script_message_handler(nint manager,string name);
    [DllImport(Web)] internal static extern void webkit_web_view_load_uri(nint view,string uri);
    [DllImport(Web)] internal static extern nint webkit_web_view_get_uri(nint view);
    [DllImport(Web)] internal static extern void webkit_web_view_evaluate_javascript(nint view,string script,nint length,nint world,nint source,nint cancel,nint cb,nint data);
    [DllImport(Web)] internal static extern nint webkit_javascript_result_get_js_value(nint result);
    [DllImport(Js)] internal static extern nint jsc_value_to_string(nint value);
    [DllImport(Web)] internal static extern nint webkit_navigation_policy_decision_get_navigation_action(nint decision);
    [DllImport(Web)] internal static extern nint webkit_navigation_action_get_request(nint action);
    [DllImport(Web)] internal static extern int webkit_navigation_action_is_user_gesture(nint action);
    [DllImport(Web)] internal static extern nint webkit_uri_request_get_uri(nint request);
    [DllImport(Web)] internal static extern void webkit_policy_decision_ignore(nint decision);
    [DllImport(Web)] internal static extern void webkit_permission_request_deny(nint request);
}
