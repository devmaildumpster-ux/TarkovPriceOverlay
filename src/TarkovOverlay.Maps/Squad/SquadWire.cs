// Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace TarkovOverlay.Maps.Squad;

/// <summary>A position as sent on the wire: raw screenshot world coordinates (metres, Y = height) and yaw in degrees.</summary>
public sealed record SquadPosition(string Scene, string Mode, double X, double Y, double Z, double Yaw, DateTimeOffset CapturedAt);

public sealed record SquadProfile(string Id, string Name, string? SquadName, bool CanHost);

public sealed record SquadMember(string Id, string Name, SquadPosition? Position, DateTimeOffset? ReceivedAt);

public sealed record SquadSnapshot(IReadOnlyList<SquadMember> Members, DateTimeOffset SentAt);

/// <summary>Messages from a client (parsed by the host).</summary>
public abstract record SquadClientMessage;
public sealed record SquadClientPair(string Name, string Token, string AccessKey) : SquadClientMessage;
public sealed record SquadClientJoin(string Name, string Token) : SquadClientMessage;
public sealed record SquadClientPosition(SquadPosition Position, long? PositionAgeMs) : SquadClientMessage;
public sealed record SquadClientClear : SquadClientMessage;
public sealed record SquadClientPing : SquadClientMessage;
public sealed record SquadClientUnknown(string Type) : SquadClientMessage;

/// <summary>Messages from the host.</summary>
public abstract record SquadHostMessage;
public sealed record SquadWelcome(string MemberId) : SquadHostMessage;
public sealed record SquadPaired(SquadProfile Profile) : SquadHostMessage;
public sealed record SquadSnapshotMessage(SquadSnapshot Snapshot) : SquadHostMessage;
public sealed record SquadError(string Message) : SquadHostMessage;
public sealed record SquadUnknown(string Type) : SquadHostMessage;

/// <summary>
/// 1.8.0: squad protocol v1 framing and JSON (clean-room from the protocol description): each message is a 4-byte
/// big-endian length (1–16384) followed by UTF-8 camelCase JSON carrying "type" and "version":1.
/// </summary>
public static class SquadWire
{
    public const int Version = 1;
    public const int MaxFrame = 16384;

    public static bool ValidName(string? name)
    {
        var t = name?.Trim();
        return !string.IsNullOrEmpty(t) && t.Length <= 24 && !t.Any(char.IsControl);
    }

    /// <summary>True when <paramref name="s"/> is exactly 64 hexadecimal characters.</summary>
    public static bool ValidHex64(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length != 64) return false;
        foreach (var ch in s)
            if (!Uri.IsHexDigit(ch)) return false;
        return true;
    }

    /// <summary>Constant-time comparison for tokens and access keys (case-insensitive for hex).</summary>
    public static bool ConstantTimeEquals(string? a, string? b)
    {
        if (a == null || b == null) return false;
        var ha = SHA256.HashData(Encoding.UTF8.GetBytes(a.ToUpperInvariant()));
        var hb = SHA256.HashData(Encoding.UTF8.GetBytes(b.ToUpperInvariant()));
        return CryptographicOperations.FixedTimeEquals(ha, hb);
    }

    /// <summary>A new client access key: 32 random bytes as upper-case hex.</summary>
    public static string NewAccessKey() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    /// <summary>Yaw from the screenshot quaternion as the protocol defines it, in [0, 360).</summary>
    public static double YawFromQuaternion(double qx, double qy, double qz, double qw)
    {
        double norm = qx * qx + qy * qy + qz * qz + qw * qw;
        double deg = Math.Atan2(2 * (qw * qy + qx * qz), norm - 2 * (qx * qx + qy * qy)) * 180 / Math.PI;
        deg %= 360; if (deg < 0) deg += 360;
        return deg >= 360 ? 0 : deg;
    }

    // ---------------- framing ----------------
    public static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        if (body.Length is < 1 or > MaxFrame) throw new ArgumentException($"squad message must be 1–{MaxFrame} bytes (was {body.Length})");
        var buf = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)body.Length);
        body.CopyTo(buf, 4);
        return buf;
    }

    /// <summary>Reads one frame; null at a clean end of stream. Throws <see cref="InvalidDataException"/> on a bad length.</summary>
    public static async Task<string?> ReadFrameAsync(Stream s, CancellationToken ct)
    {
        var head = new byte[4];
        if (!await ReadExactAsync(s, head, ct).ConfigureAwait(false)) return null;
        uint len = BinaryPrimitives.ReadUInt32BigEndian(head);
        if (len is < 1 or > MaxFrame) throw new InvalidDataException($"bad squad frame length {len}");
        var body = new byte[len];
        if (!await ReadExactAsync(s, body, ct).ConfigureAwait(false)) throw new EndOfStreamException("squad frame cut off");
        return Encoding.UTF8.GetString(body);
    }

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(got), ct).ConfigureAwait(false);
            if (n == 0) { if (got == 0) return false; throw new EndOfStreamException("squad stream ended mid-frame"); }
            got += n;
        }
        return true;
    }

    // ---------------- client messages ----------------
    private static JsonObject Msg(string type) => new() { ["type"] = type, ["version"] = Version };

    public static string Join(string name, string token)
    {
        var m = Msg("join"); m["name"] = name.Trim(); m["token"] = token; return m.ToJsonString();
    }

    public static string Pair(string name, string inviteToken, string accessKey)
    {
        var m = Msg("pair"); m["name"] = name.Trim(); m["token"] = inviteToken; m["accessKey"] = accessKey; return m.ToJsonString();
    }

    public static string Position(SquadPosition p, long? positionAgeMs = null)
    {
        var m = Msg("position");
        m["position"] = new JsonObject
        {
            ["scene"] = p.Scene, ["mode"] = p.Mode,
            ["x"] = Round(p.X), ["y"] = Round(p.Y), ["z"] = Round(p.Z), ["yaw"] = Round(p.Yaw),
            ["capturedAt"] = p.CapturedAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
        };
        if (positionAgeMs is { } age) m["positionAgeMs"] = Math.Max(0, age);
        return m.ToJsonString();
    }

    public static string Clear() => Msg("clear").ToJsonString();
    public static string Ping() => Msg("ping").ToJsonString();

    private static double Round(double v) => Math.Round(v, 3);

    // ---------------- host message serializers ----------------
    public static string Welcome(string memberId)
    {
        var m = Msg("welcome"); m["memberId"] = memberId; return m.ToJsonString();
    }

    public static string Paired(SquadProfile profile)
    {
        var m = Msg("paired");
        var pr = new JsonObject
        {
            ["id"] = profile.Id,
            ["name"] = profile.Name,
            ["canHost"] = profile.CanHost,
        };
        if (profile.SquadName != null) pr["squadName"] = profile.SquadName;
        m["profile"] = pr;
        return m.ToJsonString();
    }

    public static string Snapshot(SquadSnapshot snapshot)
    {
        var m = Msg("snapshot");
        var members = new JsonArray();
        foreach (var mem in snapshot.Members)
        {
            JsonObject? pos = null;
            if (mem.Position is { } p)
            {
                pos = new JsonObject
                {
                    ["scene"] = p.Scene,
                    ["mode"] = p.Mode,
                    ["x"] = Round(p.X),
                    ["z"] = Round(p.Z),
                    ["yaw"] = Round(p.Yaw),
                    ["capturedAt"] = p.CapturedAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
                };
                if (double.IsFinite(p.Y)) pos["y"] = Round(p.Y);
            }
            members.Add(new JsonObject
            {
                ["id"] = mem.Id,
                ["name"] = mem.Name,
                ["position"] = pos,
                ["receivedAt"] = mem.ReceivedAt?.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
            });
        }
        m["snapshot"] = new JsonObject
        {
            ["members"] = members,
            ["sentAt"] = snapshot.SentAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
        };
        return m.ToJsonString();
    }

    public static string Error(string message)
    {
        var m = Msg("error"); m["message"] = message; return m.ToJsonString();
    }

    // ---------------- client message parser (for host) ----------------
    public static SquadClientMessage ParseClient(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new InvalidDataException("squad message is not an object");
        string type = Str(r, "type") ?? "";
        switch (type)
        {
            case "pair":
                return new SquadClientPair(Str(r, "name") ?? "", Str(r, "token") ?? "", Str(r, "accessKey") ?? "");
            case "join":
                return new SquadClientJoin(Str(r, "name") ?? "", Str(r, "token") ?? "");
            case "position":
            {
                if (!r.TryGetProperty("position", out var p) || p.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("position without body");
                double? x = Num(p, "x"), y = Num(p, "y"), z = Num(p, "z"), yaw = Num(p, "yaw");
                var scene = Str(p, "scene");
                var mode = Str(p, "mode") ?? "";
                if (x is not { } xv || z is not { } zv || string.IsNullOrWhiteSpace(scene))
                    throw new InvalidDataException("position missing coordinates or scene");
                long? ageMs = null;
                if (r.TryGetProperty("positionAgeMs", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetInt64(out var av) && av >= 0)
                    ageMs = av;
                var pos = new SquadPosition(scene.Trim().ToLowerInvariant(), mode.Trim().ToLowerInvariant(),
                    xv, y ?? double.NaN, zv, yaw ?? 0, Time(p, "capturedAt") ?? DateTimeOffset.UtcNow);
                return new SquadClientPosition(pos, ageMs);
            }
            case "clear": return new SquadClientClear();
            case "ping": return new SquadClientPing();
            default: return new SquadClientUnknown(type);
        }
    }

    // ---------------- host messages ----------------
    public static SquadHostMessage Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new InvalidDataException("squad message is not an object");
        string type = Str(r, "type") ?? "";
        switch (type)
        {
            case "welcome": return new SquadWelcome(Str(r, "memberId") ?? "");
            case "paired":
                if (!r.TryGetProperty("profile", out var pr) || pr.ValueKind != JsonValueKind.Object) throw new InvalidDataException("paired without profile");
                return new SquadPaired(new SquadProfile(Str(pr, "id") ?? "", Str(pr, "name") ?? "", Str(pr, "squadName"),
                    pr.TryGetProperty("canHost", out var ch) && ch.ValueKind == JsonValueKind.True));
            case "snapshot":
                if (!r.TryGetProperty("snapshot", out var sn) || sn.ValueKind != JsonValueKind.Object) throw new InvalidDataException("snapshot without body");
                return new SquadSnapshotMessage(ParseSnapshot(sn));
            case "error": return new SquadError(Str(r, "message") ?? "error");
            default: return new SquadUnknown(type);
        }
    }

    private static SquadSnapshot ParseSnapshot(JsonElement sn)
    {
        var members = new List<SquadMember>();
        if (sn.TryGetProperty("members", out var ms) && ms.ValueKind == JsonValueKind.Array)
            foreach (var m in ms.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object) continue;
                SquadPosition? pos = null;
                if (m.TryGetProperty("position", out var p) && p.ValueKind == JsonValueKind.Object)
                {
                    double? x = Num(p, "x"), y = Num(p, "y"), z = Num(p, "z"), yaw = Num(p, "yaw");
                    var scene = Str(p, "scene");
                    // y (height) is optional for us: without it the squadmate is still drawn, just with no floor hint (NaN).
                    if (x is { } xv && z is { } zv && scene != null)
                        pos = new SquadPosition(scene.ToLowerInvariant(), Str(p, "mode") ?? "", xv, y ?? double.NaN, zv, yaw ?? 0, Time(p, "capturedAt") ?? DateTimeOffset.MinValue);
                }
                members.Add(new SquadMember(Str(m, "id") ?? "", Str(m, "name") ?? "?", pos, Time(m, "receivedAt")));
            }
        return new SquadSnapshot(members, Time(sn, "sentAt") ?? DateTimeOffset.UtcNow);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    private static DateTimeOffset? Time(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
}
