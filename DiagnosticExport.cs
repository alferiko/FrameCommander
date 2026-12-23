using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace FrameControlCenter;

// The web view can request a snapshot and refer to it by ID. It cannot supply
// the contents, destination path or URL of a report.
internal sealed class DiagnosticExport(DiagnosticJournal journal, string? customRoot)
{
    internal sealed record View(string Id, string Text, string File, string Repository);
    View? current;
    string? saved;

    internal View Preview()
    {
        var repo = CommanderUpdates.Repository;
        if(!Regex.IsMatch(repo,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/(?!\.{1,2}\z)[A-Za-z0-9_.-]{1,100}\z"))
            throw new InvalidOperationException();
        var id=Guid.NewGuid().ToString("N");
        saved=null;
        return current=new View(id,journal.Snapshot(),
            $"FrameCommander-{Program.Version}-diagnostics-{id[..8]}.zip",repo);
    }

    View Require(string id) => current is { } view && view.Id==id ? view : throw new InvalidOperationException();

    internal string Save(string id)
    {
        var view=Require(id);
        if(saved!=null && File.Exists(saved))return saved;
        var folder=Directory.CreateDirectory(Path.Combine(customRoot??Profiles.AppFolder,"Diagnostics"));
        if(folder.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        var path=Path.Combine(folder.FullName,view.File);
        // Keep the preview and the actual report identical even if another error
        // is logged while the user is reading it. Never enumerate local files.
        using var buffer=new MemoryStream();
        using(var zip=new ZipArchive(buffer,ZipArchiveMode.Create,true))
        {
            var entry=zip.CreateEntry("diagnostics.txt",CompressionLevel.Optimal);
            entry.LastWriteTime=new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
            using var log=new StreamWriter(entry.Open(),new UTF8Encoding(false));
            log.Write(view.Text);
        }
        var options=new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None};
        if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
        using(var output=new FileStream(path,options))
            buffer.WriteTo(output);
        saved=path;
        return path;
    }

    internal string IssueUrl(string id)
    {
        var view=Require(id);
        var platform=OperatingSystem.IsLinux()?"Linux":"Windows";
        var title=$"[{platform} {Program.Version}] ";
        // Only fixed headings and public build metadata go into browser history.
        var body=$"Frame Commander {Program.Version} · {platform}\n\n"+
            (CommanderLanguage.Current.Code=="ru"
                ? "### Что произошло?\n\n\n### Как повторить?\n\n1. \n\n### Что ожидалось?\n\n\n### Диагностика\n\n"
                : "### What happened?\n\n\n### Steps to reproduce\n\n1. \n\n### Expected result\n\n\n### Diagnostics\n\n");
        return $"https://github.com/{view.Repository}/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
    }

    internal void Reveal(string id)
    {
        var file=Save(id);
        if(customRoot!=null)return;
#if LINUX_DESKTOP
        Process.Start(new ProcessStartInfo(Path.GetDirectoryName(file)!){UseShellExecute=true});
#else
        var explorer=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
        explorer.ArgumentList.Add("/select,");
        explorer.ArgumentList.Add(file);
        Process.Start(explorer);
#endif
    }

    internal void OpenIssue(string id)
    {
        var url=IssueUrl(id);
        Reveal(id);
        if(customRoot==null)Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
    }
}
