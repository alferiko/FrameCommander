using System.Security.Cryptography;

namespace FrameControlCenter;

// Each type of credential has its own purpose. Windows wraps the key with DPAPI.
// On Linux the profile holds a reference to a key in the user's Secret Service.
internal sealed class LocalSecretProtector(byte[] purpose)
{
    const int KeyBytes = 32, NonceBytes = 12, TagBytes = 16;

#if LINUX_DESKTOP
    string Wrap(byte[] key) => SecretService.Store(purpose, key);
    byte[] Unwrap(string wrapped) => SecretService.Read(purpose, wrapped);
#else
    string Wrap(byte[] key)
    {
        var userBlob = ProtectedData.Protect(key, purpose, DataProtectionScope.CurrentUser);
        var machineBlob = ProtectedData.Protect(userBlob, purpose, DataProtectionScope.LocalMachine);
        return Convert.ToBase64String(machineBlob);
    }

    byte[] Unwrap(string wrapped)
    {
        var machineBlob = Convert.FromBase64String(wrapped);
        var userBlob = ProtectedData.Unprotect(machineBlob, purpose, DataProtectionScope.LocalMachine);
        var key = ProtectedData.Unprotect(userBlob, purpose, DataProtectionScope.CurrentUser);
        if (key.Length == KeyBytes) return key;
        CryptographicOperations.ZeroMemory(key);
        throw new CryptographicException();
    }

#endif
    public bool IsLocal(string wrapped)
    {
        try
        {
            CryptographicOperations.ZeroMemory(Unwrap(wrapped));
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return false; }
    }

    public (string WrappedKey, string Payload) Seal(ReadOnlySpan<byte> plain, ReadOnlySpan<byte> binding,
        string? localKey = null)
    {
        var key = localKey == null ? RandomNumberGenerator.GetBytes(KeyBytes) : Unwrap(localKey);
        try
        {
            var data = new byte[NonceBytes + TagBytes + plain.Length];
            var nonce = data.AsSpan(0, NonceBytes);
            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(key, TagBytes);
            aes.Encrypt(nonce, plain, data.AsSpan(NonceBytes + TagBytes), data.AsSpan(NonceBytes, TagBytes), binding);
            return (localKey ?? Wrap(key), Convert.ToBase64String(data));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public byte[] Open(string wrappedKey, string payload, ReadOnlySpan<byte> binding)
    {
        if (string.IsNullOrEmpty(wrappedKey) || string.IsNullOrEmpty(payload)) throw new CryptographicException();
        var data = Convert.FromBase64String(payload);
        if (data.Length <= NonceBytes + TagBytes) throw new CryptographicException();
        var key = Unwrap(wrappedKey);
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            var plain = new byte[data.Length - NonceBytes - TagBytes];
            aes.Decrypt(data.AsSpan(0, NonceBytes), data.AsSpan(NonceBytes + TagBytes),
                data.AsSpan(NonceBytes, TagBytes), plain, binding);
            return plain;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
