using System.IO.Compression;

namespace FrameControlCenter;

internal sealed class DroppedGame : IDisposable
{
    string? staging;
    public string SelectAndroid(string[] paths)
    {
        Dispose();
        if(!paths.Any(p=>p.EndsWith(".apk",StringComparison.OrdinalIgnoreCase))||
           paths.Any(p=>Path.GetExtension(p).ToLowerInvariant() is not (".apk" or ".obb")))
            throw new IOException(L10n.T("native.selectApkAndDataFilesOr"));
        var root=Directory.CreateDirectory(Path.Combine(Profiles.Cache,"Packages",Guid.NewGuid().ToString("N"))).FullName;
        staging=root;
        foreach(var path in paths)File.Copy(path,Filesystem.Child(root,Path.GetFileName(path),true));
        return root;
    }
    public Package Inspect(string input)
    {
        if(input==staging)return Games.Inspect(input);
        Dispose();
        if (Path.GetExtension(input).ToLowerInvariant() is not (".zip" or ".xapk" or ".apks" or ".apkm") || Directory.Exists(input)) return Games.Inspect(input);
        var parent = Directory.CreateDirectory(Path.Combine(Profiles.Cache,"Packages")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(parent,Guid.NewGuid().ToString("N"))).FullName;
        staging = folder;
        try
        {
            using var archive=ZipFile.OpenRead(input);
            if (archive.Entries.Count > 150000) throw new IOException(L10n.T("native.tooManyZipEntries"));
            var free = new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
            long total=0;
            foreach (var item in archive.Entries)
            {
                total=checked(total+item.Length);
                if (total > free-256L*1024*1024 || total > (160L<<30))
                    throw new IOException(L10n.T("native.extractedDataExceedsAvailableSpace"));
                var name=item.FullName.Replace('\\','/');
                if (name.StartsWith('/') || ((item.ExternalAttributes>>16)&0xf000)==0xa000 ||
                    (item.ExternalAttributes & (int)FileAttributes.ReparsePoint)!=0)
                    throw new IOException(L10n.T("native.zipContainsALinkOrAbsolute"));
                var target=folder;
                foreach(var part in name.TrimEnd('/').Split('/'))
                    target=Filesystem.Child(target,part,true);
                if (name.EndsWith('/')) Directory.CreateDirectory(target);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    item.ExtractToFile(target,false);
                }
            }
            var root=folder;
            while (Directory.EnumerateFileSystemEntries(root).Take(2).ToArray() is [var child] && Directory.Exists(child))
                root=child;
            return Games.Inspect(root);
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        var path=staging;
        staging=null;
        if(path!=null && Directory.Exists(path))
        {
            try { Directory.Delete(path,true); }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
