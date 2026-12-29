using System;
using System.Collections.Generic;
using System.IO;

namespace WPFWeb.Model
{
    public enum StartupBehavior
    {
        Homepage,
        BlankPage,
        RestoreLastSession
    }

    public enum SearchEngineKind
    {
        Google,
        Naver,
        Bing,
        DuckDuckGo
    }

    public enum AppTheme
    {
        System,
        Light,
        Dark
    }

    public enum TrackingPreventionLevel
    {
        None,
        Basic,
        Balanced,
        Strict
    }

    public sealed class BrowserSettings
    {
        public const string DefaultHomepage = "https://www.google.com";

        // 일반
        public string Homepage { get; set; } = DefaultHomepage;
        public StartupBehavior StartupBehavior { get; set; } = StartupBehavior.Homepage;
        public SearchEngineKind SearchEngine { get; set; } = SearchEngineKind.Google;
        public List<string> LastSessionUrls { get; set; } = new();

        // 모양
        public AppTheme Theme { get; set; } = AppTheme.System;
        public int DefaultZoomPercent { get; set; } = 100;
        public bool ShowHomeButton { get; set; } = true;
        public bool ShowBookmarksBar { get; set; } = true;
        public bool ShowStatusBar { get; set; } = true;

        // 개인정보 및 보안
        public TrackingPreventionLevel TrackingPrevention { get; set; } = TrackingPreventionLevel.Balanced;
        public bool EnableAutofill { get; set; } = true;
        public bool EnablePasswordAutosave { get; set; } = true;
        public bool EnableJavaScript { get; set; } = true;
        public bool EnableDevTools { get; set; } = true;
        public bool EnableContextMenus { get; set; } = true;
        public bool BlockPopups { get; set; } = false;
        public bool AskPermissionPrompts { get; set; } = true;

        // 다운로드
        public string DownloadFolder { get; set; } = string.Empty;
        public bool AskWhereToSave { get; set; } = false;

        public string GetEffectiveDownloadFolder()
        {
            if (!string.IsNullOrWhiteSpace(DownloadFolder))
                return DownloadFolder.Trim();

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");
        }

        public BrowserSettings Normalize()
        {
            if (string.IsNullOrWhiteSpace(Homepage))
                Homepage = DefaultHomepage;
            DefaultZoomPercent = Math.Clamp(DefaultZoomPercent, 50, 200);
            LastSessionUrls ??= new List<string>();
            DownloadFolder ??= string.Empty;
            return this;
        }

        public static BrowserSettings CreateDefault()
        {
            return new BrowserSettings().Normalize();
        }
    }
}

