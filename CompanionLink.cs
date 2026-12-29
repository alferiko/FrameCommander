using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace FrameControlCenter;

internal sealed partial class Session
{
#if !LINUX_DESKTOP
    // Kept only in this verified session. A one-time login must not become a saved profile.
    private Profile? linkLogin;
    internal void PrepareLinkLogin(byte[] password, string? passphrase, SavedPassword? saved)
    {
        byte[]? temporary = null;
        try
        {
            if (Device.KeyPath.Length > 0)
            {
                saved = null;
                if (!string.IsNullOrEmpty(passphrase))
                {
                    temporary = Encoding.UTF8.GetBytes(passphrase);
                    saved = SavedPassword.Seal(Device with { KeyPath = "" }, temporary, null);
                }
            }
            else saved ??= SavedPassword.Seal(Device, password, null);
            linkLogin = Device with { EncryptedPassword = saved };
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // An unavailable local protector must not prevent ordinary SSH use.
            linkLogin = null;
        }
        finally
        {
            if (temporary != null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(temporary);
        }
    }

    internal string? LinkMessage() => linkLogin == null ? null :
        JsonSerializer.Serialize(new { Device = linkLogin, Route = ssh.ConnectionInfo.Host });
#endif
}

// All link state belongs to this Commander window. The companion process owns
// its SFTP client and sensor DLLs. Closing the pipe also stops it if the parent dies.
internal sealed partial class MainForm
{
    string linkStatus = "off";
    bool LinkBusy => linkStatus == "busy";
#if !LINUX_DESKTOP
    CompanionLink? pcLink;
    Session? linkDevice;
    void RefreshLink()
    {
        var next = !shuttingDown && CommanderLanguage.CompanionSharing &&
            session is { Connected: true } && session == linkDevice ? session : null;
        if (next == null)
        {
            pcLink?.Stop();
            return;
        }
        pcLink ??= new CompanionLink(value =>
        {
            linkStatus = value;
            if (!shuttingDown) Event("companionLink", value);
        });
        pcLink.Start(next);
    }
#endif

    void BindLink(Session? next)
    {
#if !LINUX_DESKTOP
        if (next != linkDevice) pcLink?.Stop();
        linkDevice = next;
        RefreshLink();
#endif
    }
}

#if !LINUX_DESKTOP
internal sealed class CompanionLink(Action<string> notify)
{
    Process? linkProcess;
    string linkStatus = "off";

    void LinkState(string value)
    {
        if (linkStatus == value) return;
        linkStatus = value;
        notify(value);
    }

    internal void Stop()
    {
        var timeout = linkStatus == "busy" ? 17000 : 2500;
        var child = linkProcess;
        linkProcess = null;
        LinkState("off");
        if (child == null) return;
        try
        {
            child.StandardInput.Close();
            if (!child.WaitForExit(timeout) && !child.HasExited)
            {
                // Only the child we started, never a process found by name.
                child.Kill();
                child.WaitForExit(1500);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { child.Dispose(); }
    }

    internal void Start(Session target)
    {
        if (linkProcess != null) return;
        var request = target.LinkMessage();
        string file = Path.Combine(AppContext.BaseDirectory, "CompanionPC.exe");
        if (request == null || !File.Exists(file))
        {
            LinkState("error");
            return;
        }
        var child = new Process {
            StartInfo = new ProcessStartInfo(file, "--session") {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8
            }
        };
        try
        {
            if (!child.Start()) throw new IOException();
            linkProcess = child;
            LinkState("starting");
            _ = WatchLink(child, request);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            child.Dispose();
            LinkState("error");
        }
    }

    async Task WatchLink(Process child, string request)
    {
        // Only a private inherited pipe carries this encrypted login. No profile
        // path, address, password or passphrase is exposed on the command line.
        try
        {
            await child.StandardInput.WriteLineAsync(request);
            request = "";
            while (await child.StandardOutput.ReadLineAsync() is string line)
            {
                if (child != linkProcess) return;
                if (line is "waiting" or "ready" or "retry" or "busy" or "conflict")
                    LinkState(line);
            }
            if (child == linkProcess) await child.WaitForExitAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException) { }
        finally
        {
            if (child == linkProcess)
            {
                var status = linkStatus == "conflict" ? "conflict" : "error";
                Stop();
                LinkState(status);
            }
        }
    }
}
#endif
