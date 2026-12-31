using System.Security.Cryptography;
using System.Text.Json;

namespace FrameControlCenter;

internal sealed partial class MainForm
{
    // Called with remoteGate held. Bind the decision to the verified SSH user
    // and host key, even if the headset has switched transport or IP.
    async Task<object> Companion(Session device, string op, string expectedKey, string previous = "")
    {
        var profile = device.Device;
        var key = DisplayPreferences.DeviceKey(profile);
        if (profile.Fingerprint.Length == 0 || (op != "companionStatus" && key != expectedKey))
            throw new IOException(L10n.T("native.headsetDisconnected"));

        if (op == "companionDecline")
            DisplayPreferences.SetCompanionDeclined(customRoot, profile, true);

        bool automatic = op == "companionAutoUpdate";
        bool declined = DisplayPreferences.Read(customRoot, profile).CompanionDeclined;
        bool skipAutoStart = op == "companionAutoStart" && (!CommanderLanguage.CompanionAutoStart || declined);
        bool postpone = automatic && (LinkBusy || pendingCopy != null || backingUp || repairingGame || removingGame);
        if (skipAutoStart || (automatic && (declined || postpone))) op = "companionStatus";

        if (op == "companionUninstall" && (LinkBusy || pendingCopy != null || backingUp || repairingGame || removingGame))
            throw new IOException(L10n.T("native.companionBusy"));
        var state = await Task.Run(() => CompanionInstaller.Request(device, op, previous));
        if (session != device || !device.Connected)
            throw new IOException(L10n.T("native.headsetDisconnected"));
        var preferences = DisplayPreferences.Read(customRoot, profile);
        var installed = state.GetProperty("installed").GetBoolean();
        if (installed && op == "companionInstall" && preferences.CompanionDeclined)
            preferences = DisplayPreferences.SetCompanionDeclined(customRoot, profile, false);
        bool enabled = installed && !preferences.CompanionDeclined;
        BindLink(enabled ? device : null);
        OnCompanionState(device, state, enabled);
        if (!installed && op == "companionUninstall")
            preferences = DisplayPreferences.SetCompanionDeclined(customRoot, profile, true);
        bool Flag(string name) => state.TryGetProperty(name, out var value) && value.GetBoolean();
        return new {
            key, installed, linkStatus,
            managed = Flag("managed"),
            version = state.TryGetProperty("version", out var version) ? version.GetString() : null,
            updateAvailable = CompanionInstaller.UpdateAvailable(state),
            autoUpdateAvailable = !preferences.CompanionDeclined && CompanionInstaller.AutoUpdateAvailable(state),
            deferred = automatic && (postpone || Flag("deferred")),
            updated = Flag("updated"), pendingRestart = Flag("pendingRestart"), rolledBack = Flag("rolledBack"),
            running = state.GetProperty("running").GetBoolean(),
            waitingForVR = Flag("waitingForVR"),
            headsetAutostart = Flag("headsetAutostart"),
            autostartDisabled = Flag("autostartDisabled"),
            skipped = skipAutoStart || Flag("skipped"),
            available = state.GetProperty("supported").GetBoolean(),
            declined = preferences.CompanionDeclined
        };
    }
}

internal static class CompanionInstaller
{
    static readonly Lazy<string> PackageDigest = new(() =>
    {
        using var payload = Resources.Open("frame-companion.tgz");
        return Convert.ToHexString(SHA256.HashData(payload));
    });

    static readonly Version LocalRelease = new(Program.Version);
    static Version? InstalledRelease(JsonElement state) =>
        state.TryGetProperty("release", out var value) && Version.TryParse(value.GetString(), out var version)
            ? version : null;

    internal static bool AutoUpdateAvailable(JsonElement state) =>
        UpdateAvailable(state) && state.TryGetProperty("managed", out var managed) && managed.GetBoolean() &&
        (InstalledRelease(state) is not { } release || release < LocalRelease);

    internal static bool UpdateAvailable(JsonElement state) =>
        state.GetProperty("installed").GetBoolean() &&
        (InstalledRelease(state) is not { } release || release <= LocalRelease) &&
        !string.Equals(state.GetProperty("version").GetString()?.Split('-', 2)[0], PackageDigest.Value,
            StringComparison.OrdinalIgnoreCase);

    internal static JsonElement Request(Session device, string op, string expectedVersion = "")
    {
        JsonElement Run(string action, string? token = null, string? sha256 = null, string? previous = null)
        {
            try
            {
                return device.Utility(new { action, token, sha256, previous, release = Program.Version },
                    "companion.py", action == "status" ? 10 : 45);
            }
            catch (IOException e) when (e.Message.StartsWith("companion.", StringComparison.Ordinal))
            {
                throw new IOException(L10n.T(e.Message switch {
                    "companion.unsupported" => "native.companionUnsupported",
                    "companion.conflict" => "native.companionConflict",
                    "companion.package" => "native.companionPackage",
                    "companion.busy" when op == "companionUninstall" => "native.companionBusy",
                    "companion.exit" => "native.companionExit",
                    "companion.busy" => "companion.exitToUpdate",
                    "companion.missing" => "native.companionMissing",
                    _ => "native.companionFailure"
                }), e);
            }
        }

        if (op == "companionUninstall") return Run("uninstall", previous: expectedVersion);
        if (op == "companionStart") return Run("start");
        if (op == "companionAutoStart") return Run("autostart", sha256: PackageDigest.Value);
        var state = Run("status");
        bool automatic = op == "companionAutoUpdate";
        if (automatic && (!AutoUpdateAvailable(state) || state.GetProperty("deferred").GetBoolean())) return state;
        bool update = automatic || op == "companionUpdate";
        if (!update && op != "companionInstall") return state;
        if (!state.GetProperty("supported").GetBoolean())
            throw new IOException(L10n.T("native.companionUnsupported"));
        bool installed = state.GetProperty("installed").GetBoolean();
        if (update)
        {
            if (!installed) throw new IOException(L10n.T("native.companionMissing"));
            if (!UpdateAvailable(state)) return state;
            if (!automatic && state.GetProperty("running").GetBoolean())
                throw new IOException(L10n.T("companion.exitToUpdate"));
        }
        else if (installed) return state;

        // A background transfer is allowed only for a managed, older installation.
        // Never accept a client-supplied path, executable, URI or checksum.
        using var payload = Resources.Open("frame-companion.tgz");
        var token = Guid.NewGuid().ToString("N");
        var path = device.Home.TrimEnd('/') + "/.fc-companion-" + token + ".tgz";
        bool created = false;
        try
        {
            using (var output = device.Files.Open(path, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                payload.CopyTo(output);
            }
            return Run(automatic ? "autoupdate" : update ? "update" : "install", token, PackageDigest.Value,
                update ? state.GetProperty("version").GetString() : null);
        }
        finally
        {
            if (created && device.Files.IsConnected)
                try { device.Files.DeleteFile(path); } catch { /* The SSH link may have closed. */ }
        }
    }
}
