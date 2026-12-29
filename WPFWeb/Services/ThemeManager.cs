using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using WPFWeb.Model;

namespace WPFWeb.Services
{
    public static class ThemeManager
    {
        private const int DwmUseImmersiveDarkMode = 20;

        public static bool IsDarkEffective(AppTheme theme)
        {
            return theme switch
            {
                AppTheme.Dark => true,
                AppTheme.Light => false,
                _ => IsSystemDarkMode()
            };
        }

        public static CoreWebView2PreferredColorScheme ToWebViewColorScheme(AppTheme theme)
        {
            return theme switch
            {
                AppTheme.Dark => CoreWebView2PreferredColorScheme.Dark,
                AppTheme.Light => CoreWebView2PreferredColorScheme.Light,
                _ => CoreWebView2PreferredColorScheme.Auto
            };
        }

        public static System.Drawing.Color GetWebViewBackgroundColor(AppTheme theme)
        {
            return IsDarkEffective(theme)
                ? System.Drawing.Color.FromArgb(30, 30, 34)
                : System.Drawing.Color.White;
        }

        public static void Apply(ResourceDictionary resources, AppTheme theme, bool isPrivateMode, IntPtr windowHandle)
        {
            var isDark = IsDarkEffective(theme) || isPrivateMode;

            if (isDark)
            {
                SetBrush(resources, "AppBackgroundBrush", "#18181B");
                SetBrush(resources, "TitleBarBrush", isPrivateMode ? "#1E1630" : "#18181D");
                SetBrush(resources, "TabActiveBrush", "#27272E");
                SetBrush(resources, "TabInactiveBrush", "Transparent");
                SetBrush(resources, "TabHoverBrush", "#2F2F38");
                SetBrush(resources, "ToolbarBrush", "#27272E");
                SetBrush(resources, "BookmarksBarBrush", "#222228");
                SetBrush(resources, "SurfaceBrush", "#1F1F25");
                SetBrush(resources, "CardBrush", "#282830");
                SetBrush(resources, "InputBackgroundBrush", "#18181E");
                SetBrush(resources, "InputFocusBrush", "#131318");
                SetBrush(resources, "BorderBrushToken", "#3A3A46");
                SetBrush(resources, "WindowBorderBrush", isPrivateMode ? "#9333EA" : "#4C3F78");
                SetBrush(resources, "PrimaryTextBrush", "#F4F4F6");
                SetBrush(resources, "SecondaryTextBrush", "#A6A6B5");
                SetBrush(resources, "TitleBarTextBrush", "#F4F4F6");
                SetBrush(resources, "ButtonHoverBrush", "#383846");
                SetBrush(resources, "ButtonPressedBrush", "#454558");
                SetBrush(resources, "AccentBrush", isPrivateMode ? "#A855F7" : "#8B5CF6");
                SetBrush(resources, "AccentHoverBrush", isPrivateMode ? "#9333EA" : "#7C3AED");
                SetBrush(resources, "AccentSoftBrush", isPrivateMode ? "#3B2158" : "#2F2452");
                SetBrush(resources, "BannerBackgroundBrush", "#2C283B");
                SetBrush(resources, "DangerBrush", "#EF4444");
                SetBrush(resources, "SuccessBrush", "#22C55E");
                SetBrush(resources, "WarningBrush", "#F59E0B");
            }
            else
            {
                SetBrush(resources, "AppBackgroundBrush", "#FFFFFF");
                SetBrush(resources, "TitleBarBrush", "#E6E4EE");
                SetBrush(resources, "TabActiveBrush", "#FFFFFF");
                SetBrush(resources, "TabInactiveBrush", "Transparent");
                SetBrush(resources, "TabHoverBrush", "#DCD9E8");
                SetBrush(resources, "ToolbarBrush", "#FFFFFF");
                SetBrush(resources, "BookmarksBarBrush", "#F8F7FC");
                SetBrush(resources, "SurfaceBrush", "#F4F3F8");
                SetBrush(resources, "CardBrush", "#FFFFFF");
                SetBrush(resources, "InputBackgroundBrush", "#F1F0F6");
                SetBrush(resources, "InputFocusBrush", "#FFFFFF");
                SetBrush(resources, "BorderBrushToken", "#DDDCE6");
                SetBrush(resources, "WindowBorderBrush", "#7C3AED");
                SetBrush(resources, "PrimaryTextBrush", "#1E1E24");
                SetBrush(resources, "SecondaryTextBrush", "#646474");
                SetBrush(resources, "TitleBarTextBrush", "#1E1E24");
                SetBrush(resources, "ButtonHoverBrush", "#E9E5F5");
                SetBrush(resources, "ButtonPressedBrush", "#DBD4F0");
                SetBrush(resources, "AccentBrush", "#7C3AED");
                SetBrush(resources, "AccentHoverBrush", "#6D28D9");
                SetBrush(resources, "AccentSoftBrush", "#EDE9FE");
                SetBrush(resources, "BannerBackgroundBrush", "#F3EEFF");
                SetBrush(resources, "DangerBrush", "#DC2626");
                SetBrush(resources, "SuccessBrush", "#16A34A");
                SetBrush(resources, "WarningBrush", "#D97706");
            }

            if (windowHandle != IntPtr.Zero)
            {
                var useDark = isDark ? 1 : 0;
                _ = DwmSetWindowAttribute(windowHandle, DwmUseImmersiveDarkMode, ref useDark, sizeof(int));
            }
        }

        private static bool IsSystemDarkMode()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                var value = key?.GetValue("AppsUseLightTheme");
                if (value is int intValue)
                    return intValue == 0;
            }
            catch
            {
            }

            return false;
        }

        private static void SetBrush(ResourceDictionary resources, string key, string colorHex)
        {
            var color = colorHex == "Transparent"
                ? Colors.Transparent
                : (Color)ColorConverter.ConvertFromString(colorHex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}

