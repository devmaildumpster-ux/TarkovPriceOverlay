using System.Net;
using TarkovOverlay.Maps.Squad;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>1.9.2: unit and loopback TLS integration tests for built-in squad hosting.</summary>
public class SquadHostTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tpo-host-" + Guid.NewGuid().ToString("N"));
    private SquadHostStore NewStore() => new(Path.Combine(_dir, "squad-host.json"), s => "P:" + s, s => s.StartsWith("P:") ? s[2..] : throw new FormatException());

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Wire_host_messages_and_client_messages_roundtrip()
    {
        var pos = new SquadPosition("maps/customs_preset.bundle", "pve", 12.345, 4.5, -67.89, 180.25,
            new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero));
        var parsedPos = Assert.IsType<SquadClientPosition>(SquadWire.ParseClient(SquadWire.Position(pos, positionAgeMs: 1234)));
        Assert.Equal("maps/customs_preset.bundle", parsedPos.Position.Scene);
        Assert.Equal("pve", parsedPos.Position.Mode);
        Assert.Equal(12.345, parsedPos.Position.X, 3);
        Assert.Equal(4.5, parsedPos.Position.Y, 3);
        Assert.Equal(-67.89, parsedPos.Position.Z, 3);
        Assert.Equal(180.25, parsedPos.Position.Yaw, 3);
        Assert.Equal(1234, parsedPos.PositionAgeMs);

        var snap = new SquadSnapshot(new[]
        {
            new SquadMember("host-1", "Alpha", pos, pos.CapturedAt),
            new SquadMember("mem-2", "Bravo", null, null),
        }, new DateTimeOffset(2026, 12, 31, 17, 0, 5, TimeSpan.Zero));
        var parsedSnap = Assert.IsType<SquadSnapshotMessage>(SquadWire.Parse(SquadWire.Snapshot(snap)));
        Assert.Equal(2, parsedSnap.Snapshot.Members.Count);
        Assert.Equal("Alpha", parsedSnap.Snapshot.Members[0].Name);
        Assert.Equal(12.345, parsedSnap.Snapshot.Members[0].Position!.X, 3);
        Assert.Null(parsedSnap.Snapshot.Members[1].Position);

        var welcome = Assert.IsType<SquadWelcome>(SquadWire.Parse(SquadWire.Welcome("mem-2")));
        Assert.Equal("mem-2", welcome.MemberId);

        var paired = Assert.IsType<SquadPaired>(SquadWire.Parse(SquadWire.Paired(new SquadProfile("mem-2", "Bravo", "My Squad", false))));
        Assert.Equal("mem-2", paired.Profile.Id);
        Assert.Equal("My Squad", paired.Profile.SquadName);

        var err = Assert.IsType<SquadError>(SquadWire.Parse(SquadWire.Error("nope")));
        Assert.Equal("nope", err.Message);

        Assert.True(SquadWire.ConstantTimeEquals("abcd", "ABCD"));
        Assert.False(SquadWire.ConstantTimeEquals("abcd", "abce"));
        Assert.False(SquadWire.ConstantTimeEquals("abcd", "abc"));
    }

    [Fact]
    public void Invite_format_roundtrips_ipv4_ipv6_and_hostname()
    {
        var token = SquadWire.NewAccessKey();
        var fp = SquadWire.NewAccessKey();

        var v4 = SquadInvite.Format(true, "203.0.113.10", 52487, token, fp);
        Assert.True(SquadInvite.TryParse(v4, out var inv4));
        Assert.True(inv4!.Direct);
        Assert.Equal("203.0.113.10", inv4.Host);
        Assert.Equal(52487, inv4.Port);
        Assert.Equal(token, inv4.Token);
        Assert.Equal(fp, inv4.Fingerprint);

        var v6 = SquadInvite.Format(false, "2001:db8::1", 50000, token, fp);
        Assert.True(SquadInvite.TryParse(v6, out var inv6));
        Assert.False(inv6!.Direct);
        Assert.Equal("2001:db8::1", inv6.Host);

        var host = SquadInvite.Format(true, "squad.example.com", 52487, token, fp);
        Assert.True(SquadInvite.TryParse(host, out var invH));
        Assert.Equal("squad.example.com", invH!.Host);
    }

    [Fact]
    public void Store_persists_certificate_and_members_protected()
    {
        var s1 = NewStore();
        var (c1, fp1) = s1.EnsureCertificate();
        c1.Dispose();
        var key = SquadWire.NewAccessKey();
        var m = s1.AddMember("Bravo", key);

        // Raw file must not contain plaintext access key
        var raw = File.ReadAllText(Path.Combine(_dir, "squad-host.json"));
        Assert.Contains("P:" + key, raw);
        Assert.DoesNotContain($"\"AccessKey\": \"{key}\"", raw);

        // Reload from disk: same cert fingerprint and member lookup works
        var s2 = NewStore();
        var (c2, fp2) = s2.EnsureCertificate();
        c2.Dispose();
        Assert.Equal(fp1, fp2);
        var found = s2.FindMemberByAccessKey(key);
        Assert.NotNull(found);
        Assert.Equal(m.Id, found!.Id);
        Assert.Null(s2.FindMemberByAccessKey(SquadWire.NewAccessKey()));

        Assert.True(s2.RevokeMember(m.Id));
        Assert.Null(s2.FindMemberByAccessKey(key));
    }

    [Fact]
    public async Task Loopback_pairing_single_use_and_expiry()
    {
        var store = NewStore();
        var now = DateTimeOffset.UtcNow;
        var logs = new List<string>();
        await using var host = new SquadHostServer(store, "HostOne", 0, IPAddress.Loopback, log: logs.Add, clock: () => now);
        host.Start();

        // Create pairing invite
        var uri = host.CreatePairingInvite("127.0.0.1", TimeSpan.FromMinutes(15));
        Assert.True(SquadInvite.TryParse(uri, out var inv));

        // Pair client 1
        var key1 = SquadWire.NewAccessKey();
        var acct = await SquadPairing.PairAsync(inv!, "Bravo", key1, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal("Bravo", acct.Profile.Name);
        Assert.Equal(host.Fingerprint, acct.Fingerprint);
        Assert.Single(store.Members);

        // Idempotent retry with exact same token + key succeeds
        var retry = await SquadPairing.PairAsync(inv!, "Bravo", key1, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(acct.Profile.Id, retry.Profile.Id);
        Assert.Single(store.Members);

        // Single-use: another client with different key is rejected
        var ex = await Assert.ThrowsAsync<SquadException>(() =>
            SquadPairing.PairAsync(inv!, "Charlie", SquadWire.NewAccessKey(), TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Contains("invalid, expired, or already used", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Expired invite is rejected
        var expUri = host.CreatePairingInvite("127.0.0.1", TimeSpan.FromSeconds(10));
        Assert.True(SquadInvite.TryParse(expUri, out var expInv));
        now = now.AddSeconds(30);
        await Assert.ThrowsAsync<SquadException>(() =>
            SquadPairing.PairAsync(expInv!, "Delta", SquadWire.NewAccessKey(), TimeSpan.FromSeconds(5), CancellationToken.None));

        // Logs must never contain tokens, keys, or IP
        var allLogs = string.Join("\n", logs);
        Assert.DoesNotContain(inv!.Token, allLogs);
        Assert.DoesNotContain(key1, allLogs);
        Assert.DoesNotContain("127.0.0.1", allLogs);
    }

    [Fact]
    public async Task Loopback_relay_among_three_clients_and_host()
    {
        var store = NewStore();
        await using var host = new SquadHostServer(store, "HostAlpha", 0, IPAddress.Loopback);
        host.Start();

        async Task<SquadSession> PairAndJoin(string name)
        {
            var uri = host.CreatePairingInvite("127.0.0.1");
            Assert.True(SquadInvite.TryParse(uri, out var inv));
            var key = SquadWire.NewAccessKey();
            var acct = await SquadPairing.PairAsync(inv!, name, key, TimeSpan.FromSeconds(5), CancellationToken.None);
            var s = await SquadSession.JoinAsync("127.0.0.1", host.BoundPort, host.Fingerprint, name, acct.AccessKey, TimeSpan.FromSeconds(5), CancellationToken.None);
            s.Start();
            return s;
        }

        await using var c1 = await PairAndJoin("Bravo");
        await using var c2 = await PairAndJoin("Charlie");
        await using var c3 = await PairAndJoin("Delta");

        // Host shares its own position, and all 3 clients share positions
        var t0 = DateTimeOffset.UtcNow;
        host.SetHostPosition(new SquadPosition("maps/customs_preset.bundle", "pve", 10, 1, 20, 90, t0));
        await c1.SendPositionAsync(new SquadPosition("maps/customs_preset.bundle", "pve", 30, 2, 40, 180, t0));
        await c2.SendPositionAsync(new SquadPosition("maps/customs_preset.bundle", "pve", 50, 3, 60, 270, t0));
        await c3.SendPositionAsync(new SquadPosition("maps/customs_preset.bundle", "pve", 70, 4, 80, 0, t0));

        await WaitForAsync(() =>
            c1.Snapshot?.Members.Count == 4 && c1.Snapshot.Members.All(m => m.Position != null) &&
            c2.Snapshot?.Members.Count == 4 && c2.Snapshot.Members.All(m => m.Position != null) &&
            c3.Snapshot?.Members.Count == 4 && c3.Snapshot.Members.All(m => m.Position != null) &&
            host.Snapshot.Members.Count == 4 && host.Snapshot.Members.All(m => m.Position != null));

        // Client 1 sees HostAlpha, Charlie, Delta (excluding self via SquadRoster)
        var markersForC1 = SquadRoster.Markers(c1.Snapshot, c1.MemberId, k => k == "customs", "pve", DateTimeOffset.UtcNow);
        Assert.Equal(3, markersForC1.Count);
        Assert.Contains(markersForC1, m => m.Name == "HostAlpha" && Math.Abs(m.Position.X - 10) < 0.01);
        Assert.Contains(markersForC1, m => m.Name == "Charlie" && Math.Abs(m.Position.X - 50) < 0.01);
        Assert.Contains(markersForC1, m => m.Name == "Delta" && Math.Abs(m.Position.X - 70) < 0.01);

        // Host sees Bravo, Charlie, Delta (excluding self via HostId)
        var markersForHost = SquadRoster.Markers(host.Snapshot, host.HostId, k => k == "customs", "pve", DateTimeOffset.UtcNow);
        Assert.Equal(3, markersForHost.Count);
        Assert.DoesNotContain(markersForHost, m => m.Name == "HostAlpha");

        // Clear removes a client's position without disconnecting
        await c2.ClearAsync();
        await WaitForAsync(() => host.Snapshot.Members.Single(m => m.Name == "Charlie").Position == null);
        Assert.Equal(4, host.Snapshot.Members.Count);

        // Disconnect removes client from roster
        await c3.DisposeAsync();
        await WaitForAsync(() => host.Snapshot.Members.Count == 3 && c1.Snapshot?.Members.Count == 3);
    }

    [Fact]
    public async Task Loopback_delayed_broadcast_cannot_overwrite_newer_snapshot()
    {
        var store = NewStore();
        await using var host = new SquadHostServer(store, "HostAlpha", 0, IPAddress.Loopback);
        host.Start();

        var uri = host.CreatePairingInvite("127.0.0.1");
        Assert.True(SquadInvite.TryParse(uri, out var inv));
        var acct = await SquadPairing.PairAsync(inv!, "Bravo", SquadWire.NewAccessKey(), TimeSpan.FromSeconds(5), CancellationToken.None);
        await using var client = await SquadSession.JoinAsync("127.0.0.1", host.BoundPort, host.Fingerprint, "Bravo", acct.AccessKey, TimeSpan.FromSeconds(5), CancellationToken.None);
        client.Start();

        double? HostX(SquadSnapshot? s) => s?.Members.FirstOrDefault(m => m.Name == "HostAlpha")?.Position?.X;
        var now = DateTimeOffset.UtcNow;
        host.SetHostPosition(new SquadPosition("maps/customs_preset.bundle", "pve", 1, 1, 1, 0, now));
        var older = host.Snapshot;
        await WaitForAsync(() => HostX(client.Snapshot) == 1);

        host.SetHostPosition(new SquadPosition("maps/customs_preset.bundle", "pve", 2, 1, 1, 0, now));
        await WaitForAsync(() => HostX(client.Snapshot) == 2);

        var next = new TaskCompletionSource<SquadSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.SnapshotReceived += s => next.TrySetResult(s);

        // A broadcaster that captured the older state, and only now gets to deliver it.
        var broadcast = typeof(SquadHostServer).GetMethod("BroadcastSnapshot",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        broadcast.Invoke(host, new object[] { older });

        var delivered = await next.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, HostX(delivered));
    }

    [Fact]
    public async Task Loopback_revoke_disconnects_member_and_blocks_rejoin()
    {
        var store = NewStore();
        await using var host = new SquadHostServer(store, "HostAlpha", 0, IPAddress.Loopback);
        host.Start();

        var uri = host.CreatePairingInvite("127.0.0.1");
        Assert.True(SquadInvite.TryParse(uri, out var inv));
        var key = SquadWire.NewAccessKey();
        var acct = await SquadPairing.PairAsync(inv!, "Bravo", key, TimeSpan.FromSeconds(5), CancellationToken.None);

        var session = await SquadSession.JoinAsync("127.0.0.1", host.BoundPort, host.Fingerprint, "Bravo", acct.AccessKey, TimeSpan.FromSeconds(5), CancellationToken.None);
        var ended = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Ended += reason => ended.TrySetResult(reason);
        session.Start();
        await WaitForAsync(() => host.ConnectedMemberIds.Contains(acct.Profile.Id));

        // Revoke while online
        Assert.True(await host.RevokeMemberAsync(acct.Profile.Id));
        var endReason = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(endReason);
        Assert.Contains("revoked", endReason!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(host.ConnectedMemberIds);
        await session.DisposeAsync();

        // Rejoin attempt must be rejected permanently by the host
        await using var retry = await SquadSession.JoinAsync("127.0.0.1", host.BoundPort, host.Fingerprint, "Bravo", acct.AccessKey, TimeSpan.FromSeconds(5), CancellationToken.None);
        retry.EnableReconnect(paired: true);
        var retryEnded = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        retry.Ended += r => retryEnded.TrySetResult(r);
        retry.Start();
        var retryReason = await retryEnded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(retryReason);
        Assert.Contains("rejected or revoked", retryReason!, StringComparison.OrdinalIgnoreCase);
        Assert.True(retry.EndedPermanently);
    }

    [Fact]
    public async Task Loopback_client_reconnects_after_host_restart()
    {
        var store = NewStore();
        int port;
        string fp;
        SquadAccount acct;

        var host1 = new SquadHostServer(store, "HostAlpha", 0, IPAddress.Loopback);
        host1.Start();
        port = host1.BoundPort;
        fp = host1.Fingerprint;

        var uri = host1.CreatePairingInvite("127.0.0.1");
        Assert.True(SquadInvite.TryParse(uri, out var inv));
        acct = await SquadPairing.PairAsync(inv!, "Bravo", SquadWire.NewAccessKey(), TimeSpan.FromSeconds(5), CancellationToken.None);

        var session = await SquadSession.JoinAsync("127.0.0.1", port, fp, "Bravo", acct.AccessKey, TimeSpan.FromSeconds(5), CancellationToken.None);
        session.EnableReconnect(paired: true, new SquadReconnectOptions
        {
            Delay = (_, ct) => Task.Delay(50, ct),
            RetryWindow = TimeSpan.FromSeconds(10),
        });
        session.Start();
        var t0 = DateTimeOffset.UtcNow;
        await session.SendPositionAsync(new SquadPosition("maps/woods_preset.bundle", "pve", 11, 2, 33, 45, t0));
        await WaitForAsync(() => host1.Snapshot.Members.Any(m => m.Name == "Bravo" && m.Position != null));

        // Stop host1 -> client enters Reconnecting
        await host1.DisposeAsync();
        await WaitForAsync(() => session.State == SquadConnectionState.Reconnecting);

        // Start host2 on the same port with the same persisted store (same cert & member key)
        await using var host2 = new SquadHostServer(store, "HostAlpha", port, IPAddress.Loopback);
        host2.Start();
        Assert.Equal(fp, host2.Fingerprint);

        // Client automatically reconnects and re-sends its position
        await WaitForAsync(() => session.State == SquadConnectionState.Connected &&
                                 host2.Snapshot.Members.Any(m => m.Name == "Bravo" && m.Position != null));
        await session.DisposeAsync();
    }

    [Fact]
    public async Task Loopback_rate_limiting_and_room_invite_and_reachability()
    {
        var store = NewStore();
        await using var host = new SquadHostServer(store, "HostAlpha", 0, IPAddress.Loopback, maxAuthFailuresPerIpPerMinute: 2);
        host.Start();

        // Reachability check against loopback succeeds and verifies cert fingerprint
        var reach = await SquadNetworking.CheckReachabilityAsync("127.0.0.1", host.BoundPort, host.Fingerprint, CancellationToken.None);
        Assert.True(reach.Reachable, reach.Message);

        // Room invite allows joining without pairing
        var roomUri = host.CreateRoomInvite("127.0.0.1");
        Assert.True(SquadInvite.TryParse(roomUri, out var roomInv));
        await using (var guest = await SquadSession.JoinAsync("127.0.0.1", host.BoundPort, host.Fingerprint, "Guest1", roomInv!.Token, TimeSpan.FromSeconds(5), CancellationToken.None))
        {
            guest.Start();
            await WaitForAsync(() => host.Snapshot.Members.Any(m => m.Name == "Guest1"));
        }

        // Two failed pairing attempts hit the rate limit on the 3rd
        var badInv = new SquadInvite(true, "127.0.0.1", host.BoundPort, SquadWire.NewAccessKey(), host.Fingerprint);
        await Assert.ThrowsAsync<SquadException>(() => SquadPairing.PairAsync(badInv, "Bad1", SquadWire.NewAccessKey(), TimeSpan.FromSeconds(5), CancellationToken.None));
        await Assert.ThrowsAsync<SquadException>(() => SquadPairing.PairAsync(badInv, "Bad2", SquadWire.NewAccessKey(), TimeSpan.FromSeconds(5), CancellationToken.None));
        var limited = await Assert.ThrowsAsync<SquadException>(() => SquadPairing.PairAsync(badInv, "Bad3", SquadWire.NewAccessKey(), TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Contains("Too many pairing attempts", limited.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Upnp_xml_parser_finds_wan_service()
    {
        const string xml = """
            <?xml version="1.0"?>
            <root xmlns="urn:schemas-upnp-org:device-1-0">
              <device>
                <deviceList>
                  <device>
                    <serviceList>
                      <service>
                        <serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType>
                        <controlURL>/ctl/IPConn</controlURL>
                      </service>
                    </serviceList>
                  </device>
                </deviceList>
              </device>
            </root>
            """;
        var found = SquadNetworking.FindWanService(xml, new Uri("http://192.168.1.1:5000/rootDesc.xml"));
        Assert.NotNull(found);
        Assert.Equal("http://192.168.1.1:5000/ctl/IPConn", found!.Value.ControlUrl.ToString());
        Assert.Equal("urn:schemas-upnp-org:service:WANIPConnection:1", found.Value.ServiceType);
    }

    private static async Task WaitForAsync(Func<bool> cond, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!cond())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Condition not met within timeout.");
            await Task.Delay(25);
        }
    }
}
