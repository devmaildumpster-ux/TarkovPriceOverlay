using System.Windows;
using System.Windows.Controls;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.App.Views;

namespace TarkovOverlay.App.Map;

/// <summary>
/// 1.8.0: squad sharing controls (opened from the map's "Squad" button, main tab or pop-out). Display name, invite box,
/// Pair / Join / Leave, a status line and the show-squadmates toggle. No hotkeys.
/// </summary>
public sealed class SquadWindow : Window
{
    private static SquadWindow? _open;
    private readonly SquadService _s;
    private readonly TextBox _name = new() { Width = 180, Margin = new Thickness(3), Background = Theme.Field, Foreground = Theme.Text, MaxLength = 24 };
    private readonly PasswordBox _invite = new() { Width = 360, Margin = new Thickness(3), Background = Theme.Field, Foreground = Theme.Text,
        ToolTip = "Paste the invite your squad host sent you (lootdesk-direct://… to pair once, or lootdesk-squad://… for one room). It's hidden because it contains a secret." };
    private readonly Button _pair, _join, _leave, _forget;
    private readonly CheckBox _show = new() { Content = "Show squadmates on the map", Foreground = Theme.Text, Margin = new Thickness(3, 6, 3, 3) };
    private readonly CheckBox _autoJoin = new() { Content = "Rejoin automatically on startup", Foreground = Theme.Text, Margin = new Thickness(3, 3, 3, 3),
        ToolTip = "When the overlay starts, join your saved squad pairing by itself and keep retrying quietly while the host is offline. Press Leave to stop retrying." };
    private readonly TextBlock _status = Ui.Text("", 11.5, Theme.Text, wrap: true);
    private readonly TextBlock _members = Ui.Text("", 11, Theme.Muted, wrap: true);

    public static void Open(SquadService s, Window? owner)
    {
        if (_open != null) { _open.Activate(); return; }
        _open = new SquadWindow(s);
        if (owner != null && owner.IsVisible) _open.Owner = owner;
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    private SquadWindow(SquadService s)
    {
        _s = s;
        Title = "Squad · Tarkov Price Overlay";
        Background = Theme.WindowGradient; Foreground = Theme.Text; FontFamily = Theme.Font;
        SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _name.Text = s.Name;
        _name.LostFocus += (_, _) => { if (_name.Text.Trim() != s.Name) s.Name = _name.Text; };
        _show.IsChecked = s.ShowMarkers;
        _show.Click += (_, _) => s.ShowMarkers = _show.IsChecked == true;
        _autoJoin.IsChecked = s.AutoJoin;
        _autoJoin.Click += (_, _) => s.AutoJoin = _autoJoin.IsChecked == true;
        _pair = Ui.Button("Pair", async (_, _) => { s.Name = _name.Text; await s.PairAsync(_invite.Password); if (s.Paired) _invite.Clear(); },
            "One time: pair with the host using a lootdesk-direct invite. The pairing is saved (protected with Windows DPAPI).");
        _join = Ui.Button("Join", async (_, _) => { s.Name = _name.Text; await s.JoinAsync(_invite.Password); },
            "Connect to your squad host (they press Host first). Outbound connection only — you don't need to open any port.");
        _leave = Ui.Button("Leave", async (_, _) => await s.LeaveAsync(), "Disconnect and take your marker off the squad's maps");
        _forget = Ui.Button("Forget pairing", async (_, _) =>
        {
            if (MessageBox.Show(this, "Forget the saved squad pairing? You'll need a new invite to pair again.", "Squad", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                await s.ForgetAsync();
        }, "Delete the saved pairing from this PC");

        var root = new StackPanel { Margin = new Thickness(12), Width = 470 };
        root.Children.Add(Ui.Text("SQUAD LOCATION SHARING", 14, Theme.AccentLight, FontWeights.SemiBold));
        var squadNote = Ui.Text("Pair once with your friend's invite, then they press Host and you press Join.", 11, Theme.Secondary, wrap: true);
        squadNote.ToolTip = "While joined, each in-raid PrtScn shares your position and squadmates show up on your map (same map and mode only).";
        root.Children.Add(squadNote);
        var nameRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        nameRow.Children.Add(Ui.Text("Display name:", 11.5)); nameRow.Children.Add(_name);
        root.Children.Add(nameRow);
        var invRow = new WrapPanel();
        invRow.Children.Add(Ui.Text("Invite:", 11.5)); invRow.Children.Add(_invite);
        root.Children.Add(invRow);
        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        buttons.Children.Add(_pair); buttons.Children.Add(_join); buttons.Children.Add(_leave); buttons.Children.Add(_forget);
        root.Children.Add(buttons);
        root.Children.Add(_show);
        root.Children.Add(_autoJoin);
        _status.Margin = new Thickness(3, 6, 3, 2);
        root.Children.Add(_status);
        root.Children.Add(_members);
        Content = root;

        s.Changed += Refresh;
        Closed += (_, _) => s.Changed -= Refresh;
        Refresh();
    }

    private void Refresh()
    {
        _status.Text = _s.Status;
        _pair.IsEnabled = !_s.Busy && !_s.Joined;
        _join.IsEnabled = !_s.Busy && !_s.Joined;
        _leave.IsEnabled = _s.Joined || _s.AutoJoining;
        _forget.IsEnabled = !_s.Busy && _s.Paired;
        _show.IsChecked = _s.ShowMarkers;
        _autoJoin.IsChecked = _s.AutoJoin;
        var snap = _s.Snapshot;
        _members.Text = snap == null ? "" : "In the squad: " + string.Join(", ", snap.Members.Select(m =>
            m.Name + (m.Position == null ? " (no position yet)" : m.ReceivedAt is { } r ? $" ({MapPanel.Ago(snap.SentAt - r)})" : "")));
    }
}
