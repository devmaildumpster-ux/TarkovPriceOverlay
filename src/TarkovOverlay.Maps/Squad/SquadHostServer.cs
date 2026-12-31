using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace TarkovOverlay.Maps.Squad;

/// <summary>
/// 1.9.2: built-in TLS squad host implementing Squad protocol v1 (clean-room from PROTOCOL.md).
/// Accepts paired clients (lootdesk-direct://) and optional session room invites (lootdesk-squad://),
/// relays position snapshots to all members (including the host's own position), enforces rate limits
/// and constant-time key verification, and never logs IPs, tokens, keys or invite URIs.
/// </summary>
public sealed class SquadHostServer : IAsyncDisposable
{
    public const int MaxParticipants = 8; // host + up to 7 remote squadmates
    public static readonly TimeSpan DefaultPairingInviteTtl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DefaultRoomInviteTtl = TimeSpan.FromHours(12);
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxPositionAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryIdempotencyWindow = TimeSpan.FromMinutes(2);

    private sealed class InviteEntry(string token, bool direct, DateTimeOffset expiresAt)
    {
        public string Token { get; } = token;
        public bool Direct { get; } = direct;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
    }

    private sealed record RecentPair(string Token, string AccessKey, SquadProfile Profile, DateTimeOffset At);

    private sealed class ClientConn : IAsyncDisposable
    {
        public required string MemberId { get; init; }
        public required string Name { get; set; }
        public required bool Paired { get; init; }
        public required TcpClient Tcp { get; init; }
        public required SslStream Ssl { get; init; }
        public SquadPosition? Position { get; set; }
        public DateTimeOffset? ReceivedAt { get; set; }
        public SemaphoreSlim SendLock { get; } = new(1, 1);
        /// <summary>Guarded by _broadcastGate. No snapshot may reach the client before its welcome.</summary>
        public bool Welcomed { get; set; }
        private readonly object _snapGate = new();
        private byte[]? _pendingSnapshot;
        private bool _draining;
        private int _disposed;

        public async Task<bool> TrySendAsync(byte[] frame, CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0) return false;
            try
            {
                await SendLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (Volatile.Read(ref _disposed) != 0) return false;
                    using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    t.CancelAfter(TimeSpan.FromSeconds(5));
                    await Ssl.WriteAsync(frame, t.Token).ConfigureAwait(false);
                    await Ssl.FlushAsync(t.Token).ConfigureAwait(false);
                    return true;
                }
                finally { SendLock.Release(); }
            }
            catch { return false; }
        }

        /// <summary>Queues a snapshot in order, coalescing superseded snapshots so the client always gets the latest.</summary>
        public void EnqueueSnapshot(byte[] frame, CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            lock (_snapGate)
            {
                _pendingSnapshot = frame;
                if (_draining) return;
                _draining = true;
            }
            _ = DrainSnapshotsAsync(ct);
        }

        private async Task DrainSnapshotsAsync(CancellationToken ct)
        {
            while (true)
            {
                byte[]? next;
                lock (_snapGate)
                {
                    next = _pendingSnapshot;
                    _pendingSnapshot = null;
                    if (next == null || Volatile.Read(ref _disposed) != 0) { _draining = false; return; }
                }
                if (!await TrySendAsync(next, ct).ConfigureAwait(false))
                {
                    lock (_snapGate) { _pendingSnapshot = null; _draining = false; }
                    return;
                }
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
            try { Ssl.Dispose(); } catch { }
            try { Tcp.Dispose(); } catch { }
            try { SendLock.Dispose(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    private readonly SquadHostStore _store;
    private readonly X509Certificate2 _cert;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    // Serializes delivery. Each broadcast reads the newest state and queues it while holding this lock,
    // so an older snapshot can never be queued after a newer one. Lock order: _broadcastGate, then _gate.
    private readonly object _broadcastGate = new();
    private readonly Dictionary<string, ClientConn> _clients = new();
    private readonly List<InviteEntry> _invites = new();
    private readonly List<RecentPair> _recentPairs = new();
    private readonly AuthRateLimiter _rateLimiter;
    private readonly Action<string>? _log;
    private readonly TimeSpan _idleTimeout;
    private readonly Func<DateTimeOffset> _clock;
    private string _hostName;
    private SquadPosition? _hostPosition;
    private DateTimeOffset? _hostReceivedAt;
    private Task? _acceptLoop;
    private int _disposed;

    public string HostId => _store.HostId;
    public string Fingerprint { get; }
    public int BoundPort => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string SquadName => _store.SquadName ?? $"{_hostName}'s squad";
    public SquadSnapshot Snapshot { get; private set; }

    /// <summary>Fires whenever the room roster or any position changes.</summary>
    public event Action<SquadSnapshot>? SnapshotChanged;
    /// <summary>Fires whenever a member pairs or is revoked.</summary>
    public event Action? MembersChanged;

    public SquadHostServer(
        SquadHostStore store,
        string hostName,
        int port,
        IPAddress? bindAddress = null,
        TimeSpan? idleTimeout = null,
        Action<string>? log = null,
        Func<DateTimeOffset>? clock = null,
        int maxAuthFailuresPerIpPerMinute = 5)
    {
        if (!SquadWire.ValidName(hostName)) throw new ArgumentException("Display name must be 1–24 characters.", nameof(hostName));
        _store = store;
        _hostName = hostName.Trim();
        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
        _log = log;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _rateLimiter = new AuthRateLimiter(maxAuthFailuresPerIpPerMinute, globalLimit: Math.Max(20, maxAuthFailuresPerIpPerMinute * 4), TimeSpan.FromMinutes(1), _clock);

        (_cert, Fingerprint) = store.EnsureCertificate();
        _listener = CreateListener(bindAddress, port);
        Snapshot = BuildSnapshotLocked();
    }

    private static TcpListener CreateListener(IPAddress? bindAddress, int port)
    {
        if (bindAddress != null)
        {
            var l = new TcpListener(bindAddress, port);
            l.Start();
            return l;
        }
        try
        {
            var l = new TcpListener(IPAddress.IPv6Any, port);
            l.Server.DualMode = true;
            l.Start();
            return l;
        }
        catch (SocketException)
        {
            var l = new TcpListener(IPAddress.Any, port);
            l.Start();
            return l;
        }
    }

    public void Start()
    {
        if (_acceptLoop != null) return;
        _acceptLoop = Task.Run(AcceptLoopAsync);
        _log?.Invoke($"squad host: listening on port {BoundPort}");
    }

    public void SetHostName(string name)
    {
        if (!SquadWire.ValidName(name)) return;
        SquadSnapshot snap;
        lock (_gate)
        {
            if (_hostName == name.Trim()) return;
            _hostName = name.Trim();
            snap = BuildSnapshotLocked();
            Snapshot = snap;
        }
        BroadcastSnapshot(snap);
    }

    public void SetHostPosition(SquadPosition position)
    {
        SquadSnapshot snap;
        lock (_gate)
        {
            _hostPosition = position;
            _hostReceivedAt = _clock();
            snap = BuildSnapshotLocked();
            Snapshot = snap;
        }
        BroadcastSnapshot(snap);
    }

    public void ClearHostPosition()
    {
        SquadSnapshot snap;
        lock (_gate)
        {
            if (_hostPosition == null) return;
            _hostPosition = null;
            _hostReceivedAt = null;
            snap = BuildSnapshotLocked();
            Snapshot = snap;
        }
        BroadcastSnapshot(snap);
    }

    public IReadOnlySet<string> ConnectedMemberIds
    {
        get { lock (_gate) return new HashSet<string>(_clients.Keys); }
    }

    /// <summary>Creates a single-use, expiring lootdesk-direct:// pairing invite. Never log the returned string.</summary>
    public string CreatePairingInvite(string hostAddress, TimeSpan? ttl = null)
    {
        var token = SquadWire.NewAccessKey();
        var exp = _clock() + (ttl ?? DefaultPairingInviteTtl);
        var uri = SquadInvite.Format(direct: true, hostAddress, BoundPort, token, Fingerprint);
        lock (_gate)
        {
            PruneInvitesLocked();
            _invites.Add(new InviteEntry(token, direct: true, exp));
        }
        _log?.Invoke("squad host: created one-time pairing invite");
        return uri;
    }

    /// <summary>Creates a session-scoped lootdesk-squad:// guest room invite. Never log the returned string.</summary>
    public string CreateRoomInvite(string hostAddress, TimeSpan? ttl = null)
    {
        var token = SquadWire.NewAccessKey();
        var exp = _clock() + (ttl ?? DefaultRoomInviteTtl);
        var uri = SquadInvite.Format(direct: false, hostAddress, BoundPort, token, Fingerprint);
        lock (_gate)
        {
            PruneInvitesLocked();
            _invites.Add(new InviteEntry(token, direct: false, exp));
        }
        _log?.Invoke("squad host: created session room invite");
        return uri;
    }

    /// <summary>Revokes a paired member and disconnects them immediately if online.</summary>
    public async Task<bool> RevokeMemberAsync(string memberId)
    {
        bool removed = _store.RevokeMember(memberId);
        ClientConn? live = null;
        SquadSnapshot? snap = null;
        lock (_gate)
        {
            if (_clients.Remove(memberId, out live))
            {
                snap = BuildSnapshotLocked();
                Snapshot = snap;
            }
        }
        if (live != null)
        {
            await SendErrorAndCloseAsync(live.Ssl, live.Tcp, "Your access was revoked by the host.").ConfigureAwait(false);
            await live.DisposeAsync().ConfigureAwait(false);
        }
        if (snap != null) BroadcastSnapshot(snap);
        if (removed)
        {
            _log?.Invoke("squad host: revoked paired member");
            MembersChanged?.Invoke();
        }
        return removed || live != null;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (_cts.IsCancellationRequested) break; continue; }
            tcp.NoDelay = true;
            _ = Task.Run(() => HandleClientAsync(tcp));
        }
    }

    private async Task HandleClientAsync(TcpClient tcp)
    {
        string remoteKey = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.MapToIPv6().ToString() ?? "unknown";
        SslStream? ssl = null;
        ClientConn? active = null;
        try
        {
            ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            using (var hs = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
            {
                hs.CancelAfter(HandshakeTimeout);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _cert,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                }, hs.Token).ConfigureAwait(false);
            }

            string? firstJson;
            using (var firstCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
            {
                firstCts.CancelAfter(HandshakeTimeout);
                firstJson = await SquadWire.ReadFrameAsync(ssl, firstCts.Token).ConfigureAwait(false);
            }
            if (firstJson == null) return;

            var first = SquadWire.ParseClient(firstJson);
            switch (first)
            {
                case SquadClientPair pair:
                    await HandlePairAsync(ssl, tcp, remoteKey, pair).ConfigureAwait(false);
                    return;

                case SquadClientJoin join:
                    active = await HandleJoinAsync(ssl, tcp, remoteKey, join).ConfigureAwait(false);
                    if (active == null) return;
                    break;

                default:
                    await SendErrorAndCloseAsync(ssl, tcp, "Expected join or pair first.").ConfigureAwait(false);
                    return;
            }

            await ReadLoopAsync(active).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException or InvalidDataException or JsonException or OperationCanceledException or ObjectDisposedException)
        {
            // Normal disconnect or malformed client; never log remote IP or secrets.
        }
        finally
        {
            if (active != null)
            {
                SquadSnapshot? snap = null;
                lock (_gate)
                {
                    if (_clients.TryGetValue(active.MemberId, out var cur) && ReferenceEquals(cur, active))
                    {
                        _clients.Remove(active.MemberId);
                        snap = BuildSnapshotLocked();
                        Snapshot = snap;
                    }
                }
                await active.DisposeAsync().ConfigureAwait(false);
                if (snap != null)
                {
                    _log?.Invoke("squad host: member disconnected");
                    BroadcastSnapshot(snap);
                }
            }
            else
            {
                try { ssl?.Dispose(); } catch { }
                try { tcp.Dispose(); } catch { }
            }
        }
    }

    private async Task HandlePairAsync(SslStream ssl, TcpClient tcp, string remoteKey, SquadClientPair pair)
    {
        if (!_rateLimiter.Allow(remoteKey))
        {
            _log?.Invoke("squad host: rate-limited pairing attempt");
            await SendErrorAndCloseAsync(ssl, tcp, "Too many pairing attempts. Try again in a minute.").ConfigureAwait(false);
            return;
        }
        if (!SquadWire.ValidName(pair.Name) || !SquadWire.ValidHex64(pair.Token) || !SquadWire.ValidHex64(pair.AccessKey))
        {
            _rateLimiter.RecordFailure(remoteKey);
            await SendErrorAndCloseAsync(ssl, tcp, "Invalid pairing request.").ConfigureAwait(false);
            return;
        }

        SquadProfile? profile = null;
        bool isNew = false;
        lock (_gate)
        {
            PruneInvitesLocked();
            // Check idempotent retry window first (client saved pending key and retried after a dropped reply).
            foreach (var rp in _recentPairs)
            {
                if (SquadWire.ConstantTimeEquals(rp.Token, pair.Token) && SquadWire.ConstantTimeEquals(rp.AccessKey, pair.AccessKey))
                    profile = rp.Profile;
            }
            if (profile == null)
            {
                InviteEntry? matched = null;
                foreach (var inv in _invites)
                {
                    if (inv.Direct && SquadWire.ConstantTimeEquals(inv.Token, pair.Token))
                        matched = inv;
                }
                if (matched != null)
                {
                    _invites.Remove(matched);
                    var member = _store.AddMember(pair.Name, pair.AccessKey);
                    profile = new SquadProfile(member.Id, member.Name, SquadName, CanHost: false);
                    _recentPairs.Add(new RecentPair(pair.Token.ToUpperInvariant(), pair.AccessKey.ToUpperInvariant(), profile, _clock()));
                    isNew = true;
                }
            }
        }

        if (profile == null)
        {
            _rateLimiter.RecordFailure(remoteKey);
            _log?.Invoke("squad host: rejected pairing invite");
            await SendErrorAndCloseAsync(ssl, tcp, "Invite is invalid, expired, or already used.").ConfigureAwait(false);
            return;
        }

        var frame = SquadWire.Frame(SquadWire.Paired(profile));
        await ssl.WriteAsync(frame, _cts.Token).ConfigureAwait(false);
        await ssl.FlushAsync(_cts.Token).ConfigureAwait(false);
        if (isNew)
        {
            _log?.Invoke("squad host: paired a new squadmate");
            MembersChanged?.Invoke();
        }
    }

    private async Task<ClientConn?> HandleJoinAsync(SslStream ssl, TcpClient tcp, string remoteKey, SquadClientJoin join)
    {
        if (!_rateLimiter.Allow(remoteKey))
        {
            _log?.Invoke("squad host: rate-limited join attempt");
            await SendErrorAndCloseAsync(ssl, tcp, "Too many attempts. Try again in a minute.").ConfigureAwait(false);
            return null;
        }
        if (!SquadWire.ValidName(join.Name) || !SquadWire.ValidHex64(join.Token))
        {
            _rateLimiter.RecordFailure(remoteKey);
            await SendErrorAndCloseAsync(ssl, tcp, "Invalid join request.").ConfigureAwait(false);
            return null;
        }

        var pairedMember = _store.FindMemberByAccessKey(join.Token);
        string? memberId = pairedMember?.Id;
        bool isPaired = pairedMember != null;

        if (!isPaired)
        {
            bool roomOk = false;
            lock (_gate)
            {
                PruneInvitesLocked();
                foreach (var inv in _invites)
                    if (!inv.Direct && SquadWire.ConstantTimeEquals(inv.Token, join.Token))
                        roomOk = true;
            }
            if (!roomOk)
            {
                _rateLimiter.RecordFailure(remoteKey);
                _log?.Invoke("squad host: rejected join (invalid or revoked key)");
                await SendErrorAndCloseAsync(ssl, tcp, "Access key was rejected or revoked.").ConfigureAwait(false);
                return null;
            }
            memberId = "guest-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        }
        else
        {
            _store.TouchMember(memberId!, join.Name);
        }

        ClientConn? replaced = null;
        ClientConn conn;
        SquadSnapshot snap;
        lock (_gate)
        {
            bool alreadyIn = _clients.TryGetValue(memberId!, out replaced);
            if (!alreadyIn && _clients.Count + 1 >= MaxParticipants)
            {
                // +1 for the host
                replaced = null;
                conn = null!;
                snap = null!;
            }
            else
            {
                conn = new ClientConn
                {
                    MemberId = memberId!,
                    Name = join.Name.Trim(),
                    Paired = isPaired,
                    Tcp = tcp,
                    Ssl = ssl,
                };
                _clients[memberId!] = conn;
                snap = BuildSnapshotLocked();
                Snapshot = snap;
            }
        }

        if (conn == null)
        {
            await SendErrorAndCloseAsync(ssl, tcp, "The squad is full.").ConfigureAwait(false);
            return null;
        }

        if (replaced != null)
            _ = replaced.DisposeAsync();

        var welcome = SquadWire.Frame(SquadWire.Welcome(conn.MemberId));
        if (!await conn.TrySendAsync(welcome, _cts.Token).ConfigureAwait(false))
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            return null;
        }

        _log?.Invoke(isPaired ? "squad host: paired member joined" : "squad host: guest joined");
        lock (_broadcastGate)
        {
            conn.Welcomed = true;
            BroadcastSnapshot(snap);
        }
        return conn;
    }

    private async Task ReadLoopAsync(ClientConn conn)
    {
        while (!_cts.IsCancellationRequested)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            idle.CancelAfter(_idleTimeout);
            string? json;
            try { json = await SquadWire.ReadFrameAsync(conn.Ssl, idle.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            if (json == null) break;

            var msg = SquadWire.ParseClient(json);
            switch (msg)
            {
                case SquadClientPosition p:
                {
                    var now = _clock();
                    var age = p.PositionAgeMs is { } ms ? TimeSpan.FromMilliseconds(ms) : TimeSpan.Zero;
                    if (age < TimeSpan.Zero) age = TimeSpan.Zero;
                    if (age > MaxPositionAge) age = MaxPositionAge;
                    SquadSnapshot snap;
                    lock (_gate)
                    {
                        if (!_clients.TryGetValue(conn.MemberId, out var cur) || !ReferenceEquals(cur, conn)) return;
                        conn.Position = p.Position;
                        conn.ReceivedAt = now - age;
                        snap = BuildSnapshotLocked();
                        Snapshot = snap;
                    }
                    BroadcastSnapshot(snap);
                    break;
                }
                case SquadClientClear:
                {
                    SquadSnapshot snap;
                    lock (_gate)
                    {
                        if (!_clients.TryGetValue(conn.MemberId, out var cur) || !ReferenceEquals(cur, conn)) return;
                        conn.Position = null;
                        conn.ReceivedAt = null;
                        snap = BuildSnapshotLocked();
                        Snapshot = snap;
                    }
                    BroadcastSnapshot(snap);
                    break;
                }
                case SquadClientPing:
                case SquadClientUnknown:
                    break;
            }
        }
    }

    private SquadSnapshot BuildSnapshotLocked()
    {
        var members = new List<SquadMember>(_clients.Count + 1)
        {
            new SquadMember(_store.HostId, _hostName, _hostPosition, _hostReceivedAt),
        };
        foreach (var c in _clients.Values)
            members.Add(new SquadMember(c.MemberId, c.Name, c.Position, c.ReceivedAt));
        return new SquadSnapshot(members, _clock());
    }

    private void BroadcastSnapshot(SquadSnapshot snap)
    {
        SquadSnapshot latest;
        lock (_broadcastGate)
        {
            // The caller built the snapshot earlier and released _gate; another change may have happened since.
            // Always deliver the current state.
            List<ClientConn> targets;
            lock (_gate)
            {
                latest = Snapshot;
                targets = _clients.Values.Where(c => c.Welcomed).ToList();
            }
            if (targets.Count > 0)
            {
                var frame = SquadWire.Frame(SquadWire.Snapshot(latest));
                foreach (var c in targets)
                    c.EnqueueSnapshot(frame, _cts.Token);
            }
        }
        SnapshotChanged?.Invoke(latest);
    }

    private void PruneInvitesLocked()
    {
        var now = _clock();
        _invites.RemoveAll(i => i.ExpiresAt <= now);
        _recentPairs.RemoveAll(r => now - r.At > RetryIdempotencyWindow);
    }

    private static async Task SendErrorAndCloseAsync(SslStream ssl, TcpClient tcp, string message)
    {
        try
        {
            using var t = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ssl.WriteAsync(SquadWire.Frame(SquadWire.Error(message)), t.Token).ConfigureAwait(false);
            await ssl.FlushAsync(t.Token).ConfigureAwait(false);
        }
        catch { }
        try { ssl.Dispose(); } catch { }
        try { tcp.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        List<ClientConn> live;
        lock (_gate)
        {
            live = _clients.Values.ToList();
            _clients.Clear();
            _invites.Clear();
        }
        foreach (var c in live)
            await c.DisposeAsync().ConfigureAwait(false);
        if (_acceptLoop != null)
        {
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { }
        }
        _cert.Dispose();
        _cts.Dispose();
        _log?.Invoke("squad host: stopped");
    }

    /// <summary>Per-IP and global sliding-window failure limiter for pairing/join attempts.</summary>
    internal sealed class AuthRateLimiter
    {
        private readonly int _perIpLimit, _globalLimit;
        private readonly TimeSpan _window;
        private readonly Func<DateTimeOffset> _clock;
        private readonly object _gate = new();
        private readonly Dictionary<string, Queue<DateTimeOffset>> _byIp = new();
        private readonly Queue<DateTimeOffset> _global = new();

        public AuthRateLimiter(int perIpLimit, int globalLimit, TimeSpan window, Func<DateTimeOffset> clock)
        {
            _perIpLimit = Math.Max(1, perIpLimit);
            _globalLimit = Math.Max(_perIpLimit, globalLimit);
            _window = window;
            _clock = clock;
        }

        public bool Allow(string key)
        {
            lock (_gate)
            {
                var cutoff = _clock() - _window;
                Prune(_global, cutoff);
                if (_global.Count >= _globalLimit) return false;
                if (_byIp.TryGetValue(key, out var q))
                {
                    Prune(q, cutoff);
                    if (q.Count >= _perIpLimit) return false;
                    if (q.Count == 0) _byIp.Remove(key);
                }
                return true;
            }
        }

        public void RecordFailure(string key)
        {
            lock (_gate)
            {
                var now = _clock();
                var cutoff = now - _window;
                Prune(_global, cutoff);
                _global.Enqueue(now);
                if (!_byIp.TryGetValue(key, out var q))
                {
                    if (_byIp.Count > 512) _byIp.Clear();
                    q = new Queue<DateTimeOffset>();
                    _byIp[key] = q;
                }
                Prune(q, cutoff);
                q.Enqueue(now);
            }
        }

        private static void Prune(Queue<DateTimeOffset> q, DateTimeOffset cutoff)
        {
            while (q.Count > 0 && q.Peek() < cutoff) q.Dequeue();
        }
    }
}
