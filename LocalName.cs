using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Makaretu.Dns;
using DnsMessage = Makaretu.Dns.Message;

namespace FrameControlCenter;

// One-shot mDNS resolver (RFC 6762 §§5.1 and 6.7). Ask only for the selected
// headset's name. A unicast reply to an ephemeral port doesn't require a local service.
internal static class LocalName
{
    static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);

    internal static IPAddress? Match(byte[] packet, IPEndPoint sender, ushort id, string name)
    {
        if (sender.Port != Group.Port || packet.Length is < 12 or > 9000 ||
            packet[0] != id >> 8 || packet[1] != (byte)id) return null;
        try
        {
            var response = new DnsMessage();
            response.Read(packet);
            if (!response.IsResponse || response.Status != MessageStatus.NoError || response.TC) return null;
            // Do not follow unrelated addresses or aliases advertised in multicast packets.
            foreach (var record in response.Answers.OfType<ARecord>())
                if (record.Name == new DomainName(name) && record.Class == DnsClass.IN &&
                    record.TTL > TimeSpan.Zero && record.Address.Equals(sender.Address))
                    return record.Address;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* Ignore malformed packets. */ }
        return null;
    }

    static async Task<IPAddress?> Query(IPAddress local, string name, CancellationToken token)
    {
        try
        {
            using var socket = new UdpClient(new IPEndPoint(local, 0));
            socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
            socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            var id = (ushort)RandomNumberGenerator.GetInt32(1, 65536);
            var request = new DnsMessage { Id = id, RD = false };
            request.Questions.Add(new Question { Name = name, Type = DnsType.A, Class = DnsClass.IN });
            var data = request.ToByteArray();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await socket.SendAsync(data, Group, token).ConfigureAwait(false);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    while (!wait.IsCancellationRequested)
                    {
                        var reply = await socket.ReceiveAsync(wait.Token).ConfigureAwait(false);
                        if (Match(reply.Buffer, reply.RemoteEndPoint, id, name) is { } address)
                            return address;
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException) { }
        return null;
    }

    public static async Task<IPAddress[]> Lookup(string name, CancellationToken token)
    {
        if (!name.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || name.Length is < 7 or > 69 ||
            name.IndexOf('.') != name.Length - 6) return [];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var requests = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast &&
                    n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Distinct().Select(a => Query(a, name, stop.Token)).ToList();
            while (requests.Count > 0)
            {
                var response = await Task.WhenAny(requests).ConfigureAwait(false);
                requests.Remove(response);
                if (await response.ConfigureAwait(false) is { } ip) return [ip];
            }
        }
        catch (NetworkInformationException) { }
        finally { stop.Cancel(); }
        return [];
    }
}
