using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;
[assembly:DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory|DllImportSearchPath.System32|DllImportSearchPath.UseDllDirectoryForDependencies)]
namespace FrameControlCenter;

[StructLayout(LayoutKind.Sequential)]
internal struct Sensors {
    public double Game,Fps,Latency,Cpu,Gpu,Used,Total,CpuTemp,GpuTemp;
    [DllImport("CompanionSensors",CallingConvention=CallingConvention.Cdecl)]
    static extern void readSensors(out Sensors data,int compositorRunning);
    [DllImport("CompanionSensors",CallingConvention=CallingConvention.Cdecl)]
    public static extern void closeSensors();

    static bool Running(string name) {
        var found=Process.GetProcessesByName(name);
        try { return found.Any(p=>p.SessionId==SessionId && !p.HasExited); }
        catch {return false;}
        finally {foreach(var p in found)p.Dispose();}
    }
    static readonly int SessionId=Process.GetCurrentProcess().SessionId;
    public static Sensors Sample(bool allowVr=true) {
        readSensors(out var data,allowVr&&Running("vrserver")&&Running("vrcompositor")?1:0);
        return data;
    }
    public string Snapshot(FolderSession session,double disk,IEnumerable<(long size,string name)> entries,bool truncated) {
        const int maxBytes=512*1024;
        var sample=this;
        string header(int flags)=>FormattableString.Invariant($"{Environment.MachineName}\t{sample.Game}\t{sample.Fps:0.##}\t{sample.Latency:0.###}\t{sample.Cpu}\t{sample.Gpu}\t{sample.Used:0.##}\t{sample.Total:0.##}\t{sample.CpuTemp}\t{sample.GpuTemp}\t{disk:0.##}\t{session.Current}\t{session.Token}\t{flags}\t{session.RequestId}\t{session.Result}\n");
        var sb=new StringBuilder();
        // Reserve the longest possible header so the truncation flag always fits.
        int remaining=maxBytes-Encoding.UTF8.GetByteCount(header(session.Flags|16));
        foreach(var f in entries) {
            var line=FormattableString.Invariant($"{f.size}\t{f.name}\n");
            remaining-=Encoding.UTF8.GetByteCount(line);
            if(remaining<0){truncated=true;break;}
            sb.Append(line);
        }
        return sb.Insert(0,header(session.Flags|(truncated?16:0))).ToString();
    }
}

internal record Request(string Id,string Action,string Filename,string Token,string FramePath) {
    public bool IsTransfer=>Action is "get" or "put";
    public static Request? Parse(string header) {
        var words=header.TrimEnd('\n','\r').Split('\t');
        if(words.Length!=5||!Regex.IsMatch(words[0],@"\A[0-9a-fA-F]{1,64}\z"))return null;
        if(words[1] is not ("get" or "put" or "cd" or "up" or "root" or "home" or "pick"))return null;
        return new(words[0],words[1],words[2],words[3],words[4]);
    }
}

internal static class Files {
    public const string Link="/.local/share/frame-commander-companion/link/";
    public const int Limit=8192;
    const FileAttributes Excluded=FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint;
    static readonly UTF8Encoding Utf8=new(false,true);
    public static bool Safe(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length<=255 && !name.StartsWith('.') &&
        !name.EndsWith(' ')&&!name.EndsWith('.') && !name.Any(char.IsControl) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars())<0 && Utf8.GetByteCount(name)<=255 &&
        !Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    public static void CheckShare(string dir,bool create=false) {
        if(!Path.IsPathFullyQualified(dir)||dir.StartsWith(@"\\")||dir.Any(char.IsControl)||
            Path.GetFullPath(dir)!=dir||Path.GetPathRoot(dir) is not {Length:3} drive||dir==drive||
            new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("Папка обмена недоступна.");
        // Walk from the drive down, checking each ancestor before accessing its child.
        string at=drive;
        foreach(var part in dir[drive.Length..].Split('\\')) {
            if(part.Length==0||part.EndsWith(' ')||part.EndsWith('.')||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new InvalidDataException();
            at=Path.Combine(at,part);
            if(create&&!Directory.Exists(at))Directory.CreateDirectory(at);
            var attr=File.GetAttributes(at);
            if(!attr.HasFlag(FileAttributes.Directory)||(attr&FileAttributes.ReparsePoint)!=0||
                (at==dir&&(attr&Excluded)!=0))throw new InvalidDataException("Папка обмена недоступна.");
        }
    }
    public static double FreeSpace(string dir)=>new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace/1073741824d;

    public static List<(long size,string name)> List(string dir,out bool truncated) {
        CheckShare(dir);
        var parent=new DirectoryInfo(dir);
        var entries=new List<(long size,string name)>();
        truncated=false;
        foreach(var item in parent.EnumerateDirectories().Concat<FileSystemInfo>(parent.EnumerateFiles())){
            try {
                if((item.Attributes&Excluded)!=0||!Safe(item.Name))continue;
                if(entries.Count>=Limit){truncated=true;break;}
                entries.Add((item is FileInfo file?file.Length:-1,item.Name));
            }catch(Exception e) when (e is IOException or UnauthorizedAccessException or EncoderFallbackException){continue;}
        }
        entries.Sort((a,b)=>(a.size<0)==(b.size<0)?StringComparer.OrdinalIgnoreCase.Compare(a.name,b.name):a.size<0?-1:1);
        return entries;
    }

    public static bool ValidFramePath(string path,string home,string user) {
        if(!path.StartsWith('/')||path.Contains('\\')||path.Any(char.IsControl)||Utf8.GetByteCount(path)>4095||
            path[1..].Split('/').Any(p=>p.Length==0||p.StartsWith('.')||Utf8.GetByteCount(p)>255))return false;
        if(home.Length>1&&(path==home||path.StartsWith(home+"/",StringComparison.Ordinal)))return true;
        return user.Length>0&&!user.Contains('/')&&path.StartsWith("/run/media/"+user+"/",StringComparison.Ordinal);
    }

    public static string? Read(SftpClient s,string path) {
        try {
            var f=s.Get(path);
            if(!f.IsRegularFile||f.IsSymbolicLink||f.FullName!=path)return null;
            if(f.Length>8192)return "";
            using var input=s.OpenRead(path);
            var b=new byte[8193];
            int n=input.ReadAtLeast(b,b.Length,false);
            if(n>=b.Length)return "";
            return Utf8.GetString(b,0,n);
        } catch(SftpPathNotFoundException){return null;}
          catch(DecoderFallbackException){return "";}
    }
    // SSH.NET canonicalizes names for rename/delete. Never target a resolved link.
    internal static bool RegularRemote(SftpClient s,string path) {
        try {
            var f=s.Get(path);
            if(f.FullName!=path||f.IsSymbolicLink||!f.IsRegularFile)throw new InvalidDataException();
            return true;
        }catch(SftpPathNotFoundException){return false;}
    }
    public static void DeleteRemote(SftpClient s,string path){
        if(RegularRemote(s,path))s.DeleteFile(path);
    }
    public static void Atomic(SftpClient s,string path,string text) {
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        bool made=false;
        try {
            using(var output=s.Open(tmp,FileMode.CreateNew,FileAccess.Write)){
                made=true;output.Write(Utf8.GetBytes(text));
            }
            RegularRemote(s,path);
            s.RenameFile(tmp,path,true);
            made=false;
        }finally{if(made&&s.IsConnected)try{DeleteRemote(s,tmp);}catch{}}
    }
    public static void CheckRemoteFolder(SftpClient s,string path) {
        CheckRemoteFolder(path,prefix=>{
            // SSH.NET can resolve a link before LSTAT, so also compare the returned absolute path.
            var folder=s.Get(prefix);
            return folder.FullName==prefix&&folder.IsDirectory&&!folder.IsSymbolicLink;
        });
    }
    internal static void CheckRemoteFolder(string path,Func<string,bool> realDirectory) {
        var prefix="";
        foreach(var part in path.TrimEnd('/')[1..].Split('/')){
            prefix+="/"+part;
            if(!realDirectory(prefix))throw new InvalidDataException("Ожидается каталог.");
        }
    }
}

internal sealed class Transfer(Request request, string share) {
    public readonly Request Job=request;
    public volatile bool Cancel;
    long sent,total;
    readonly Stopwatch clock=new();
    string status="running",message="Подключение";
    readonly object gate=new();

    public string Progress(){
        lock(gate){
            var n=Interlocked.Read(ref sent);
            long speed=clock.ElapsedMilliseconds>0?(long)(n/clock.Elapsed.TotalSeconds):0;
            return $"{Job.Id}\t{status}\t{n}\t{Interlocked.Read(ref total)}\t{speed}\t{message}\n";
        }
    }
    public void Finish(string state,string text){
        lock(gate){status=state;message=text;clock.Stop();}
    }
    void CheckCancel(){
        if(Cancel)throw new OperationCanceledException();
    }
    public void Copy(Stream from, Stream to,long size) {
        Interlocked.Exchange(ref total,size);
        lock(gate){message="Копирование";clock.Restart();}
        var buf=new byte[256*1024];
        while(sent<size) {
            CheckCancel();
            int n=from.Read(buf,0,(int)Math.Min(buf.Length,size-sent));
            if(n==0)throw new EndOfStreamException();
            to.Write(buf,0,n);
            Interlocked.Add(ref sent,n);
        }
        to.Flush();CheckCancel();
        if(from.ReadByte()>=0)throw new IOException("Файл изменился.");
    }
    // The destination is only visible after the complete file has been flushed.
    // Always use a new temporary file, and never unlink an existing destination.
    internal void Get(Func<string,Stream> create,Action<string> publish,Action<string> discard) {
        if(!Files.Safe(Job.Filename)||!Files.List(share,out _).Any(f=>f.size>=0&&f.name==Job.Filename))throw new FileNotFoundException();
        using var input=File.Open(Path.Combine(share,Job.Filename),FileMode.Open,FileAccess.Read,FileShare.Read);
        Files.CheckShare(share);
        if((File.GetAttributes(input.Name)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        var tmp=".fc-"+Guid.NewGuid().ToString("N")+".part";
        bool staging=false;
        try {
            using(var output=create(tmp)){
                staging=true;Copy(input,output,input.Length);
            }
            CheckCancel();publish(tmp);
            staging=false;
        }finally {if(staging)try{discard(tmp);}catch{}}
    }
    internal void Put(Stream input,long size) {
        Files.CheckShare(share);
        if(!Files.Safe(Job.Filename)||size<0)throw new InvalidDataException();
        if(size>new DriveInfo(Path.GetPathRoot(share)!).AvailableFreeSpace-67108864L)throw new IOException();
        string temp=Path.Combine(share,".fc-"+Guid.NewGuid().ToString("N")+".part");
        bool staging=false;
        try {
            using(var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                staging=true;Copy(input,output,size);
            }
            Files.CheckShare(share);
            CheckCancel();File.Move(temp,Path.Combine(share,Job.Filename),false);
            staging=false;
        }finally { if(staging)try{Files.CheckShare(share);File.Delete(temp);}catch{} }
    }
    public void Run(Func<SftpClient> connect){
        try {
            if(!Files.Safe(Job.Filename)){Finish("error","Недопустимое имя файла");return;}
            CheckCancel();
            using var s=connect();
            var home=s.WorkingDirectory.TrimEnd('/');
            var path=Job.FramePath;
            if(!Files.ValidFramePath(path,home,s.ConnectionInfo.Username))throw new InvalidDataException();
            Files.CheckRemoteFolder(s,path);
            var folder=path+"/";
            Files.CheckShare(share);
            var remote=folder+Job.Filename;
            var local=Path.Combine(share,Job.Filename);
            CheckCancel();
            if(Job.Action=="get"){
                if(s.Exists(remote)){Finish("error","Файл уже есть на гарнитуре");return;}
                Get(tmp=>s.Open(folder+tmp,FileMode.CreateNew,FileAccess.Write),
                    tmp=>{
                        Files.CheckRemoteFolder(s,path);
                        CheckCancel();
                        if(s.Exists(remote)||!Files.RegularRemote(s,folder+tmp))throw new IOException();
                        s.RenameFile(folder+tmp,remote,false);
                    },
                    tmp=>Files.DeleteRemote(s,folder+tmp));
            }else{
                var info=s.Get(remote);
                if(info.FullName!=remote||!info.IsRegularFile||info.IsSymbolicLink||info.Length<0){Finish("error","Ожидается обычный файл");return;}
                if(File.Exists(local)||Directory.Exists(local)){Finish("error","Файл уже есть на ПК");return;}
                using var input=s.OpenRead(remote);
                Put(input,info.Length);
            }
            Finish("done","Скопировано");
        }catch(OperationCanceledException){Finish("cancelled","Передача отменена");}
         catch(Exception e) when (e is SftpPathNotFoundException or SftpPermissionDeniedException or InvalidDataException or UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException){Finish("error","Файл или папка недоступны");}
         catch(Exception){Finish("error","Не удалось скопировать файл. Проверьте подключение и свободное место");}
    }
}
