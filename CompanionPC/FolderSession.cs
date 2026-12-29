using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FrameControlCenter;

// Only the PC chooses roots. A headset request can name one visible child at a time.
// The entire session, including permission for a second root, ends on disconnect.
internal sealed class FolderSession : IDisposable {
    readonly string home;
    readonly Func<string,CancellationToken,Task<string?>> choose;
    string root;
    public FolderSession(string home,Func<string,CancellationToken,Task<string?>> choose) {
        this.home=Current=root=home;
        this.choose=choose;
    }
    bool unavailable;
    string? approved;
    Task<string?>? picker;
    CancellationTokenSource? cancel;
    public string Current {get;private set;}
    public string Token {get;private set;}=NewToken();
    public string RequestId {get;private set;}="-";
    public string Result {get;private set;}="ok";
    public bool Picking=>picker!=null;
    public int Flags=>(Current!=root?1:0)|(approved!=null?2:0)|(Picking?4:0)|(Current==home?8:0);
    static string NewToken()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public bool CanTransfer(Request r)=>!unavailable&&!Picking&&r.IsTransfer&&
        r.Token==Token&&r.FramePath!=null;

    void Select(string next,string boundary) {
        Files.CheckShare(next);
        // Probe access before replacing a usable folder (e.g. on an ACL failure).
        using var probe=Directory.EnumerateFileSystemEntries(next).GetEnumerator();
        probe.MoveNext();
        if(next!=Current||boundary!=root)Token=NewToken();
        Current=next;
        root=boundary;
    }
    public void Stale(string id){RequestId=id;Result="error";}
    public void Browse(Request r,bool cancelled=false) {
        if(Picking)throw new InvalidOperationException();
        RequestId=r.Id;
        Result="error";
        if(r.Token!=Token||r.FramePath!="-"||(r.Action!="cd"&&r.Filename!="-"))return;
        if(cancelled){Result="cancel";return;}
        try {
            switch(r.Action) {
                case "home":Select(home,home);break;
                case "root" when approved!=null:Select(approved,approved);break;
                case "up" when Current!=root:Select(Directory.GetParent(Current)!.FullName,root);break;
                case "cd":
                    if(!Files.Safe(r.Filename)||!Files.List(Current,out _).Contains((-1,r.Filename)))return;
                    Select(Path.Combine(Current,r.Filename),root);
                    break;
                case "pick":
                    cancel=new();
                    picker=choose(Current,cancel.Token);
                    Result="pending";
                    return;
                default:return;
            }
            Result="ok";
        }catch(Exception){ReleasePicker();}
    }

    public bool Poll(bool cancelled) {
        if(picker==null)return false;
        if(cancelled)cancel!.Cancel();
        if(!picker.IsCompleted)return false;
        Result="error";
        try {
            var path=picker.GetAwaiter().GetResult();
            if(cancel!.IsCancellationRequested||path==null){Result="cancel";return true;}
            path=Path.TrimEndingDirectorySeparator(path);
            Select(path,path);
            approved=path;
            Result="ok";
        }catch(Exception){Result="error";}
        finally {ReleasePicker();}
        return true;
    }
    void ReleasePicker(){
        picker=null;
        cancel?.Dispose();
        cancel=null;
    }
    public void Dispose(){
        cancel?.Cancel();
        ReleasePicker();
    }

    public string Snapshot(Sensors sensors) {
        try {
            var entries=Files.List(Current,out var truncated);
            var free=Files.FreeSpace(Current);
            unavailable=false;
            return sensors.Snapshot(this,free,entries,truncated);
        }catch(Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) {
            // A removed device or vanished subdirectory must not take telemetry offline.
            // Invalidate the previous destination before accepting any more transfers.
            if(!Picking)Result="error";
            if(root==approved)approved=null;
            if(!unavailable||Current!=home)Token=NewToken();
            unavailable=true;
            Current=root=home;
            return sensors.Snapshot(this,-1,[],false);
        }
    }
}

internal static class FolderPicker {
    [DllImport("shell32.dll",ExactSpelling=true)]
    static extern int SHGetKnownFolderPath(in Guid id,uint flags,IntPtr token,out IntPtr path);
    public static string DefaultShare() {
        var downloads=new Guid("374DE290-123F-4565-9164-39C4925E467B");
        const uint dontVerify=0x4000; // Support a redirected or not-yet-created Downloads folder.
        int error=SHGetKnownFolderPath(in downloads,dontVerify,IntPtr.Zero,out var ptr);
        try {
            var path=error==0?Marshal.PtrToStringUni(ptr):null;
            if(string.IsNullOrEmpty(path))path=Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE")??
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
            return Path.Combine(path,"steam_frame");
        }finally{Marshal.FreeCoTaskMem(ptr);}
    }

    delegate bool WindowVisitor(IntPtr hwnd,IntPtr data);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint id,WindowVisitor visitor,IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp);

    // The overlay persists the shared language as the final field in its preferences.
    // Accept only known codes; never use text from the device as a Windows prompt.
    internal static string Title(string? preferences) {
        string? code=preferences!=null && (preferences.StartsWith("FrameORec-2\n",StringComparison.Ordinal)
            ||preferences.StartsWith("FrameCommander-1\n",StringComparison.Ordinal))
            ?preferences.TrimEnd().Split(' ')[^1]:null;
        return "Frame Commander • "+(code switch {
            "EN"=>"Share this folder and its subfolders with the headset until disconnect",
            "DE"=>"Ordner und Unterordner bis zur Trennung für das Headset freigeben",
            _=>"Открыть гарнитуре доступ к папке и её подпапкам до отключения"
        });
    }
    public static Task<string?> Show(string initial,CancellationToken cancellation,string title) {
        var result=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try {
                using var dialog=new FolderBrowserDialog {
                    Description=title,
                    UseDescriptionForTitle=true,
                    InitialDirectory=initial,
                    AutoUpgradeEnabled=true,
                    ShowNewFolderButton=true
                };
                using var timer=new System.Windows.Forms.Timer {Interval=150};
                timer.Tick+=(_,_)=>{
                    // Close even a background picker, restricted to this dedicated STA.
                    if(!cancellation.IsCancellationRequested)return;
                    EnumThreadWindows(GetCurrentThreadId(),(hwnd,_)=>{
                        if(IsWindowVisible(hwnd))PostMessageW(hwnd,0x0010,IntPtr.Zero,IntPtr.Zero); // WM_CLOSE
                        return true;
                    },IntPtr.Zero);
                };
                timer.Start();
                var ok=!cancellation.IsCancellationRequested&&dialog.ShowDialog()==DialogResult.OK;
                result.SetResult(ok&&!cancellation.IsCancellationRequested?dialog.SelectedPath:null);
            }catch(Exception e){result.TrySetException(e);}
        }) {IsBackground=true,Name="Companion PC folder picker"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }
}
