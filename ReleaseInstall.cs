using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

// Nothing in a release may select an arbitrary destination. Only the two application
// entries and the Linux manual can be replaced. All user data is beside them.
internal static class ReleaseInstall
{
    static bool Linux => OperatingSystem.IsLinux();
    static string Launcher => Linux ? "FrameCommander" : "Frame Commander.exe";
    static string Binary => Linux ? "resources/frame-commander" : Launcher;
    static string Library => Linux ? "resources/frame-commander.dll" : "resources/Frame Commander.dll";
    static readonly Regex FolderPattern=new(@"\A\.fc-update-[0-9a-f]{32}\z");

    internal static string CreateFolder(string root)
    {
        string path=Path.Combine(root,".fc-update-"+Guid.NewGuid().ToString("N"));
        if(OperatingSystem.IsLinux())Directory.CreateDirectory(path,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        else Directory.CreateDirectory(path);
        return path;
    }

    internal static void Cleanup(string path)
    {
        try{
            var info=new DirectoryInfo(path);
            if(info.Exists && FolderPattern.IsMatch(info.Name) && info.LinkTarget==null)
                info.Delete(true);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }

    internal static void Extract(string archive,string dest,bool linux,CancellationToken cancel)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        int entries=0;
        void WriteEntry(string name, bool directory, long length, Func<Stream?> open)
        {
            cancel.ThrowIfCancellationRequested();
            if(++entries>8000 || name.Length>512 || length<0 || length>512L*1024*1024 ||
                (total+=length)>1024L*1024*1024 || name.Contains('\\') || name.Contains(':') || name.Contains('\0'))
                throw new InvalidDataException();
            if(directory)name=name.TrimEnd('/');
            if(linux){
                const string prefix="FrameCommander-linux-x64";
                if(name==prefix && directory)return;
                if(!name.StartsWith(prefix+"/",StringComparison.Ordinal))throw new InvalidDataException();
                name=name[(prefix.Length+1)..];
            }
            if(!seen.Add(name) || name.Split('/').Any(s=>s is "" or "." or ".." || s.EndsWith(' ') || s.EndsWith('.')))
                throw new InvalidDataException();
            if(!(name.StartsWith("resources/",StringComparison.Ordinal) || (directory && name=="resources") ||
                (!directory && (linux ? name is "FrameCommander" or "README.md" : name=="Frame Commander.exe"))))
                throw new InvalidDataException();
            var target=Path.Combine(dest,name);
            if(directory){Directory.CreateDirectory(target);return;}
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write);
            if(length>0){
                // TarReader owns its sequential entry stream and needs it open when
                // advancing to the next header. ZIP entry streams are independent.
                var input=open()??throw new InvalidDataException();
                using var owned=linux?null:input;
                var buffer=new byte[65536];
                int n;
                while((n=input.Read(buffer))>0){
                    cancel.ThrowIfCancellationRequested();
                    if((length-=n)<0)throw new InvalidDataException();
                    output.Write(buffer,0,n);
                }
                if(length!=0)throw new InvalidDataException();
            }
            if(!OperatingSystem.IsWindows() && linux && name is "FrameCommander" or "resources/frame-commander")
                File.SetUnixFileMode(target,(UnixFileMode)0x1ed);
        }
        if(linux){
            using var input=File.OpenRead(archive);
            using var gzip=new GZipStream(input,CompressionMode.Decompress);
            using var tar=new TarReader(gzip);
            while(tar.GetNextEntry() is {} item){
                if(item.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory))
                    throw new InvalidDataException();
                WriteEntry(item.Name,item.EntryType==TarEntryType.Directory,item.Length,()=>item.DataStream);
            }
        }else{
            using var zip=ZipFile.OpenRead(archive);
            foreach(var item in zip.Entries){
                if(((item.ExternalAttributes>>16)&0xf000)==0xa000)throw new InvalidDataException();
                WriteEntry(item.FullName,item.FullName.EndsWith('/'),item.Length,item.Open);
            }
        }
        foreach(string expected in linux
            ? new[]{"FrameCommander","resources/frame-commander","resources/frame-commander.dll","README.md"}
            : new[]{"Frame Commander.exe","resources/Frame Commander.dll"})
            if(new FileInfo(Path.Combine(dest,expected)) is not { Exists:true, Length:>0 })throw new InvalidDataException();
    }

    internal static void CheckRuntime(string ready,CommanderUpdates.Package kind)
    {
        string resources=Path.Combine(ready,"resources");
        string assembly=kind==CommanderUpdates.Package.Linux ? "frame-commander" : "Frame Commander";
        string[] runtime=kind switch {
            CommanderUpdates.Package.Windows => [],
            CommanderUpdates.Package.Portable => ["coreclr.dll","hostfxr.dll","hostpolicy.dll"],
            CommanderUpdates.Package.Linux => ["libcoreclr.so","libhostfxr.so","libhostpolicy.so"],
            _ => throw new InvalidDataException()
        };
        foreach(string name in runtime.Append(assembly+".deps.json").Append(assembly+".runtimeconfig.json"))
            if(new FileInfo(Path.Combine(resources,name)) is not { Exists:true, Length:>0 })throw new InvalidDataException();
    }

    internal static void Prepare(string file,string folder,CommanderUpdates.Package kind,CancellationToken cancel)
    {
        bool linux=kind==CommanderUpdates.Package.Linux;
        string ready=Path.Combine(folder,"ready");
        Extract(file,ready,linux,cancel);
        CheckRuntime(ready,kind);
        // Keep the worker outside the tree being swapped, including on Windows
        // where executable files remain locked for the process lifetime.
        Extract(file,Path.Combine(folder,"worker"),linux,cancel);
        File.Delete(file);
    }

    internal static void Start(string folder,string file,CommanderUpdates.Package kind)
    {
        var root=Profiles.AppFolder;
        if(!File.Exists(Path.Combine(root,Launcher)) || !File.Exists(Path.Combine(root,Library)))
            throw new InvalidDataException();
        var setup=kind==CommanderUpdates.Package.Setup;
        var start=new ProcessStartInfo(setup ? file : Path.Combine(folder,"worker",Binary)){
            UseShellExecute=false,WorkingDirectory=root
        };
        if(setup){
            start.ArgumentList.Add("/LANG="+CommanderLanguage.Current.Code);
            start.ArgumentList.Add("/DIR="+root);
        }else{
            start.ArgumentList.Add("--apply-release");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
        }
        using var child=Process.Start(start)??throw new IOException();
        if(setup)File.WriteAllText(Path.Combine(folder,"complete"),child.Id.ToString());
    }

    internal static void Swap(string root,string ready,string backup,bool linux,Action? activate=null)
    {
        string launcher=linux?"FrameCommander":"Frame Commander.exe";
        string[] names=linux?["resources","README.md",launcher]:["resources",launcher];
        if(Directory.Exists(backup))throw new IOException();
        Directory.CreateDirectory(backup);
        var moved=new Stack<(string From,string To)>();
        void Move(string from,string to,string name){
            var before=Path.Combine(from,name);
            var after=Path.Combine(to,name);
            if(name=="resources")Directory.Move(before,after);
            else File.Move(before,after);
            moved.Push((before,after));
        }
        try{
            foreach(var name in names)
                if(name!="README.md" || File.Exists(Path.Combine(root,name)))Move(root,backup,name);
            foreach(var name in names)Move(ready,root,name);
            // Starting the new launcher belongs to the same rollback boundary as the moves.
            activate?.Invoke();
        }catch{
            foreach(var pair in moved){
                if(Directory.Exists(pair.To))Directory.Move(pair.To,pair.From);
                else File.Move(pair.To,pair.From);
            }
            throw;
        }
    }

    // Only the copy started inside our private staging directory may perform the swap.
    internal static int? HandleWorker(string[] args)
    {
        if(args is not ["--apply-release",var value])return null;
        var worker=new DirectoryInfo(Profiles.AppFolder);
        if(worker.Name!="worker" || worker.Parent is not { Parent: {} parent } stage ||
            !FolderPattern.IsMatch(stage.Name) || !int.TryParse(value,out int pid) || pid<=0 ||
            worker.LinkTarget!=null || stage.LinkTarget!=null)return 1;
        string root=parent.FullName;
        try{
            try{
                using var previous=Process.GetProcessById(pid);
                if(!previous.WaitForExit(60000))throw new TimeoutException();
            }catch(ArgumentException){ /* already closed */ }
            var ready=Path.Combine(stage.FullName,"ready");
            if(!File.Exists(Path.Combine(root,Library)) || !File.Exists(Path.Combine(ready,Library)) ||
                !File.Exists(Path.Combine(ready,Binary)) || new DirectoryInfo(ready).LinkTarget!=null)
                throw new InvalidDataException();
            string backup=Path.Combine(root,".fc-previous-"+stage.Name[11..]);
            Swap(root,ready,backup,Linux,()=>{
                var marker=Path.Combine(stage.FullName,"complete");
                File.WriteAllText(marker,Environment.ProcessId.ToString());
                try{
                    using var app=Process.Start(new ProcessStartInfo(Path.Combine(root,Binary)){
                        WorkingDirectory=root,UseShellExecute=false
                    })??throw new IOException();
                }catch{
                    File.Delete(marker);
                    throw;
                }
            });
            return 0;
        }catch(Exception e){
            var msg="Frame Commander update failed. Check the installation folder and backup.\n"+
                "Не удалось обновить Frame Commander. Проверьте папку программы и резервную копию.\n"+e.Message;
#if LINUX_DESKTOP
            Console.Error.WriteLine(msg);
            File.WriteAllText(Path.Combine(stage.FullName,"error.log"),msg);
#else
            MessageBox.Show(msg,"Frame Commander",MessageBoxButtons.OK,MessageBoxIcon.Error);
#endif
            return 1;
        }
    }

    internal static void CleanCompleted()
    {
        if(new DirectoryInfo(AppContext.BaseDirectory).Name!="resources")return;
        try{
            foreach(string path in Directory.EnumerateDirectories(Profiles.AppFolder,".fc-update-*")){
                var dir=new DirectoryInfo(path);
                if(!FolderPattern.IsMatch(dir.Name) || dir.LinkTarget!=null)continue;
                var marker=new FileInfo(Path.Combine(path,"complete"));
                if(!marker.Exists || marker.Length>12 || marker.LinkTarget!=null ||
                   !int.TryParse(File.ReadAllText(marker.FullName),out var pid) || pid<=0)continue;
                try{
                    using var worker=Process.GetProcessById(pid);
                    if(!worker.WaitForExit(5000))continue;
                }catch(ArgumentException){}
                Cleanup(path);
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.ComponentModel.Win32Exception){}
    }
}
