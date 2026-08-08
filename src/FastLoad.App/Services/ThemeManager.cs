using System.Windows;
using System.Windows.Media;

namespace FastLoad.App.Services;

public static class ThemeManager
{
    private static string _currentTheme = "System";
    private static bool _monitoring;

    public static void StartMonitoring()
    {
        if (_monitoring) return;
        _monitoring = true;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => ReapplyOnDispatcher();
        SystemParameters.StaticPropertyChanged += (_, _) => ReapplyOnDispatcher();
    }

    public static void Apply(string theme)
    {
        _currentTheme = theme;
        var resources = Application.Current.Resources;
        ApplyMotion(resources);
        if (SystemParameters.HighContrast)
        {
            Application.Current.ThemeMode = ThemeMode.System;
            resources["WindowBackgroundBrush"] = SystemColors.WindowBrush;
            resources["SurfaceBrush"] = SystemColors.WindowBrush;
            resources["SurfaceSecondaryBrush"] = SystemColors.ControlBrush;
            resources["SurfaceHoverBrush"] = SystemColors.HighlightBrush;
            resources["CardBackgroundBrush"] = SystemColors.WindowBrush;
            resources["ActiveCardBackgroundBrush"] = SystemColors.WindowBrush;
            resources["CardBorderBrush"] = SystemColors.WindowTextBrush;
            resources["PrimaryTextBrush"] = SystemColors.WindowTextBrush;
            resources["SecondaryTextBrush"] = SystemColors.GrayTextBrush;
            resources["AccentBrush"] = SystemColors.HighlightBrush;
            resources["AccentHoverBrush"] = SystemColors.HotTrackBrush;
            resources["AccentSubtleBrush"] = SystemColors.ControlBrush;
            resources["AccentForegroundBrush"] = SystemColors.HighlightTextBrush;
            resources["DangerBrush"] = SystemColors.WindowTextBrush;
            resources["SuccessBrush"] = SystemColors.WindowTextBrush;
            resources["FocusBrush"] = SystemColors.HighlightBrush;
            resources["ThumbnailFallbackBrush"] = SystemColors.ControlBrush;
            resources["StatusBackgroundBrush"] = SystemColors.ControlBrush;
            return;
        }

        var dark = theme == "Dark" || theme == "System" && IsSystemDark();
        Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        SetBrush(resources, "WindowBackgroundBrush", dark ? "#FF0F141B" : "#FFF5F7FB");
        SetBrush(resources, "SurfaceBrush", dark ? "#FF1A212B" : "#FFFFFFFF");
        SetBrush(resources, "SurfaceSecondaryBrush", dark ? "#FF242D39" : "#FFF0F4FA");
        SetBrush(resources, "SurfaceHoverBrush", dark ? "#FF2C3745" : "#FFE8EEF6");
        SetBrush(resources, "CardBackgroundBrush", dark ? "#FF171E27" : "#FFFFFFFF");
        SetBrush(resources, "ActiveCardBackgroundBrush", dark ? "#FF17293A" : "#FFF7FBFF");
        SetBrush(resources, "CardBorderBrush", dark ? "#FF34404F" : "#FFD8E0EA");
        SetBrush(resources, "PrimaryTextBrush", dark ? "#FFF4F6FA" : "#FF172033");
        SetBrush(resources, "SecondaryTextBrush", dark ? "#FFB8C4D2" : "#FF526071");
        SetBrush(resources, "AccentBrush", dark ? "#FF65B7FF" : "#FF0067C0");
        SetBrush(resources, "AccentHoverBrush", dark ? "#FF8BC9FF" : "#FF005AA8");
        SetBrush(resources, "AccentSubtleBrush", dark ? "#FF16354E" : "#FFE5F2FC");
        SetBrush(resources, "AccentForegroundBrush", dark ? "#FF10141C" : "#FFFFFFFF");
        SetBrush(resources, "DangerBrush", dark ? "#FFFF8B83" : "#FFB42318");
        SetBrush(resources, "SuccessBrush", dark ? "#FF60D394" : "#FF137A48");
        SetBrush(resources, "FocusBrush", dark ? "#FF8BC9FF" : "#FF005FB8");
        SetBrush(resources, "ThumbnailFallbackBrush", dark ? "#FF242D39" : "#FFE7EDF5");
        SetBrush(resources, "StatusBackgroundBrush", dark ? "#FF183A55" : "#FFE9F3FC");
    }

    private static void ReapplyOnDispatcher()
    {
        var application = Application.Current;
        if (application is null) return;
        _ = application.Dispatcher.BeginInvoke(() => Apply(_currentTheme));
    }

    private static void ApplyMotion(ResourceDictionary resources)
    {
        var reduced = !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast;
        resources["MotionFast"] = new Duration(reduced ? TimeSpan.Zero : TimeSpan.FromMilliseconds(140));
        resources["MotionNormal"] = new Duration(reduced ? TimeSpan.Zero : TimeSpan.FromMilliseconds(180));
    }

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch { return false; }
    }

    private static void SetBrush(ResourceDictionary resources, string key, string color) =>
        resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
}
