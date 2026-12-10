namespace TarkovOverlay.Maps.Squad;

/// <summary>
/// 1.8.0: a joined squad connection: sends our positions, receives roster snapshots, keeps alive with a ping
/// after 15 s without sending. Events fire on a worker thread; the app marshals them to the UI.
/// </summary>
public sealed class SquadSession : IAsyncDisposable
{
    public static readonly TimeSpan PingAfter = TimeSpan.FromSeconds(15);
    private readonly SquadConnection _c;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop, _pinger;

    private SquadSession(SquadConnection c) { _c = c; }

    public string? MemberId { get; private set; }
    public SquadSnapshot? Snapshot { get; private set; }
    public DateTimeOffset SnapshotArrived { get; private set; }

    public event Action<SquadSnapshot>? SnapshotReceived;
    public event Action<string>? MemberIdAssigned;
    /// <summary>The session ended: null = we left; otherwise a safe reason.</summary>
    public event Action<string?>? Ended;

    /// <summary>Connect and send "join" with <paramref name="token"/> (the saved access key, or a room invite token).</summary>
    public static async Task<SquadSession> JoinAsync(string host, int port, string fingerprint, string name, string token, TimeSpan timeout, CancellationToken ct)
    {
        if (!SquadWire.ValidName(name)) throw new SquadException("pick a display name (1–24 characters)");
        var c = await SquadConnection.ConnectAsync(host, port, fingerprint, timeout, ct).ConfigureAwait(false);
        try { await c.SendAsync(SquadWire.Join(name, token), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { await c.DisposeAsync().ConfigureAwait(false); throw new SquadException("the squad host closed the connection", ex); }
        return new SquadSession(c);
    }

    /// <summary>Starts the read loop and keepalive (call after subscribing to events).</summary>
    public void Start()
    {
        _loop ??= Task.Run(ReadLoop);
        _pinger ??= Task.Run(PingLoop);
    }

    public Task SendPositionAsync(SquadPosition p) => Send(SquadWire.Position(p));
    public Task ClearAsync() => Send(SquadWire.Clear());

    private async Task Send(string json)
    {
        if (_cts.IsCancellationRequested) return;
        try { await _c.SendAsync(json, _cts.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { Stop("the connection to the squad host broke"); }
    }

    private async Task ReadLoop()
    {
        string? reason = "the squad host closed the connection";
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var msg = await _c.ReceiveAsync(_cts.Token).ConfigureAwait(false);
                if (msg == null) break;
                switch (msg)
                {
                    case SquadWelcome w: MemberId = w.MemberId; MemberIdAssigned?.Invoke(w.MemberId); break;
                    case SquadSnapshotMessage s:
                        Snapshot = s.Snapshot; SnapshotArrived = DateTimeOffset.Now;
                        SnapshotReceived?.Invoke(s.Snapshot); break;
                    case SquadError e: reason = "host said: " + SquadPairing.SafeText(e.Message); break;
                }
            }
        }
        catch (OperationCanceledException) { reason = null; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or System.Text.Json.JsonException)
        {
            reason = _cts.IsCancellationRequested ? null : "the connection to the squad host broke";
        }
        Stop(reason);
    }

    private async Task PingLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), _cts.Token).ConfigureAwait(false);
                if (DateTimeOffset.UtcNow - _c.LastSent >= PingAfter) await Send(SquadWire.Ping()).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private int _stopped;
    private void Stop(string? reason)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        _cts.Cancel();
        _ = _c.DisposeAsync();
        Snapshot = null;
        Ended?.Invoke(reason);
    }

    /// <summary>Leave: clears our position (best effort) then closes.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _stopped) == 0)
        {
            try
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _c.SendAsync(SquadWire.Clear(), t.Token).ConfigureAwait(false);
            }
            catch { }
        }
        Stop(null);
    }
}
