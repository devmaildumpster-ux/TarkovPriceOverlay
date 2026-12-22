using System.Windows.Media;
using TarkovOverlay.Core.Economics;

namespace TarkovOverlay.App.Overlay;

/// <summary>1.8.3: matte charcoal / khaki palette modelled on Tarkov's menus, shared by every window and the cursor card.</summary>
public static class Theme
{
    public static readonly SolidColorBrush Card = Brush("#151513");
    public static readonly SolidColorBrush CardEdge = Brush("#4A4438");
    public static readonly SolidColorBrush Text = Brush("#E5DEC9");
    public static readonly SolidColorBrush Muted = Brush("#A69D88");
    public static readonly SolidColorBrush Blue = Brush("#7FA9C8");
    public static readonly SolidColorBrush Green = Brush("#8AB86D");
    public static readonly SolidColorBrush Gold = Brush("#D6B86C");
    public static readonly SolidColorBrush Separator = Brush("#2F2C26");
    public static readonly SolidColorBrush Window = Brush("#0E0E0D");
    public static readonly SolidColorBrush Panel = Brush("#151513");
    public static readonly SolidColorBrush Warn = Brush("#D4943A");
    public static readonly SolidColorBrush Kappa = Brush("#C9A2E0");
    public static readonly SolidColorBrush FlagActiveBg = Brush("#27231A");
    public static readonly SolidColorBrush FlagQuestBg = Brush("#261D15");
    public static readonly SolidColorBrush FlagHideoutBg = Brush("#17212A");
    /// <summary>1.8.3: Chakra Petch (SIL OFL 1.1) embedded in the exe; Bahnschrift / Segoe UI if it can't load.</summary>
    public static readonly FontFamily Font = Embedded();
    public static readonly FontFamily Numbers = Font;
    public static readonly FontFamily Fallback = new("Bahnschrift, Segoe UI");

    private static FontFamily Embedded()
    {
        try { return new FontFamily(new Uri("pack://application:,,,/"), "./fonts/#Chakra Petch, Bahnschrift, Segoe UI"); }
        catch (Exception) { return new FontFamily("Bahnschrift, Segoe UI"); }
    }

    // 1.8.3 EFT-style tactical palette
    public static readonly SolidColorBrush Surface = Brush("#1D1C19");
    public static readonly SolidColorBrush Hover = Brush("#26241F");
    public static readonly SolidColorBrush Selected = Brush("#2D2920");
    public static readonly SolidColorBrush Secondary = Brush("#A69D88");
    public static readonly SolidColorBrush Dim = Brush("#736C5D");
    public static readonly SolidColorBrush Accent = Brush("#9A8866");
    public static readonly SolidColorBrush AccentLight = Brush("#C7B692");
    public static readonly SolidColorBrush Border = Brush("#2F2C26");
    public static readonly SolidColorBrush Danger = Brush("#B84A39");
    public static readonly SolidColorBrush Squad = Brush("#5C93B8");
    public static readonly SolidColorBrush OnAccent = Brush("#0E0E0D");

    public static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static SolidColorBrush ForTier(ValueTier t) => t switch
    {
        ValueTier.Low => Muted, ValueTier.Decent => Blue, ValueTier.Good => Green, _ => Gold,
    };

    public static SolidColorBrush ForStatus(string? status) => status switch
    {
        "KEEP" => Gold, "FLEA IF ELIGIBLE" => Green, "TRADER" => Blue, _ => Muted,
    };

    /// <summary>1.3.0: pen vs armor class 1–6 (4 usually / 3 often / 2 50-50 / 1 rarely / 0 almost never).</summary>
    public static readonly SolidColorBrush Armor4 = Brush("#8AB86D");
    public static readonly SolidColorBrush Armor3 = Green;
    public static readonly SolidColorBrush Armor2 = Gold;
    public static readonly SolidColorBrush Armor1 = Warn;
    public static readonly SolidColorBrush Armor0 = Brush("#6E3A31");

    public static SolidColorBrush ForArmor(int level) => level switch
    {
        4 => Armor4, 3 => Armor3, 2 => Armor2, 1 => Armor1, _ => Armor0,
    };
}
