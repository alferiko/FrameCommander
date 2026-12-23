using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal sealed partial class DeviceTools
{
    sealed record SavedFile(string Relative,long Size,string Sha256,string? Game=null);
    sealed record Candidate(string Path,long Size,string Title);
    // The remote scanner supplies candidates only. Revalidate each entry locally,
    // including when loading a manifest that could have been edited on disk.
    internal static string? SaveGroup(string path)
    {
        if(path.Length>2048||path.Contains('\\')||path.Any(char.IsControl)||
            path.Split('/').Any(s=>s is "" or "." or ".."))return null;
        var proton=Regex.Match(path,@"^(?:\.local/share/Steam|SteamLibrary)/steamapps/compatdata/([0-9]{1,10})/pfx/drive_c/users/steamuser/(?:Saved Games|Documents|AppData/(?:Local|LocalLow|Roaming))/(.+)$");
        var linux=Regex.Match(path,@"^(?:\.local/share|\.config)/([^./][^/]*?)/(.+)$");
        if(!proton.Success&&(!linux.Success||linux.Groups[1].Value.ToLowerInvariant() is "steam" or "openvr" or "autostart" or "systemd" or "applications" or "chromium" or "google-chrome"))return null;
        var tail=(proton.Success?proton:linux).Groups[2].Value;
        if(tail.Split('/').Any(s=>s.StartsWith('.')||Regex.IsMatch(s,@"^(cache|logs?|cookies?|temp|webcache|cef|plugins|systemd|autostart|crashes)$",RegexOptions.IgnoreCase)))return null;
        var file=tail.Split('/')[^1];
        if(Regex.IsMatch(file,@"password|login|account|credential|token|cookie|secret|authdata|sign.in",RegexOptions.IgnoreCase))return null;
        var direct=Regex.IsMatch(file,@"\.(sav\d*|save|savegame|ess|fos|sl2|rpgsave|srm|plr|wld|state)$",RegexOptions.IgnoreCase);
        var saved=Regex.IsMatch(tail,@"(?:^|/)(?:saves?|savegames?|saved games|save data|savedata|save files|saveslots|players|worlds)/|(?:^|/)(?:save|slot|profile\d|progress|user\d)",RegexOptions.IgnoreCase);
        if(!direct&&!(saved&&Regex.IsMatch(file,@"\.(dat|bin|json|xml|db|vdf|zip)$|^SaveGameInfo$|_\d{5,}$",RegexOptions.IgnoreCase)))return null;
        if(proton.Success)return "proton:"+proton.Groups[1].Value;
        var title=linux.Groups[1].Value;
        if(title=="unity3d"&&tail.Split('/').Length>=3)title+="/"+string.Join("/",tail.Split('/').Take(2));
        if(title=="godot"&&tail.StartsWith("app_userdata/")&&tail.Split('/').Length>=3)title+="/"+tail.Split('/')[1];
        return "linux:"+title;
    }
    string BackupDir=>Path.Combine(dataRoot??Filesystem.KnownFolder("::documents"),"SteamFrame",L10n.T("controls.backups"),DeviceKey);
    static bool Supported(string rel,bool android)=>
        rel is ".config/openvr/steamvr.vrsettings" or ".local/share/Steam/config/steamvr.vrsettings" or ".local/share/Steam/config/config.vdf"||
        Regex.IsMatch(rel,@"^\.local/share/Steam/userdata/\d+/(?:config/(?:shortcuts|localconfig)\.vdf|\d+/(?:remote/[^/].*|remotecache\.vdf))\z")||
        (android&&Regex.IsMatch(rel,@"^Applications/Android/[\w.-]+/(?:meta\.json|data/.+)\z"))||SaveGroup(rel)!=null;
    object Backup(JsonElement req)
    {
        var op=req.GetProperty("action").GetString();
        var remote=device.Files;
        var home=device.Home.TrimEnd('/');
        bool Option(string key,bool fallback)=>req.TryGetProperty(key,out var v)?v.GetBoolean():fallback;
        var android=Option("android",false);
        var settings=Option("settings",true);
        var saves=Option("saves",true);
        var proton=Option("proton",false);
        var linux=Option("linux",false);
        var filter=req.TryGetProperty("games",out var games)&&games.ValueKind==JsonValueKind.Array?
            games.Deserialize<string[]>()!.ToHashSet(StringComparer.Ordinal):null;
        bool Chosen(string group)=>(group.StartsWith("linux:")?linux:proton)&&(filter==null||filter.Contains(group));
        bool Included(string name)=>name.StartsWith("Applications/Android/")?android:
            SaveGroup(name) is string g?Chosen(g):name.Contains("/remote/")||name.EndsWith("/remotecache.vdf")?saves:settings;
        object Groups(IEnumerable<Candidate> rows)=>rows.Select(x=>(row:x,key:SaveGroup(x.Path))).Where(x=>x.key!=null)
            .GroupBy(x=>x.key!).Select(g=>new{key=g.Key,title=g.Key.StartsWith("linux:")?g.Key[6..]:g.First().row.Title,
                count=g.Count(),bytes=g.Sum(x=>x.row.Size)}).OrderBy(g=>g.title).ToArray();
        Directory.CreateDirectory(BackupDir);
        const string manifest="files.json";
        var dirs=Directory.EnumerateDirectories(BackupDir).Where(x=>File.Exists(Path.Combine(x,manifest))&&
            !File.GetAttributes(x).HasFlag(FileAttributes.ReparsePoint)).ToArray();
        if(op=="backups")return dirs.Select(Path.GetFileName).OrderDescending().ToArray();
        if(op is "createBackup" or "estimateBackup" or "backupGames"){
            var plan=new List<(string Relative,long Size)>();
            var titles=new Dictionary<string,string>();
            if(proton||linux||op=="backupGames"){
                var extra=device.Utility(new{action="extraSaves"},timeout:60).Deserialize<Candidate[]>(Json)??[];
                if(op=="backupGames")return Groups(extra);
                foreach(var e in extra){
                    if(e.Size<0||SaveGroup(e.Path) is not string group||!Chosen(group)||!titles.TryAdd(e.Path,e.Title))continue;
                    plan.Add((e.Path,e.Size));
                }
            }
            void Read(string path,int depth=0){
                ct.ThrowIfCancellationRequested();
                if(depth>32||plan.Count>150000)throw new IOException(L10n.T("native.tooManyItemsInThisBackup"));
                if(depth==0){
                    string prefix=home;
                    foreach(var part in path.Split('/')){
                        prefix+="/"+part;
                        if(!remote.Exists(prefix)||remote.Get(prefix).IsSymbolicLink)return;
                    }
                }
                foreach(var f in remote.ListDirectory(home+"/"+path)){
                    if(f.Name is "." or ".."||f.IsSymbolicLink)continue;
                    var rel=path+"/"+f.Name;
                    if(f.IsDirectory){
                        if(path==".local/share/Steam/config"||path==".config/openvr"||
                            depth==2&&path.StartsWith(".local/share/Steam/userdata/")&&path.EndsWith("/config"))continue;
                        if(depth==1&&path.StartsWith("Applications/Android/")&&f.Name!="data")continue;
                        if(depth==2&&path.StartsWith(".local/share/Steam/userdata/")&&f.Name!="remote")continue;
                        if(depth==1&&path.StartsWith(".local/share/Steam/userdata/")&&
                            !(settings&&f.Name=="config"||saves&&f.Name.All(char.IsAsciiDigit)&&f.Name!="760"))continue;
                        Read(rel,depth+1);
                    }else if(f.IsRegularFile&&Supported(rel,android)&&Included(rel))plan.Add((rel,f.Length));
                }
            }
            if(settings){Read(".config/openvr");Read(".local/share/Steam/config");}
            if(settings||saves)Read(".local/share/Steam/userdata");
            if(android)Read("Applications/Android");
            var bytes=plan.Sum(f=>f.Size);
            if(op=="estimateBackup")return new{count=plan.Count,bytes,path=BackupDir};
            if(plan.Count==0)throw new IOException(L10n.T("native.noSavesOrSettingsAvailable"));
            if(Path.GetPathRoot(BackupDir) is {Length:3} drive && new DriveInfo(drive).AvailableFreeSpace<bytes)
                throw new IOException(L10n.T("native.insufficientSpaceInTheBackupFolder"));
            var id=DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss")+"_"+Guid.NewGuid().ToString("N")[..6];
            var dir=Directory.CreateDirectory(Path.Combine(BackupDir,id)).FullName;
            var files=new List<SavedFile>();
            var verified=new HashSet<string>();
            foreach(var (rel,size) in plan){
                ct.ThrowIfCancellationRequested();
                var parent=home;
                foreach(var part in rel.Split('/')[..^1]){
                    parent=Filesystem.Child(parent,part,false);
                    if(verified.Add(parent)&&remote.Get(parent).IsSymbolicLink)throw new IOException(L10n.T("native.linkFoundInSavePath"));
                }
                var src=home+"/"+rel;
                var entry=remote.Get(src);
                if(entry.IsSymbolicLink||!entry.IsRegularFile||entry.Length!=size)throw new IOException(L10n.T("native.sourceFileChanged") + " "+rel);
                string local=Path.Combine(dir,files.Count.ToString("D6")+".dat");
                using var data=File.Open(local,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                remote.DownloadFile(src,data,_=>ct.ThrowIfCancellationRequested());
                if(data.Length!=size)throw new IOException(L10n.T("native.fileChangedDuringCopyingCloseThe"));
                data.Position=0;
                files.Add(new(rel,data.Length,Convert.ToHexString(SHA256.HashData(data)),titles.GetValueOrDefault(rel)));
            }
            File.WriteAllText(Path.Combine(dir,manifest),JsonSerializer.Serialize(files,Json));
            return new{count=files.Count,bytes,path=dir};
        }
        var root=dirs.Single(x=>Path.GetFileName(x)==req.GetProperty("id").GetString());
        if(File.GetAttributes(Path.Combine(root,manifest)).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(L10n.T("native.invalidManifestFile"));
        var list=JsonSerializer.Deserialize<SavedFile[]>(File.ReadAllText(Path.Combine(root,manifest)),Json)??[];
        var restore=op=="restoreBackup";
        if(list.Length is 0 or >150000||list.DistinctBy(x=>x.Relative).Count()!=list.Length)
            throw new IOException(L10n.T("native.invalidBackupManifest"));
        if(op=="backupContents")return Groups(list.Select(f=>new Candidate(f.Relative,f.Size,f.Game??L10n.T("native.game"))));
        var selected=list.Where(e=>!restore||Included(e.Relative)).ToArray();
        if(selected.Length==0)throw new IOException(L10n.T("native.noDataFromTheSelectedCategories"));
        string Local(int n)=>Path.Combine(root,n.ToString("D6")+".dat");
        for(int i=0;i<list.Length;i++){
            ct.ThrowIfCancellationRequested();
            var entry=list[i];
            if(!Supported(entry.Relative,true)||entry.Relative.Split('/').Any(s=>s is "" or "." or ".."||s.Contains('\0'))||
                File.GetAttributes(Local(i)).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(L10n.T("native.invalidBackupPath"));
            using var file=File.OpenRead(Local(i));
            if(file.Length!=entry.Size||Convert.ToHexString(SHA256.HashData(file))!=entry.Sha256)
                throw new IOException(L10n.T("native.checksumMismatch") + " "+entry.Relative);
        }
        if(restore)for(int i=0;i<list.Length;i++){
            if(!Included(list[i].Relative))continue;
            ct.ThrowIfCancellationRequested();
            var parts=list[i].Relative.Split('/');
            string dir=home;
            foreach(var part in parts[..^1]){
                dir=Filesystem.Child(dir,part,false);
                if(!remote.Exists(dir))remote.CreateDirectory(dir);
                var info=remote.Get(dir);
                if(info.IsSymbolicLink||!info.IsDirectory)throw new IOException(L10n.T("native.invalidRestorePath"));
            }
            var disk=Filesystem.Child(dir,parts[^1],false);
            var temp=dir+"/.fcc-"+Guid.NewGuid().ToString("N");
            using var input=File.OpenRead(Local(i));
            if(Convert.ToHexString(SHA256.HashData(input))!=list[i].Sha256)throw new IOException(L10n.T("native.backupChanged"));
            input.Position=0;
            remote.UploadFile(input,temp,false);
            var previous=temp+".original";
            var replace=remote.Exists(disk);
            if(replace){
                var old=remote.Get(disk);
                if(!old.IsRegularFile||old.IsSymbolicLink)throw new IOException(L10n.T("native.aLinkOrFolderReplacedThe"));
                remote.RenameFile(disk,previous);
            }
            try{remote.RenameFile(temp,disk);}
            catch{if(replace&&!remote.Exists(disk))remote.RenameFile(previous,disk);throw;}
        }
        return new{count=selected.Length,bytes=selected.Sum(x=>x.Size),path=root};
    }
}
