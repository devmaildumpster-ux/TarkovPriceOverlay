// Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;

namespace TarkovOverlay.Maps.Squad;

public enum SquadConnectionState { Connected, Reconnecting, Disconnected }

public static class SquadReconnect
{
    public const string BusyMessage = "The squad is full or this member is already connected.";
    public static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    /// <summary>1 s, 2 s, 4 s, then 5 s for every later attempt.</summary>
    public static TimeSpan Delay(int attempt) => TimeSpan.FromSeconds(attempt switch
    {
        <= 0 => 1,
        1 => 2,
        2 => 4,
        _ => 5,
    });

    public static string ReconnectingText(int attempt) =>
        $"Reconnecting… (attempt {Math.Max(1, attempt)}). Last known squad positions are dimmed. Press Leave to stop.";

    public static string ButtonText(bool joined, bool reconnecting, int count) =>
        !joined ? "Squad" : reconnecting ? "Squad (reconnecting…)" : $"Squad ({count})";
}

internal sealed class SquadReconnectOptions
{
    public TimeSpan RetryWindow { get; init; } = SquadReconnect.RetryWindow;
    public TimeSpan AttemptTimeout { get; init; } = SquadReconnect.AttemptTimeout;
    public TimeSpan SendTimeout { get; init; } = SquadReconnect.SendTimeout;
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (d, ct) => Task.Delay(d, ct);
}

/// <summary>
/// 1.8.0: a joined squad connection: sends our positions, receives roster snapshots, keeps alive with a ping
/// after 15 s without sending. 1.9.0-beta.2: optionally reconnects after a drop. Events fire on a worker thread;
/// the app marshals them to the UI.
/// </summary>
public sealed class SquadSession : IAsyncDisposable
{
    public static readonly TimeSpan PingAfter = TimeSpan.FromSeconds(15);

    private sealed class Link(SquadConnection c)
    {
        public SquadConnection C { get; } = c;
        public string? Failure;
        public long SentVersion;
        public bool Resume;
    }

    private sealed class RefusedException(string message) : Exception(message);

    private readonly object _gate = new();
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly string _host, _fingerprint, _name, _token;
    private readonly int _port;
    private Link _link;
    private Task? _loop, _pinger;
    private bool _reconnect, _paired, _leaving, _welcomed;
    private SquadReconnectOptions _options = new();
    private SquadConnectionState _state = SquadConnectionState.Connected;
    private int _attempt;
    private SquadPosition? _position;
    private long _positionTick, _version;
    private int _stopped;

    private SquadSession(SquadConnection c, string host, int port, string fingerprint, string name, string token)
    {
        _link = new Link(c);
        _host = host; _port = port; _fingerprint = fingerprint; _name = name; _token = token;
    }

    public string? MemberId { get; private set; }
    public SquadSnapshot? Snapshot { get; private set; }
    public DateTimeOffset SnapshotArrived { get; private set; }
    public SquadConnectionState State { get { lock (_gate) return _state; } }
    public int ReconnectAttempt { get { lock (_gate) return _attempt; } }

    public event Action<SquadSnapshot>? SnapshotReceived;
    public event Action<string>? MemberIdAssigned;
    public event Action? StateChanged;
    /// <summary>The session ended: null = we left; otherwise a safe reason.</summary>
    public event Action<string?>? Ended;
    /// <summary>Set before <see cref="Ended"/> fires: retrying won't help (the host refused the join, the access key was
    /// rejected or revoked, the certificate changed, or the host sent data we couldn't read).</summary>
    public bool EndedPermanently { get; private set; }

    /// <summary>Connect and send "join" with <paramref name="token"/> (the saved access key, or a room invite token).</summary>
    public static async Task<SquadSession> JoinAsync(string host, int port, string fingerprint, string name, string token, TimeSpan timeout, CancellationToken ct)
    {
        if (!SquadWire.ValidName(name)) throw new SquadException("pick a display name (1–24 characters)");
        var c = await SquadConnection.ConnectAsync(host, port, fingerprint, timeout, ct).ConfigureAwait(false);
        try { await c.SendAsync(SquadWire.Join(name, token), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { await c.DisposeAsync().ConfigureAwait(false); throw new SquadException("the squad host closed the connection", ex); }
        return new SquadSession(c, host, port, fingerprint, name, token);
    }

    /// <summary>Turns on auto-reconnect for this session (call before <see cref="Start"/>). Credentials stay in memory only.</summary>
    public void EnableReconnect(bool paired) => EnableReconnect(paired, new SquadReconnectOptions());

    internal void EnableReconnect(bool paired, SquadReconnectOptions options)
    {
        lock (_gate)
        {
            if (_loop != null) throw new InvalidOperationException("Enable reconnect before starting the session.");
            _reconnect = true;
            _paired = paired;
            _options = options;
        }
    }

    /// <summary>Starts the read loop and keepalive (call after subscribing to events).</summary>
    public void Start()
    {
        lock (_gate)
        {
            _loop ??= Task.Run(ReadLoop);
            _pinger ??= Task.Run(PingLoop);
        }
    }

    public Task SendPositionAsync(SquadPosition p)
    {
        if (!_reconnect) return SendLegacy(SquadWire.Position(p));
        return Share(p);
    }

    public Task ClearAsync()
    {
        if (!_reconnect) return SendLegacy(SquadWire.Clear());
        return Share(null);
    }

    private async Task SendLegacy(string json)
    {
        if (_cts.IsCancellationRequested) return;
        try { await _link.C.SendAsync(json, _cts.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { Finish("the connection to the squad host broke"); }
    }

    private Task Share(SquadPosition? p)
    {
        lock (_gate)
        {
            if (_stopped != 0 || _leaving) return Task.CompletedTask;
            _position = p;
            _positionTick = Stopwatch.GetTimestamp();
            _version++;
        }
        return FlushSharedAsync();
    }

    /// <summary>Sends the newest position or clear; while reconnecting it is kept for the next connection.</summary>
    private async Task FlushSharedAsync()
    {
        try { await _writes.WaitAsync(_cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        try
        {
            while (true)
            {
                Link link;
                long version;
                string json;
                lock (_gate)
                {
                    if (_stopped != 0 || _leaving || _state != SquadConnectionState.Connected) return;
                    link = _link;
                    if (link.SentVersion == _version) return;
                    version = _version;
                    if (_position == null && link.Resume)
                    {
                        // A new connection starts without a position.
                        link.SentVersion = version;
                        link.Resume = false;
                        continue;
                    }
                    if (_position == null) json = SquadWire.Clear();
                    else if (link.Resume && _paired)
                    {
                        long age = Math.Clamp((long)Stopwatch.GetElapsedTime(_positionTick).TotalMilliseconds, 0, 7L * 24 * 60 * 60 * 1000);
                        json = SquadWire.Position(_position, age);
                    }
                    else json = SquadWire.Position(_position);
                }
                if (!await WriteAsync(link, json).ConfigureAwait(false)) return;
                lock (_gate)
                {
                    link.SentVersion = version;
                    link.Resume = false;
                }
            }
        }
        finally { _writes.Release(); }
    }

    private async Task<bool> WriteAsync(Link link, string json)
    {
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            t.CancelAfter(_options.SendTimeout);
            await link.C.SendAsync(json, t.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            if (!_cts.IsCancellationRequested)
            {
                lock (_gate) link.Failure ??= "the connection to the squad host broke";
                _ = link.C.DisposeAsync(); // the read loop sees the closed connection and reconnects
            }
            return false;
        }
    }

    private async Task ReadLoop()
    {
        while (true)
        {
            Link link;
            lock (_gate) link = _link;
            string reason = "the squad host closed the connection";
            bool permanent = false;
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var msg = await link.C.ReceiveAsync(_cts.Token).ConfigureAwait(false);
                    if (msg == null) break;
                    switch (msg)
                    {
                        case SquadWelcome w:
                            lock (_gate)
                            {
                                if (_stopped != 0) break;
                                _welcomed = true;
                                MemberId = w.MemberId;
                            }
                            if (Volatile.Read(ref _stopped) == 0) MemberIdAssigned?.Invoke(w.MemberId);
                            break;
                        case SquadSnapshotMessage s:
                            bool deliver;
                            lock (_gate)
                            {
                                deliver = _stopped == 0;
                                if (deliver) { Snapshot = s.Snapshot; SnapshotArrived = DateTimeOffset.Now; }
                            }
                            if (deliver) SnapshotReceived?.Invoke(s.Snapshot);
                            break;
                        case SquadError e:
                            reason = "host said: " + SquadPairing.SafeText(e.Message);
                            if (_reconnect && e.Message != SquadReconnect.BusyMessage) permanent = true;
                            break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (_cts.IsCancellationRequested) { Finish(null); return; }
                reason = "the connection to the squad host broke";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or JsonException)
            {
                if (_cts.IsCancellationRequested) { Finish(null); return; }
                reason = "the connection to the squad host broke";
                if (_reconnect && ex is InvalidDataException or JsonException) permanent = true;
            }

            if (_cts.IsCancellationRequested) { Finish(null); return; }
            bool retry;
            lock (_gate)
            {
                if (link.Failure != null && !permanent) reason = link.Failure;
                retry = _reconnect && !permanent && !_leaving && _stopped == 0 && (_welcomed || Snapshot != null);
                if (retry)
                {
                    _state = SquadConnectionState.Reconnecting;
                    _attempt = 1;
                }
            }
            if (!retry) { Finish(reason, permanent); return; }
            _ = link.C.DisposeAsync();
            StateChanged?.Invoke();
            if (!await ReconnectAsync(reason).ConfigureAwait(false)) return;
        }
    }

    private async Task<bool> ReconnectAsync(string originalReason)
    {
        using var window = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        window.CancelAfter(_options.RetryWindow);
        for (int attempt = 0; !window.IsCancellationRequested; attempt++)
        {
            lock (_gate) _attempt = attempt + 1;
            StateChanged?.Invoke();
            SquadConnection? candidate = null;
            try
            {
                await _options.Delay(SquadReconnect.Delay(attempt), window.Token).ConfigureAwait(false);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(window.Token);
                deadline.CancelAfter(_options.AttemptTimeout);
                candidate = await SquadConnection.ConnectAsync(_host, _port, _fingerprint, _options.AttemptTimeout, deadline.Token).ConfigureAwait(false);
                await candidate.SendAsync(SquadWire.Join(_name, _token), deadline.Token).ConfigureAwait(false);

                string? id = null;
                SquadSnapshot? snapshot = null;
                while (snapshot == null)
                {
                    var msg = await candidate.ReceiveAsync(deadline.Token).ConfigureAwait(false)
                              ?? throw new IOException("closed before joining");
                    switch (msg)
                    {
                        case SquadWelcome w:
                            if (string.IsNullOrEmpty(w.MemberId) ||
                                (_paired && MemberId is { Length: > 0 } expected && !string.Equals(expected, w.MemberId, StringComparison.OrdinalIgnoreCase)))
                                throw new RefusedException("the squad host returned a different member");
                            id = w.MemberId;
                            break;
                        case SquadSnapshotMessage s:
                            if (id == null) throw new RefusedException("the squad host sent a roster before accepting the join");
                            snapshot = s.Snapshot;
                            break;
                        case SquadError e:
                            if (e.Message == SquadReconnect.BusyMessage) throw new IOException("squad busy");
                            throw new RefusedException("host said: " + SquadPairing.SafeText(e.Message));
                    }
                }

                lock (_gate)
                {
                    if (_stopped != 0 || _leaving) return false;
                    _link = new Link(candidate) { Resume = true, SentVersion = _position == null ? _version : -1 };
                    candidate = null;
                    MemberId = id;
                    Snapshot = snapshot;
                    SnapshotArrived = DateTimeOffset.Now;
                    _state = SquadConnectionState.Connected;
                    _attempt = 0;
                }
                await FlushSharedAsync().ConfigureAwait(false);
                if (_cts.IsCancellationRequested) return false;
                MemberIdAssigned?.Invoke(id!);
                SnapshotReceived?.Invoke(snapshot);
                StateChanged?.Invoke();
                return true;
            }
            catch (RefusedException ex) { Finish(ex.Message, permanent: true); return false; }
            catch (SquadException ex) when (ex.Permanent) { Finish(ex.Message, permanent: true); return false; }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                Finish("the squad host sent data the overlay couldn't read", permanent: true);
                return false;
            }
            catch (Exception ex) when (ex is SquadException or IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                // Transient: try again until the retry window ends.
            }
            finally
            {
                if (candidate != null) await candidate.DisposeAsync().ConfigureAwait(false);
            }
        }
        if (_cts.IsCancellationRequested) Finish(null);
        else Finish(originalReason + "; couldn't reconnect within " + DescribeWindow(_options.RetryWindow));
        return false;
    }

    private static string DescribeWindow(TimeSpan t) =>
        t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0.#} minutes" : $"{t.TotalSeconds:0.#} seconds";

    private async Task PingLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), _cts.Token).ConfigureAwait(false);
                Link? link;
                lock (_gate) link = _stopped == 0 && !_leaving && _state == SquadConnectionState.Connected ? _link : null;
                if (link == null || DateTimeOffset.UtcNow - link.C.LastSent < PingAfter) continue;
                if (_reconnect) await WriteAsync(link, SquadWire.Ping()).ConfigureAwait(false);
                else await SendLegacy(SquadWire.Ping()).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Finish(string? reason, bool permanent = false)
    {
        Link link;
        lock (_gate)
        {
            if (_stopped != 0) return;
            Volatile.Write(ref _stopped, 1);
            if (_leaving) { reason = null; permanent = false; }
            EndedPermanently = permanent && reason != null;
            _state = SquadConnectionState.Disconnected;
            Snapshot = null;
            _position = null;
            link = _link;
        }
        _cts.Cancel();
        _ = link.C.DisposeAsync();
        Ended?.Invoke(reason);
        if (_reconnect) StateChanged?.Invoke();
    }

    /// <summary>Leave: clears our position (best effort) then closes. Stops any reconnect.</summary>
    public async ValueTask DisposeAsync()
    {
        Link? link = null;
        lock (_gate)
        {
            if (_reconnect)
            {
                if (_leaving) return;
                _leaving = true;
            }
            if (_stopped == 0 && _state == SquadConnectionState.Connected) link = _link;
        }
        if (link != null)
        {
            try
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await link.C.SendAsync(SquadWire.Clear(), t.Token).ConfigureAwait(false);
            }
            catch { }
        }
        Finish(null);
    }
}
