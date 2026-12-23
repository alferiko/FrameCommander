using System.IO.Compression;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

internal record Launcher(string Entry, string Runtime);
internal record Package(string Path, bool IsDirectory, long Size, int Files, Launcher[] Choices);
internal static class Games
{
    internal static string? Runtime(string path)
    {
        if (path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
        {
            using var apk = ZipFile.OpenRead(path);
            if (apk.GetEntry("AndroidManifest.xml") == null)
                throw new InvalidDataException(L10n.T("native.apkLacksAndroidmanifestXml"));
            var native = apk.Entries.Where(x => x.FullName.StartsWith("lib/") && x.FullName.EndsWith(".so")).ToArray();
            if (native.Length > 0 && !native.Any(x => x.FullName.StartsWith("lib/arm64-v8a/")))
                throw new InvalidDataException(L10n.T("native.apkHasNoArm64V8ANative"));
            return "lepton";
        }
        using var f = File.OpenRead(path);
        Span<byte> header = stackalloc byte[64];
        if (f.Length < header.Length) return null;
        f.ReadExactly(header);
        if (header[..4].SequenceEqual("\u007fELF"u8) && header[4] == 2 && header[5] == 1 &&
            BitConverter.ToUInt16(header[18..]) == 183 && BitConverter.ToUInt16(header[16..]) is 2 or 3)
            return "SteamLinuxRuntime_4-arm64";
        if (!header[..2].SequenceEqual("MZ"u8) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var pos = BitConverter.ToInt32(header[60..]);
        if (pos < 64 || pos > f.Length - 24) return null;
        f.Position = pos;
        f.ReadExactly(header[..24]);
        return header[..4].SequenceEqual("PE\0\0"u8) && BitConverter.ToUInt16(header[4..]) is 0x8664 or 0x14c
            ? "proton-stable" : null;
    }

    public static Package Inspect(string input)
    {
        var path = Filesystem.Local(input);
        bool folder = Directory.Exists(path);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(L10n.T("native.selectTheOriginalFolderOrFile"));
        if (folder && Path.GetPathRoot(path) == path) throw new IOException(L10n.T("native.selectASingleGameFolder"));
        long total = 0;
        int count = 0;
        var choices = new List<Launcher>();
        var all = folder ? Directory.EnumerateFiles(path, "*", new EnumerationOptions {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        }) : new[] { path };
        foreach (var file in all)
        {
            count++;
            total += new FileInfo(file).Length;
            if (folder && (Path.GetExtension(file).ToLowerInvariant() is ".dll" or ".so" or ".pak" or ".obb" or ".pdb"
                or ".png" or ".mp3" or ".wav" or ".jpg" or ".json" or ".txt" or ".dat" or ".assets")) continue;
            var runtime = Runtime(file);
            if (runtime != null)
                choices.Add(new(folder ? Path.GetRelativePath(path, file).Replace('\\', '/') : Path.GetFileName(file), runtime));
        }
        if (choices.Count == 0) throw new InvalidDataException(L10n.T("native.chooseAnApkWindowsExeX64"));
        return new(path, folder, total, count, choices.OrderBy(c => c.Entry.Length).ToArray());
    }

    public static string Install(Session session, Package pkg, string name, string entry, string runtime, bool flat,
        Action<object> status, CancellationToken token, string? helper = null)
    {
        var choice = pkg.Choices.Single(c => c.Entry == entry);
        if (runtime != choice.Runtime && !(choice.Runtime == "proton-stable" && runtime == "proton-experimental"))
            throw new InvalidDataException(L10n.T("native.runtimeIncompatibleWithFileFormat"));
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,62}\z"))
            throw new ArgumentException(L10n.T("native.useLatinLettersDigitsHyphensOr"));
        var copy = new Transfer(session.Files, true, status, token);
        copy.Add(pkg.Path, pkg.IsDirectory ? "" : entry);
        if (copy.Size != pkg.Size) throw new IOException(L10n.T("native.packageChangedSelectItAgain"));
        var root = session.Devkit(new { op = "check", name, entry, runtime, size = pkg.Size }).GetProperty("root").GetString()!;
        if (root != Filesystem.Child(session.Home, "devkit-game", false))
            throw new IOException(L10n.T("native.sshAndSftpHomeFoldersDiffer"));
        var target = copy.Copy(root, name, !pkg.IsDirectory, false);
        status(new { current = L10n.T("native.registeringInSteam"), done = pkg.Size, total = pkg.Size, registering = true });
        try
        {
            var response = session.Devkit(new { op = "register", name, entry, runtime, flat, helper });
            if (!response.TryGetProperty("success", out _)) throw new IOException(L10n.T("native.steamDidNotConfirmRegistration"));
            return target;
        }
        catch (Exception ex)
        {
            throw new IOException(L10n.T("native.filesAreIn0RegistrationUnconfirmed", target, ex.Message), ex);
        }
    }
}
