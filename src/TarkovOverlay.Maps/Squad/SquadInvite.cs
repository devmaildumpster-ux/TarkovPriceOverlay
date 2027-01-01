using System.Globalization;
using System.Text.RegularExpressions;

namespace TarkovOverlay.Maps.Squad;

/// <summary>
/// 1.8.0: a squad invite, written from the published squad protocol v1 description (clean-room, no shared code).
/// <c>lootdesk-direct://host:port/1/TOKEN/FINGERPRINT</c> is a one-time pairing invite; <c>lootdesk-squad://…</c> joins one room.
/// TOKEN is 64 hex characters (a secret); FINGERPRINT is the SHA-256 of the host's TLS leaf certificate (64 hex).
/// </summary>
public sealed record SquadInvite(bool Direct, string Host, int Port, string Token, string Fingerprint)
{
    public const int DefaultPort = 52487;
    private static readonly Regex Rx = new(
        @"^(?<scheme>lootdesk-direct|lootdesk-squad)://(?<host>\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9.\-]{1,253}):(?<port>\d{1,5})/1/(?<token>[0-9A-Fa-f]{64})/(?<fp>[0-9A-Fa-f]{64})/?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool TryParse(string? text, out SquadInvite? invite)
    {
        invite = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = Rx.Match(text.Trim());
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups["port"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535) return false;
        var host = m.Groups["host"].Value.Trim('[', ']');
        if (host.Length == 0 || host[0] is '.' or '-' || host[^1] is '.' or '-') return false;
        TarkovOverlay.Core.LogRedactor.Remember(host, host: true);
        invite = new SquadInvite(m.Groups["scheme"].Value == "lootdesk-direct", host, port,
            m.Groups["token"].Value.ToUpperInvariant(), m.Groups["fp"].Value.ToUpperInvariant());
        return true;
    }

    /// <summary>Builds a protocol v1 invite URI. Never log the returned string.</summary>
    public static string Format(bool direct, string host, int port, string token, string fingerprint)
    {
        var h = (host ?? "").Trim().Trim('[', ']');
        if (string.IsNullOrEmpty(h)) throw new ArgumentException("Host address is required.", nameof(host));
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (!SquadWire.ValidHex64(token)) throw new ArgumentException("Token must be 64 hex characters.", nameof(token));
        if (!SquadWire.ValidHex64(fingerprint)) throw new ArgumentException("Fingerprint must be 64 hex characters.", nameof(fingerprint));
        var formattedHost = h.Contains(':') ? $"[{h}]" : h;
        var scheme = direct ? "lootdesk-direct" : "lootdesk-squad";
        var uri = $"{scheme}://{formattedHost}:{port}/1/{token.ToUpperInvariant()}/{fingerprint.ToUpperInvariant()}";
        if (!TryParse(uri, out _)) throw new ArgumentException("Host address is not valid for an invite.", nameof(host));
        return uri;
    }

    /// <summary>Safe for logs and the UI: no host address, port, token or certificate fingerprint.</summary>
    public string Redacted => Direct ? "<pairing invite hidden>" : "<room invite hidden>";

    public override string ToString() => Redacted; // never print secrets by accident
}
