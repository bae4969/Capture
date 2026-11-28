using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Capture.Models;
using Microsoft.Win32;

namespace Capture.Services;

/// <summary>
/// design.onulkit.com (--bae-*) 다크/라이트 테마 및 Win11 DWM 타이틀바 관리자.
/// </summary>
public static class ThemeManager
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    private static ResourceDictionary? _currentThemeDict;

    public static ThemePreference CurrentPreference { get; private set; } = ThemePreference.Dark;
    public static bool IsDarkActive { get; private set; } = true;

    public static event EventHandler? ThemeChanged;

    public static void ApplyTheme(ThemePreference preference)
    {
        CurrentPreference = preference;
        bool useDark = preference switch
        {
            ThemePreference.Dark => true,
            ThemePreference.Light => false,
            _ => IsWindowsDarkMode()
        };

        IsDarkActive = useDark;

        var app = System.Windows.Application.Current;
        if (app != null)
        {
            var uri = new Uri(
                useDark
                    ? "pack://application:,,,/Capture;component/Resources/ThemeDark.xaml"
                    : "pack://application:,,,/Capture;component/Resources/ThemeLight.xaml",
                UriKind.Absolute);
            var dict = new ResourceDictionary { Source = uri };

            var merged = app.Resources.MergedDictionaries;
            if (_currentThemeDict != null)
                merged.Remove(_currentThemeDict);

            merged.Insert(0, dict);
            _currentThemeDict = dict;

            foreach (Window win in app.Windows)
                ApplyWindowTitleBar(win, useDark);
        }

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void ApplyWindowTitleBar(Window window, bool? darkOverride = null)
    {
        bool dark = darkOverride ?? IsDarkActive;
        void Apply()
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref value, sizeof(int));
        }

        if (window.IsLoaded)
            Apply();
        else
            window.SourceInitialized += (_, _) => Apply();
    }

    public static bool IsWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v)
                return v == 0;
        }
        catch
        {
            // 레지스트리 조회 실패 시 다크 기본값 유지
        }
        return true;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
