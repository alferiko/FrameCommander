using System.Net;
using System.Net.Sockets;

namespace FrameControlCenter;

internal static class HostAddresses
{
    internal static string[] Names(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return [host];
        if (!host.Contains('.')) return [host, host + ".local"];
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && host.IndexOf('.') == host.Length - 6)
            return [host, host[..^6]];
        return [host];
    }

    internal static bool IsName(string host) =>
        Uri.CheckHostName(host) == UriHostNameType.Dns && !IPAddress.TryParse(host, out _);

    static bool IsUsable(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !ip.Equals(IPAddress.IPv6Any) && !ip.IsIPv6Multicast;
        return ip.GetAddressBytes()[0] is > 0 and < 224;
    }

    internal static IPAddress Parse(string value)
    {
        if (IPAddress.TryParse(value, out var address) && IsUsable(address) &&
            (address.AddressFamily == AddressFamily.InterNetworkV6 || address.ToString() == value))
            return address;
        throw new ArgumentException(L10n.T("native.enterHeadsetIpWithoutUsernameOr"));
    }

    // Only the route changes. SSH trust and the encrypted password stay bound to the profile name.
    public static IEnumerable<IPAddress> Candidates(Profile profile, string directIp, bool byName,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        if (directIp.Length > 0)
        {
            if (!IsName(profile.Host) || string.IsNullOrEmpty(profile.Fingerprint))
                throw new InvalidOperationException(L10n.T("native.connectingByAnotherIpRequiresA"));
            yield return Parse(directIp);
            yield break;
        }
        if (IPAddress.TryParse(profile.Host, out _))
        {
            var original = Parse(profile.Host);
            // A return from the Valve link can discover a new DHCP address even
            // when the original profile was created with a numeric address.
            if (!byName && profile.ValveId == null && !string.IsNullOrEmpty(profile.Fingerprint) &&
                IPAddress.TryParse(profile.AddressHint, out var last) && IsUsable(last) && !last.Equals(original))
                yield return last;
            yield return original;
            yield break;
        }
        if (!IsName(profile.Host)) throw new ArgumentException(L10n.T("native.checkHeadsetHostnameOrIpAddress"));

        var seen = new HashSet<IPAddress>();
        var names = Names(profile.Host);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        async Task<IPAddress[]> Lookup(string name)
        {
            try
            {
                var work = resolve == null ? Dns.GetHostAddressesAsync(name, timeout.Token) : resolve(name, timeout.Token);
                return await work.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return []; }
        }

        async Task<IPAddress[]> Cached(IPAddress address)
        {
            // Give fresh replies a head start in case DHCP changed the address.
            await Task.Delay(80).ConfigureAwait(false);
            return [address];
        }

        var pending = names.Select(Lookup).ToList();
        if (resolve == null && names.Length == 2)
            pending.Add(LocalName.Lookup(names.First(n => n.EndsWith(".local", StringComparison.OrdinalIgnoreCase)), timeout.Token));
        if (!byName && !string.IsNullOrEmpty(profile.Fingerprint) &&
            IPAddress.TryParse(profile.AddressHint, out var hint) && IsUsable(hint))
            pending.Add(Cached(hint));
        try
        {
            while (pending.Count > 0)
            {
                var ready = Task.WhenAny(pending).GetAwaiter().GetResult();
                pending.Remove(ready);
                foreach (var address in ready.GetAwaiter().GetResult()
                    .Where(IsUsable).OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork))
                {
                    if (seen.Add(address)) yield return address;
                }
            }
        }
        finally { timeout.Cancel(); }

        if (seen.Count == 0)
        {
            var help = string.IsNullOrEmpty(profile.Fingerprint)
                ? L10n.T("native.enterTheIpFromHeadsetWi")
                : L10n.T("native.enterTheCurrentWiFiIp");
            throw new IOException(L10n.T("native.windowsCouldNotResolveTheName") + " " + string.Join(" " + L10n.T("native.or") + " ", names) + ". " + help);
        }
    }
}
