using System.Windows;
using System.Windows.Controls;
using TarkovOverlay.App.Views;

namespace TarkovOverlay.App.Map;

/// <summary>
/// 1.8.3: the main window's MAP tab. The map fills the whole body under the angled tab bar; "Pop out" moves it into
/// its own normal window (good maximized on a second monitor), and the page then offers to bring it back.
/// </summary>
internal static class MainMapLayout
{
    public static UIElement Build(MapFeature f)
    {
        var mapHost = new ContentControl();
        var page = Ui.Panel(mapHost);
        page.Margin = new Thickness(0);

        var poppedNote = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        poppedNote.Children.Add(Ui.Text("The map is in its own window.", 12, Overlay.Theme.Muted));
        poppedNote.Children.Add(Ui.Button("Bring it back here", (_, _) => f.DockMap()));

        void Place(bool host)
        {
            mapHost.Content = null;
            if (!host) { mapHost.Content = poppedNote; return; }
            f.Panel.Margin = new Thickness(0);
            f.Panel.SetHostMode(poppedOut: false);
            mapHost.Content = f.Panel;
        }
        f.PanelHostRequested += Place;
        Place(true);
        return page;
    }
}
