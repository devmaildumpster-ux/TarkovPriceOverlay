// Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission
using TarkovOverlay.App.Services;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using TarkovOverlay.Maps;
using TarkovOverlay.Maps.Logs;
using TarkovOverlay.Maps.Position;
using TarkovOverlay.Maps.Squad;

namespace TarkovOverlay.App.Map;

/// <summary>
/// 1.8.0: squad location sharing (protocol v1, outbound TLS only). Pair once with a lootdesk-direct invite, then Join
/// whenever the host is hosting. While joined, each new screenshot position is sent; squadmates come back as map
/// markers. Logs never contain the invite, token, access key or host address.
/// </summary>
public sealed class SquadService : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private readonly MapFeature _f;
    private readonly Dispatcher _ui;
    private readonly SquadPairingStore _store;
    private readonly SquadHostStore _hostStore;
    private SquadSession? _session;
    private SquadHostServer? _hostServer;
    private DateTimeOffset _hostSnapArrived;
    private PortMapResult? _portMap;
    private bool _busy;
    private string? _lastSentScene;
    private readonly SquadAutoJoinLoop _autoJoin;
    private bool _autoJoinActive;   // the retry loop is running, or an auto attempt is in flight
    private bool _autoAttempt;      // the join in flight was started by the auto-join loop
    private bool _userLeft;         // the user pressed Leave: stay left until the next startup or a manual Join
    private bool _sessionPaired;    // the live session joined the saved pairing (not a one-room invite)
    private bool _disposed;
    private int _generation;        // bumped whenever a join in flight must be thrown away (Leave, Forget, dispose)

    public SquadService(MapFeature f, Dispatcher ui, string file)
    {
        _f = f; _ui = ui;
        _store = new SquadPairingStore(file, Dpapi.Protect, Dpapi.Unprotect);
        _hostStore = new SquadHostStore(f.Paths.SquadHostFile, Dpapi.Protect, Dpapi.Unprotect);
        HostStatus = "Not hosting.";
        PortMapStatus = "Automatic UPnP / NAT-PMP port mapping runs when you click Host.";
        FirewallStatus = "";
        Status = _store.Account is { } a ? $"Paired with {Label(a)}. Press Join when they're hosting." : "Not paired.";
        _autoJoin = new SquadAutoJoinLoop(ct => _ui.InvokeAsync(() => AutoJoinAttemptAsync(ct)).Task.Unwrap());
        _autoJoin.Waiting += OnAutoJoinWaiting;
        _autoJoin.Stopped += OnAutoJoinStopped;
    }

    /// <summary>Rejoin the saved pairing automatically on startup and after a dropped paired session.</summary>
    public bool AutoJoin
    {
        get => _store.AutoJoin;
        set
        {
            if (_store.AutoJoin == value) return;
            _store.AutoJoin = value; Save();
            Log.Write("squad: auto-join " + (value ? "on" : "off"));
            if (!value && _autoJoinActive && _session == null)
            {
                StopAutoJoin();
                SetStatus(_store.Account is { } a ? $"Paired with {Label(a)}. Press Join when they're hosting." : "Not paired.");
            }
            else if (value && !_userLeft && _session == null && !_busy) StartAutoJoinIfWanted();
            Changed?.Invoke();
        }
    }

    /// <summary>Auto-join is waiting for the host or trying to join it (Leave stops it).</summary>
    public bool AutoJoining => _autoJoinActive && _session == null;

    /// <summary>Called once the map feature has started: joins the saved pairing in the background when auto-join is on.</summary>
    public void StartAutoJoinOnStartup()
    {
        if (_disposed || _session != null || _busy) return;
        StartAutoJoinIfWanted();
    }

    private bool CanAutoJoin => !_disposed && !_userLeft && _session == null && _hostServer == null
        && SquadAutoJoin.ShouldStartOnStartup(Paired, AutoJoin, SquadWire.ValidName(Name));

    private void StartAutoJoinIfWanted()
    {
        if (!CanAutoJoin || _autoJoinActive) return;
        _autoJoinActive = true;
        Log.Write("squad: auto-join started for the saved pairing");
        SetStatus("Joining your squad automatically…");
        _autoJoin.Start();
    }

    private void StopAutoJoin()
    {
        if (!_autoJoinActive) return;
        _autoJoinActive = false;
        _autoJoin.Stop();
        if (_autoAttempt) _generation++; // an auto attempt still connecting is discarded when it finishes
    }

    private async Task<SquadJoinOutcome> AutoJoinAttemptAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !_autoJoinActive) return SquadJoinOutcome.Unavailable;
        if (!CanAutoJoin) return SquadJoinOutcome.Unavailable;
        if (_busy) return SquadJoinOutcome.Transient; // a manual Pair/Join is running; look again after the next wait
        _autoAttempt = true;
        try { return await JoinCoreAsync(null, auto: true); }
        finally { _autoAttempt = false; }
    }

    private void OnAutoJoinWaiting(int failures, string? why, TimeSpan retryIn)
    {
        _ui.BeginInvoke(() =>
        {
            if (!_autoJoinActive || _session != null || _disposed) return;
            if (failures == 1) Log.Write("squad: auto-join couldn't join yet" + (why != null ? ": " + why : "") + "; retrying with backoff");
            SetStatus(SquadAutoJoin.WaitingText(why, retryIn));
        });
    }

    private void OnAutoJoinStopped(SquadJoinOutcome? outcome)
    {
        _ui.BeginInvoke(() =>
        {
            if (outcome == null || !_autoJoinActive || _disposed) return; // stopped from outside: whoever stopped it set the status
            _autoJoinActive = false;
            if (outcome == SquadJoinOutcome.Permanent)
            {
                Log.Write("squad: auto-join stopped" + (_autoJoin.LastFailure is { } w ? ": " + w : ""));
                SetStatus("Couldn't join automatically" + (_autoJoin.LastFailure is { } why ? ": " + why : "") + ". Press Join to try again.");
            }
            else if (_session == null)
                SetStatus(_store.Account is { } a ? $"Paired with {Label(a)}. Press Join when they're hosting." : "Not paired.");
        });
    }

    public event Action? Changed;

    public string Status { get; private set; }
    public string HostStatus { get; private set; }
    public string PortMapStatus { get; private set; }
    public bool PortMapSucceeded => _portMap?.Succeeded ?? false;
    public string FirewallStatus { get; private set; }
    public bool FirewallRulePresent { get; private set; }
    public string? DetectedPublicIp { get; private set; }
    public bool Busy => _busy;
    public bool Joined => _session != null;
    public bool Hosting => _hostServer != null;
    public bool Paired => _store.Account != null;
    public SquadAccount? Account => _store.Account;
    public string Name
    {
        get => _store.Name ?? "";
        set { _store.Name = value.Trim(); Save(); _hostServer?.SetHostName(_store.Name); }
    }
    public int HostPort
    {
        get => _hostStore.Port;
        set { if (_hostServer == null && value is >= 1024 and <= 65535) { _hostStore.Port = value; Changed?.Invoke(); } }
    }
    public string HostAddressOverride
    {
        get => _hostStore.AddressOverride;
        set { _hostStore.AddressOverride = value; Changed?.Invoke(); }
    }
    public string EffectiveHostAddress => !string.IsNullOrWhiteSpace(_hostStore.AddressOverride)
        ? _hostStore.AddressOverride
        : DetectedPublicIp ?? "";
    public IReadOnlyList<SquadMemberInfo> PairedMembers => _hostStore.Members;
    public IReadOnlySet<string> ConnectedMemberIds => _hostServer?.ConnectedMemberIds ?? (IReadOnlySet<string>)new HashSet<string>();
    public bool ShowMarkers { get => _store.ShowMarkers; set { _store.ShowMarkers = value; Save(); Changed?.Invoke(); } }
    public bool Reconnecting => _session?.State == SquadConnectionState.Reconnecting;
    public SquadSnapshot? Snapshot => _hostServer?.Snapshot ?? _session?.Snapshot;
    public int MemberCount => Snapshot?.Members.Count ?? 0;

    private static string Label(SquadAccount a) => string.IsNullOrWhiteSpace(a.Profile.SquadName) ? "your squad host" : $"\"{a.Profile.SquadName}\"";

    /// <summary>Squadmates for the map shown (its key and alt maps), our mode, never ourselves.</summary>
    public IReadOnlyList<SquadMarker> MarkersFor(Func<string, bool> isShownMap)
    {
        if (!ShowMarkers) return Array.Empty<SquadMarker>();
        if (_hostServer is { Snapshot: { } hsnap } h)
            return SquadRoster.Markers(hsnap, h.HostId, isShownMap, _f.ModeId, _hostSnapArrived == default ? DateTimeOffset.Now : _hostSnapArrived);
        if (_session is not { Snapshot: { } snap } s) return Array.Empty<SquadMarker>();
        var marks = SquadRoster.Markers(snap, s.MemberId, isShownMap, _f.ModeId, s.SnapshotArrived);
        return s.State == SquadConnectionState.Reconnecting ? marks.Select(m => m with { Reconnecting = true }).ToList() : marks;
    }

    private void Save()
    {
        try { _store.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("squad: couldn't save settings: " + ex.GetType().Name); }
    }

    private void SetStatus(string s) { Status = s; Changed?.Invoke(); }

    // ---------------- pair / join / leave ----------------
    public async Task PairAsync(string inviteText)
    {
        if (_busy) return;
        StopAutoJoin();
        if (!SquadInvite.TryParse(inviteText, out var inv) || inv == null) { SetStatus("That doesn't look like an invite (lootdesk-direct://…)."); return; }
        if (!inv.Direct) { SetStatus("That's a one-room invite — press Join to use it. For a saved pairing ask for a lootdesk-direct invite."); return; }
        if (!SquadWire.ValidName(Name)) { SetStatus("Type a display name first (1–24 characters)."); return; }
        _busy = true; SetStatus("Pairing…");
        try
        {
            // Re-use the pending key when retrying the same invite (the protocol asks clients to save it before sending).
            var pending = _store.Pending is { } p && p.Invite == inv.Token + "/" + inv.Fingerprint ? p : null;
            var key = pending?.AccessKey ?? SquadWire.NewAccessKey();
            _store.SetPending(new SquadPending(inv.Token + "/" + inv.Fingerprint, Name, key));
            Log.Write("squad: pairing with " + inv.Redacted);
            var account = await Task.Run(() => SquadPairing.PairAsync(inv, Name, key, ConnectTimeout, CancellationToken.None));
            _store.SetAccount(account);
            Log.Write("squad: paired" + (account.Profile.CanHost ? " (can host)" : ""));
            SetStatus($"Paired with {Label(account)}. Press Join when they're hosting.");
        }
        catch (SquadException ex) { Log.Write("squad: pairing failed: " + ex.Message); SetStatus("Pairing failed: " + ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("squad: pairing failed: " + ex.GetType().Name); SetStatus("Pairing failed: couldn't save the pairing."); }
        finally
        {
            _busy = false; Changed?.Invoke();
            if (!_userLeft) StartAutoJoinIfWanted(); // pairing paused auto-join; pick it up again for the saved pairing
        }
    }

    /// <summary>Join the saved pairing, or a one-room lootdesk-squad invite when one is given.</summary>
    public async Task JoinAsync(string? inviteText)
    {
        if (_session != null) return;
        if (_hostServer != null) { SetStatus("Stop hosting before joining another squad."); return; }
        if (_busy && _autoAttempt)
        {
            // An automatic attempt is connecting: stop auto-join and let that attempt finish (it gets discarded).
            StopAutoJoin();
            SetStatus("Joining…");
            while (_busy) await Task.Delay(50);
            if (_session != null || _disposed) return;
        }
        if (_busy) return;
        StopAutoJoin(); // manual Join cancels the auto-join wait; no second session
        _userLeft = false;
        var outcome = await JoinCoreAsync(inviteText, auto: false);
        // Manual join of the saved pairing failed for a temporary reason: keep trying quietly if auto-join is on.
        bool room = SquadInvite.TryParse(inviteText, out var inv) && inv is { Direct: false };
        if (outcome == SquadJoinOutcome.Transient && !room && AutoJoin && !_userLeft && Paired && _session == null && !_disposed)
            StartAutoJoinIfWanted();
    }

    private async Task<SquadJoinOutcome> JoinCoreAsync(string? inviteText, bool auto)
    {
        if (_busy || _session != null) return SquadJoinOutcome.Unavailable;
        if (!SquadWire.ValidName(Name)) { if (!auto) SetStatus("Type a display name first (1–24 characters)."); return SquadJoinOutcome.Unavailable; }
        string host, fp, token; int port; string what; bool paired;
        if (SquadInvite.TryParse(inviteText, out var inv) && inv is { Direct: false })
        { host = inv.Host; port = inv.Port; fp = inv.Fingerprint; token = inv.Token; what = "the room"; paired = false; Log.Write("squad: joining room " + inv.Redacted); }
        else if (_store.Account is { } a)
        { host = a.Host; port = a.Port; fp = a.Fingerprint; token = a.AccessKey; what = Label(a); paired = true; if (!auto) Log.Write("squad: joining saved pairing (…" + a.Fingerprint[^6..] + ")"); }
        else { SetStatus(inv is { Direct: true } ? "Press Pair first for a lootdesk-direct invite." : "Not paired yet — paste the invite and press Pair."); return SquadJoinOutcome.Unavailable; }

        int generation = _generation;
        _busy = true; if (!auto) SetStatus("Joining…");
        try
        {
            var s = await Task.Run(() => SquadSession.JoinAsync(host, port, fp, Name, token, ConnectTimeout, CancellationToken.None));
            if (generation != _generation || _disposed || _session != null)
            {
                // Left, forgotten, disposed or joined elsewhere while connecting: don't keep this connection.
                await s.DisposeAsync();
                return SquadJoinOutcome.Unavailable;
            }
            s.EnableReconnect(paired);
            s.SnapshotReceived += _ => _ui.BeginInvoke(() =>
            {
                if (_session == s && s.State == SquadConnectionState.Connected) SetStatus(JoinedText(what));
            });
            SquadConnectionState shown = SquadConnectionState.Connected;
            s.StateChanged += () => _ui.BeginInvoke(() =>
            {
                if (_session != s) return;
                var state = s.State;
                if (state == SquadConnectionState.Reconnecting)
                {
                    if (shown != state) Log.Write("squad: connection lost; reconnecting");
                    SetStatus(SquadReconnect.ReconnectingText(s.ReconnectAttempt));
                }
                else if (state == SquadConnectionState.Connected)
                {
                    if (shown == SquadConnectionState.Reconnecting) Log.Write("squad: reconnected");
                    SetStatus(JoinedText(what));
                }
                shown = state;
            });
            s.MemberIdAssigned += _ => _ui.BeginInvoke(() => { if (_session == s) Changed?.Invoke(); });
            s.Ended += reason => _ui.BeginInvoke(() =>
            {
                if (_session != s) return;
                _session = null; _lastSentScene = null;
                bool wasPaired = _sessionPaired; _sessionPaired = false;
                bool permanent = s.EndedPermanently;
                Log.Write("squad: disconnected" + (reason != null ? ": " + reason : ""));
                if (reason != null && SquadAutoJoin.ShouldRejoinAfterEnd(wasPaired, reason, permanent, _userLeft, Paired, AutoJoin, SquadWire.ValidName(Name)) && !_disposed)
                {
                    // Temporary end of a paired session (e.g. the host restarted and the reconnect window ran out):
                    // go back to quietly retrying instead of waiting for a manual Join.
                    _autoJoinActive = false;
                    SetStatus("Disconnected: " + reason + ". Rejoining automatically…");
                    StartAutoJoinIfWanted();
                    return;
                }
                SetStatus(reason == null ? "Left the squad." : "Disconnected: " + reason + ". Press Join to reconnect.");
            });
            _session = s;
            _sessionPaired = paired;
            if (auto) _autoJoinActive = false;
            s.Start();
            Log.Write(auto ? "squad: joined (auto-join)" : "squad: joined");
            SetStatus(s.State == SquadConnectionState.Reconnecting ? SquadReconnect.ReconnectingText(s.ReconnectAttempt) : JoinedText(what));
            SendLatest(); // share where we are right away if we have a fresh in-raid position
            return SquadJoinOutcome.Joined;
        }
        catch (SquadException ex)
        {
            if (generation != _generation) return SquadJoinOutcome.Unavailable;
            _autoJoin.LastFailure = ex.Message;
            if (!auto) { Log.Write("squad: join failed: " + ex.Message); SetStatus("Couldn't join: " + ex.Message); }
            return ex.Permanent ? SquadJoinOutcome.Permanent : SquadJoinOutcome.Transient;
        }
        finally { _busy = false; Changed?.Invoke(); }
    }

    private string JoinedText(string what)
    {
        int others = Math.Max(0, MemberCount - 1);
        return $"Joined {what} · {others} squadmate{(others == 1 ? "" : "s")} connected. Your position is shared on each PrtScn in raid.";
    }

    public async Task LeaveAsync()
    {
        _userLeft = true;
        if (_session == null && _autoJoinActive)
        {
            StopAutoJoin();
            Log.Write("squad: auto-join stopped (Leave)");
            SetStatus("Left the squad.");
            return;
        }
        StopAutoJoin();
        var s = _session;
        if (s == null) return;
        _session = null; _lastSentScene = null;
        Log.Write("squad: left");
        SetStatus("Left the squad.");
        await s.DisposeAsync();
    }

    public async Task ForgetAsync()
    {
        StopAutoJoin();
        _generation++;
        await LeaveAsync();
        _store.Forget();
        Log.Write("squad: pairing forgotten");
        SetStatus("Pairing forgotten. Not paired.");
    }

    // ---------------- built-in hosting ----------------
    private void SetHostStatus(string s) { HostStatus = s; Changed?.Invoke(); }

    public async Task RefreshHostNetworkInfoAsync()
    {
        var ipTask = SquadNetworking.DetectPublicIpAsync(CancellationToken.None);
        var fwTask = SquadFirewall.CheckRuleAsync(HostPort, CancellationToken.None);
        var ip = await ipTask;
        var fw = await fwTask;
        if (_disposed) return;
        if (ip != null) DetectedPublicIp = ip;
        FirewallRulePresent = fw.RulePresent;
        FirewallStatus = fw.Message;
        Changed?.Invoke();
    }

    public async Task StartHostingAsync()
    {
        if (_busy || _hostServer != null) return;
        if (!SquadWire.ValidName(Name)) { SetHostStatus("Type a display name first (1–24 characters)."); return; }
        _busy = true;
        StopAutoJoin();
        if (_session != null) await LeaveAsync();
        SetHostStatus("Starting squad host…");
        try
        {
            int port = HostPort;
            var server = await Task.Run(() =>
            {
                var s = new SquadHostServer(_hostStore, Name, port, log: Log.Write);
                s.Start();
                return s;
            });
            server.SnapshotChanged += _ => _ui.BeginInvoke(() =>
            {
                if (_hostServer != server) return;
                _hostSnapArrived = DateTimeOffset.Now;
                int others = Math.Max(0, server.Snapshot.Members.Count - 1);
                HostStatus = $"Hosting on TCP {server.BoundPort} · {others} squadmate{(others == 1 ? "" : "s")} connected.";
                Changed?.Invoke();
            });
            server.MembersChanged += () => _ui.BeginInvoke(() => Changed?.Invoke());

            _hostServer = server;
            _hostSnapArrived = DateTimeOffset.Now;
            HostStatus = $"Hosting on TCP {server.BoundPort} · 0 squadmates connected. Checking router & public IP…";
            Changed?.Invoke();
            SendLatest();

            // Run public IP detection, UPnP/NAT-PMP port mapping, and firewall check in parallel.
            var ipTask = SquadNetworking.DetectPublicIpAsync(CancellationToken.None);
            var mapTask = SquadNetworking.TryMapPortAsync(server.BoundPort, CancellationToken.None);
            var fwTask = SquadFirewall.CheckRuleAsync(server.BoundPort, CancellationToken.None);
            await Task.WhenAll(ipTask, mapTask, fwTask);

            if (_hostServer != server || _disposed)
            {
                if (mapTask.Result.RemoveAsync != null)
                    try { await mapTask.Result.RemoveAsync(CancellationToken.None); } catch { }
                return;
            }

            if (ipTask.Result != null) DetectedPublicIp = ipTask.Result;
            _portMap = mapTask.Result;
            PortMapStatus = _portMap.Message;
            Log.Write(_portMap.Succeeded ? $"squad host: {_portMap.Method} port mapping active" : "squad host: automatic port mapping unavailable");

            FirewallRulePresent = fwTask.Result.RulePresent;
            FirewallStatus = fwTask.Result.Message;

            int connected = Math.Max(0, server.Snapshot.Members.Count - 1);
            HostStatus = $"Hosting on TCP {server.BoundPort} · {connected} squadmate{(connected == 1 ? "" : "s")} connected.";
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Log.Write("squad host: couldn't start: " + ex.GetType().Name);
            SetHostStatus($"Couldn't start hosting on TCP {HostPort}: {ex.Message}");
        }
        finally { _busy = false; Changed?.Invoke(); }
    }

    public async Task StopHostingAsync()
    {
        var server = _hostServer;
        var map = _portMap;
        _hostServer = null;
        _portMap = null;
        _lastSentScene = null;
        if (server == null && map == null) return;
        HostStatus = "Stopping squad host…";
        Changed?.Invoke();

        if (server != null) await server.DisposeAsync();
        if (map?.RemoveAsync != null)
        {
            try
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await map.RemoveAsync(t.Token);
                Log.Write("squad host: removed automatic port mapping");
            }
            catch { }
        }
        PortMapStatus = "Automatic UPnP / NAT-PMP port mapping runs when you click Host.";
        SetHostStatus("Stopped hosting.");
    }

    public async Task<(string? InviteUri, string? Error)> CreateInviteAsync(bool direct)
    {
        var server = _hostServer;
        if (server == null) return (null, "Start hosting before creating an invite.");
        var addr = EffectiveHostAddress;
        if (string.IsNullOrWhiteSpace(addr))
        {
            var detected = await SquadNetworking.DetectPublicIpAsync(CancellationToken.None);
            if (detected != null) { DetectedPublicIp = detected; Changed?.Invoke(); addr = detected; }
        }
        if (string.IsNullOrWhiteSpace(addr))
            return (null, "Couldn't detect your public IP. Enter your public IP or hostname in the Address box.");
        try
        {
            var uri = direct ? server.CreatePairingInvite(addr) : server.CreateRoomInvite(addr);
            return (uri, null);
        }
        catch (ArgumentException ex)
        {
            return (null, ex.Message);
        }
    }

    public async Task RevokeMemberAsync(string memberId)
    {
        if (_hostServer != null)
            await _hostServer.RevokeMemberAsync(memberId);
        else
            _hostStore.RevokeMember(memberId);
        Changed?.Invoke();
    }

    public async Task<ReachabilityResult> CheckReachabilityAsync()
    {
        var server = _hostServer;
        if (server == null) return new ReachabilityResult(false, "Start hosting first.");
        var addr = EffectiveHostAddress;
        if (string.IsNullOrWhiteSpace(addr))
            return new ReachabilityResult(false, "No public address detected or entered yet.");
        return await SquadNetworking.CheckReachabilityAsync(addr, server.BoundPort, server.Fingerprint, CancellationToken.None);
    }

    public async Task<string> AllowFirewallAsync()
    {
        var (_, msg) = await SquadFirewall.AllowInboundTcpAsync(HostPort, CancellationToken.None);
        var fw = await SquadFirewall.CheckRuleAsync(HostPort, CancellationToken.None);
        FirewallRulePresent = fw.RulePresent;
        FirewallStatus = fw.Message;
        Changed?.Invoke();
        return msg;
    }

    // ---------------- position sharing ----------------
    /// <summary>Called on the UI thread for each new screenshot position.</summary>
    public void OnFix(PositionFix f)
    {
        if (_session == null && _hostServer == null) return;
        if (_f.Raid.Phase == RaidPhase.Menu) return; // positions outside a raid mean nothing to the squad
        var scene = _f.Raid.Scene ?? MapIds.SceneFor(_f.LastFixMap);
        if (scene == null) { Log.Write("squad: position not shared (map unknown)"); return; }
        var p = f.Data;
        var pos = new SquadPosition(scene, _f.ModeId, p.Position.X, p.Position.Y, p.Position.Z,
            SquadWire.YawFromQuaternion(p.Qx, p.Qy, p.Qz, p.Qw), f.SeenAt);
        _lastSentScene = scene;
        if (_hostServer != null) _hostServer.SetHostPosition(pos);
        else if (_session != null) _ = _session.SendPositionAsync(pos);
    }

    private void SendLatest()
    {
        if (_f.LastFix is { } fx && _f.Raid.Phase != RaidPhase.Menu && DateTimeOffset.Now - fx.SeenAt < TimeSpan.FromMinutes(10)) OnFix(fx);
    }

    /// <summary>Raid ended (back to menu): take our marker off the squad's maps.</summary>
    public void OnRaidChanged()
    {
        if ((_session != null || _hostServer != null) && _lastSentScene != null && _f.Raid.Phase == RaidPhase.Menu)
        {
            _lastSentScene = null;
            if (_hostServer != null) _hostServer.ClearHostPosition();
            else if (_session != null) _ = _session.ClearAsync();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _autoJoinActive = false;
        _autoJoin.Stop();
        _generation++;
        var s = _session; _session = null;
        if (s != null) { try { s.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { } }
        var h = _hostServer; _hostServer = null;
        if (h != null) { try { h.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { } }
        var m = _portMap; _portMap = null;
        if (m?.RemoveAsync != null)
        {
            try
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                m.RemoveAsync(t.Token).Wait(TimeSpan.FromSeconds(2));
            }
            catch { }
        }
    }

    // ---------------- Windows DPAPI (current user), no extra package ----------------
    internal static class Dpapi
    {
        private static readonly byte[] Entropy = "TarkovPriceOverlay.squad.v1"u8.ToArray();

        public static string Protect(string plain) => Convert.ToBase64String(Run(System.Text.Encoding.UTF8.GetBytes(plain), protect: true));
        public static string Unprotect(string cipher) => System.Text.Encoding.UTF8.GetString(Run(Convert.FromBase64String(cipher), protect: false));

        [StructLayout(LayoutKind.Sequential)]
        private struct Blob { public int Size; public IntPtr Data; }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref Blob dataIn, string? description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob dataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref Blob dataIn, IntPtr description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob dataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr mem);

        private const int UiForbidden = 0x1;

        private static byte[] Run(byte[] input, bool protect)
        {
            var hIn = GCHandle.Alloc(input, GCHandleType.Pinned);
            var hEnt = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
            try
            {
                var inBlob = new Blob { Size = input.Length, Data = hIn.AddrOfPinnedObject() };
                var entBlob = new Blob { Size = Entropy.Length, Data = hEnt.AddrOfPinnedObject() };
                var outBlob = new Blob();
                bool ok = protect
                    ? CryptProtectData(ref inBlob, "squad", ref entBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref outBlob)
                    : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref outBlob);
                if (!ok) throw new System.Security.Cryptography.CryptographicException("DPAPI failed", new Win32Exception(Marshal.GetLastWin32Error()));
                try
                {
                    var result = new byte[outBlob.Size];
                    Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                    return result;
                }
                finally { LocalFree(outBlob.Data); }
            }
            finally { hIn.Free(); hEnt.Free(); }
        }
    }
}
