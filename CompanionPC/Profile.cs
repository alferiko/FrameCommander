using System.Net;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;

namespace FrameControlCenter;

internal static class L10n
{
    // SavedPassword shares its implementation with Commander. Only status codes
    // are sent to the parent process, never exception details.
    public static string T(string key) => key;
}

internal record Profile(string Host, int Port, string User, string KeyPath, string Fingerprint,
    SavedPassword? EncryptedPassword = null)
{
    public string Endpoint => $"{Host.ToLowerInvariant()}:{Port}";
}

// Commander passes exactly one verified profile and the IP already in use.
// Never load a list of profiles, fall back to another IP or accept a new host key.
internal record Connection(Profile Device, string Route)
{
    public void Validate()
    {
        if (!IPAddress.TryParse(Route, out _) || Device is null ||
            string.IsNullOrWhiteSpace(Device.Host) || Device.Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(Device.User) || Device.Fingerprint?.StartsWith("SHA256:", StringComparison.Ordinal) != true ||
            Device.KeyPath is null || (Device.KeyPath.Length == 0 && Device.EncryptedPassword is null))
            throw new InvalidDataException();
    }

    public SftpClient Connect()
    {
        // Both login methods use the same endpoint + user + key fingerprint
        // binding for this one session. Never write these credentials to disk.
        byte[] secret = Device.EncryptedPassword?.Open(Device with { KeyPath = "" }) ?? [];
        try
        {
            using var key = Device.KeyPath.Length == 0 ? null : new PrivateKeyFile(Device.KeyPath,
                secret.Length == 0 ? null : Encoding.UTF8.GetString(secret));
            AuthenticationMethod auth = key == null ? new PasswordAuthenticationMethod(Device.User, secret)
                : new PrivateKeyAuthenticationMethod(Device.User, key);
            var info = new ConnectionInfo(Route, Device.Port, Device.User, auth) { Timeout = TimeSpan.FromSeconds(8) };
            var client = new SftpClient(info)
            {
                OperationTimeout = TimeSpan.FromSeconds(12),
                KeepAliveInterval = TimeSpan.FromSeconds(10),
                BufferSize = 65536
            };
            client.HostKeyReceived += (_, e) => e.CanTrust = Device.Fingerprint == "SHA256:" + e.FingerPrintSHA256;
            try { client.Connect(); return client; }
            catch { client.Dispose(); throw; }
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }
}
