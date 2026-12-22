using System.Windows;

namespace TarkovOverlay.App.Overlay;

/// <summary>1.8.3: loads the shared EFT-style control styles into an Application (main app, previews, self-tests).</summary>
public static class TarkovTheme
{
    private static bool _applied;

    public static void Apply(Application app)
    {
        if (_applied || app == null) return;
        try
        {
            var dict = new ResourceDictionary { Source = new Uri("pack://application:,,,/TarkovPriceOverlay;component/Overlay/TarkovTheme.xaml") };
            app.Resources.MergedDictionaries.Add(dict);
            _applied = true;
        }
        catch (Exception ex) { Services.Log.Write("theme: could not load styles: " + ex.Message); }
    }
}
