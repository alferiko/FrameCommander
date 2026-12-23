using System.Security.Cryptography;
using System.Text;

namespace FrameControlCenter;

// Each encrypted record carries a copy of the wrapped PC key so that importing
// a file and saving one login never destroys the other PC's encrypted records.
internal sealed record SavedPassword(string WrappedKey, string Payload)
{
    static readonly LocalSecretProtector Protection = new("FrameControlCenter/SSH/v1"u8.ToArray());

    static byte[] Binding(Profile p)
    {
        if (string.IsNullOrEmpty(p.Fingerprint) || p.KeyPath.Length != 0)
            throw new InvalidOperationException(L10n.T("native.onlyAVerifiedSshPasswordLogin"));
        return Encoding.UTF8.GetBytes($"{p.Endpoint}\0{p.User}\0{p.Fingerprint}");
    }

    public static bool IsLocal(string wrapped) => Protection.IsLocal(wrapped);

    public static SavedPassword Seal(Profile profile, ReadOnlySpan<byte> password, string? localKey)
    {
        var binding = Binding(profile);
        if (password.IsEmpty) throw new ArgumentException(L10n.T("native.enterYourPassword"));
        var saved = Protection.Seal(password, binding, localKey);
        return new SavedPassword(saved.WrappedKey, saved.Payload);
    }

    public byte[] Open(Profile profile)
    {
        var binding = Binding(profile);
        try { return Protection.Open(WrappedKey, Payload, binding); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new IOException(L10n.T("native.passwordUnavailableOnThisPcOr"));
        }
    }
}
