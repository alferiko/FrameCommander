using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Renci.SshNet;

namespace FrameControlCenter;

internal sealed partial class Session
{
    // Use the existing authenticated connection. The remote terminal driver
    // controls echo, signals and the foreground process, including password prompts.
    internal TerminalChannel OpenTerminal(uint columns, uint rows) =>
        new(ssh.CreateShellStream("xterm-256color", columns, rows, 0, 0, 32768));
}

internal sealed class TerminalChannel : IDisposable
{
    readonly ShellStream shell;
    readonly SemaphoreSlim writer = new(1, 1);
    // ShellStream already buffers bytes. Signal availability without duplicating
    // its buffer or leaving a thread blocked for the lifetime of an idle shell.
    readonly Channel<bool> ready = Channel.CreateBounded<bool>(1);
    int reading, stopped;
    volatile bool overflow;
    internal bool Overflow => overflow;

    internal TerminalChannel(ShellStream stream)
    {
        shell = stream;
        shell.DataReceived += Available;
        shell.Closed += Closed;
    }

    void Available(object? sender, EventArgs e)
    {
        // Never drop partial escape sequences. Stop only this channel if a
        // runaway process keeps flooding an unresponsive or minimized WebView.
        if (shell.Length > 8 * 1024 * 1024)
        {
            overflow = true;
            Dispose();
        }
        else ready.Writer.TryWrite(true);
    }

    void Closed(object? sender, EventArgs e) => ready.Writer.TryComplete();

    internal async Task<byte[]?> Read()
    {
        if (Interlocked.Exchange(ref reading, 1) != 0) throw new InvalidOperationException();
        try
        {
            while (true)
            {
                if (Volatile.Read(ref stopped) != 0) return null;
                var size = (int)Math.Min(shell.Length, 65536);
                if (size > 0)
                {
                    var data = new byte[size];
                    shell.ReadExactly(data);
                    return data;
                }
                if (!shell.CanWrite && !shell.DataAvailable) return null;
                if (await ready.Reader.WaitToReadAsync().ConfigureAwait(false))
                    ready.Reader.TryRead(out _);
            }
        }
        finally { Volatile.Write(ref reading, 0); }
    }

    async Task Send(Action send)
    {
        await writer.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref stopped) != 0, this);
                send();
            }).ConfigureAwait(false);
        }
        finally { writer.Release(); }
    }

    internal async Task Write(byte[] data)
    {
        try
        {
            if (data.Length is < 1 or > 16384) throw new ArgumentOutOfRangeException(nameof(data));
            await Send(() =>
            {
                shell.Write(data, 0, data.Length);
                shell.Flush();
            }).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    internal Task Resize(uint columns, uint rows) => Send(() => shell.ChangeWindowSize(columns, rows, 0, 0));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        shell.DataReceived -= Available;
        shell.Closed -= Closed;
        ready.Writer.TryComplete();
        // An SSH channel close can wait for the peer. Keep both the UI and
        // SSH.NET's receive callback free to handle other channels.
        _ = Task.Run(() =>
        {
            try { shell.Dispose(); }
            catch (Exception) when (!shell.CanWrite) { /* Transport already closed. */ }
        });
    }
}

internal sealed partial class MainForm
{
    // Leave room on the shared SSH connection for monitoring and commands.
    internal const int TerminalLimit = 6;
    sealed class TerminalSlot { internal TerminalChannel? Channel; }
    readonly Dictionary<Guid, TerminalSlot> terminals = new();

    void CloseTerminals()
    {
        foreach (var slot in terminals.Values) slot.Channel?.Dispose();
        terminals.Clear();
    }

    void CloseTerminal(Guid id)
    {
        if (terminals.Remove(id, out var slot)) slot.Channel?.Dispose();
    }

    // Keep clipboard operations on the desktop STA, separate from terminal
    // output and from WebView permission requests (including remote pages).
    string? ConsoleClipboard(string op, JsonElement args)
    {
#if LINUX_DESKTOP
        if (session == null || !WindowActive)
#else
        if (session == null || (!ContainsFocus && ActiveForm != this))
#endif
            throw new InvalidOperationException(L10n.T("terminal.clipboardFailed"));
        if (op == "consolePaste") return Clipboard.GetText();
        var text = args.GetProperty("text").GetString();
        if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
        return null;
    }

    // Called only by the desktop WebView. A delayed keypress or close from a
    // previous document must never reach another shell, even on the same host.
    async Task<object?> TerminalRequest(string op, JsonElement args)
    {
        var id = args.GetProperty("id").GetGuid();
        if (op == "ptyClose")
        {
            CloseTerminal(id);
            return null;
        }
        uint columns = 0, rows = 0;
        if (op is "ptyOpen" or "ptyResize")
        {
            columns = args.GetProperty("cols").GetUInt32();
            rows = args.GetProperty("rows").GetUInt32();
            if (columns is < 2 or > 1024 || rows is < 1 or > 512)
                throw new IOException(L10n.T("terminal.failed"));
        }
        if (op == "ptyOpen")
        {
            var device = session ?? throw new IOException(L10n.T("controls.connectYourHeadset"));
            // Reserve a slot on the UI thread before yielding. A close or a
            // navigation can arrive while SSH is still opening the channel.
            var pending = new TerminalSlot();
            if (terminals.Count >= TerminalLimit || !terminals.TryAdd(id, pending))
                throw new IOException(L10n.T("terminal.openFailed"));
            try
            {
                var opened = await Task.Run(() => device.OpenTerminal(columns, rows));
                if (session != device || terminals.GetValueOrDefault(id) != pending || shuttingDown)
                {
                    opened.Dispose();
                    throw new OperationCanceledException();
                }
                pending.Channel = opened;
                return null;
            }
            catch
            {
                if (terminals.GetValueOrDefault(id) == pending) CloseTerminal(id);
                throw new IOException(L10n.T("terminal.openFailed"));
            }
        }
        if (terminals.GetValueOrDefault(id)?.Channel is not {} channel)
            throw new IOException(L10n.T("terminal.ended"));
        try
        {
            if (op == "ptyRead")
            {
                var data = await channel.Read();
                if (terminals.GetValueOrDefault(id)?.Channel != channel) return null;
                if (channel.Overflow) throw new IOException();
                if (data == null) CloseTerminal(id);
                return data;
            }
            if (op == "ptyResize") await channel.Resize(columns, rows);
            else if (op == "ptyWrite")
                await channel.Write(args.GetProperty("data").GetBytesFromBase64());
            return null;
        }
        catch
        {
            if (terminals.GetValueOrDefault(id)?.Channel == channel) CloseTerminal(id);
            // Never forward terminal input or transport diagnostics to the event log.
            throw new IOException(L10n.T(channel.Overflow ? "terminal.overflow" : "terminal.failed"));
        }
    }
}
