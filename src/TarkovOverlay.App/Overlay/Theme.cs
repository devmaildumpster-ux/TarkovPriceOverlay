using System.Windows.Media;
using TarkovOverlay.Core.Economics;

namespace TarkovOverlay.App.Overlay;

/// <summary>1.8.3: cool gunmetal / silver palette modelled on Tarkov's menus (with the warm sand-gold quest accent), shared by every window and the cursor card.</summary>
public static class Theme
{
    public static readonly SolidColorBrush Card = Brush("#12171C");
    public static readonly SolidColorBrush CardEdge = Brush("#3C4752");
    public static readonly SolidColorBrush Text = Brush("#E4E9EE");
    public static readonly SolidColorBrush Muted = Brush("#9AA5B0");
    public static readonly SolidColorBrush Blue = Brush("#5CA4D6");
    public static readonly SolidColorBrush Green = Brush("#84C25B");
    public static readonly SolidColorBrush Gold = Brush("#D6B86C");
    public static readonly SolidColorBrush Separator = Brush("#2E3740");
    public static readonly SolidColorBrush Window = Brush("#0D1115");
    public static readonly SolidColorBrush Panel = Brush("#13181D");
    public static readonly SolidColorBrush Warn = Brush("#E09A3E");
    public static readonly SolidColorBrush Kappa = Brush("#C9A2E0");
    public static readonly SolidColorBrush FlagActiveBg = Brush("#26241A");
    public static readonly SolidColorBrush FlagQuestBg = Brush("#2A2117");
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

    // 1.8.3 EFT-style tactical palette (gunmetal steel + silver)
    public static readonly SolidColorBrush Surface = Brush("#1E252C");
    public static readonly SolidColorBrush Hover = Brush("#2C3640");
    public static readonly SolidColorBrush Selected = Brush("#2A333C");
    public static readonly SolidColorBrush Secondary = Brush("#9AA5B0");
    public static readonly SolidColorBrush Dim = Brush("#66717D");
    public static readonly SolidColorBrush Accent = Brush("#5E6C7A");
    public static readonly SolidColorBrush AccentLight = Brush("#C9D2DA");
    public static readonly SolidColorBrush Border = Brush("#2E3740");
    public static readonly SolidColorBrush Danger = Brush("#C94A3D");
    public static readonly SolidColorBrush Squad = Brush("#5CA4D6");
    public static readonly SolidColorBrush OnAccent = Brush("#15191D");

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
    public static readonly SolidColorBrush Armor4 = Brush("#84C25B");
    public static readonly SolidColorBrush Armor3 = Green;
    public static readonly SolidColorBrush Armor2 = Gold;
    public static readonly SolidColorBrush Armor1 = Warn;
    public static readonly SolidColorBrush Armor0 = Brush("#6E3A31");

    public static SolidColorBrush ForArmor(int level) => level switch
    {
        4 => Armor4, 3 => Armor3, 2 => Armor2, 1 => Armor1, _ => Armor0,
    };

    // 1.8.3 gunmetal chrome: metallic gradients, bevel hairlines and the silver active state.
    public static readonly SolidColorBrush Silver = Brush("#E8EDF1");
    public static readonly SolidColorBrush OnSilver = Brush("#15191D");
    public static readonly SolidColorBrush Highlight = Brush("#4A5663");
    public static readonly SolidColorBrush Inset = Brush("#0A0D10");
    public static readonly SolidColorBrush Field = Brush("#0C1014");
    public static readonly Brush WindowGradient = Vertical("#141A20", "#0B0E11");
    public static readonly Brush PanelGradient = Vertical("#151B21", "#11161B");
    public static readonly Brush HeaderGradient = Vertical("#222A32", "#171D23");
    public static readonly Brush ButtonGradient = Vertical("#2B343D", "#1B2229");
    public static readonly Brush ButtonHoverGradient = Vertical("#3A4652", "#262F38");
    public static readonly Brush ButtonPressedGradient = Vertical("#181E24", "#232B33");
    public static readonly Brush SilverGradient = Vertical("#EAEFF3", "#BDC6CE");
    public static readonly Brush TabGradient = Vertical("#262E36", "#181E24");
    public static readonly Brush TabHoverGradient = Vertical("#313B45", "#20272F");
    public static readonly Brush TabActiveGradient = Vertical("#EEF2F5", "#BFC7CE");

    public static LinearGradientBrush Vertical(string top, string bottom)
    {
        var b = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90);
        b.Freeze();
        return b;
    }
}

