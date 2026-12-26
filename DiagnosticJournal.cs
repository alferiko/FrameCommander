using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Renci.SshNet.Common;

namespace FrameControlCenter;

// This is an exportable history, separate from the UI's free-form notifications.
// Never retain a request, response, exception, URL, localized message or command.
internal sealed class DiagnosticJournal
{
    const int Capacity = 96;
    const string Marker = "last-crash.code";
    // Codes are persisted as a single byte. Append only, never renumber.
    enum Fault : byte
    {
        Unknown, Canceled, Timeout, SshAuthentication, SshConnection, SftpMissing,
        SftpPermission, Ssh, Socket, Dns, Refused, Unreachable, Disconnected, Http,
        Tls, Crypto, Permissions, NotFound, BadData, Json, Io, InvalidArgument,
        InvalidState, Unsupported, Dependency, OutOfMemory, NullReference, Native
    }

    readonly record struct Entry(long At, string Operation, string Status, long Duration, int Count);
    readonly List<Entry> entries = new(Capacity);
    readonly long origin = Stopwatch.GetTimestamp();
    readonly Fault? previous;

    public DiagnosticJournal(string? customRoot)
    {
        try
        {
            var file = new FileInfo(Path.Combine(customRoot ?? Profiles.Cache, Marker));
            if (!file.Exists || file.LinkTarget != null || file.Length != 1) return;
            int value;
            using (var stream = file.OpenRead()) value = stream.ReadByte();
            if (value >= 0 && Enum.IsDefined((Fault)value)) previous = (Fault)value;
            file.Delete();
        }
        catch (Exception) { /* A read-only or absent cache must not prevent startup. */ }
    }

    public static void Fatal(Exception ex)
    {
        try
        {
            var cache = Directory.CreateDirectory(Profiles.Cache);
            var temp = Path.Combine(cache.FullName, Path.GetRandomFileName());
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.WriteByte((byte)Classify(ex));
            try { File.Move(temp, Path.Combine(cache.FullName, Marker), true); }
            finally { File.Delete(temp); }
        }
        catch (Exception) { /* Never mask the original failure. */ }
    }

    static string? Operation(string op, JsonElement args, bool failed)
    {
        if (op == "toolAction")
        {
            if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("action", out var action)
                || action.ValueKind != JsonValueKind.String) return null;
            // Deliberately omit keys, typing, pointer, clipboard, and individual frames.
            var name = action.GetString();
            return name switch
            {
                "saveMedia" or "deleteMedia" or "sync" or "createBackup" or "verifyBackup"
                or "restoreBackup" or "streamStart" or "streamStop" or "androidDisplay"
                or "androidChecks" or "flatpaks" => "tool." + name,
                "owned" or "preview" or "media" or "storage" or "sources" or "backupContents"
                or "backupGames" or "estimateBackup" or "backups" when failed => "tool." + name,
                _ => null
            };
        }
        return op switch
        {
            "init" or "connect" or "disconnect" or "commanderSettings" or "streamQuality"
            or "inspect" or "install" or "steamInstall" or "metaInstall" or "metaRepair"
            or "framePort" or "communityInstall" or "communityUpgrade" or "communityUninstall" or "communityRepairSteam"
            or "communityUpdate" or "fdroid" or "power" or "launchGame" or "quitGame"
            or "removeGame" or "copy" or "dropCopy" or "deleteFiles" or "renameFile"
            or "mkdir" or "setFileAccess" or "broadcast" or "headsetVideo" or "record"
            or "speedTest" or "checkRelease" or "installRelease" => op,
            // Successful polls and background lookups would displace useful history.
            "usbStatus" or "valve" or "controllers" or "controls" or "speedRoutes"
            or "list" or "fileAccess" or "imagePreview" or "library" or "runningGames"
            or "steamBrowse" or "meta" or "metaCard" or "storeCard" or "gameDetails"
            or "community" or "communityInstalled" or "catalogue" or "videoState" when failed => op,
            _ => null
        };
    }

    public void Finish(string operation, JsonElement args, long started, Exception? error = null)
    {
        try
        {
            if (Operation(operation, args, error != null) is { } name)
                Add(name, started, error, "ok");
        }
        catch (Exception) { /* Reporting cannot change the result of a command. */ }
    }

    public void Background(string kind, Exception? error = null)
    {
        try
        {
            if (kind is "monitor" or "lost" or "media" or "interface" or "startup")
                Add("background." + kind, 0, error, "event");
        }
        catch (Exception) { }
    }

    void Add(string name, long started, Exception? error, string status)
    {
        if (error != null)
        {
            status = error is OperationCanceledException ? "canceled" : "error " + Classify(error) + Site(error);
            if (error is HttpRequestException { StatusCode: { } http } && (int)http is >= 100 and <= 599)
                status += FormattableString.Invariant($" http={(int)http}");
        }
        lock (entries)
        {
            long now = Stopwatch.GetTimestamp();
            long duration = started > 0 && started <= now ? (long)Stopwatch.GetElapsedTime(started, now).TotalMilliseconds : -1;
            var row = new Entry((long)Stopwatch.GetElapsedTime(origin, now).TotalMilliseconds, name, status, duration, 1);
            var last = entries.Count == 0 ? default : entries[^1];
            if (last.Operation == name && last.Status == status && last.Count < int.MaxValue)
            {
                entries[^1] = row with { Count = last.Count + 1 };
                return;
            }
            if (entries.Count == Capacity) entries.RemoveAt(0);
            entries.Add(row);
        }
    }

    // Only numeric metadata from our own module. Do not format a stack frame.
    static string Site(Exception error)
    {
        try
        {
            var trace = new StackTrace(error, false);
            for (int i = 0; i < Math.Min(24, trace.FrameCount); i++)
            {
                var frame = trace.GetFrame(i);
                if (frame?.GetMethod() is { } method && method.Module == typeof(DiagnosticJournal).Module)
                    return FormattableString.Invariant($" site={method.MetadataToken:X8} il={frame.GetILOffset()}");
            }
        }
        catch (Exception) { }
        return "";
    }

    static Fault Classify(Exception error)
    {
        // SSH, filesystem and HTTP helpers wrap lower-level exceptions.
        var code = Fault.Unknown;
        Exception? current = error;
        for (int i = 0; current != null && i < 6; i++, current = current.InnerException)
        {
            code = current switch
            {
                OperationCanceledException => Fault.Canceled,
                TimeoutException or SshOperationTimeoutException => Fault.Timeout,
                SshAuthenticationException => Fault.SshAuthentication,
                SshConnectionException => Fault.SshConnection,
                SftpPermissionDeniedException => Fault.SftpPermission,
                SftpPathNotFoundException => Fault.SftpMissing,
                SshException => Fault.Ssh,
                SocketException socket => socket.SocketErrorCode switch
                {
                    SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => Fault.Dns,
                    SocketError.ConnectionRefused => Fault.Refused,
                    SocketError.HostUnreachable or SocketError.NetworkUnreachable => Fault.Unreachable,
                    SocketError.ConnectionAborted or SocketError.ConnectionReset => Fault.Disconnected,
                    SocketError.TimedOut => Fault.Timeout,
                    _ => Fault.Socket
                },
                HttpRequestException => Fault.Http,
                System.Security.Authentication.AuthenticationException => Fault.Tls,
                CryptographicException => Fault.Crypto,
                UnauthorizedAccessException => Fault.Permissions,
                FileNotFoundException or DirectoryNotFoundException => Fault.NotFound,
                InvalidDataException => Fault.BadData,
                JsonException => Fault.Json,
                IOException => Fault.Io,
                ArgumentException => Fault.InvalidArgument,
                InvalidOperationException => Fault.InvalidState,
                NotSupportedException => Fault.Unsupported,
                DllNotFoundException or EntryPointNotFoundException or BadImageFormatException => Fault.Dependency,
                OutOfMemoryException => Fault.OutOfMemory,
                NullReferenceException => Fault.NullReference,
                System.ComponentModel.Win32Exception or COMException => Fault.Native,
                _ => code
            };
        }
        return code;
    }

    public string Snapshot()
    {
        Entry[] rows;
        lock (entries) rows = entries.ToArray();
        var platform = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : "Other";
        var engine = OperatingSystem.IsWindows() ? "WebView2" : "WebKitGTK";
        var result = new StringBuilder();
        result.AppendLine($"Frame Commander {Program.Version}");
        result.AppendLine($"Platform: {platform} {Environment.OSVersion.Version} ({RuntimeInformation.ProcessArchitecture})");
        result.AppendLine($"Runtime: .NET {Environment.Version} / {engine}");
        result.AppendLine($"Language: {CommanderLanguage.Current.Code}");
        result.AppendLine($"Monitoring: {(CommanderLanguage.LightMonitoring ? "light" : "normal")}");
        if (previous is { } fault) result.AppendLine($"Previous fatal error: {fault}");
        result.AppendLine("Session events (elapsed ms, duration ms, operation, status; repeats show last timing):");
        foreach (var row in rows)
        {
            var duration = row.Duration < 0 ? "-" : row.Duration.ToString(System.Globalization.CultureInfo.InvariantCulture);
            result.Append(FormattableString.Invariant($"+{row.At,8} {duration,7}  {row.Operation}  {row.Status}"));
            if (row.Count > 1) result.Append(FormattableString.Invariant($" x{row.Count}"));
            result.AppendLine();
        }
        return result.ToString();
    }
}
