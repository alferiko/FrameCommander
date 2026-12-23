using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace FrameControlCenter;

internal record FileRow(string Name, bool Dir, long Size, DateTime? Modified, bool Link = false);

internal static class Filesystem
{
    public static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#if LINUX_DESKTOP
    [DllImport("libglib-2.0.so.0")]
    static extern nint g_get_user_special_dir(int directory);
#else
    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr user,
        [MarshalAs(UnmanagedType.LPWStr)] out string path);
#endif

    // Ask the shell so the shortcuts also work after a folder is moved to another drive.
    internal static string KnownFolder(string location)
    {
#if LINUX_DESKTOP
        // GLib resolves localized and relocated XDG user directories. Its string is borrowed.
        var path=Native.Text(g_get_user_special_dir(location=="::downloads" ? 2 : 1));
        if(path!=null && Path.IsPathFullyQualified(path) && Directory.Exists(path))return path;
        path=Path.Combine(UserHome,location=="::downloads" ? "Downloads" : "Documents");
        return Directory.Exists(path)?path:UserHome;
#else
        var id = location switch
        {
            "::downloads" => new Guid("374DE290-123F-4565-9164-39C4925E467B"),
            "::documents" => new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
            _ => throw new ArgumentException(L10n.T("native.unknownWindowsFolder"))
        };
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(in id, 0, IntPtr.Zero, out var path));
        return path;
#endif
    }
    public static string Local(string path)
    {
        if (path.Length == 0) return UserHome;
        if (!Path.IsPathFullyQualified(path) || OperatingSystem.IsWindows() && (path.StartsWith('\\') || path.StartsWith('/')))
            throw new ArgumentException(L10n.T(OperatingSystem.IsLinux()?"native.enterAnAbsolutePathStartingWith":"native.selectALocalDriveOrEnter"));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
    public static string Remote(string path)
    {
        if (!path.StartsWith('/') || path.Contains('\0'))
            throw new ArgumentException(L10n.T("native.enterAnAbsolutePathStartingWith"));
        var chain = new List<string>();
        foreach (var s in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (s == "..") { if (chain.Count > 0) chain.RemoveAt(chain.Count - 1); }
            else if (s != ".") chain.Add(s);
        return "/" + string.Join("/", chain);
    }
    public static string Child(string dir, string name, bool local)
    {
        if (name is "" or "." or ".." || name.Contains('/') || name.Contains('\0'))
            throw new IOException(L10n.T("native.invalidFileName"));
        if (!local) return dir.TrimEnd('/') + "/" + name;
        if (OperatingSystem.IsLinux()) return Path.Combine(dir, name);
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(' ') || name.EndsWith('.') ||
            Regex.IsMatch(name, @"^(?:CON|AUX|NUL|PRN|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase))
            throw new IOException(L10n.T("native.theName0IsIncompatibleWith", name));
        return Path.Combine(dir, name);
    }

    public static FileRow FromLocal(FileSystemInfo f)
    {
        bool dir = f.Attributes.HasFlag(FileAttributes.Directory);
        bool link=f.Attributes.HasFlag(FileAttributes.ReparsePoint);
#if LINUX_DESKTOP
        // Never open a named pipe, socket or device as a regular transfer file.
        if (!dir && !link) link=!LinuxFiles.Regular(f.FullName);
#endif
        return new(f.Name, dir, dir || link ? 0 : ((FileInfo)f).Length, f.LastWriteTimeUtc, link);
    }
    public static FileRow FromRemote(ISftpFile f) => new(f.Name, f.IsDirectory, f.Length, f.LastWriteTimeUtc,
        f.IsSymbolicLink || !(f.IsRegularFile || f.IsDirectory));

    internal static string ImagePreview(SftpClient? remote,string folder,string name)
    {
        var ext=Path.GetExtension(name).ToLowerInvariant();
        if(ext is not (".png" or ".jpg" or ".jpeg" or ".jfif" or ".gif" or ".bmp" or ".tiff" or ".tif" or ".webp" or ".ico" or ".avif"))
            throw new IOException(L10n.T("native.unsupportedImageFormat"));
        var path=Child(remote==null?Local(folder):Remote(folder),name,remote==null);
        var row=remote==null?FromLocal(new FileInfo(path)):FromRemote(remote.Get(path));
        if(row.Dir||row.Link||row.Size is <=0 or >32*1024*1024)
            throw new IOException(L10n.T("native.onlyRegularFilesUpTo32"));
        using var input=remote==null?(Stream)File.OpenRead(path):remote.OpenRead(path);
        var data=new byte[row.Size];
        input.ReadExactly(data);
        if(ext==".webp"&&data.Length>=12&&data.AsSpan().StartsWith("RIFF"u8)&&data.AsSpan(8).StartsWith("WEBP"u8)||
            ext==".avif"&&data.Length>=12&&data.AsSpan(4).StartsWith("ftypavi"u8))
            return "data:image/"+ext[1..]+";base64,"+Convert.ToBase64String(data);
        if(!(data.AsSpan().StartsWith(new byte[]{0x89,0x50,0x4e,0x47})||data.AsSpan().StartsWith(new byte[]{0xff,0xd8,0xff})||
             data.AsSpan().StartsWith("GIF8"u8)||data.AsSpan().StartsWith("BM"u8)||data.AsSpan().StartsWith("\0\0\u0001\0"u8)||
             data.AsSpan().StartsWith("II*\0"u8)||data.AsSpan().StartsWith("MM\0*"u8)))
            throw new IOException(L10n.T("native.unrecognizedImageFormat"));
#if LINUX_DESKTOP
        return LinuxFiles.Thumbnail(data,600);
#else
        using var buffer=new MemoryStream(data);
        using var img=Image.FromStream(buffer);
        var factor=Math.Min(1,600d/Math.Max(img.Width,img.Height));
        using var reduced=new Bitmap(img,Math.Max(1,(int)(img.Width*factor)),Math.Max(1,(int)(img.Height*factor)));
        using var result=new MemoryStream();
        reduced.Save(result,System.Drawing.Imaging.ImageFormat.Png);
        return "data:image/png;base64,"+Convert.ToBase64String(result.ToArray());
#endif
    }
    public static IEnumerable<FileRow> Entries(SftpClient? remote, string path) =>
        remote == null ? new DirectoryInfo(path).EnumerateFileSystemInfos().Select(FromLocal) :
            remote.ListDirectory(path).Where(f => f.Name is not "." and not "..").Select(FromRemote);

    public static object Browse(SftpClient? remote, string path)
    {
        if (remote != null)
        {
            var dir = Remote(path.Length == 0 ? remote.WorkingDirectory : path);
            return new { path = dir, parent = Remote(dir + "/.."), rows = Entries(remote, dir).ToArray() };
        }
        if (path == "::")
        {
#if LINUX_DESKTOP
            path = "/";
#else
            var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType != DriveType.Network);
            return new { path, parent = "::", rows = drives.Select(d => new FileRow(d.Name, true, 0, null)).ToArray() };
#endif
        }
        var folder = Local(path is "::downloads" or "::documents" ? KnownFolder(path) : path);
        return new { path = folder, parent = Directory.GetParent(folder)?.FullName ?? (OperatingSystem.IsLinux()?"/":"::"), rows = Entries(null, folder).ToArray() };
    }

    public static void MkDir(SftpClient? remote, string dir, string name)
    {
        var path = Child(remote == null ? Local(dir) : Remote(dir), name, remote == null);
        if (remote == null) Directory.CreateDirectory(path);
        else remote.CreateDirectory(path);
    }

    // Never use File.Exists alone for destructive work. It also returns false for access errors.
    internal static FileRow? Inspect(SftpClient? remote, string path)
    {
        try
        {
            if (remote != null)
            {
                // SSH.NET can resolve a link before LSTAT. Never treat its target as
                // the requested file or merge a folder into a redirected directory.
                var entry = remote.Get(path);
                var row = FromRemote(entry);
                return entry.FullName == path ? row : row with { Name = path[(path.LastIndexOf('/') + 1)..], Link = true };
            }
            var attributes = File.GetAttributes(path);
            return FromLocal(attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or SftpPathNotFoundException)
        {
            return null;
        }
    }

    internal static void CheckFolder(SftpClient? remote, string folder)
    {
        if (folder is "" or "::" || (remote == null ? Local(folder) : Remote(folder)) != folder)
            throw new IOException(L10n.T("native.openAFolderAndRefreshThe"));
        var path = remote == null ? Path.GetPathRoot(folder)! : "/";
        foreach (var part in folder[path.Length..].Split(remote == null ? Path.DirectorySeparatorChar : '/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = Child(path, part, remote == null);
            if (Inspect(remote, path) is not { Dir:true, Link:false })
                throw new IOException(L10n.T("native.folder0IsUnavailableOrIs", path));
        }
    }

    static FileRow Selected(JsonElement item, Dictionary<string,FileRow> rows)
    {
        var name = item.GetProperty("name").GetString()!;
        if (!rows.TryGetValue(name, out var row) || row.Link || row.Dir != item.GetProperty("dir").GetBoolean() ||
            row.Size != item.GetProperty("size").GetInt64() || row.Modified != item.GetProperty("modified").GetDateTime())
            throw new IOException(L10n.T("native.item0ChangedOrIsUnavailable", name));
        return row;
    }

    internal static string AccessPath(SftpClient remote, string dir, JsonElement item)
    {
        CheckFolder(remote, dir);
        var row = Selected(item, Entries(remote, dir).ToDictionary(f => f.Name, StringComparer.Ordinal));
        return Child(dir, row.Name, false);
    }

    public static void Rename(SftpClient? remote, string dir, JsonElement item, string name)
    {
        CheckFolder(remote, dir);
        if (string.IsNullOrWhiteSpace(name)) throw new IOException(L10n.T("app.enterANewName"));
        var local = remote == null;
        var dest = Child(dir, name, local);
        var rows = Entries(remote, dir).ToDictionary(f => f.Name, StringComparer.Ordinal);
        var row = Selected(item, rows);
        if (row.Name == name) return;
        var source = Child(dir, row.Name, local);
        var caseOnly=OperatingSystem.IsWindows() && row.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        if (rows.ContainsKey(name) || local && !caseOnly && Inspect(null, dest) != null)
            throw new IOException(L10n.T("native.theName0IsTakenChoose", name));
        if (remote != null) remote.RenameFile(source, dest);
        else if (row.Dir) Directory.Move(source, dest);
        else File.Move(source, dest);
    }

    public static object DeleteFiles(SftpClient? remote, string dir, JsonElement selection, bool recursive = false)
    {
        CheckFolder(remote, dir);
        var local = remote == null;
        var current = Entries(remote, dir).ToDictionary(f => f.Name, StringComparer.Ordinal);
        var targets = new Dictionary<string, List<(string Path, FileRow Row)>>(StringComparer.Ordinal);

        // Validate the entire selection before removing anything. Remove only enumerated entries,
        // children first, so that a newly created file can never be swept up by a recursive delete.
        void Plan(List<(string,FileRow)> plan, string parent, FileRow row, int depth)
        {
            if (depth > 100) throw new IOException(L10n.T("native.foldersNestedTooDeeply"));
            var path = Child(parent, row.Name, local);
            if (row.Link) throw new IOException(L10n.T("native.linkOrSpecialFile0Found", path));
            if (row.Dir)
            {
                if (!recursive) throw new IOException(L10n.T("native.confirmRemovalOfTheFolderAnd"));
                if (Inspect(remote, path) is not { Dir:true, Link:false }) throw new IOException(L10n.T("native.folderChanged"));
                foreach (var child in Entries(remote, path)) Plan(plan, path, child, depth + 1);
            }
            plan.Add((path,row));
        }

        foreach (var item in selection.EnumerateArray())
        {
            var row = Selected(item, current);
            if (!targets.TryAdd(row.Name, [])) throw new IOException(L10n.T("native.itemSelectedTwice"));
            Plan(targets[row.Name], dir, row, 0);
        }
        if (targets.Count == 0) throw new IOException(L10n.T("native.selectFilesOrFoldersToDelete"));
        var errors = new List<string>();
        foreach (var (name, plan) in targets)
        {
            try
            {
                foreach (var (path, row) in plan)
                {
                    var now = Inspect(remote, path);
                    if (now == null || now.Link || now.Dir != row.Dir ||
                        !row.Dir && (now.Size != row.Size || now.Modified != row.Modified))
                        throw new IOException(L10n.T("native.item0ChangedRefreshTheList", path));
                    if (remote != null)
                    {
                        if (row.Dir) remote.DeleteDirectory(path);
                        else remote.DeleteFile(path);
                    }
                    else if (row.Dir) Directory.Delete(path, false);
                    else File.Delete(path);
                }
            }
            catch (Exception ex) { errors.Add($"{name} — {ex.Message}"); }
        }
        return new { deleted = targets.Count - errors.Count, errors };
    }
}

internal enum FileChoice { Replace, Skip, Both }
internal record ConflictAnswer(FileChoice Choice, bool All = false);
internal record FileConflict(bool Upload, string Source, string Target, FileRow Incoming, FileRow Existing)
{
    public bool CanReplace => !Incoming.Dir && !Existing.Dir && !Existing.Link;
}

// One instance per copy command, including all top-level items and all nested files.
internal sealed class CopyBatch(Func<FileConflict, ConflictAnswer> ask)
{
    FileChoice? remembered;
    public int Copied { get; set; }
    public int Replaced { get; set; }
    public int Skipped { get; set; }
    internal long SkippedBytes { get; set; }
    public int Created { get; set; }
    public int Merged { get; set; }
    public List<string> Examples { get; } = [];

    public FileChoice Choose(FileConflict conflict)
    {
        if (conflict.CanReplace && remembered is {} choice) return choice;
        var answer = ask(conflict);
        if (!conflict.CanReplace && answer.Choice == FileChoice.Replace)
            throw new IOException(L10n.T("native.cannotReplaceAFolderOrLink"));
        if (answer.All && conflict.CanReplace) remembered = answer.Choice;
        return answer.Choice;
    }
}

internal sealed record TransferProgress(string Current, long Done, long Total);

// One validated source tree per top-level item.
internal sealed class Transfer(SftpClient remote, bool upload, Action<TransferProgress> status, CancellationToken ct)
    : IProgress<UploadFileProgressReport>, IProgress<DownloadFileProgressReport>
{
    readonly List<(string Source, string Relative, FileRow Row)> plan = [];
    long total, done, last;
    string current = "";

    public long Size => total;
    public void Add(string source, string relative = "", int depth = 0)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 100) throw new IOException(L10n.T("native.foldersNestedTooDeeply"));
        FileRow row = upload
            ? Filesystem.FromLocal(Directory.Exists(source) ? new DirectoryInfo(source) : new FileInfo(source))
            : Filesystem.Inspect(remote, source) ?? throw new IOException(L10n.T("native.item0NoLongerExists", source));
        if (row.Link) throw new IOException(L10n.T("native.cannotCopyLinkOrSpecialFile", source));
        plan.Add((source, relative, row));
        if (!row.Dir)
        {
            total = checked(total + row.Size);
            return;
        }
        foreach (var item in Filesystem.Entries(upload ? null : remote, source))
        {
            if (item.Link) throw new IOException(L10n.T("native.folderContainsALinkOrDevice", item.Name));
            Filesystem.Child("", item.Name, !upload);
            Add(Filesystem.Child(source, item.Name, upload),
                relative.Length == 0 ? item.Name : relative + "/" + item.Name, depth + 1);
        }
    }

    public void Report(UploadFileProgressReport p) => Update((long)p.TotalBytesUploaded);
    public void Report(DownloadFileProgressReport p) => Update((long)p.TotalBytesDownloaded);
    void Update(long transferred, bool force = false)
    {
        var now = Environment.TickCount64;
        if (force || now - last > 100)
        {
            last = now;
            status(new(current, done + transferred, total));
        }
    }

    // Cancelling an in-flight SFTP write can leave a handle open on the server.
    // Stop supplying bytes instead. SSH.NET can then flush outstanding requests and
    // close the staging file normally before we discard it. Never publish a short read.
    sealed class UploadSource(string path, CancellationToken stop)
        : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            stop.IsCancellationRequested ? 0 : base.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) =>
            stop.IsCancellationRequested ? 0 : base.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            stop.IsCancellationRequested ? Task.FromResult(0) : base.ReadAsync(buffer, offset, count, token);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token=default) =>
            stop.IsCancellationRequested ? ValueTask.FromResult(0) : base.ReadAsync(buffer, token);
    }

    void WriteFile(string source, long size, string path, Action track)
    {
        current = source;
        Update(0);
        ct.ThrowIfCancellationRequested();
        if (upload)
        {
            using var file = new UploadSource(source,ct);
            if (file.Length != size) throw new IOException(L10n.T("native.sourceFileSizeChanged"));
            track();
            remote.UploadFileAsync(file, path, false, this, CancellationToken.None).GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            if (remote.Get(path).Length != size) throw new IOException(L10n.T("native.fileSizesDiffer"));
        }
        else
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            track();
            remote.DownloadFileAsync(source, file, this, ct).GetAwaiter().GetResult();
            if (file.Length != size) throw new IOException(L10n.T("native.fileSizesDiffer"));
        }
        done += size;
        Update(0);
    }

    bool Exists(string path)
    {
        if (!upload) return File.Exists(path) || Directory.Exists(path);
        try { remote.Get(path); return true; }
        catch (SftpPathNotFoundException) { return false; }
    }

    string FreeName(string parent, string name, bool directory)
    {
        var ext = directory || name.LastIndexOf('.') <= 0 ? "" : Path.GetExtension(name);
        for (int i = 1; ; i++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = Filesystem.Child(parent, $"{name[..^ext.Length]} ({i}){ext}", !upload);
            if (!Exists(candidate)) return candidate;
        }
    }

    // Interactive copies commit one file at a time. Never replace a directory to merge it.
    public void Merge(string destination, string name, CopyBatch batch)
    {
        ct.ThrowIfCancellationRequested();
        var sink = upload ? remote : null;
        Filesystem.CheckFolder(sink, destination);
        var folders = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (source, relative, row) in plan)
        {
            ct.ThrowIfCancellationRequested();
            var slash = relative.LastIndexOf('/');
            string? parent = relative.Length == 0 ? destination : folders[slash < 0 ? "" : relative[..slash]];
            var leaf = relative.Length == 0 ? name : relative[(slash+1)..];
            void SkipEntry()
            {
                if (row.Dir) folders[relative] = null;
                else
                {
                    done += row.Size;
                    batch.SkippedBytes += row.Size;
                }
            }
            if (parent == null)
            {
                SkipEntry();
                continue;
            }

            var target = Filesystem.Child(parent, leaf, !upload);
            var existing = Filesystem.Inspect(sink, target);
            ct.ThrowIfCancellationRequested();
            if (row.Dir && existing is {Dir:true, Link:false})
            {
                folders[relative] = target;
                batch.Merged++;
                continue;
            }
            if (existing != null)
            {
                var choice = batch.Choose(new(upload, source, target, row, existing));
                ct.ThrowIfCancellationRequested();
                if (choice == FileChoice.Skip)
                {
                    batch.Skipped++;
                    SkipEntry();
                    continue;
                }
                if (choice == FileChoice.Both)
                {
                    target = FreeName(parent, leaf, row.Dir);
                    existing = null;
                }
                Filesystem.CheckFolder(sink, parent);
            }
            if (row.Dir)
            {
                if (upload) remote.CreateDirectory(target);
                else Directory.CreateDirectory(target);
                folders[relative] = target;
                batch.Created++;
                continue;
            }

            var part = Filesystem.Child(parent, ".frame-" + Guid.NewGuid().ToString("N") + ".part", !upload);
            bool staged = false;
            try
            {
                WriteFile(source, row.Size, part, () => staged = true);
                ct.ThrowIfCancellationRequested();
                if (existing != null)
                {
                    // A long upload or a dialog can outlive the version the user agreed to replace.
                    Filesystem.CheckFolder(sink, parent);
                    if (Filesystem.Inspect(sink, target) != existing)
                        throw new IOException(L10n.T("native.file0ChangedDuringTransferReplacement", target));
                }
                ct.ThrowIfCancellationRequested();
                if (upload)
                {
                    if (existing == null) remote.RenameFile(part, target);
                    else remote.RenameFile(part, target, isPosix:true);
                }
                else File.Move(part, target, overwrite:existing != null);
                staged = false;
                batch.Copied++;
                if (existing != null) batch.Replaced++;
                if (batch.Examples.Count < 4) batch.Examples.Add(target);
            }
            finally
            {
                if (staged)
                {
                    try { if (upload) remote.DeleteFile(part); else File.Delete(part); }
                    catch (Exception) { /* A disconnected server may retain a .part file. */ }
                }
            }
        }
        Update(0, true);
    }

    // Non-interactive staging for installers. A package is published as a whole.
    public string Copy(string destination, string name, bool folder = false, bool rename = true)
    {
        string InDest(string leaf) => Filesystem.Child(destination, leaf, !upload);
        var target = InDest(name);
        if (Exists(target))
        {
            if (!rename) throw new IOException(L10n.T("native.nameAlreadyExists"));
            target = FreeName(destination, name, folder || plan[0].Row.Dir);
        }
        var part = InDest(".frame-" + Guid.NewGuid().ToString("N") + ".part");
        var created = new Stack<(string Path, bool Dir)>();
        void CreateDir(string dir)
        {
            if (upload) remote.CreateDirectory(dir);
            else Directory.CreateDirectory(dir);
            created.Push((dir, true));
        }
        try
        {
            if (folder) CreateDir(part);
            foreach (var item in plan)
            {
                ct.ThrowIfCancellationRequested();
                var path = part;
                if (item.Relative.Length > 0)
                    foreach (var segment in item.Relative.Split('/'))
                        path = Filesystem.Child(path, segment, !upload);
                if (item.Row.Dir) { CreateDir(path); continue; }
                WriteFile(item.Source, item.Row.Size, path, () => created.Push((path, false)));
            }
            ct.ThrowIfCancellationRequested();
            if (upload) remote.RenameFile(part, target);
            else if (folder || plan[0].Row.Dir) Directory.Move(part, target);
            else File.Move(part, target);
            created.Clear();
            Update(0, true);
            return target;
        }
        finally
        {
            // Only our temporary entries. No recursive deletion, even on failure.
            foreach (var entry in created)
            {
                try
                {
                    if (upload)
                    {
                        if (!remote.IsConnected) break;
                        if (entry.Dir) remote.DeleteDirectory(entry.Path);
                        else remote.DeleteFile(entry.Path);
                    }
                    else if (entry.Dir) Directory.Delete(entry.Path);
                    else File.Delete(entry.Path);
                }
                catch (Exception) { /* Network lost or temp file not created. */ }
            }
        }
    }
}
