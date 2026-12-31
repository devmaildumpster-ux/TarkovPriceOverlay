using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.App.Views;
using TarkovOverlay.Maps.Squad;

namespace TarkovOverlay.App.Map;

/// <summary>
/// 1.8.0 / 1.9.2: squad sharing controls (opened from the map's "Squad" button, main tab or pop-out).
/// Supports both joining a squad host and hosting your own squad right inside the overlay.
/// </summary>
internal sealed class SquadWindow : Window
{
    private static SquadWindow? _open;
    public static void Open(SquadService s, Window? owner)
    {
        if (_open != null) { if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal; _open.Activate(); return; }
        _open = new SquadWindow(s) { Owner = owner };
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    private readonly SquadService _s;
    private readonly TextBox _name = new() { Width = 200, Margin = new Thickness(4, 2, 0, 2) };
    private readonly CheckBox _show = new() { Content = "Show squadmates on the map", Margin = new Thickness(2, 4, 2, 4), Foreground = Theme.Text };

    // Join tab
    private readonly PasswordBox _invite = new()
    {
        Width = 360, Margin = new Thickness(4, 2, 0, 2),
        ToolTip = "Paste the invite your squad host sent you (lootdesk-direct://… to pair once, or lootdesk-squad://… for one room). It's hidden because it contains a secret.",
    };
    private readonly CheckBox _autoJoin = new()
    {
        Content = "Rejoin automatically on startup", Margin = new Thickness(2, 4, 2, 4), Foreground = Theme.Text,
        ToolTip = "When the overlay starts, join your saved squad pairing by itself and keep retrying quietly while the host is offline. Press Leave to stop retrying.",
    };
    private readonly Button _pair, _join, _leave, _forget;
    private readonly TextBlock _joinStatus = Ui.Text("", 11.5, Theme.Secondary, wrap: true);
    private readonly TextBlock _joinMembers = Ui.Text("", 11, Theme.Muted, wrap: true);

    // Host tab
    private readonly TextBox _portBox = new() { Width = 78, Margin = new Thickness(4, 2, 10, 2), ToolTip = "TCP port to listen on (1024–65535, default 52487)." };
    private readonly TextBox _addrBox = new() { Width = 210, Margin = new Thickness(4, 2, 0, 2), ToolTip = "Your public IP (auto-detected) or DDNS hostname put into invites. Never written to logs." };
    private readonly Button _hostToggle, _createInvite, _createRoomInvite, _checkReach, _allowFw;
    private readonly TextBlock _hostStatus = Ui.Text("", 11.5, Theme.Secondary, wrap: true);
    private readonly TextBlock _inviteFeedback = Ui.Text("", 11, Theme.AccentLight, wrap: true);
    private readonly TextBlock _portMapText = Ui.Text("", 11, Theme.Secondary, wrap: true);
    private readonly TextBlock _fwText = Ui.Text("", 11, Theme.Secondary, wrap: true);
    private readonly TextBlock _reachText = Ui.Text("", 11, Theme.Muted, wrap: true);
    private readonly StackPanel _memberList = new() { Margin = new Thickness(0, 4, 0, 0) };

    private SquadWindow(SquadService s)
    {
        _s = s;
        Title = "Squad";
        Width = 520; SizeToContent = SizeToContent.Height; MaxHeight = 700;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Theme.Window; Foreground = Theme.Text;

        _name.Text = s.Name;
        _name.LostFocus += (_, _) => s.Name = _name.Text;
        _show.Checked += (_, _) => s.ShowMarkers = true;
        _show.Unchecked += (_, _) => s.ShowMarkers = false;

        // ---------------- Join tab ----------------
        _autoJoin.Checked += (_, _) => s.AutoJoin = true;
        _autoJoin.Unchecked += (_, _) => s.AutoJoin = false;
        _pair = Ui.Button("Pair", async (_, _) => { s.Name = _name.Text; await s.PairAsync(_invite.Password); _invite.Password = ""; },
            "One time: pair with the host using a lootdesk-direct invite. The pairing is saved (protected with Windows DPAPI).");
        _join = Ui.Button("Join", async (_, _) => { s.Name = _name.Text; var t = _invite.Password; _invite.Password = ""; await s.JoinAsync(t); },
            "Connect to your squad host (they press Host first). Outbound connection only — you don't need to open any port.");
        _leave = Ui.Button("Leave", async (_, _) => await s.LeaveAsync(), "Disconnect and take your marker off the squad's maps");
        _forget = Ui.Button("Forget pairing", async (_, _) =>
        {
            if (MessageBox.Show(this, "Forget the saved squad pairing? You'll need a new invite to pair again.", "Squad", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                await s.ForgetAsync();
        }, "Delete the saved pairing from this PC");

        var joinPanel = new StackPanel { Margin = new Thickness(6) };
        joinPanel.Children.Add(Ui.Text("Pair once with your friend's invite, then they press Host and you press Join.", 11, Theme.Secondary, wrap: true));
        var invRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        invRow.Children.Add(Ui.Text("Invite:", 11.5)); invRow.Children.Add(_invite);
        joinPanel.Children.Add(invRow);
        var jButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
        jButtons.Children.Add(_pair); jButtons.Children.Add(_join); jButtons.Children.Add(_leave); jButtons.Children.Add(_forget);
        joinPanel.Children.Add(jButtons);
        joinPanel.Children.Add(_autoJoin);
        _joinStatus.Margin = new Thickness(2, 6, 2, 2);
        joinPanel.Children.Add(_joinStatus);
        joinPanel.Children.Add(_joinMembers);

        // ---------------- Host tab ----------------
        _portBox.Text = s.HostPort.ToString(CultureInfo.InvariantCulture);
        _portBox.LostFocus += (_, _) => ApplyPortInput();
        _addrBox.Text = s.EffectiveHostAddress;
        _addrBox.LostFocus += (_, _) =>
        {
            var t = _addrBox.Text.Trim();
            s.HostAddressOverride = string.Equals(t, s.DetectedPublicIp, StringComparison.OrdinalIgnoreCase) ? "" : t;
        };

        _hostToggle = Ui.Button("Host", async (_, _) =>
        {
            s.Name = _name.Text;
            if (s.Hosting) await s.StopHostingAsync();
            else { if (ApplyPortInput()) await s.StartHostingAsync(); }
        }, "Start or stop hosting a TLS squad server on this PC");

        _createInvite = Ui.Button("Create invite (copy)", async (_, _) => await CopyInviteAsync(direct: true),
            "Creates a single-use lootdesk-direct:// pairing invite (expires in 15 min) and copies it to your clipboard. Compatible with this overlay and TarkovLootDesk.");
        _createRoomInvite = Ui.Button("Guest room invite (copy)", async (_, _) => await CopyInviteAsync(direct: false),
            "Creates a session-only lootdesk-squad:// invite for this hosting session (no permanent pairing) and copies it to your clipboard.");

        _checkReach = Ui.Button("Test reachability", async (_, _) =>
        {
            _reachText.Text = "Testing TCP/TLS reachability…";
            var res = await s.CheckReachabilityAsync();
            _reachText.Text = res.Message;
            _reachText.Foreground = res.Reachable ? Theme.Green : Theme.Warn;
        }, "Tests whether your public address and port answer with this host's TLS certificate");

        _allowFw = Ui.Button("Allow in Firewall", async (_, _) =>
        {
            if (_allowFw != null) _allowFw.IsEnabled = false;
            var msg = await s.AllowFirewallAsync();
            _inviteFeedback.Text = msg;
            Refresh();
        }, "Adds an inbound TCP rule in Windows Defender Firewall for this app (prompts for admin permission)");

        var hostPanel = new StackPanel { Margin = new Thickness(6) };
        hostPanel.Children.Add(Ui.Text("Host a squad directly from this overlay. Send each squadmate a one-time pairing invite — after pairing once, they just press Join.", 11, Theme.Secondary, wrap: true));

        var cfgRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
        cfgRow.Children.Add(Ui.Text("Port:", 11.5)); cfgRow.Children.Add(_portBox);
        cfgRow.Children.Add(Ui.Text("Public address:", 11.5)); cfgRow.Children.Add(_addrBox);
        hostPanel.Children.Add(cfgRow);

        var hButtons = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
        hButtons.Children.Add(_hostToggle);
        hButtons.Children.Add(_createInvite);
        hButtons.Children.Add(_createRoomInvite);
        hostPanel.Children.Add(hButtons);

        _hostStatus.Margin = new Thickness(2, 4, 2, 2);
        hostPanel.Children.Add(_hostStatus);
        _inviteFeedback.Margin = new Thickness(2, 2, 2, 4);
        hostPanel.Children.Add(_inviteFeedback);

        // Networking & Firewall box
        var netInner = new StackPanel();
        netInner.Children.Add(Ui.SectionLabel("Router & Windows Firewall"));
        _portMapText.Margin = new Thickness(0, 3, 0, 2);
        netInner.Children.Add(_portMapText);
        _fwText.Margin = new Thickness(0, 2, 0, 4);
        netInner.Children.Add(_fwText);
        var netBtns = new WrapPanel();
        netBtns.Children.Add(_checkReach);
        netBtns.Children.Add(_allowFw);
        netInner.Children.Add(netBtns);
        _reachText.Margin = new Thickness(0, 4, 0, 0);
        netInner.Children.Add(_reachText);
        hostPanel.Children.Add(Ui.Panel(netInner, new Thickness(0, 4, 0, 4)));

        // Paired members list
        var memInner = new StackPanel();
        memInner.Children.Add(Ui.SectionLabel("Paired members"));
        memInner.Children.Add(_memberList);
        hostPanel.Children.Add(Ui.Panel(memInner, new Thickness(0, 2, 0, 2)));

        // ---------------- Tabs & Root ----------------
        var tabs = new TabControl
        {
            Background = Theme.Window,
            BorderBrush = Theme.Border,
            Margin = new Thickness(0, 6, 0, 0),
        };
        tabs.Items.Add(new TabItem { Header = "Join a squad", Content = joinPanel });
        tabs.Items.Add(new TabItem { Header = "Host a squad", Content = hostPanel });
        if (s.Hosting) tabs.SelectedIndex = 1;

        var root = new StackPanel { Margin = new Thickness(12) };
        var topRow = new WrapPanel();
        topRow.Children.Add(Ui.Text("Display name:", 11.5)); topRow.Children.Add(_name);
        root.Children.Add(topRow);
        root.Children.Add(_show);
        root.Children.Add(tabs);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

        s.Changed += Refresh;
        Closed += (_, _) => s.Changed -= Refresh;
        Refresh();
        _ = s.RefreshHostNetworkInfoAsync();
    }

    private bool ApplyPortInput()
    {
        if (int.TryParse(_portBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1024 and <= 65535)
        {
            _s.HostPort = port;
            return true;
        }
        _portBox.Text = _s.HostPort.ToString(CultureInfo.InvariantCulture);
        _inviteFeedback.Text = "Port must be between 1024 and 65535.";
        return false;
    }

    private async Task CopyInviteAsync(bool direct)
    {
        var t = _addrBox.Text.Trim();
        _s.HostAddressOverride = string.Equals(t, _s.DetectedPublicIp, StringComparison.OrdinalIgnoreCase) ? "" : t;
        var (uri, err) = await _s.CreateInviteAsync(direct);
        if (err != null || uri == null)
        {
            _inviteFeedback.Text = err ?? "Couldn't create invite.";
            _inviteFeedback.Foreground = Theme.Warn;
            return;
        }
        try
        {
            Clipboard.SetText(uri);
            _inviteFeedback.Foreground = Theme.Green;
            _inviteFeedback.Text = direct
                ? "Pairing invite copied to clipboard (single-use, expires in 15 min). Share only with your squadmate."
                : "Guest room invite copied to clipboard (valid while hosting). Share only with your squad.";
        }
        catch
        {
            _inviteFeedback.Foreground = Theme.Warn;
            _inviteFeedback.Text = "Invite created, but Windows clipboard was busy. Try clicking again.";
        }
    }

    private void Refresh()
    {
        // Shared
        _show.IsChecked = _s.ShowMarkers;

        // Join tab
        _joinStatus.Text = _s.Status;
        _pair.IsEnabled = !_s.Busy && !_s.Joined && !_s.Hosting;
        _join.IsEnabled = !_s.Busy && !_s.Joined && !_s.Hosting;
        _leave.IsEnabled = _s.Joined || _s.AutoJoining;
        _forget.IsEnabled = !_s.Busy && _s.Paired;
        _autoJoin.IsChecked = _s.AutoJoin;
        var snap = _s.Joined ? _s.Snapshot : null;
        _joinMembers.Text = snap == null ? "" : "In the squad: " + string.Join(", ", snap.Members.Select(m =>
            m.Name + (m.Position == null ? " (no position yet)" : m.ReceivedAt is { } r ? $" ({MapPanel.Ago(snap.SentAt - r)})" : "")));

        // Host tab
        _portBox.IsEnabled = !_s.Hosting && !_s.Busy;
        if (!_addrBox.IsKeyboardFocused && string.IsNullOrWhiteSpace(_addrBox.Text) && !string.IsNullOrWhiteSpace(_s.EffectiveHostAddress))
            _addrBox.Text = _s.EffectiveHostAddress;
        _hostToggle.IsEnabled = !_s.Busy;
        _hostToggle.Content = _s.Hosting ? "Stop hosting" : "Host";
        _createInvite.IsEnabled = _s.Hosting && !_s.Busy;
        _createRoomInvite.IsEnabled = _s.Hosting && !_s.Busy;
        _checkReach.IsEnabled = _s.Hosting && !_s.Busy;
        _allowFw.IsEnabled = !_s.Busy;
        _allowFw.Content = _s.FirewallRulePresent ? "Update Firewall rule" : "Allow in Firewall";

        _hostStatus.Text = _s.HostStatus;
        _portMapText.Text = _s.PortMapStatus;
        _portMapText.Foreground = _s.PortMapSucceeded ? Theme.Green : Theme.Secondary;
        _fwText.Text = _s.FirewallStatus;
        _fwText.Foreground = _s.FirewallRulePresent ? Theme.Green : Theme.Secondary;

        RebuildMemberList();
    }

    private void RebuildMemberList()
    {
        _memberList.Children.Clear();
        var members = _s.PairedMembers;
        var connected = _s.ConnectedMemberIds;
        var hsnap = _s.Hosting ? _s.Snapshot : null;

        if (members.Count == 0)
        {
            _memberList.Children.Add(Ui.Text("No paired squadmates yet. Click Host, then Create invite (copy).", 11, Theme.Muted, wrap: true));
            return;
        }

        foreach (var m in members)
        {
            bool online = connected.Contains(m.Id);
            string stateText = "Offline";
            if (online)
            {
                var live = hsnap?.Members.FirstOrDefault(x => x.Id == m.Id);
                stateText = live?.Position != null && live.ReceivedAt is { } r && hsnap != null
                    ? $"Online · {MapPanel.Ago(hsnap.SentAt - r)}"
                    : "Online · no position yet";
            }

            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var revoke = Ui.Button("Revoke", async (_, _) =>
            {
                if (MessageBox.Show(this, $"Revoke access for {m.Name}? They will be disconnected and will need a new invite to pair again.", "Squad", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    await _s.RevokeMemberAsync(m.Id);
            }, "Disconnect this squadmate and delete their saved access key");
            revoke.Padding = new Thickness(8, 2, 8, 2);
            DockPanel.SetDock(revoke, Dock.Right);
            row.Children.Add(revoke);

            var info = Ui.Text($"{m.Name}  —  {stateText}", 11.5, online ? Theme.Text : Theme.Muted);
            row.Children.Add(info);
            _memberList.Children.Add(row);
        }
    }
}
