using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using TarkovOverlay.Maps.Squad;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>1.8.0 squad sharing. Every invite, token and key here is fake (repeated hex digits / random per run).</summary>
public class SquadInviteTests
{
    private static readonly string Tok = new('A', 64), Fp = new('b', 64);

    [Fact]
    public void Parses_direct_invite()
    {
        Assert.True(SquadInvite.TryParse($"  lootdesk-direct://squad.example.test:52487/1/{Tok}/{Fp}  ", out var i));
        Assert.True(i!.Direct);
        Assert.Equal("squad.example.test", i.Host);
        Assert.Equal(52487, i.Port);
        Assert.Equal(Tok, i.Token);
        Assert.Equal(Fp.ToUpperInvariant(), i.Fingerprint);
    }

    [Fact]
    public void Parses_room_invite_and_ipv4_and_ipv6()
    {
        Assert.True(SquadInvite.TryParse($"lootdesk-squad://192.0.2.10:52487/1/{Tok}/{Fp}", out var a));
        Assert.False(a!.Direct);
        Assert.Equal("192.0.2.10", a.Host);
        Assert.True(SquadInvite.TryParse($"lootdesk-direct://[2001:db8::1]:4000/1/{Tok}/{Fp}", out var b));
        Assert.Equal("2001:db8::1", b!.Host);
        Assert.Equal(4000, b.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("https://example.test/1/x/y")]
    [InlineData("lootdesk-direct://example.test/1/{T}/{F}")]              // no port
    [InlineData("lootdesk-direct://example.test:0/1/{T}/{F}")]            // port 0
    [InlineData("lootdesk-direct://example.test:70000/1/{T}/{F}")]        // port too big
    [InlineData("lootdesk-direct://example.test:52487/2/{T}/{F}")]        // other version
    [InlineData("lootdesk-direct://example.test:52487/1/ABC/{F}")]        // short token
    [InlineData("lootdesk-direct://example.test:52487/1/{T}/{F}00")]      // long fingerprint
    [InlineData("lootdesk-direct://example.test:52487/1/{T}/{F}/extra")]
    [InlineData("lootdesk-direct://-bad.test:52487/1/{T}/{F}")]
    [InlineData("lootdesk-direct://ex ample:52487/1/{T}/{F}")]
    public void Rejects_bad_invites(string text)
    {
        text = text.Replace("{T}", Tok).Replace("{F}", Fp);
        Assert.False(SquadInvite.TryParse(text, out var i));
        Assert.Null(i);
    }

    [Fact]
    public void Redacted_and_ToString_never_show_host_or_token()
    {
        Assert.True(SquadInvite.TryParse($"lootdesk-direct://198.51.100.7:52487/1/{Tok}/{Fp}", out var i));
        foreach (var s in new[] { i!.Redacted, i.ToString(), $"{i}" })
        {
            Assert.DoesNotContain("198.51.100.7", s);
            Assert.DoesNotContain(Tok, s);
            Assert.DoesNotContain(Fp.ToUpperInvariant(), s);
            Assert.DoesNotContain(Fp.ToUpperInvariant()[^6..], s);
            Assert.DoesNotContain("52487", s);
        }
    }
}

public class SquadWireTests
{
    [Fact]
    public async Task Frame_roundtrip_and_big_endian_length()
    {
        var json = SquadWire.Ping();
        var f = SquadWire.Frame(json);
        Assert.Equal((uint)(f.Length - 4), BinaryPrimitives.ReadUInt32BigEndian(f));
        Assert.Equal(0, f[0]);
        var ms = new MemoryStream(f.Concat(SquadWire.Frame(SquadWire.Clear())).ToArray());
        Assert.Equal(json, await SquadWire.ReadFrameAsync(ms, default));
        Assert.Equal(SquadWire.Clear(), await SquadWire.ReadFrameAsync(ms, default));
        Assert.Null(await SquadWire.ReadFrameAsync(ms, default)); // clean end
    }

    [Fact]
    public async Task Frame_limits()
    {
        Assert.Throws<ArgumentException>(() => SquadWire.Frame(""));
        Assert.Throws<ArgumentException>(() => SquadWire.Frame(new string('x', SquadWire.MaxFrame + 1)));
        Assert.Equal(SquadWire.MaxFrame + 4, SquadWire.Frame(new string('x', SquadWire.MaxFrame)).Length);
        foreach (uint bad in new uint[] { 0, SquadWire.MaxFrame + 1, uint.MaxValue })
        {
            var head = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(head, bad);
            await Assert.ThrowsAsync<InvalidDataException>(() => SquadWire.ReadFrameAsync(new MemoryStream(head), default));
        }
        var cut = SquadWire.Frame("{\"type\":\"ping\"}")[..8];
        await Assert.ThrowsAsync<EndOfStreamException>(() => SquadWire.ReadFrameAsync(new MemoryStream(cut), default));
    }

    [Fact]
    public void Client_messages_have_type_version_and_camelCase()
    {
        using var join = JsonDocument.Parse(SquadWire.Join("  Fake Name ", "KEY"));
        Assert.Equal("join", join.RootElement.GetProperty("type").GetString());
        Assert.Equal(1, join.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("Fake Name", join.RootElement.GetProperty("name").GetString());
        Assert.Equal("KEY", join.RootElement.GetProperty("token").GetString());

        using var pair = JsonDocument.Parse(SquadWire.Pair("N", "TOK", "ACC"));
        Assert.Equal("pair", pair.RootElement.GetProperty("type").GetString());
        Assert.Equal("ACC", pair.RootElement.GetProperty("accessKey").GetString());

        var at = new DateTimeOffset(2026, 12, 9, 14, 30, 0, TimeSpan.FromHours(-5));
        using var pos = JsonDocument.Parse(SquadWire.Position(new SquadPosition("maps/customs_preset.bundle", "pve", 1.23456, 8.77, -258.5, 180, at)));
        var p = pos.RootElement.GetProperty("position");
        Assert.Equal("position", pos.RootElement.GetProperty("type").GetString());
        Assert.Equal("maps/customs_preset.bundle", p.GetProperty("scene").GetString());
        Assert.Equal("pve", p.GetProperty("mode").GetString());
        Assert.Equal(1.235, p.GetProperty("x").GetDouble());
        Assert.Equal(8.77, p.GetProperty("y").GetDouble());
        Assert.Equal(180, p.GetProperty("yaw").GetDouble());
        Assert.Equal(at, DateTimeOffset.Parse(p.GetProperty("capturedAt").GetString()!));
        Assert.EndsWith("-05:00", p.GetProperty("capturedAt").GetString());

        Assert.Contains("\"type\":\"clear\"", SquadWire.Clear());
        Assert.Contains("\"type\":\"ping\"", SquadWire.Ping());
    }

    [Theory]
    [InlineData("Ann", true)]
    [InlineData("  padded  ", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("abcdefghijklmnopqrstuvwxy", false)] // 25
    [InlineData("tab\tname", false)]
    public void Names(string n, bool ok) => Assert.Equal(ok, SquadWire.ValidName(n));

    [Fact]
    public void Access_key_is_32_random_bytes_hex()
    {
        var a = SquadWire.NewAccessKey(); var b = SquadWire.NewAccessKey();
        Assert.Equal(64, a.Length);
        Assert.Matches("^[0-9A-F]{64}$", a);
        Assert.NotEqual(a, b);
    }

    [Theory]
    [InlineData(0, 0, 0, 1, 0)]
    [InlineData(0, 0.70710678, 0, 0.70710678, 90)]
    [InlineData(0, 1, 0, 0, 180)]
    [InlineData(0, -0.70710678, 0, 0.70710678, 270)]
    [InlineData(0, 2, 0, 0, 180)] // not normalised
    public void Yaw_matches_protocol_formula(double qx, double qy, double qz, double qw, double expected) =>
        Assert.Equal(expected, SquadWire.YawFromQuaternion(qx, qy, qz, qw), 3);

    [Fact]
    public void Parses_host_messages_and_ignores_unknown_fields()
    {
        Assert.Equal(new SquadWelcome("7"), SquadWire.Parse("{\"type\":\"welcome\",\"version\":1,\"memberId\":7,\"extra\":true}"));
        Assert.Equal(new SquadError("room full"), SquadWire.Parse("{\"type\":\"error\",\"version\":1,\"message\":\"room full\"}"));
        Assert.IsType<SquadUnknown>(SquadWire.Parse("{\"type\":\"future\",\"version\":1}"));
        var paired = Assert.IsType<SquadPaired>(SquadWire.Parse("{\"type\":\"paired\",\"version\":1,\"profile\":{\"id\":\"p1\",\"name\":\"Guest\",\"squadName\":\"Fake Squad\",\"canHost\":false}}"));
        Assert.Equal(new SquadProfile("p1", "Guest", "Fake Squad", false), paired.Profile);

        var snap = Assert.IsType<SquadSnapshotMessage>(SquadWire.Parse("""
            {"type":"snapshot","version":1,"snapshot":{"sentAt":"2026-12-09T19:31:00Z","members":[
              {"id":"1","name":"A","position":{"scene":"Maps/Customs_Preset.bundle","mode":"pve","x":1,"y":2,"z":3,"yaw":90,"capturedAt":"2026-12-09T19:30:00Z"},"receivedAt":"2026-12-09T19:30:30Z"},
              {"id":"2","name":"B","position":null,"receivedAt":null},
              {"id":"3","name":"C","position":{"scene":"maps/x","x":"bad"}}]}}
            """)).Snapshot;
        Assert.Equal(3, snap.Members.Count);
        Assert.Equal("maps/customs_preset.bundle", snap.Members[0].Position!.Scene);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 19, 30, 30, TimeSpan.Zero), snap.Members[0].ReceivedAt);
        Assert.Null(snap.Members[1].Position);
        Assert.Null(snap.Members[2].Position);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 19, 31, 0, TimeSpan.Zero), snap.SentAt);
    }
}

public class SquadRosterTests
{
    private static readonly DateTimeOffset Sent = new(2026, 12, 9, 19, 31, 0, TimeSpan.Zero);
    private static SquadMember M(string id, string scene, string mode, TimeSpan age) =>
        new(id, "name" + id, new SquadPosition(scene, mode, 10, 2, 20, 45, Sent - age), Sent - age);

    [Fact]
    public void Filters_by_map_mode_self_and_missing_position()
    {
        var snap = new SquadSnapshot(new[]
        {
            M("1", "maps/customs_preset.bundle", "pve", TimeSpan.FromSeconds(10)),
            M("2", "maps/woods_preset.bundle", "pve", TimeSpan.FromSeconds(10)),     // other map
            M("3", "maps/customs_preset.bundle", "regular", TimeSpan.FromSeconds(10)), // other mode
            M("me", "maps/customs_preset.bundle", "pve", TimeSpan.Zero),             // self
            new SquadMember("5", "n5", null, null),                                  // no position
        }, Sent);
        var now = DateTimeOffset.Now;
        var list = SquadRoster.Markers(snap, "me", m => m == "customs", "pve", now);
        var only = Assert.Single(list);
        Assert.Equal("1", only.Id);
        Assert.Equal("customs", only.Map);
        Assert.Equal(new Geometry.Vec3(10, 2, 20), only.Position);
        Assert.Equal(2, SquadRoster.Markers(snap, "me", m => m == "customs", null, now).Count); // no mode filter
    }

    [Fact]
    public void Age_uses_host_clock_plus_time_since_arrival()
    {
        var snap = new SquadSnapshot(new[] { M("1", "maps/customs_preset.bundle", "pve", TimeSpan.FromSeconds(30)) }, Sent);
        var arrived = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero); // local clock way off from the host — irrelevant
        var m = Assert.Single(SquadRoster.Markers(snap, null, _ => true, "pve", arrived));
        Assert.Equal(TimeSpan.FromSeconds(30), m.Age(arrived));
        Assert.Equal(TimeSpan.FromSeconds(90), m.Age(arrived.AddMinutes(1)));
        Assert.False(m.IsStale(arrived));
        Assert.True(m.IsStale(arrived.AddMinutes(2)));
        Assert.Equal(TimeSpan.Zero, m.Age(arrived.AddHours(-1))); // never negative
    }

    [Fact]
    public void Very_old_positions_are_hidden()
    {
        var snap = new SquadSnapshot(new[] { M("1", "maps/customs_preset.bundle", "pve", SquadRoster.HideAfter + TimeSpan.FromSeconds(1)) }, Sent);
        Assert.Empty(SquadRoster.Markers(snap, null, _ => true, "pve", DateTimeOffset.Now));
    }

    [Fact]
    public void Pvp_and_regular_are_the_same_mode() => Assert.Equal(SquadRoster.NormalizeMode("PvP"), SquadRoster.NormalizeMode("regular"));

    [Fact]
    public void Scene_reverse_lookup()
    {
        Assert.Equal("customs", SquadRoster.MapOf(Logs.MapIds.SceneFor("customs")!));
        Assert.StartsWith("maps/", Logs.MapIds.SceneFor("woods"));
        Assert.Null(Logs.MapIds.SceneFor("no-such-map"));
    }
}

public class SquadPairingStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "squad-store-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(_dir, "squad.json");
    // fake "protector": reversible but visibly not plain text
    private static string P(string s) => "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(new string(s.Reverse().ToArray())));
    private static string U(string s) => s.StartsWith("enc:") ? new string(Encoding.UTF8.GetString(Convert.FromBase64String(s[4..])).Reverse().ToArray()) : throw new CryptographicException("bad");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Pending_then_account_roundtrip_without_plain_secrets()
    {
        var key = SquadWire.NewAccessKey();
        var s1 = new SquadPairingStore(File, P, U) { Name = "Guest" };
        s1.SetPending(new SquadPending("TOKEN-FAKE/FP-FAKE", "Guest", key));
        Assert.Equal(key, new SquadPairingStore(File, P, U).Pending!.AccessKey); // survives a restart → retry re-uses the key
        s1.SetAccount(new SquadAccount("host.example.test", 52487, new string('C', 64), key, new SquadProfile("p1", "Guest", "Fake Squad", false)));

        var raw = System.IO.File.ReadAllText(File);
        Assert.DoesNotContain(key, raw);
        Assert.DoesNotContain("TOKEN-FAKE", raw);

        var s2 = new SquadPairingStore(File, P, U);
        Assert.Null(s2.Pending);
        var a = s2.Account!;
        Assert.Equal(key, a.AccessKey);
        Assert.Equal("host.example.test", a.Host);
        Assert.Equal(52487, a.Port);
        Assert.Equal("Fake Squad", a.Profile.SquadName);
        Assert.Equal("Guest", s2.Name);
        Assert.True(s2.ShowMarkers);
    }

    [Fact]
    public void Unreadable_secret_means_not_paired_and_forget_keeps_preferences()
    {
        var s1 = new SquadPairingStore(File, P, U) { Name = "Guest", ShowMarkers = false };
        s1.SetAccount(new SquadAccount("h.test", 1, new string('C', 64), "K", new SquadProfile("p", "Guest", null, false)));
        Assert.Null(new SquadPairingStore(File, P, _ => throw new CryptographicException("other user")).Account);
        s1.Forget();
        var s2 = new SquadPairingStore(File, P, U);
        Assert.Null(s2.Account);
        Assert.Equal("Guest", s2.Name);
        Assert.False(s2.ShowMarkers);
    }

    [Fact]
    public void Corrupt_file_loads_empty()
    {
        Directory.CreateDirectory(_dir);
        System.IO.File.WriteAllText(File, "{not json");
        var s = new SquadPairingStore(File, P, U);
        Assert.Null(s.Account);
    }
}

/// <summary>End to end over loopback TLS against a tiny fake host that follows the protocol description.</summary>
public class SquadLoopbackTests
{
    private sealed class FakeHost : IAsyncDisposable
    {
        private readonly TcpListener _l = new(IPAddress.Loopback, 0);
        public X509Certificate2 Cert { get; }
        public string Fingerprint => Convert.ToHexString(SHA256.HashData(Cert.RawData));
        public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;
        public List<string> Received { get; } = new();
        public string? PairedKey;
        public readonly string InviteToken = new('D', 64);
        private readonly CancellationTokenSource _cts = new();

        public FakeHost()
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=fake-squad-host", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            Cert = new X509Certificate2(c.Export(X509ContentType.Pfx));
            _l.Start();
            _ = Task.Run(Accept);
        }

        private async Task Accept()
        {
            try { while (true) { var c = await _l.AcceptTcpClientAsync(_cts.Token); _ = Task.Run(() => Serve(c)); } }
            catch (Exception) { }
        }

        private static async Task Send(Stream s, string json) { await s.WriteAsync(SquadWire.Frame(json)); await s.FlushAsync(); }

        private async Task Serve(TcpClient c)
        {
            using var _ = c;
            using var ssl = new SslStream(c.GetStream());
            try
            {
                await ssl.AuthenticateAsServerAsync(Cert);
                SquadPosition? last = null;
                while (await SquadWire.ReadFrameAsync(ssl, _cts.Token) is { } json)
                {
                    lock (Received) Received.Add(json);
                    using var d = JsonDocument.Parse(json);
                    var r = d.RootElement;
                    switch (r.GetProperty("type").GetString())
                    {
                        case "pair":
                            if (r.GetProperty("token").GetString() != InviteToken) { await Send(ssl, "{\"type\":\"error\",\"version\":1,\"message\":\"invite already used\"}"); return; }
                            PairedKey = r.GetProperty("accessKey").GetString();
                            await Send(ssl, "{\"type\":\"paired\",\"version\":1,\"profile\":{\"id\":\"guest1\",\"name\":\"" + r.GetProperty("name").GetString() + "\",\"squadName\":\"Fake Squad\",\"canHost\":false}}");
                            return;
                        case "join":
                            if (r.GetProperty("token").GetString() != PairedKey) { await Send(ssl, "{\"type\":\"error\",\"version\":1,\"message\":\"not paired\"}"); return; }
                            await Send(ssl, "{\"type\":\"welcome\",\"version\":1,\"memberId\":\"m1\"}");
                            break;
                        case "position":
                            var p = r.GetProperty("position");
                            last = new SquadPosition(p.GetProperty("scene").GetString()!, p.GetProperty("mode").GetString()!, p.GetProperty("x").GetDouble(), p.GetProperty("y").GetDouble(), p.GetProperty("z").GetDouble(), p.GetProperty("yaw").GetDouble(), DateTimeOffset.UtcNow);
                            var now = DateTimeOffset.UtcNow.ToString("o");
                            await Send(ssl, "{\"type\":\"snapshot\",\"version\":1,\"snapshot\":{\"sentAt\":\"" + now + "\",\"members\":[" +
                                "{\"id\":\"m1\",\"name\":\"Guest\",\"position\":" + p.GetRawText() + ",\"receivedAt\":\"" + now + "\"}," +
                                "{\"id\":\"m0\",\"name\":\"Host\",\"position\":{\"scene\":\"maps/customs_preset.bundle\",\"mode\":\"pve\",\"x\":5,\"y\":1,\"z\":6,\"yaw\":0,\"capturedAt\":\"" + now + "\"},\"receivedAt\":\"" + now + "\"}]}}");
                            break;
                    }
                }
            }
            catch (Exception) { }
        }

        public ValueTask DisposeAsync() { _cts.Cancel(); _l.Stop(); Cert.Dispose(); return ValueTask.CompletedTask; }
    }

    private static readonly TimeSpan T = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Pair_join_position_snapshot()
    {
        await using var host = new FakeHost();
        Assert.True(SquadInvite.TryParse($"lootdesk-direct://127.0.0.1:{host.Port}/1/{host.InviteToken}/{host.Fingerprint}", out var inv));
        var key = SquadWire.NewAccessKey();
        var account = await SquadPairing.PairAsync(inv!, "Guest", key, T, default);
        Assert.Equal(key, host.PairedKey);
        Assert.Equal("Fake Squad", account.Profile.SquadName);
        Assert.Equal(host.Fingerprint, account.Fingerprint);

        await using var s = await SquadSession.JoinAsync(account.Host, account.Port, account.Fingerprint, "Guest", account.AccessKey, T, default);
        var got = new TaskCompletionSource<SquadSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.SnapshotReceived += snap => got.TrySetResult(snap);
        s.Start();
        await s.SendPositionAsync(new SquadPosition("maps/customs_preset.bundle", "pve", 81.21, 8.77, -258.51, 90, DateTimeOffset.Now));
        var snapshot = await got.Task.WaitAsync(T);
        Assert.Equal(2, snapshot.Members.Count);
        Assert.Equal("m1", s.MemberId);
        var marks = SquadRoster.Markers(snapshot, s.MemberId, m => m == "customs", "pve", DateTimeOffset.Now);
        Assert.Equal("Host", Assert.Single(marks).Name); // we never see ourselves
        lock (host.Received) Assert.Contains(host.Received, j => j.Contains("\"y\":8.77"));
    }

    [Fact]
    public async Task Wrong_fingerprint_is_rejected_before_any_secret_is_sent()
    {
        await using var host = new FakeHost();
        Assert.True(SquadInvite.TryParse($"lootdesk-direct://127.0.0.1:{host.Port}/1/{host.InviteToken}/{new string('E', 64)}", out var inv));
        var ex = await Assert.ThrowsAsync<SquadException>(() => SquadPairing.PairAsync(inv!, "Guest", SquadWire.NewAccessKey(), T, default));
        Assert.Contains("certificate", ex.Message);
        await Task.Delay(200);
        lock (host.Received) Assert.Empty(host.Received);
        Assert.Null(host.PairedKey);
    }

    [Fact]
    public async Task Host_error_is_reported_and_bad_key_cannot_join()
    {
        await using var host = new FakeHost();
        Assert.True(SquadInvite.TryParse($"lootdesk-direct://127.0.0.1:{host.Port}/1/{new string('F', 64)}/{host.Fingerprint}", out var inv));
        var ex = await Assert.ThrowsAsync<SquadException>(() => SquadPairing.PairAsync(inv!, "Guest", SquadWire.NewAccessKey(), T, default));
        Assert.Contains("invite already used", ex.Message);

        await using var s = await SquadSession.JoinAsync("127.0.0.1", host.Port, host.Fingerprint, "Guest", "WRONG", T, default);
        var ended = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Ended += r => ended.TrySetResult(r);
        s.Start();
        Assert.Contains("not paired", await ended.Task.WaitAsync(T));
    }

    [Fact]
    public async Task Nobody_listening_gives_a_friendly_error()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        var ex = await Assert.ThrowsAsync<SquadException>(() => SquadSession.JoinAsync("127.0.0.1", port, new string('A', 64), "Guest", "K", T, default));
        Assert.DoesNotContain("127.0.0.1", ex.Message);
    }
}
