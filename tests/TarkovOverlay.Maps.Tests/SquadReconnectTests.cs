// Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using TarkovOverlay.Maps.Squad;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>Loopback host only; every key is generated per run.</summary>
public class SquadReconnectTests
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(10);
    private static SquadPosition Pos(double x = 10) => new("maps/customs_preset.bundle", "pve", x, 1, 20, 90, DateTimeOffset.UtcNow);

    private sealed class Host : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 _cert;
        private readonly CancellationTokenSource _cts = new();
        private readonly ConcurrentBag<TcpClient> _clients = new();
        public readonly string Key = SquadWire.NewAccessKey();
        public readonly ConcurrentQueue<JsonElement> Received = new();
        public volatile string Mode = "ok";
        public int Connections;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public string Fingerprint => Convert.ToHexString(SHA256.HashData(_cert.RawData));

        public Host()
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=fake-squad-host", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            _cert = new X509Certificate2(c.Export(X509ContentType.Pfx));
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var c2 = await _listener.AcceptTcpClientAsync(_cts.Token);
                        _clients.Add(c2);
                        Interlocked.Increment(ref Connections);
                        _ = Task.Run(() => Serve(c2));
                    }
                }
                catch (Exception) { }
            });
        }

        private static async Task Send(Stream s, object o)
        {
            await s.WriteAsync(SquadWire.Frame(JsonSerializer.Serialize(o)));
            await s.FlushAsync();
        }

        private async Task Serve(TcpClient c)
        {
            try
            {
                using var ssl = new SslStream(c.GetStream());
                await ssl.AuthenticateAsServerAsync(_cert);
                while (await SquadWire.ReadFrameAsync(ssl, _cts.Token) is { } json)
                {
                    using var d = JsonDocument.Parse(json);
                    var r = d.RootElement.Clone();
                    Received.Enqueue(r);
                    if (r.GetProperty("type").GetString() != "join") continue;
                    var mode = Mode;
                    if (mode == "down") return;
                    if (mode == "busy") { await Send(ssl, new { type = "error", version = 1, message = SquadReconnect.BusyMessage }); return; }
                    if (mode == "reject" || r.GetProperty("token").GetString() != Key)
                    { await Send(ssl, new { type = "error", version = 1, message = "The squad invite or pairing was rejected." }); return; }
                    await Send(ssl, new { type = "welcome", version = 1, memberId = mode == "other" ? "someone-else" : "m1" });
                    var now = DateTimeOffset.UtcNow.ToString("o");
                    await Send(ssl, new
                    {
                        type = "snapshot", version = 1,
                        snapshot = new
                        {
                            sentAt = now,
                            members = new object[]
                            {
                                new { id = "m0", name = "Host", position = new { scene = "maps/customs_preset.bundle", mode = "pve", x = 5, y = 1, z = 6, yaw = 0, capturedAt = now }, receivedAt = now },
                            },
                        },
                    });
                }
            }
            catch (Exception) { }
            finally { c.Dispose(); }
        }

        public void DropAll()
        {
            foreach (var c in _clients) { try { c.Dispose(); } catch { } }
        }

        public List<JsonElement> OfType(string type) => Received.Where(r => r.GetProperty("type").GetString() == type).ToList();

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            DropAll();
            _cert.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow + T;
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("condition not reached");
            await Task.Delay(20);
        }
    }

    private static async Task<(SquadSession S, ConcurrentQueue<TimeSpan> Delays)> Join(Host h, SquadReconnectOptions? options = null)
    {
        var delays = new ConcurrentQueue<TimeSpan>();
        options ??= new SquadReconnectOptions
        {
            Delay = async (d, ct) => { delays.Enqueue(d); await Task.Delay(30, ct); },
        };
        var s = await SquadSession.JoinAsync("127.0.0.1", h.Port, h.Fingerprint, "Guest", h.Key, T, default);
        s.EnableReconnect(true, options);
        s.Start();
        await Until(() => s.Snapshot != null);
        return (s, delays);
    }

    [Fact]
    public async Task Reconnects_after_drop_with_same_pairing_and_resumes_position()
    {
        await using var h = new Host();
        var (s, delays) = await Join(h);
        await using var cleanup = s;
        await s.SendPositionAsync(Pos());
        await Until(() => h.OfType("position").Count == 1);
        Assert.False(h.OfType("position")[0].TryGetProperty("positionAgeMs", out _));

        h.Mode = "down";
        h.DropAll();
        await Until(() => s.State == SquadConnectionState.Reconnecting && delays.Count >= 2);
        Assert.NotNull(s.Snapshot); // last known roster is kept while reconnecting
        await s.SendPositionAsync(Pos(42)); // kept for the next connection
        h.Mode = "ok";

        await Until(() => s.State == SquadConnectionState.Connected && h.OfType("position").Count == 2);
        var resumed = h.OfType("position")[1];
        Assert.Equal(42, resumed.GetProperty("position").GetProperty("x").GetDouble());
        Assert.True(resumed.GetProperty("positionAgeMs").GetInt64() >= 0);
        Assert.Equal(1, resumed.GetProperty("version").GetInt32());
        Assert.All(h.OfType("join"), j => Assert.Equal(h.Key, j.GetProperty("token").GetString()));
        Assert.Equal("m1", s.MemberId);

        await s.SendPositionAsync(Pos(43));
        await Until(() => h.OfType("position").Count == 3);
        Assert.False(h.OfType("position")[2].TryGetProperty("positionAgeMs", out _));
    }

    [Fact]
    public async Task Cleared_position_is_not_shared_again_after_reconnect()
    {
        await using var h = new Host();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (s, _) = await Join(h, new SquadReconnectOptions { Delay = (_, ct) => gate.Task.WaitAsync(ct) });
        await using var __ = s;
        await s.SendPositionAsync(Pos());
        await Until(() => h.OfType("position").Count == 1);
        h.DropAll();
        await Until(() => s.State == SquadConnectionState.Reconnecting);
        await s.ClearAsync();
        gate.SetResult();
        await Until(() => s.State == SquadConnectionState.Connected);
        await s.SendPositionAsync(Pos(7));
        await Until(() => h.OfType("position").Count == 2);
        Assert.Equal(7, h.OfType("position")[1].GetProperty("position").GetProperty("x").GetDouble());
    }

    [Fact]
    public async Task Busy_host_is_retried()
    {
        await using var h = new Host();
        var (s, delays) = await Join(h);
        await using var cleanup = s;
        h.Mode = "busy";
        h.DropAll();
        await Until(() => delays.Count >= 3);
        Assert.Equal(SquadConnectionState.Reconnecting, s.State);
        h.Mode = "ok";
        await Until(() => s.State == SquadConnectionState.Connected);
    }

    [Fact]
    public void Backoff_doubles_and_caps_at_five_seconds()
    {
        Assert.Equal(new[] { 1, 2, 4, 5, 5, 5 }, Enumerable.Range(0, 6).Select(i => (int)SquadReconnect.Delay(i).TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(5), SquadReconnect.Delay(1000));
        Assert.Equal(TimeSpan.FromMinutes(3), SquadReconnect.RetryWindow);
        Assert.Equal(TimeSpan.FromSeconds(8), SquadReconnect.AttemptTimeout);
    }

    [Fact]
    public async Task Gives_up_when_retry_window_ends()
    {
        await using var h = new Host();
        var delays = new ConcurrentQueue<TimeSpan>();
        var (s, _) = await Join(h, new SquadReconnectOptions
        {
            RetryWindow = TimeSpan.FromSeconds(2),
            Delay = async (d, ct) => { delays.Enqueue(d); await Task.Delay(40, ct); },
        });
        await using var cleanup = s;
        var ended = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Ended += r => ended.TrySetResult(r);
        h.Mode = "down";
        h.DropAll();
        var reason = await ended.Task.WaitAsync(T);
        Assert.Contains("couldn't reconnect", reason);
        Assert.Equal(SquadConnectionState.Disconnected, s.State);
        Assert.Null(s.Snapshot);
        var list = delays.ToArray();
        Assert.True(list.Length >= 4);
        Assert.Equal(TimeSpan.FromSeconds(1), list[0]);
        Assert.All(list, d => Assert.True(d <= TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(5), list[^1]);
        int count = Volatile.Read(ref h.Connections);
        await Task.Delay(150);
        Assert.Equal(count, Volatile.Read(ref h.Connections));
    }

    [Fact]
    public async Task Manual_leave_does_not_reconnect()
    {
        await using var h = new Host();
        var (s, delays) = await Join(h);
        var ended = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Ended += r => ended.TrySetResult(r);
        await s.DisposeAsync();
        Assert.Null(await ended.Task.WaitAsync(T));
        await Task.Delay(200);
        Assert.Equal(SquadConnectionState.Disconnected, s.State);
        Assert.Empty(delays);
        Assert.Equal(1, Volatile.Read(ref h.Connections));
    }

    [Fact]
    public async Task Manual_leave_while_reconnecting_stops_retrying()
    {
        await using var h = new Host();
        var (s, delays) = await Join(h);
        h.Mode = "down";
        h.DropAll();
        await Until(() => s.State == SquadConnectionState.Reconnecting && delays.Count >= 1);
        await s.DisposeAsync();
        int count = delays.Count;
        await Task.Delay(250);
        Assert.Equal(SquadConnectionState.Disconnected, s.State);
        Assert.Equal(count, delays.Count);
        Assert.Null(s.Snapshot);
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("other")]
    public async Task Rejected_pairing_or_different_member_stops_reconnecting(string mode)
    {
        await using var h = new Host();
        var (s, _) = await Join(h);
        await using var cleanup = s;
        var ended = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Ended += r => ended.TrySetResult(r);
        h.Mode = mode;
        h.DropAll();
        Assert.NotNull(await ended.Task.WaitAsync(T));
        Assert.Equal(SquadConnectionState.Disconnected, s.State);
        Assert.Equal(2, Volatile.Read(ref h.Connections));
    }

    [Fact]
    public async Task Reconnecting_state_is_shown_and_markers_are_dimmed()
    {
        await using var h = new Host();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (s, _) = await Join(h, new SquadReconnectOptions { Delay = (_, ct) => gate.Task.WaitAsync(ct) });
        await using var __ = s;
        var states = new ConcurrentQueue<SquadConnectionState>();
        s.StateChanged += () => states.Enqueue(s.State);

        h.DropAll();
        await Until(() => states.Contains(SquadConnectionState.Reconnecting));
        Assert.StartsWith("Reconnecting… (attempt 1)", SquadReconnect.ReconnectingText(s.ReconnectAttempt));
        Assert.Contains("Press Leave", SquadReconnect.ReconnectingText(s.ReconnectAttempt));
        Assert.Equal("Squad (reconnecting…)", SquadReconnect.ButtonText(true, true, 1));
        var marker = Assert.Single(SquadRoster.Markers(s.Snapshot, s.MemberId, m => m == "customs", "pve", s.SnapshotArrived));
        Assert.False(marker.IsStale(DateTimeOffset.Now));
        Assert.True((marker with { Reconnecting = true }).IsStale(DateTimeOffset.Now));

        gate.SetResult();
        await Until(() => states.Contains(SquadConnectionState.Connected));
        Assert.Equal("Squad (1)", SquadReconnect.ButtonText(true, false, 1));
        await s.DisposeAsync();
        Assert.Equal(SquadConnectionState.Disconnected, states.Last());
        Assert.Equal("Squad", SquadReconnect.ButtonText(false, false, 0));
    }
}
