using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using HandyPaperForces.Data;
using Microsoft.Win32;

namespace HandyPaperForces.Services;

/// <summary>
/// Light / dark theme with live switching and Windows 10/11 dark title-bar chrome
/// (DWMWA_USE_IMMERSIVE_DARK_MODE). Swaps DynamicResource palette brushes and system colors
/// so theme changes take effect immediately without restarting.
/// </summary>
public static class ThemeService
{
    public static bool IsDark { get; private set; }
    private static bool _windowHooksRegistered;

    public static bool ResolveDark(string setting)
    {
        if (setting == "Dark") return true;
        if (setting == "Light") return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch { }
        return false;
    }

    public static void Apply(Application app)
    {
        IsDark = ResolveDark(AppConfig.GetTheme());
        var r = app.Resources;

        Color ink, bg, surface, altRow, line, line2, muted, chip, brand, accent, accentHover, warnBg, warnText;
        if (IsDark)
        {
            ink = C("#E6EDF3"); bg = C("#0E1620"); surface = C("#17222D"); altRow = C("#1B2835");
            line = C("#2A3846"); line2 = C("#3A4B5B"); muted = C("#9DB0C0"); chip = C("#22303D");
            brand = C("#6FA0FF"); accent = C("#FF6A2B"); accentHover = C("#E85A1E");
            warnBg = C("#3A2714"); warnText = C("#FFD2A0");
        }
        else
        {
            ink = C("#0F2A5E"); bg = C("#F1F4F6"); surface = C("#FFFFFF"); altRow = C("#F8FAFC");
            line = C("#DFE7EC"); line2 = C("#CBD7DE"); muted = C("#5F7485"); chip = C("#EDF3F6");
            brand = C("#0038A8"); accent = C("#D44500"); accentHover = C("#B83B00");
            warnBg = C("#FFF3E6"); warnText = C("#7A3A00");
        }

        var inkBrush = B(ink);
        r["DarkBrush"] = inkBrush;
        r["BgBrush"] = B(bg);
        r["SurfaceBrush"] = B(surface);
        r["AltRowBrush"] = B(altRow);
        r["LineBrush"] = B(line);
        r["Line2Brush"] = B(line2);
        r["MutedBrush"] = B(muted);
        r["ChipBrush"] = B(chip);
        r["BrandBrush"] = B(brand);
        r["AccentBrush"] = B(accent);
        r["AccentHoverBrush"] = B(accentHover);
        r["DangerBrush"] = B(C("#B4232D"));
        r["DangerTextBrush"] = B(IsDark ? C("#FF7A7A") : C("#B4232D"));
        r["WarningBgBrush"] = B(warnBg);
        r["WarningTextBrush"] = B(warnText);

        // System colors used by stock control templates (drop-down lists, calendars, grids, menus).
        r[SystemColors.WindowBrushKey] = B(surface);
        r[SystemColors.WindowTextBrushKey] = inkBrush;
        r[SystemColors.ControlBrushKey] = B(chip);
        r[SystemColors.ControlTextBrushKey] = inkBrush;
        r[SystemColors.ControlLightBrushKey] = B(line);
        r[SystemColors.ControlLightLightBrushKey] = B(surface);
        r[SystemColors.ControlDarkBrushKey] = B(line2);
        r[SystemColors.GrayTextBrushKey] = B(muted);
        r[SystemColors.MenuBrushKey] = B(surface);
        r[SystemColors.MenuTextBrushKey] = inkBrush;
        r[SystemColors.InfoBrushKey] = B(chip);
        r[SystemColors.InfoTextBrushKey] = inkBrush;
        r[SystemColors.HighlightBrushKey] = B(IsDark ? C("#2F5FB8") : C("#0038A8"));
        r[SystemColors.HighlightTextBrushKey] = B(Colors.White);
        r[SystemColors.InactiveSelectionHighlightBrushKey] = B(IsDark ? C("#2A4470") : C("#CBD7DE"));
        r[SystemColors.InactiveSelectionHighlightTextBrushKey] = B(IsDark ? Colors.White : ink);

        if (!_windowHooksRegistered)
        {
            _windowHooksRegistered = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) =>
                {
                    if (s is Window w) ApplyWindowChrome(w);
                }));
        }

        // Update all currently open windows immediately (live theme switching).
        foreach (Window w in app.Windows)
            ApplyWindowChrome(w);
    }

    public static void ApplyWindowChrome(Window w)
    {
        try
        {
            w.SetResourceReference(Control.ForegroundProperty, "DarkBrush");
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero)
            {
                w.SourceInitialized -= OnSourceInitialized;
                w.SourceInitialized += OnSourceInitialized;
                return;
            }
            SetImmersiveDarkMode(hwnd, IsDark);
        }
        catch { }
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is not Window w) return;
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd != IntPtr.Zero) SetImmersiveDarkMode(hwnd, IsDark);
    }

    private static void SetImmersiveDarkMode(IntPtr hwnd, bool dark)
    {
        if (!OperatingSystem.IsWindows()) return;
        int val = dark ? 1 : 0;
        // DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (Win10 20H1+ / Win11), fallback 19 (older Win10).
        if (DwmSetWindowAttribute(hwnd, 20, ref val, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref val, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
