using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows.Data;
using System.Windows.Input;
using WPFWeb.Model;
using WPFWeb.Services;

namespace WPFWeb.ViewModel
{
    public enum SidePanelMode
    {
        None,
        Bookmarks,
        History,
        Downloads
    }

    public enum SettingsSection
    {
        General,
        Appearance,
        Privacy,
        Downloads,
        Tools,
        About
    }

    public enum ClearDataTimeRange
    {
        LastHour,
        Last24Hours,
        Last7Days,
        AllTime
    }

    public sealed record OptionItem<T>(T Value, string Label);

    public sealed class MainViewModel : ViewModelBase
    {
        public event Action? GoBackRequested;
        public event Action? GoForwardRequested;
        public event Action? ReloadOrStopRequested;
        public event Action<string>? NavigationRequested;
        public event Action<string?>? NewTabRequested;
        public event Action? ThemeChanged;
        public event Action? BrowserSettingsChanged;
        public event Action<int>? DefaultZoomChanged;

        private readonly BrowserDataStore _dataStore;
        private BrowserSettings _settings;
        private bool _suppressSave;

        private BrowserTabItem? _activeTab;
        private string _addressBarText = string.Empty;
        private string _titleText = "WPF Web Browser";
        private bool _canGoBack;
        private bool _canGoForward;
        private bool _isLoading;
        private int _activeZoomPercent = 100;
        private AddressSecurityKind _securityKind = AddressSecurityKind.Blank;
        private bool _isCurrentPageBookmarked;

        private SidePanelMode _sidePanelMode = SidePanelMode.None;
        private bool _isSettingsOpen;
        private SettingsSection _selectedSettingsSection = SettingsSection.General;

        private string _bookmarkSearchQuery = string.Empty;
        private string _historySearchQuery = string.Empty;

        // 페이지 내 찾기
        private bool _isFindBarOpen;
        private string _findQuery = string.Empty;
        private string _findMatchText = string.Empty;
        private bool _findCaseSensitive;

        // 권한 / 팝업 / 토스트 배너
        private bool _hasPermissionPrompt;
        private string _permissionPromptText = string.Empty;
        private bool _hasPopupBlocked;
        private string _popupBlockedText = string.Empty;
        private string _blockedPopupUri = string.Empty;
        private string _toastMessage = string.Empty;

        // 인터넷 사용 기록 삭제 옵션
        private bool _clearCache = true;
        private bool _clearCookies = true;
        private bool _clearHistory = true;
        private bool _clearDownloads;
        private bool _clearAutofillAndPasswords;
        private ClearDataTimeRange _clearTimeRange = ClearDataTimeRange.AllTime;

        // 정보 / 진단
        private string _webViewRuntimeVersion = "확인 중...";
        private string _runtimeKindText = "Evergreen";
        private string _profileKindText = "기본 프로필";
        private string _profileFolderPath = string.Empty;

        public MainViewModel(BrowserDataStore dataStore, bool isExplicitPrivateMode)
        {
            _dataStore = dataStore;
            IsExplicitPrivateMode = isExplicitPrivateMode;
            _settings = _dataStore.LoadSettings();

            Tabs = new ObservableCollection<BrowserTabItem>();
            Bookmarks = new ObservableCollection<BookmarkItem>(_dataStore.LoadBookmarks());
            History = new ObservableCollection<HistoryItem>(_dataStore.LoadHistory());
            Downloads = new ObservableCollection<DownloadItem>();

            BookmarksView = CollectionViewSource.GetDefaultView(Bookmarks);
            BookmarksView.Filter = FilterBookmark;

            HistoryView = CollectionViewSource.GetDefaultView(History);
            HistoryView.Filter = FilterHistory;

            NavigateCommand = new ViewModelCommand(_ => ExecuteNavigate());
            GoBackCommand = new ViewModelCommand(_ => GoBackRequested?.Invoke(), _ => CanGoBack);
            GoForwardCommand = new ViewModelCommand(_ => GoForwardRequested?.Invoke(), _ => CanGoForward);
            ReloadOrStopCommand = new ViewModelCommand(_ => ReloadOrStopRequested?.Invoke());
            HomeCommand = new ViewModelCommand(_ => RequestNavigation(Homepage));
            NewTabCommand = new ViewModelCommand(param => NewTabRequested?.Invoke(param as string));
            ToggleBookmarkCommand = new ViewModelCommand(_ => ToggleCurrentPageBookmark());

            StartupBehaviorOptions = new[]
            {
                new OptionItem<StartupBehavior>(StartupBehavior.Homepage, "홈페이지 열기"),
                new OptionItem<StartupBehavior>(StartupBehavior.BlankPage, "빈 페이지 열기"),
                new OptionItem<StartupBehavior>(StartupBehavior.RestoreLastSession, "이전 세션 탭 복원")
            };

            SearchEngineOptions = new[]
            {
                new OptionItem<SearchEngineKind>(SearchEngineKind.Google, "Google"),
                new OptionItem<SearchEngineKind>(SearchEngineKind.Naver, "Naver"),
                new OptionItem<SearchEngineKind>(SearchEngineKind.Bing, "Bing"),
                new OptionItem<SearchEngineKind>(SearchEngineKind.DuckDuckGo, "DuckDuckGo")
            };

            ThemeOptions = new[]
            {
                new OptionItem<AppTheme>(AppTheme.System, "시스템 설정 따름"),
                new OptionItem<AppTheme>(AppTheme.Light, "라이트"),
                new OptionItem<AppTheme>(AppTheme.Dark, "다크")
            };

            ZoomOptions = new[] { 50, 75, 80, 90, 100, 110, 125, 150, 175, 200 }
                .Select(z => new OptionItem<int>(z, z + "%"))
                .ToArray();

            TrackingPreventionOptions = new[]
            {
                new OptionItem<TrackingPreventionLevel>(TrackingPreventionLevel.None, "끄기"),
                new OptionItem<TrackingPreventionLevel>(TrackingPreventionLevel.Basic, "기본"),
                new OptionItem<TrackingPreventionLevel>(TrackingPreventionLevel.Balanced, "균형 (권장)"),
                new OptionItem<TrackingPreventionLevel>(TrackingPreventionLevel.Strict, "엄격")
            };

            ClearTimeRangeOptions = new[]
            {
                new OptionItem<ClearDataTimeRange>(ClearDataTimeRange.LastHour, "지난 1시간"),
                new OptionItem<ClearDataTimeRange>(ClearDataTimeRange.Last24Hours, "지난 24시간"),
                new OptionItem<ClearDataTimeRange>(ClearDataTimeRange.Last7Days, "지난 7일"),
                new OptionItem<ClearDataTimeRange>(ClearDataTimeRange.AllTime, "전체 기간")
            };

            var assemblyVersion = Assembly.GetExecutingAssembly().GetName().Version;
            AppVersion = assemblyVersion != null
                ? $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}"
                : "0.2.0";
        }

        public bool IsExplicitPrivateMode { get; }
        public BrowserDataStore DataStore => _dataStore;
        public BrowserSettings Settings => _settings;

        public ObservableCollection<BrowserTabItem> Tabs { get; }
        public ObservableCollection<BookmarkItem> Bookmarks { get; }
        public ObservableCollection<HistoryItem> History { get; }
        public ObservableCollection<DownloadItem> Downloads { get; }

        public ICollectionView BookmarksView { get; }
        public ICollectionView HistoryView { get; }

        public IReadOnlyList<OptionItem<StartupBehavior>> StartupBehaviorOptions { get; }
        public IReadOnlyList<OptionItem<SearchEngineKind>> SearchEngineOptions { get; }
        public IReadOnlyList<OptionItem<AppTheme>> ThemeOptions { get; }
        public IReadOnlyList<OptionItem<int>> ZoomOptions { get; }
        public IReadOnlyList<OptionItem<TrackingPreventionLevel>> TrackingPreventionOptions { get; }
        public IReadOnlyList<OptionItem<ClearDataTimeRange>> ClearTimeRangeOptions { get; }

        public ICommand NavigateCommand { get; }
        public ICommand GoBackCommand { get; }
        public ICommand GoForwardCommand { get; }
        public ICommand ReloadOrStopCommand { get; }
        public ICommand HomeCommand { get; }
        public ICommand NewTabCommand { get; }
        public ICommand ToggleBookmarkCommand { get; }

        public BrowserTabItem? ActiveTab
        {
            get => _activeTab;
            set
            {
                if (_activeTab == value)
                    return;

                if (_activeTab != null)
                {
                    _activeTab.IsSelected = false;
                    _activeTab.PropertyChanged -= ActiveTab_PropertyChanged;
                }

                _activeTab = value;
                if (_activeTab != null)
                {
                    _activeTab.IsSelected = true;
                    _activeTab.PropertyChanged += ActiveTab_PropertyChanged;
                }

                OnPropertyChanged();
                SyncFromActiveTab();
            }
        }

        public string AddressBarText
        {
            get => _addressBarText;
            set => SetField(ref _addressBarText, value);
        }

        public string TitleText
        {
            get => _titleText;
            set => SetField(ref _titleText, value);
        }

        public bool CanGoBack
        {
            get => _canGoBack;
            private set => SetField(ref _canGoBack, value);
        }

        public bool CanGoForward
        {
            get => _canGoForward;
            private set => SetField(ref _canGoForward, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetField(ref _isLoading, value))
                {
                    OnPropertyChanged(nameof(ReloadOrStopIcon));
                    OnPropertyChanged(nameof(ReloadOrStopTooltip));
                }
            }
        }

        public string ReloadOrStopIcon => IsLoading ? "✕" : "↻";
        public string ReloadOrStopTooltip => IsLoading ? "로딩 중지 (Esc)" : "새로고침 (F5)";

        public int ActiveZoomPercent
        {
            get => _activeZoomPercent;
            private set
            {
                if (SetField(ref _activeZoomPercent, value))
                {
                    OnPropertyChanged(nameof(ShowZoomBadge));
                    OnPropertyChanged(nameof(ActiveZoomText));
                }
            }
        }

        public bool ShowZoomBadge => ActiveZoomPercent != 100;
        public string ActiveZoomText => ActiveZoomPercent + "%";

        public AddressSecurityKind SecurityKind
        {
            get => _securityKind;
            private set
            {
                if (SetField(ref _securityKind, value))
                {
                    OnPropertyChanged(nameof(SecurityIcon));
                    OnPropertyChanged(nameof(SecurityTooltip));
                    OnPropertyChanged(nameof(IsHttpsConnection));
                    OnPropertyChanged(nameof(IsInsecureHttpConnection));
                }
            }
        }

        public bool IsHttpsConnection => SecurityKind == AddressSecurityKind.Https;
        public bool IsInsecureHttpConnection => SecurityKind == AddressSecurityKind.Http;

        public string SecurityIcon => SecurityKind switch
        {
            AddressSecurityKind.Https => "🔒",
            AddressSecurityKind.Http => "⚠",
            AddressSecurityKind.Local => "💻",
            _ => "🔍"
        };

        public string SecurityTooltip => SecurityKind switch
        {
            AddressSecurityKind.Https => "보안 연결 (HTTPS)",
            AddressSecurityKind.Http => "보안되지 않은 연결 (HTTP)",
            AddressSecurityKind.Local => "로컬 주소",
            _ => "주소 입력 또는 검색"
        };

        public bool IsCurrentPageBookmarked
        {
            get => _isCurrentPageBookmarked;
            private set
            {
                if (SetField(ref _isCurrentPageBookmarked, value))
                {
                    OnPropertyChanged(nameof(BookmarkStarIcon));
                    OnPropertyChanged(nameof(BookmarkStarTooltip));
                }
            }
        }

        public string BookmarkStarIcon => IsCurrentPageBookmarked ? "★" : "☆";
        public string BookmarkStarTooltip => IsCurrentPageBookmarked ? "북마크 제거 (Ctrl+D)" : "현재 페이지 북마크 추가 (Ctrl+D)";

        // 사이드 패널
        public SidePanelMode SidePanelMode
        {
            get => _sidePanelMode;
            set
            {
                if (SetField(ref _sidePanelMode, value))
                {
                    OnPropertyChanged(nameof(IsSidePanelOpen));
                    OnPropertyChanged(nameof(IsBookmarksPanelOpen));
                    OnPropertyChanged(nameof(IsHistoryPanelOpen));
                    OnPropertyChanged(nameof(IsDownloadsPanelOpen));
                    OnPropertyChanged(nameof(SidePanelTitle));
                }
            }
        }

        public bool IsSidePanelOpen => SidePanelMode != SidePanelMode.None;
        public bool IsBookmarksPanelOpen => SidePanelMode == SidePanelMode.Bookmarks;
        public bool IsHistoryPanelOpen => SidePanelMode == SidePanelMode.History;
        public bool IsDownloadsPanelOpen => SidePanelMode == SidePanelMode.Downloads;

        public string SidePanelTitle => SidePanelMode switch
        {
            SidePanelMode.Bookmarks => "북마크",
            SidePanelMode.History => "방문 기록",
            SidePanelMode.Downloads => "다운로드",
            _ => string.Empty
        };

        // 전체 설정 화면
        public bool IsSettingsOpen
        {
            get => _isSettingsOpen;
            set => SetField(ref _isSettingsOpen, value);
        }

        public SettingsSection SelectedSettingsSection
        {
            get => _selectedSettingsSection;
            set
            {
                if (SetField(ref _selectedSettingsSection, value))
                {
                    OnPropertyChanged(nameof(IsGeneralSection));
                    OnPropertyChanged(nameof(IsAppearanceSection));
                    OnPropertyChanged(nameof(IsPrivacySection));
                    OnPropertyChanged(nameof(IsDownloadsSection));
                    OnPropertyChanged(nameof(IsToolsSection));
                    OnPropertyChanged(nameof(IsAboutSection));
                }
            }
        }

        public bool IsGeneralSection => SelectedSettingsSection == SettingsSection.General;
        public bool IsAppearanceSection => SelectedSettingsSection == SettingsSection.Appearance;
        public bool IsPrivacySection => SelectedSettingsSection == SettingsSection.Privacy;
        public bool IsDownloadsSection => SelectedSettingsSection == SettingsSection.Downloads;
        public bool IsToolsSection => SelectedSettingsSection == SettingsSection.Tools;
        public bool IsAboutSection => SelectedSettingsSection == SettingsSection.About;

        // 검색 필터
        public string BookmarkSearchQuery
        {
            get => _bookmarkSearchQuery;
            set
            {
                if (SetField(ref _bookmarkSearchQuery, value))
                    BookmarksView.Refresh();
            }
        }

        public string HistorySearchQuery
        {
            get => _historySearchQuery;
            set
            {
                if (SetField(ref _historySearchQuery, value))
                    HistoryView.Refresh();
            }
        }

        public bool HasBookmarks => Bookmarks.Count > 0;
        public bool HasHistory => History.Count > 0;
        public bool HasDownloads => Downloads.Count > 0;
        public int ActiveDownloadCount => Downloads.Count(d => d.IsInProgress);
        public bool HasActiveDownloads => ActiveDownloadCount > 0;

        // 페이지 내 찾기
        public bool IsFindBarOpen
        {
            get => _isFindBarOpen;
            set => SetField(ref _isFindBarOpen, value);
        }

        public string FindQuery
        {
            get => _findQuery;
            set => SetField(ref _findQuery, value);
        }

        public string FindMatchText
        {
            get => _findMatchText;
            set => SetField(ref _findMatchText, value);
        }

        public bool FindCaseSensitive
        {
            get => _findCaseSensitive;
            set => SetField(ref _findCaseSensitive, value);
        }

        // 배너 상태
        public bool HasPermissionPrompt
        {
            get => _hasPermissionPrompt;
            set => SetField(ref _hasPermissionPrompt, value);
        }

        public string PermissionPromptText
        {
            get => _permissionPromptText;
            set => SetField(ref _permissionPromptText, value);
        }

        public bool HasPopupBlocked
        {
            get => _hasPopupBlocked;
            set => SetField(ref _hasPopupBlocked, value);
        }

        public string PopupBlockedText
        {
            get => _popupBlockedText;
            set => SetField(ref _popupBlockedText, value);
        }

        public string BlockedPopupUri
        {
            get => _blockedPopupUri;
            set => SetField(ref _blockedPopupUri, value);
        }

        public string ToastMessage
        {
            get => _toastMessage;
            set
            {
                if (SetField(ref _toastMessage, value))
                    OnPropertyChanged(nameof(HasToast));
            }
        }

        public bool HasToast => !string.IsNullOrWhiteSpace(ToastMessage);

        // ===== 설정 바인딩 프로퍼티 =====
        public string Homepage
        {
            get => _settings.Homepage;
            set
            {
                if (_settings.Homepage == value) return;
                _settings.Homepage = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public StartupBehavior StartupBehavior
        {
            get => _settings.StartupBehavior;
            set
            {
                if (_settings.StartupBehavior == value) return;
                _settings.StartupBehavior = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public SearchEngineKind SearchEngine
        {
            get => _settings.SearchEngine;
            set
            {
                if (_settings.SearchEngine == value) return;
                _settings.SearchEngine = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SearchEnginePreview));
                SaveSettings();
            }
        }

        public string SearchEnginePreview =>
            "주소창에 검색어를 입력하면 " + SearchEngine + "에서 바로 검색합니다.";

        public AppTheme Theme
        {
            get => _settings.Theme;
            set
            {
                if (_settings.Theme == value) return;
                _settings.Theme = value;
                OnPropertyChanged();
                SaveSettings();
                ThemeChanged?.Invoke();
            }
        }

        public int DefaultZoomPercent
        {
            get => _settings.DefaultZoomPercent;
            set
            {
                var clamped = Math.Clamp(value, 50, 200);
                if (_settings.DefaultZoomPercent == clamped) return;
                _settings.DefaultZoomPercent = clamped;
                OnPropertyChanged();
                SaveSettings();
                DefaultZoomChanged?.Invoke(clamped);
            }
        }

        public bool ShowHomeButton
        {
            get => _settings.ShowHomeButton;
            set
            {
                if (_settings.ShowHomeButton == value) return;
                _settings.ShowHomeButton = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public bool ShowBookmarksBar
        {
            get => _settings.ShowBookmarksBar;
            set
            {
                if (_settings.ShowBookmarksBar == value) return;
                _settings.ShowBookmarksBar = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public bool ShowStatusBar
        {
            get => _settings.ShowStatusBar;
            set
            {
                if (_settings.ShowStatusBar == value) return;
                _settings.ShowStatusBar = value;
                OnPropertyChanged();
                SaveSettings();
                BrowserSettingsChanged?.Invoke();
            }
        }

        public TrackingPreventionLevel TrackingPrevention
        {
            get => _settings.TrackingPrevention;
            set
            {
                if (_settings.TrackingPrevention == value) return;
                _settings.TrackingPrevention = value;
                OnPropertyChanged();
                SaveSettings();
                BrowserSettingsChanged?.Invoke();
            }
        }

        public bool EnableAutofill
        {
            get => _settings.EnableAutofill;
            set
            {
                if (_settings.EnableAutofill == value) return;
                _settings.EnableAutofill = value;
                OnPropertyChanged();
                SaveSettings();
                BrowserSettingsChanged?.Invoke();
            }
        }

        public bool EnablePasswordAutosave
        {
            get => _settings.EnablePasswordAutosave;
            set
            {
                if (_settings.EnablePasswordAutosave == value) return;
                _settings.EnablePasswordAutosave = value;
                OnPropertyChanged();
                SaveSettings();
                BrowserSettingsChanged?.Invoke();
            }
        }

        public bool EnableJavaScript
        {
            get => _settings.EnableJavaScript;
            set
            {
                if (_settings.EnableJavaScript == value) return;
                _settings.EnableJavaScript = value;
                OnPropertyChanged();
                SaveSettings();
                BrowserSettingsChanged?.Invoke();
            }
        }

        public bool EnableDevTools
        {
            get => _settings.EnableDevTools;
            set
            {
                if (_settings.EnableDevTools == value) return;
                _settings.EnableDevTools = value;
                OnPropertyChanged();
                SaveSettings();
                BrowserSettingsChanged?.Invoke();
            }
        }

        public bool EnableContextMenus
        {
            get => _settings.EnableContextMenus;
            set
            {
                if (_settings.EnableContextMenus == value) return;
                _settings.EnableContextMenus = value;
                OnPropertyChanged();
                SaveSettings();
                BrowserSettingsChanged?.Invoke();
            }
        }

        public bool BlockPopups
        {
            get => _settings.BlockPopups;
            set
            {
                if (_settings.BlockPopups == value) return;
                _settings.BlockPopups = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public bool AskPermissionPrompts
        {
            get => _settings.AskPermissionPrompts;
            set
            {
                if (_settings.AskPermissionPrompts == value) return;
                _settings.AskPermissionPrompts = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public string DownloadFolder
        {
            get => _settings.DownloadFolder;
            set
            {
                if (_settings.DownloadFolder == value) return;
                _settings.DownloadFolder = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EffectiveDownloadFolder));
                SaveSettings();
                BrowserSettingsChanged?.Invoke();
            }
        }

        public string EffectiveDownloadFolder => _settings.GetEffectiveDownloadFolder();

        public bool AskWhereToSave
        {
            get => _settings.AskWhereToSave;
            set
            {
                if (_settings.AskWhereToSave == value) return;
                _settings.AskWhereToSave = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        // 인터넷 사용 기록 삭제 옵션
        public bool ClearCache { get => _clearCache; set => SetField(ref _clearCache, value); }
        public bool ClearCookies { get => _clearCookies; set => SetField(ref _clearCookies, value); }
        public bool ClearHistory { get => _clearHistory; set => SetField(ref _clearHistory, value); }
        public bool ClearDownloads { get => _clearDownloads; set => SetField(ref _clearDownloads, value); }
        public bool ClearAutofillAndPasswords { get => _clearAutofillAndPasswords; set => SetField(ref _clearAutofillAndPasswords, value); }
        public ClearDataTimeRange ClearTimeRange { get => _clearTimeRange; set => SetField(ref _clearTimeRange, value); }

        // 정보 / 진단
        public string AppVersion { get; }
        public string DataFolderPath => _dataStore.RootDirectory;

        public string WebViewRuntimeVersion
        {
            get => _webViewRuntimeVersion;
            set => SetField(ref _webViewRuntimeVersion, value);
        }

        public string RuntimeKindText
        {
            get => _runtimeKindText;
            set => SetField(ref _runtimeKindText, value);
        }

        public string ProfileKindText
        {
            get => _profileKindText;
            set => SetField(ref _profileKindText, value);
        }

        public string ProfileFolderPath
        {
            get => _profileFolderPath;
            set => SetField(ref _profileFolderPath, value);
        }

        public IReadOnlyList<string> GetStartupUrls(string? commandLineUrl)
        {
            if (NavigationAddress.TryNormalize(commandLineUrl, out var cliUrl))
                return new[] { cliUrl };

            if (IsExplicitPrivateMode)
                return new[] { GetEffectiveHomepage() };

            switch (_settings.StartupBehavior)
            {
                case StartupBehavior.BlankPage:
                    return new[] { "about:blank" };

                case StartupBehavior.RestoreLastSession:
                    var restored = _settings.LastSessionUrls
                        .Where(u => NavigationAddress.TryNormalize(u, out _))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(15)
                        .ToList();
                    if (restored.Count > 0)
                        return restored;
                    return new[] { GetEffectiveHomepage() };

                default:
                    return new[] { GetEffectiveHomepage() };
            }
        }

        public string GetEffectiveHomepage()
        {
            return NavigationAddress.TryNormalize(_settings.Homepage, out var normalized)
                ? normalized
                : BrowserSettings.DefaultHomepage;
        }

        public void SaveLastSessionUrls(IEnumerable<string> urls)
        {
            if (IsExplicitPrivateMode)
                return;

            var valid = urls
                .Where(u => !string.IsNullOrWhiteSpace(u) && !u.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                .Take(15)
                .ToList();

            _settings.LastSessionUrls = valid;
            SaveSettings();
        }

        public void ToggleSidePanel(SidePanelMode mode)
        {
            SidePanelMode = SidePanelMode == mode ? SidePanelMode.None : mode;
        }

        public void SyncFromActiveTab()
        {
            if (_activeTab == null)
            {
                TitleText = IsExplicitPrivateMode ? "WPF Web Browser (프라이빗)" : "WPF Web Browser";
                AddressBarText = string.Empty;
                CanGoBack = false;
                CanGoForward = false;
                IsLoading = false;
                ActiveZoomPercent = DefaultZoomPercent;
                SecurityKind = AddressSecurityKind.Blank;
                IsCurrentPageBookmarked = false;
            }
            else
            {
                var baseTitle = string.IsNullOrWhiteSpace(_activeTab.Title) ? "WPF Web Browser" : _activeTab.Title;
                TitleText = IsExplicitPrivateMode ? baseTitle + " - 프라이빗" : baseTitle;
                AddressBarText = _activeTab.Url;
                CanGoBack = _activeTab.CanGoBack;
                CanGoForward = _activeTab.CanGoForward;
                IsLoading = _activeTab.IsLoading;
                ActiveZoomPercent = _activeTab.ZoomPercent;
                SecurityKind = _activeTab.SecurityKind;
                UpdateBookmarkState();
            }

            CommandManager.InvalidateRequerySuggested();
        }

        public bool ToggleCurrentPageBookmark()
        {
            if (_activeTab == null || string.IsNullOrWhiteSpace(_activeTab.Url)
                || _activeTab.Url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var existing = Bookmarks.FirstOrDefault(b =>
                b.Url.Equals(_activeTab.Url, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                Bookmarks.Remove(existing);
                PersistBookmarks();
                UpdateBookmarkState();
                return false;
            }

            Bookmarks.Insert(0, new BookmarkItem
            {
                Title = string.IsNullOrWhiteSpace(_activeTab.Title) ? _activeTab.Url : _activeTab.Title,
                Url = _activeTab.Url,
                CreatedAt = DateTimeOffset.Now
            });
            PersistBookmarks();
            UpdateBookmarkState();
            return true;
        }

        public void RemoveBookmark(BookmarkItem item)
        {
            if (Bookmarks.Remove(item))
            {
                PersistBookmarks();
                UpdateBookmarkState();
            }
        }

        public void RecordHistory(string url, string title)
        {
            if (IsExplicitPrivateMode)
                return;

            if (string.IsNullOrWhiteSpace(url) || url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                return;

            if (History.Count > 0 && History[0].Url.Equals(url, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(title) && History[0].Title != title)
                {
                    History[0].Title = title;
                    History[0].VisitedAt = DateTimeOffset.Now;
                    HistoryView.Refresh();
                    PersistHistory();
                }
                return;
            }

            History.Insert(0, new HistoryItem
            {
                Url = url,
                Title = string.IsNullOrWhiteSpace(title) ? url : title,
                VisitedAt = DateTimeOffset.Now
            });

            while (History.Count > 500)
                History.RemoveAt(History.Count - 1);

            PersistHistory();
        }

        public void RemoveHistoryItem(HistoryItem item)
        {
            if (History.Remove(item))
                PersistHistory();
        }

        public void ClearLocalHistory(DateTimeOffset? since = null)
        {
            if (since == null)
            {
                History.Clear();
            }
            else
            {
                for (var i = History.Count - 1; i >= 0; i--)
                {
                    if (History[i].VisitedAt >= since.Value)
                        History.RemoveAt(i);
                }
            }

            PersistHistory();
        }

        public void AddDownload(DownloadItem item)
        {
            Downloads.Insert(0, item);
            NotifyDownloadCounters();
        }

        public void ClearCompletedDownloads()
        {
            for (var i = Downloads.Count - 1; i >= 0; i--)
            {
                if (Downloads[i].IsCompletedOrStopped)
                    Downloads.RemoveAt(i);
            }
            NotifyDownloadCounters();
        }

        public void NotifyDownloadCounters()
        {
            OnPropertyChanged(nameof(HasDownloads));
            OnPropertyChanged(nameof(ActiveDownloadCount));
            OnPropertyChanged(nameof(HasActiveDownloads));
        }

        public void ResetSettingsToDefaults()
        {
            _suppressSave = true;
            try
            {
                var preservedSession = _settings.LastSessionUrls;
                _settings = BrowserSettings.CreateDefault();
                _settings.LastSessionUrls = preservedSession;
            }
            finally
            {
                _suppressSave = false;
            }

            SaveSettings();
            OnPropertyChanged(string.Empty);
            ThemeChanged?.Invoke();
            BrowserSettingsChanged?.Invoke();
            DefaultZoomChanged?.Invoke(_settings.DefaultZoomPercent);
        }

        public void RequestNavigation(string? input)
        {
            if (!NavigationAddress.ResolveInput(input, SearchEngine, out var url))
                return;

            AddressBarText = url;
            NavigationRequested?.Invoke(url);
        }

        private void ExecuteNavigate()
        {
            RequestNavigation(AddressBarText);
        }

        private void ActiveTab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_activeTab == null)
                return;

            switch (e.PropertyName)
            {
                case nameof(BrowserTabItem.Title):
                    var baseTitle = string.IsNullOrWhiteSpace(_activeTab.Title) ? "WPF Web Browser" : _activeTab.Title;
                    TitleText = IsExplicitPrivateMode ? baseTitle + " - 프라이빗" : baseTitle;
                    break;
                case nameof(BrowserTabItem.Url):
                    AddressBarText = _activeTab.Url;
                    SecurityKind = _activeTab.SecurityKind;
                    UpdateBookmarkState();
                    break;
                case nameof(BrowserTabItem.CanGoBack):
                    CanGoBack = _activeTab.CanGoBack;
                    CommandManager.InvalidateRequerySuggested();
                    break;
                case nameof(BrowserTabItem.CanGoForward):
                    CanGoForward = _activeTab.CanGoForward;
                    CommandManager.InvalidateRequerySuggested();
                    break;
                case nameof(BrowserTabItem.IsLoading):
                    IsLoading = _activeTab.IsLoading;
                    break;
                case nameof(BrowserTabItem.ZoomPercent):
                    ActiveZoomPercent = _activeTab.ZoomPercent;
                    break;
                case nameof(BrowserTabItem.SecurityKind):
                    SecurityKind = _activeTab.SecurityKind;
                    break;
            }
        }

        private void UpdateBookmarkState()
        {
            if (_activeTab == null || string.IsNullOrWhiteSpace(_activeTab.Url))
            {
                IsCurrentPageBookmarked = false;
                return;
            }

            IsCurrentPageBookmarked = Bookmarks.Any(b =>
                b.Url.Equals(_activeTab.Url, StringComparison.OrdinalIgnoreCase));
        }

        private bool FilterBookmark(object obj)
        {
            if (obj is not BookmarkItem item)
                return false;
            if (string.IsNullOrWhiteSpace(BookmarkSearchQuery))
                return true;

            var q = BookmarkSearchQuery.Trim();
            return item.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Url.Contains(q, StringComparison.OrdinalIgnoreCase);
        }

        private bool FilterHistory(object obj)
        {
            if (obj is not HistoryItem item)
                return false;
            if (string.IsNullOrWhiteSpace(HistorySearchQuery))
                return true;

            var q = HistorySearchQuery.Trim();
            return item.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Url.Contains(q, StringComparison.OrdinalIgnoreCase);
        }

        private void PersistBookmarks()
        {
            _dataStore.SaveBookmarks(Bookmarks);
            OnPropertyChanged(nameof(HasBookmarks));
            BookmarksView.Refresh();
        }

        private void PersistHistory()
        {
            _dataStore.SaveHistory(History);
            OnPropertyChanged(nameof(HasHistory));
            HistoryView.Refresh();
        }

        private void SaveSettings()
        {
            if (_suppressSave)
                return;

            _dataStore.SaveSettings(_settings);
        }
    }
}
