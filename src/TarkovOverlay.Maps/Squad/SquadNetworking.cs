using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;

namespace TarkovOverlay.Maps.Squad;

public sealed record PortMapResult(
    bool Succeeded,
    string Method,
    string Message,
    Func<CancellationToken, Task>? RemoveAsync = null);

public sealed record ReachabilityResult(bool Reachable, string Message);

/// <summary>
/// 1.9.2: networking helpers for built-in squad hosting — public IP detection, automatic UPnP IGD / NAT-PMP
/// port forwarding (with removal on stop), and a TLS reachability self-check. Never logs IP addresses.
/// </summary>
public static class SquadNetworking
{
    private static readonly string[] PublicIpEndpoints =
    {
        "https://api.ipify.org",
        "https://icanhazip.com",
        "https://checkip.amazonaws.com",
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    /// <summary>Detects the host's public IPv4/IPv6 address via HTTPS echo services. Returns null if offline.</summary>
    public static async Task<string?> DetectPublicIpAsync(CancellationToken ct)
    {
        foreach (var url in PublicIpEndpoints)
        {
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(TimeSpan.FromSeconds(4));
                var text = (await Http.GetStringAsync(url, t.Token).ConfigureAwait(false)).Trim();
                if (IPAddress.TryParse(text, out var ip) && IsPublicUnicast(ip))
                    return ip.ToString();
            }
            catch { }
        }
        return null;
    }

    public static bool IsPublicUnicast(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 10) return false;
            if (b[0] == 172 && b[1] is >= 16 and <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 100 && b[1] is >= 64 and <= 127) return false; // CGNAT
            if (b[0] == 127 || b[0] == 0 || b[0] >= 224) return false;
            return true;
        }
        return !ip.IsIPv6LinkLocal && !ip.IsIPv6SiteLocal && !ip.IsIPv6Multicast && (ip.GetAddressBytes()[0] & 0xFE) != 0xFC;
    }

    public static bool IsPrivateOrLinkLocal(IPAddress ip) => !IsPublicUnicast(ip) && !IPAddress.IsLoopback(ip);

    /// <summary>
    /// Attempts to open TCP <paramref name="port"/> on the local router via UPnP IGD, falling back to NAT-PMP.
    /// Call <see cref="PortMapResult.RemoveAsync"/> when hosting stops.
    /// </summary>
    public static async Task<PortMapResult> TryMapPortAsync(int port, CancellationToken ct)
    {
        var upnp = await TryUpnpMapAsync(port, ct).ConfigureAwait(false);
        if (upnp != null) return upnp;

        var pmp = await TryNatPmpMapAsync(port, ct).ConfigureAwait(false);
        if (pmp != null) return pmp;

        return new PortMapResult(
            Succeeded: false,
            Method: "Manual",
            Message: $"Automatic port mapping (UPnP / NAT-PMP) didn't succeed. Forward TCP port {port} to this PC in your router settings.");
    }

    /// <summary>
    /// Tests whether <paramref name="host"/>:<paramref name="port"/> accepts a TLS connection presenting
    /// <paramref name="expectedFingerprint"/>. Note that many home routers block hairpinning to your own public IP.
    /// </summary>
    public static async Task<ReachabilityResult> CheckReachabilityAsync(string host, int port, string expectedFingerprint, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host))
            return new ReachabilityResult(false, "Enter or detect a host address first.");
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(TimeSpan.FromSeconds(4));
            using var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync(host.Trim().Trim('[', ']'), port, t.Token).ConfigureAwait(false);
            bool matched = false;
            using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, cert, _, _) =>
            {
                matched = SquadConnection.FingerprintMatches(cert, expectedFingerprint);
                return matched;
            });
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host.Trim().Trim('[', ']'),
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, t.Token).ConfigureAwait(false);
            return matched
                ? new ReachabilityResult(true, $"Reachable on TCP {port} (TLS certificate verified).")
                : new ReachabilityResult(false, $"Connected to TCP {port}, but a different certificate answered.");
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException or AuthenticationException)
        {
            return new ReachabilityResult(false,
                $"Couldn't reach TCP {port} from this PC. Many routers block connecting to your own public IP (NAT hairpinning) — if UPnP succeeded or TCP {port} is forwarded, ask a squadmate to test joining.");
        }
    }

    // ---------------- UPnP IGD (SSDP + SOAP) ----------------
    private static async Task<PortMapResult?> TryUpnpMapAsync(int port, CancellationToken ct)
    {
        var location = await DiscoverUpnpLocationAsync(ct).ConfigureAwait(false);
        if (location == null) return null;

        // SSRF guard: only talk to a router on a private/link-local LAN address.
        if (location.Scheme != Uri.UriSchemeHttp || !IPAddress.TryParse(location.Host, out var routerIp) || !IsPrivateOrLinkLocal(routerIp))
            return null;

        string xml;
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(TimeSpan.FromSeconds(3));
            xml = await Http.GetStringAsync(location, t.Token).ConfigureAwait(false);
        }
        catch { return null; }

        var service = FindWanService(xml, location);
        if (service == null) return null;

        var localIp = GetLocalIpFor(routerIp);
        if (localIp == null) return null;

        // Some routers reject permanent lease (0) and require a finite lease such as 3600 s.
        bool ok = await SendUpnpAddAsync(service.Value.ControlUrl, service.Value.ServiceType, port, localIp.ToString(), leaseSeconds: 0, ct).ConfigureAwait(false)
                  || await SendUpnpAddAsync(service.Value.ControlUrl, service.Value.ServiceType, port, localIp.ToString(), leaseSeconds: 3600, ct).ConfigureAwait(false);
        if (!ok) return null;

        var ctrl = service.Value.ControlUrl;
        var st = service.Value.ServiceType;
        return new PortMapResult(
            Succeeded: true,
            Method: "UPnP",
            Message: $"UPnP mapped TCP port {port} on your router (removed automatically when you stop hosting).",
            RemoveAsync: token => SendUpnpDeleteAsync(ctrl, st, port, token));
    }

    private static async Task<Uri?> DiscoverUpnpLocationAsync(CancellationToken ct)
    {
        string[] targets =
        {
            "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
            "urn:schemas-upnp-org:service:WANIPConnection:1",
            "urn:schemas-upnp-org:service:WANPPPConnection:1",
        };
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.ReceiveTimeout = 2000;
            var multicast = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            foreach (var st in targets)
            {
                var req = $"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {st}\r\n\r\n";
                var bytes = Encoding.ASCII.GetBytes(req);
                await udp.SendAsync(bytes, multicast, ct).ConfigureAwait(false);
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMilliseconds(2000));
            while (!deadline.IsCancellationRequested)
            {
                var res = await udp.ReceiveAsync(deadline.Token).ConfigureAwait(false);
                var text = Encoding.ASCII.GetString(res.Buffer);
                foreach (var line in text.Split('\n'))
                {
                    if (line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = line["LOCATION:".Length..].Trim();
                        if (Uri.TryCreate(val, UriKind.Absolute, out var uri))
                            return uri;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    internal static (Uri ControlUrl, string ServiceType)? FindWanService(string deviceXml, Uri baseUri)
    {
        try
        {
            var doc = XDocument.Parse(deviceXml);
            foreach (var svc in doc.Descendants().Where(e => e.Name.LocalName == "service"))
            {
                var st = svc.Elements().FirstOrDefault(e => e.Name.LocalName == "serviceType")?.Value.Trim();
                var ctrl = svc.Elements().FirstOrDefault(e => e.Name.LocalName == "controlURL")?.Value.Trim();
                if (st == null || ctrl == null) continue;
                if (st is "urn:schemas-upnp-org:service:WANIPConnection:1"
                    or "urn:schemas-upnp-org:service:WANIPConnection:2"
                    or "urn:schemas-upnp-org:service:WANPPPConnection:1")
                {
                    if (Uri.TryCreate(baseUri, ctrl, out var controlUrl))
                        return (controlUrl, st);
                }
            }
        }
        catch { }
        return null;
    }

    private static async Task<bool> SendUpnpAddAsync(Uri controlUrl, string serviceType, int port, string localIp, int leaseSeconds, CancellationToken ct)
    {
        var soap =
            "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            $"<s:Body><u:AddPortMapping xmlns:u=\"{serviceType}\">" +
            "<NewRemoteHost></NewRemoteHost>" +
            $"<NewExternalPort>{port}</NewExternalPort>" +
            "<NewProtocol>TCP</NewProtocol>" +
            $"<NewInternalPort>{port}</NewInternalPort>" +
            $"<NewInternalClient>{localIp}</NewInternalClient>" +
            "<NewEnabled>1</NewEnabled>" +
            "<NewPortMappingDescription>TarkovPriceOverlay Squad</NewPortMappingDescription>" +
            $"<NewLeaseDuration>{leaseSeconds}</NewLeaseDuration>" +
            "</u:AddPortMapping></s:Body></s:Envelope>";
        return await PostSoapAsync(controlUrl, $"\"{serviceType}#AddPortMapping\"", soap, ct).ConfigureAwait(false);
    }

    private static async Task SendUpnpDeleteAsync(Uri controlUrl, string serviceType, int port, CancellationToken ct)
    {
        var soap =
            "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            $"<s:Body><u:DeletePortMapping xmlns:u=\"{serviceType}\">" +
            "<NewRemoteHost></NewRemoteHost>" +
            $"<NewExternalPort>{port}</NewExternalPort>" +
            "<NewProtocol>TCP</NewProtocol>" +
            "</u:DeletePortMapping></s:Body></s:Envelope>";
        await PostSoapAsync(controlUrl, $"\"{serviceType}#DeletePortMapping\"", soap, ct).ConfigureAwait(false);
    }

    private static async Task<bool> PostSoapAsync(Uri controlUrl, string action, string body, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, controlUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/xml"),
            };
            req.Headers.TryAddWithoutValidation("SOAPACTION", action);
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(TimeSpan.FromSeconds(3));
            using var resp = await Http.SendAsync(req, t.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // ---------------- NAT-PMP (RFC 6886) ----------------
    private static async Task<PortMapResult?> TryNatPmpMapAsync(int port, CancellationToken ct)
    {
        var gateway = FindDefaultIpv4Gateway();
        if (gateway == null || !IsPrivateOrLinkLocal(gateway)) return null;

        if (!await SendNatPmpAsync(gateway, port, lifetimeSeconds: 3600, ct).ConfigureAwait(false))
            return null;

        return new PortMapResult(
            Succeeded: true,
            Method: "NAT-PMP",
            Message: $"NAT-PMP mapped TCP port {port} on your router (removed automatically when you stop hosting).",
            RemoveAsync: token => SendNatPmpAsync(gateway, port, lifetimeSeconds: 0, token));
    }

    private static async Task<bool> SendNatPmpAsync(IPAddress gateway, int port, uint lifetimeSeconds, CancellationToken ct)
    {
        try
        {
            var req = new byte[12];
            req[0] = 0; // version 0
            req[1] = 2; // map TCP
            BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(4, 2), (ushort)port);
            BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(6, 2), (ushort)port);
            BinaryPrimitives.WriteUInt32BigEndian(req.AsSpan(8, 4), lifetimeSeconds);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var ep = new IPEndPoint(gateway, 5351);
            await udp.SendAsync(req, ep, ct).ConfigureAwait(false);

            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(TimeSpan.FromMilliseconds(1500));
            var resp = await udp.ReceiveAsync(t.Token).ConfigureAwait(false);
            var b = resp.Buffer;
            if (b.Length < 16) return false;
            if (b[0] != 0 || b[1] != 130) return false;
            ushort result = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(2, 2));
            return result == 0;
        }
        catch { return false; }
    }

    private static IPAddress? FindDefaultIpv4Gateway()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var gw in ni.GetIPProperties().GatewayAddresses)
                {
                    if (gw.Address.AddressFamily == AddressFamily.InterNetwork && !gw.Address.Equals(IPAddress.Any))
                        return gw.Address;
                }
            }
        }
        catch { }
        return null;
    }

    private static IPAddress? GetLocalIpFor(IPAddress remote)
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(remote, 80);
            return (s.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch { return null; }
    }
}
