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
    private SquadSession? _session;
    private bool _busy;
    private string? _lastSentScene;

    public SquadService(MapFeature f, Dispatcher ui, string file)
    {
        _f = f; _ui = ui;
        _store = new SquadPairingStore(file, Dpapi.Protect, Dpapi.Unprotect);
        Status = _store.Account is { } a ? $"Paired with {Label(a)}. Press Join when they're hosting." : "Not paired.";
    }

    public event Action? Changed;

    public string Status { get; private set; }
    public bool Busy => _busy;
    public bool Joined => _session != null;
    public bool Paired => _store.Account != null;
    public SquadAccount? Account => _store.Account;
    public string Name { get => _store.Name ?? ""; set { _store.Name = value.Trim(); Save(); } }
    public bool ShowMarkers { get => _store.ShowMarkers; set { _store.ShowMarkers = value; Save(); Changed?.Invoke(); } }
    public bool Reconnecting => _session?.State == SquadConnectionState.Reconnecting;
    public SquadSnapshot? Snapshot => _session?.Snapshot;
    public int MemberCount => _session?.Snapshot?.Members.Count ?? 0;

    private static string Label(SquadAccount a) => string.IsNullOrWhiteSpace(a.Profile.SquadName) ? "your squad host" : $"\"{a.Profile.SquadName}\"";

    /// <summary>Squadmates for the map shown (its key and alt maps), our mode, never ourselves.</summary>
    public IReadOnlyList<SquadMarker> MarkersFor(Func<string, bool> isShownMap)
    {
        if (!ShowMarkers || _session is not { Snapshot: { } snap } s) return Array.Empty<SquadMarker>();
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
        finally { _busy = false; Changed?.Invoke(); }
    }

    /// <summary>Join the saved pairing, or a one-room lootdesk-squad invite when one is given.</summary>
    public async Task JoinAsync(string? inviteText)
    {
        if (_busy || _session != null) return;
        if (!SquadWire.ValidName(Name)) { SetStatus("Type a display name first (1–24 characters)."); return; }
        string host, fp, token; int port; string what; bool paired;
        if (SquadInvite.TryParse(inviteText, out var inv) && inv is { Direct: false })
        { host = inv.Host; port = inv.Port; fp = inv.Fingerprint; token = inv.Token; what = "the room"; paired = false; Log.Write("squad: joining room " + inv.Redacted); }
        else if (_store.Account is { } a)
        { host = a.Host; port = a.Port; fp = a.Fingerprint; token = a.AccessKey; what = Label(a); paired = true; Log.Write("squad: joining saved pairing (…" + a.Fingerprint[^6..] + ")"); }
        else { SetStatus(inv is { Direct: true } ? "Press Pair first for a lootdesk-direct invite." : "Not paired yet — paste the invite and press Pair."); return; }

        _busy = true; SetStatus("Joining…");
        try
        {
            var s = await Task.Run(() => SquadSession.JoinAsync(host, port, fp, Name, token, ConnectTimeout, CancellationToken.None));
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
                Log.Write("squad: disconnected" + (reason != null ? ": " + reason : ""));
                SetStatus(reason == null ? "Left the squad." : "Disconnected: " + reason + ". Press Join to reconnect.");
            });
            _session = s;
            s.Start();
            Log.Write("squad: joined");
            SetStatus(s.State == SquadConnectionState.Reconnecting ? SquadReconnect.ReconnectingText(s.ReconnectAttempt) : JoinedText(what));
            SendLatest(); // share where we are right away if we have a fresh in-raid position
        }
        catch (SquadException ex) { Log.Write("squad: join failed: " + ex.Message); SetStatus("Couldn't join: " + ex.Message); }
        finally { _busy = false; Changed?.Invoke(); }
    }

    private string JoinedText(string what)
    {
        int others = Math.Max(0, MemberCount - 1);
        return $"Joined {what} · {others} squadmate{(others == 1 ? "" : "s")} connected. Your position is shared on each PrtScn in raid.";
    }

    public async Task LeaveAsync()
    {
        var s = _session;
        if (s == null) return;
        _session = null; _lastSentScene = null;
        Log.Write("squad: left");
        SetStatus("Left the squad.");
        await s.DisposeAsync();
    }

    public async Task ForgetAsync()
    {
        await LeaveAsync();
        _store.Forget();
        Log.Write("squad: pairing forgotten");
        SetStatus("Pairing forgotten. Not paired.");
    }

    // ---------------- position sharing ----------------
    /// <summary>Called on the UI thread for each new screenshot position.</summary>
    public void OnFix(PositionFix f)
    {
        if (_session == null) return;
        if (_f.Raid.Phase == RaidPhase.Menu) return; // positions outside a raid mean nothing to the squad
        var scene = _f.Raid.Scene ?? MapIds.SceneFor(_f.LastFixMap);
        if (scene == null) { Log.Write("squad: position not shared (map unknown)"); return; }
        var p = f.Data;
        var pos = new SquadPosition(scene, _f.ModeId, p.Position.X, p.Position.Y, p.Position.Z,
            SquadWire.YawFromQuaternion(p.Qx, p.Qy, p.Qz, p.Qw), f.SeenAt);
        _lastSentScene = scene;
        _ = _session.SendPositionAsync(pos);
    }

    private void SendLatest()
    {
        if (_f.LastFix is { } fx && _f.Raid.Phase != RaidPhase.Menu && DateTimeOffset.Now - fx.SeenAt < TimeSpan.FromMinutes(10)) OnFix(fx);
    }

    /// <summary>Raid ended (back to menu): take our marker off the squad's maps.</summary>
    public void OnRaidChanged()
    {
        if (_session != null && _lastSentScene != null && _f.Raid.Phase == RaidPhase.Menu)
        {
            _lastSentScene = null;
            _ = _session.ClearAsync();
        }
    }

    public void Dispose()
    {
        var s = _session; _session = null;
        if (s != null) { try { s.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { } }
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
