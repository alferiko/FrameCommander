using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using static FrameControlCenter.Native;

namespace FrameControlCenter;

internal static class LinuxDesktop
{
    public static int Run(string[] args)
    {
        try
        {
            if(args is ["--frameport-worker",..])return FramePort.RunLinuxWorker(args[1..]);
            if(args is ["--version"]){Console.WriteLine("Frame Commander "+Program.Version+" (Linux preview)");return 0;}
            if(!OperatingSystem.IsLinux() || gtk_init_check(0,0)==0)
                throw new InvalidOperationException(L10n.T("linux.display"));
            if(webkit_get_major_version()!=2 || webkit_get_minor_version()<40)
                throw new InvalidOperationException("WebKitGTK 4.1 (2.40+)");
            SynchronizationContext.SetSynchronizationContext(new GtkContext());
            return new MainForm(!args.Contains("--no-autoconnect")).RunWindow();
        }
        catch(DllNotFoundException ex){DiagnosticJournal.Fatal(ex);Console.Error.WriteLine(L10n.T("linux.dependencies")+"\n"+ex.Message);return 2;}
        catch(Exception ex){DiagnosticJournal.Fatal(ex);Console.Error.WriteLine(ex.Message);return 1;}
    }
}

internal sealed class GtkContext : SynchronizationContext
{
    static readonly Source Run = ptr =>
    {
        var handle=GCHandle.FromIntPtr(ptr);
        try { ((Action)handle.Target!)(); }
        catch(Exception ex){ Console.Error.WriteLine(ex.Message); }
        finally { handle.Free(); }
        return 0;
    };
    public static void Queue(Action task)=>g_idle_add(Run,GCHandle.ToIntPtr(GCHandle.Alloc(task)));
    public override void Post(SendOrPostCallback d,object? state)=>Queue(()=>d(state));
    public override SynchronizationContext CreateCopy()=>this;
}

internal sealed partial class MainForm
{
    const string Scheme="framecommander", Origin=Scheme+"://app/";
    const string PolicyText="default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; media-src 'self' blob:; connect-src 'self'; img-src 'self' data: https://f-droid.org https://*.steamstatic.com https://*.fbcdn.net https://*.oculuscdn.com; base-uri 'none'; form-action 'none'";
    readonly int uiThread=Environment.CurrentManagedThreadId;
    nint window, webView;
    bool IsDisposed=>window==0;
    bool WindowActive=>!IsDisposed && gtk_window_is_active(window)!=0;
    void BeginInvoke(Action action)=>GtkContext.Queue(()=>{if(!IsDisposed)action();});
    void Close()
    {
        if(IsDisposed || !TryClose())return;
        var old=window;
        window=webView=0;
        gtk_widget_destroy(old);
        gtk_main_quit();
    }

    internal int RunWindow()
    {
        window=gtk_window_new(0);
        gtk_window_set_title(window,"Frame Commander");
        gtk_window_set_default_size(window,1340,850);
        gtk_widget_set_size_request(window,920,600);
        gtk_window_set_icon_from_file(window,Path.Combine(AppContext.BaseDirectory,"app-icon.png"),0);
        On(window,"delete-event",(Delete)((_,_,_)=>{BeginInvoke(Close);return 1;}));

        // Ephemeral storage and a private URI scheme keep the privileged bridge off the network.
        nint context=webkit_web_context_new_ephemeral();
        var security=webkit_web_context_get_security_manager(context);
        webkit_security_manager_register_uri_scheme_as_secure(security,Scheme);
        webkit_security_manager_register_uri_scheme_as_cors_enabled(security,Scheme);
        Request serve=Serve;
        webkit_web_context_register_uri_scheme(context,Scheme,serve,0,0);
        webView=webkit_web_view_new_with_context(context);
        g_object_unref(context);
        var manager=webkit_web_view_get_user_content_manager(webView);
        On(manager,"script-message-received::commander",(Native.Message)OnMessage);
        if(webkit_user_content_manager_register_script_message_handler(manager,"commander")==0)
            throw new InvalidOperationException("WebKitGTK script handler");
        On(webView,"decide-policy",(Policy)Navigate);
        On(webView,"permission-request",(Delete)((_,request,_)=>{webkit_permission_request_deny(request);return 1;}));
        On(webView,"context-menu",(ContextMenu)((_,_,_,_,_)=>1));
        EnableFileDrops();
        gtk_container_add(window,webView);
        NetworkAddressChangedEventHandler change=(_,_)=>Event("linksChanged",true);
        NetworkChange.NetworkAddressChanged+=change;
        gtk_widget_show_all(window);
        webkit_web_view_load_uri(webView,Origin);
        gtk_main();
        NetworkChange.NetworkAddressChanged-=change;
        GC.KeepAlive(serve);
        return 0;
    }
    int Navigate(nint view,nint decision,int type,nint data)
    {
        if(type!=0 && type!=1)return 0; // Response policy.
        var action=webkit_navigation_policy_decision_get_navigation_action(decision);
        var address=Text(webkit_uri_request_get_uri(webkit_navigation_action_get_request(action)));
        if(type==0 && address==Origin && pendingCopy==null && job==null && !shuttingDown)
        {
            CloseTerminals();
            return 0;
        }
        bool user=webkit_navigation_action_is_user_gesture(action)!=0;
        webkit_policy_decision_ignore(decision);
        if(user && Uri.TryCreate(address,UriKind.Absolute,out var link) &&
           link.Scheme=="https" && !link.IsLoopback && link.Host!="frame.internal")
            BeginInvoke(()=>{
                if(!Confirm(L10n.T("native.openInBrowser")+"\n"+link.AbsoluteUri))return;
                try{Process.Start(new ProcessStartInfo(link.AbsoluteUri){UseShellExecute=true});}
                catch(Exception e){Event("notice",e.Message);}
            });
        return 1;
    }

    internal static (byte[] Bytes,string Type) ReadResource(CommanderLanguage lang,string uri)
    {
        if(!uri.StartsWith(Origin,StringComparison.Ordinal))throw new FileNotFoundException();
        var name=uri[Origin.Length..];
        var mime=name switch {
            ""=>"text/html; charset=utf-8",
            "shell.css" or "xterm.css"=>"text/css; charset=utf-8",
            "language.js" or "shell.js" or "xterm.js" or "addon-fit.js"=>"text/javascript; charset=utf-8",
            "frame.png" or "frame-arcturus.png" or "about.png"=>"image/png",
            "headset.svg"=>"image/svg+xml",
            "triage.mp3"=>"audio/mpeg","companion_cube.glb"=>"model/gltf-binary",
            _=>throw new FileNotFoundException()
        };
        using var input=lang.Open(name==""?"index.html":name);
        using var buffer=new MemoryStream();
        input.CopyTo(buffer);
        if(name is "" or "language.js" or "shell.css")
        {
            var text=Encoding.UTF8.GetString(buffer.ToArray());
            if(name=="")text=text.Replace("<head>","<head><meta http-equiv=\"Content-Security-Policy\" content=\""+PolicyText+"\">");
            if(name=="shell.css")text+="\n.titlebar .wc{display:none!important} body{font-family:Inter,'Noto Sans',sans-serif}";
            if(name=="language.js")text+="\n"+Resources.Read("linux.js");
            return (Encoding.UTF8.GetBytes(text),mime);
        }
        return (buffer.ToArray(),mime);
    }
    void Serve(nint request,nint data)
    {
        (byte[] Bytes,string Type) file;
        try{file=ReadResource(CommanderLanguage.Current,Text(webkit_uri_scheme_request_get_uri(request))??"");}
        catch(Exception)
        {
            file=([],"text/plain");
        }
        var stream=Input(file.Bytes);
        try{webkit_uri_scheme_request_finish(request,stream,file.Bytes.Length,file.Type);}
        finally{g_object_unref(stream);}
    }
    void OnMessage(nint manager,nint result,nint data)
    {
        if(shuttingDown || webView==0 || Text(webkit_web_view_get_uri(webView))!=Origin)return;
        var json=Take(jsc_value_to_string(webkit_javascript_result_get_js_value(result)));
        if(json==null)return;
        // Dispatch outside WebKit's call stack, especially for modal native dialogs.
        BeginInvoke(()=>{if(!shuttingDown)Receive(json);});
    }
    void Send(object message)
    {
        if(shuttingDown || IsDisposed)return;
        if(Environment.CurrentManagedThreadId!=uiThread){BeginInvoke(()=>Send(message));return;}
        if(Text(webkit_web_view_get_uri(webView))!=Origin)return;
        string js="window.frameBridge?.deliver("+JsonSerializer.Serialize(message,Json)+");void 0";
        webkit_web_view_evaluate_javascript(webView,js,-1,0,0,0,0,0);
    }
    bool Confirm(string text,string title="Frame Commander")
    {
        if(Environment.CurrentManagedThreadId!=uiThread)
        {
            var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            GtkContext.Queue(()=> {
                try{result.TrySetResult(!shuttingDown && Confirm(text,title));}
                catch(Exception e){result.TrySetException(e);}
            });
            return result.Task.GetAwaiter().GetResult();
        }
        if(IsDisposed)return false;
        var dialog=gtk_message_dialog_new(window,1,2,4,"%s",text);
        try
        {
            gtk_window_set_title(dialog,title);
            gtk_dialog_set_default_response(dialog,-9);
            return gtk_dialog_run(dialog)==-8;
        }
        finally{gtk_widget_destroy(dialog);}
    }
    internal string? ChooseFile(string title,string? suggested=null) =>
        Choose(title,suggested==null?0:1,false,suggested).FirstOrDefault();

    object? Pick(string kind)
    {
        var title=L10n.T(kind switch {"folder"=>"index.gameFolder","key"=>"native.privateSshKey",
            "android"=>"catalog.importAndroidGame",_=>"native.gameExecutable"});
        var paths=Choose(title,kind=="folder"?2:0,kind=="android",null);
        if(paths.Length<=1)return paths.FirstOrDefault();
        if(job!=null||inspecting)throw new IOException(L10n.T("native.waitForTheCurrentOperationTo"));
        package=null;
        return archive.SelectAndroid(paths);
    }
    string[] Choose(string title,int action,bool multiple,string? suggested)
    {
        var picker=gtk_file_chooser_native_new(title,window,action,0,0);
        try
        {
            gtk_file_chooser_set_select_multiple(picker,multiple?1:0);
            if(suggested!=null)
            {
                gtk_file_chooser_set_current_name(picker,suggested);
                gtk_file_chooser_set_do_overwrite_confirmation(picker,1);
            }
            if(gtk_native_dialog_run(picker)!=-3)return [];
            var list=gtk_file_chooser_get_filenames(picker);
            var paths=new List<string>();
            try
            {
                for(var item=list;item!=0;item=Marshal.ReadIntPtr(item,IntPtr.Size))
                    if(Take(Marshal.ReadIntPtr(item)) is { } path)paths.Add(path);
            }
            finally{g_slist_free(list);}
            return paths.ToArray();
        }
        finally{g_object_unref(picker);}
    }
}

internal static class Clipboard
{
    static nint Board=>gtk_clipboard_get(gdk_atom_intern("CLIPBOARD",0));
    public static void SetText(string text)=>gtk_clipboard_set_text(Board,text,-1);
    public static string GetText()=>Take(gtk_clipboard_wait_for_text(Board))??"";
}
