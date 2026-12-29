using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using WPFWeb.Model;
using WPFWeb.Services;
using WPFWeb.ViewModel;

namespace WPFWeb.View
{
    public partial class MainView : Window
    {
        private const int DwmWindowCornerPreference = 33;
        private const int DwmWindowCornerDoNotRound = 1;
        private const int DwmWindowCornerRound = 2;
        private const int GwlStyle = -16;
        private const int GwlExStyle = -20;
        private const long WsCaption = 0x00C00000L;
        private const long WsThickFrame = 0x00040000L;
        private const long WsMinimizeBox = 0x00020000L;
        private const long WsMaximizeBox = 0x00010000L;
        private const long WsSysMenu = 0x00080000L;
        private const long WsMaximize = 0x01000000L;
        private const long WsExDlgModalFrame = 0x00000001L;
        private const long WsExWindowEdge = 0x00000100L;
        private const long WsExClientEdge = 0x00000200L;
        private const long WsExStaticEdge = 0x00020000L;
        private const int WmGetMinMaxInfo = 0x0024;
        private const int WmNcCalcSize = 0x0083;
        private const uint MonitorDefaultToNearest = 2;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpFrameChanged = 0x0020;
        private const uint SwpShowWindow = 0x0040;
        private static readonly IntPtr HwndTop = IntPtr.Zero;
        private static readonly Guid ClsidTaskbarList = new("56FDF344-FD6D-11D0-958A-006097C9A090");

        private readonly string? _commandLineUrl;
        private readonly bool _isExplicitPrivateMode;
        private readonly BrowserDataStore _dataStore;
        private readonly MainViewModel _viewModel;
        private readonly Stack<string> _closedTabUrls = new();
        private readonly DispatcherTimer _toastTimer;

        private BrowserSession? _session;
        private CoreWebView2Environment? _environment;
        private (CoreWebView2PermissionRequestedEventArgs Args, CoreWebView2Deferral Deferral)? _pendingPermission;
        private bool _isFullScreen;
        private int _closed;
        private int _released;
        private WindowState _restoreState;
        private Win32Rect _restoreRect;
        private bool _hasRestoreRect;
        private double _restoreLeft;
        private double _restoreTop;
        private double _restoreWidth;
        private double _restoreHeight;
        private long _restoreStyle;
        private long _restoreExStyle;
        private bool _hasRestoreStyle;
        private WindowChrome? _restoreWindowChrome;
        private Thickness _restoreBorderThickness = new(1.5);
        private ResizeMode _restoreResizeMode = ResizeMode.CanResizeWithGrip;
        private IntPtr _windowHandle;

        public MainView()
            : this(null, false)
        {
        }

        public MainView(string? initialUrl, bool isPrivateMode = false)
        {
            InitializeComponent();
            _commandLineUrl = initialUrl;
            _isExplicitPrivateMode = isPrivateMode;
            _dataStore = new BrowserDataStore();
            _viewModel = new MainViewModel(_dataStore, isPrivateMode);
            DataContext = _viewModel;

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                _viewModel.ToastMessage = string.Empty;
            };

            WireViewModelEvents();
            WireChildViewEvents();

            ThemeManager.Apply(Application.Current.Resources, _viewModel.Theme, _isExplicitPrivateMode, IntPtr.Zero);

            Loaded += OnLoaded;
            Closed += OnClosed;
            SourceInitialized += OnSourceInitialized;
            StateChanged += OnWindowStateChanged;
            Activated += OnWindowActivated;
        }

        private void WireViewModelEvents()
        {
            _viewModel.GoBackRequested += OnGoBack;
            _viewModel.GoForwardRequested += OnGoForward;
            _viewModel.ReloadOrStopRequested += OnReloadOrStop;
            _viewModel.NavigationRequested += OnNavigationRequested;
            _viewModel.NewTabRequested += url => _ = OpenNewTabAsync(url, selectTab: true);
            _viewModel.ThemeChanged += ApplyThemeEverywhere;
            _viewModel.BrowserSettingsChanged += ApplyWebViewSettingsToAllTabs;
            _viewModel.DefaultZoomChanged += ApplyDefaultZoomToAllTabs;
        }

        private void WireChildViewEvents()
        {
            settingsView.CloseRequested += CloseSettings;
            settingsView.SetCurrentPageAsHomepageRequested += SetCurrentPageAsHomepage;
            settingsView.GoHomeRequested += () =>
            {
                CloseSettings();
                _viewModel.HomeCommand.Execute(null);
            };
            settingsView.OpenPrivateWindowRequested += LaunchPrivateWindow;
            settingsView.ClearBrowsingDataRequested += () => _ = ClearBrowsingDataAsync();
            settingsView.NavigateRequested += (url, newTab) =>
            {
                CloseSettings();
                if (newTab)
                    _ = OpenNewTabAsync(url, selectTab: true);
                else
                    _viewModel.RequestNavigation(url);
            };
            settingsView.RemoveHistoryRequested += item => _viewModel.RemoveHistoryItem(item);
            settingsView.ClearAllHistoryRequested += () =>
            {
                _viewModel.ClearLocalHistory();
                ShowToast("방문 기록을 모두 비웠습니다.");
            };
            settingsView.BrowseDownloadFolderRequested += BrowseDownloadFolder;
            settingsView.ResetDownloadFolderRequested += () =>
            {
                _viewModel.DownloadFolder = string.Empty;
                ShowToast("기본 다운로드 폴더로 복원했습니다.");
            };
            settingsView.OpenDownloadFolderRequested += OpenDownloadFolder;
            settingsView.OpenDownloadsPanelRequested += ToggleDownloadDialog;
            settingsView.PrintRequested += PrintActiveTab;
            settingsView.SavePdfRequested += () => _ = SaveActiveTabAsPdfAsync();
            settingsView.CaptureScreenshotRequested += () => _ = CaptureActiveTabAsync();
            settingsView.OpenDevToolsRequested += OpenDevTools;
            settingsView.OpenFindBarRequested += () =>
            {
                CloseSettings();
                OpenFindBar();
            };
            settingsView.OpenProfileFolderRequested += () => OpenDirectoryInExplorer(_viewModel.ProfileFolderPath);
            settingsView.OpenDataFolderRequested += () => OpenDirectoryInExplorer(_dataStore.RootDirectory);
            settingsView.OpenLogFileRequested += OpenLogFile;
            settingsView.ResetAllSettingsRequested += ResetAllSettings;

            sidePanelView.CloseRequested += () => _viewModel.IsBookmarksPanelOpen = false;
            sidePanelView.NavigateRequested += (url, newTab) =>
            {
                CloseSettings();
                if (newTab)
                    _ = OpenNewTabAsync(url, selectTab: true);
                else
                    _viewModel.RequestNavigation(url);
            };
            sidePanelView.AddCurrentBookmarkRequested += ToggleBookmarkWithToast;
            sidePanelView.RemoveBookmarkRequested += item => _viewModel.RemoveBookmark(item);
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;
            try
            {
                await StartBrowserAsync();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (Volatile.Read(ref _closed) == 0)
                    ShowBrowserError(ex);
            }
        }

        private async Task StartBrowserAsync()
        {
            var bundledRuntime = WebView2RuntimeLocator.Find(AppContext.BaseDirectory);
            _viewModel.RuntimeKindText = bundledRuntime != null ? "Bundled Fixed Runtime" : "Evergreen Runtime";

            _session = _isExplicitPrivateMode
                ? BrowserSession.OpenPrivateDefault()
                : BrowserSession.OpenDefault();

            try
            {
                _environment = await WebViewEnvironmentBootstrap.CreateAsync(_session);
            }
            catch (Exception ex) when (_session.Kind == BrowserProfileKind.Shared && ex is not OutOfMemoryException)
            {
                BrowserLog.Write("Shared profile busy; starting a private profile. " + ex.Message);
                var failed = _session;
                _session = BrowserSession.OpenPrivateDefault();
                failed.Dispose();
                _environment = await WebViewEnvironmentBootstrap.CreateAsync(_session);
            }

            if (Volatile.Read(ref _closed) != 0)
                return;

            _viewModel.WebViewRuntimeVersion = _environment.BrowserVersionString;
            _viewModel.ProfileFolderPath = _session.UserDataFolder;
            _viewModel.ProfileKindText = _isExplicitPrivateMode
                ? "프라이빗 모드 (종료 시 자동 삭제)"
                : _session.Kind == BrowserProfileKind.Shared
                    ? "기본 공유 프로필"
                    : "분리 프로필 (다중 창 인스턴스)";

            var startupUrls = _viewModel.GetStartupUrls(_commandLineUrl);
            for (var i = 0; i < startupUrls.Count; i++)
            {
                await OpenNewTabAsync(startupUrls[i], selectTab: i == 0);
            }
        }

        private async Task<BrowserTabItem?> OpenNewTabAsync(
            string? initialUrl,
            bool selectTab,
            CoreWebView2NewWindowRequestedEventArgs? newWindowArgs = null,
            CoreWebView2Deferral? newWindowDeferral = null)
        {
            if (_environment == null || Volatile.Read(ref _closed) != 0)
            {
                newWindowDeferral?.Complete();
                return null;
            }

            var targetUrl = newWindowArgs != null
                ? null
                : (NavigationAddress.ResolveInput(initialUrl, _viewModel.SearchEngine, out var resolved)
                    ? resolved
                    : _viewModel.GetEffectiveHomepage());

            var webView = new WebView2
            {
                DefaultBackgroundColor = ThemeManager.GetWebViewBackgroundColor(_viewModel.Theme),
                Visibility = Visibility.Collapsed
            };

            var tab = new BrowserTabItem(webView, targetUrl);
            _viewModel.Tabs.Add(tab);
            tabHostGrid.Children.Add(webView);

            if (selectTab || _viewModel.ActiveTab == null)
                SelectTab(tab);

            try
            {
                CoreWebView2ControllerOptions? controllerOptions = null;
                if (_isExplicitPrivateMode)
                {
                    try
                    {
                        controllerOptions = _environment.CreateCoreWebView2ControllerOptions();
                        controllerOptions.IsInPrivateModeEnabled = true;
                    }
                    catch (Exception ex) when (ex is NotImplementedException or COMException)
                    {
                        controllerOptions = null;
                    }
                }

                if (controllerOptions != null)
                    await webView.EnsureCoreWebView2Async(_environment, controllerOptions);
                else
                    await webView.EnsureCoreWebView2Async(_environment);

                if (Volatile.Read(ref _closed) != 0 || tab.IsDisposed || webView.CoreWebView2 == null)
                {
                    newWindowDeferral?.Complete();
                    return tab;
                }

                AttachTabWebViewEvents(tab);
                ApplySettingsToTab(tab);
                ApplyZoomToTab(tab, _viewModel.DefaultZoomPercent);
                tab.IsReady = true;

                if (newWindowArgs != null)
                {
                    newWindowArgs.NewWindow = webView.CoreWebView2;
                    newWindowDeferral?.Complete();
                }
                else if (!string.IsNullOrWhiteSpace(tab.PendingInitialUrl))
                {
                    var navUrl = tab.PendingInitialUrl;
                    tab.PendingInitialUrl = null;
                    NavigateTab(tab, navUrl);
                }

                return tab;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                newWindowDeferral?.Complete();
                if (Volatile.Read(ref _closed) == 0 && !tab.IsDisposed)
                {
                    BrowserLog.Write("Tab init error: " + ex.Message);
                    if (_viewModel.Tabs.Count <= 1)
                        ShowBrowserError(ex);
                    else
                        ShowToast("새 탭을 초기화하지 못했습니다.");
                }
                return null;
            }
        }

        private void AttachTabWebViewEvents(BrowserTabItem tab)
        {
            var wv = tab.WebView;
            var core = wv.CoreWebView2;
            if (core == null)
                return;

            wv.NavigationStarting += (_, _) =>
            {
                tab.IsLoading = true;
            };

            wv.NavigationCompleted += (_, _) =>
            {
                tab.IsLoading = false;
                var currentUrl = wv.Source?.ToString() ?? string.Empty;
                tab.Url = currentUrl;
                tab.CanGoBack = wv.CanGoBack;
                tab.CanGoForward = wv.CanGoForward;
                var docTitle = core.DocumentTitle;
                tab.Title = string.IsNullOrWhiteSpace(docTitle) ? currentUrl : docTitle;

                _viewModel.RecordHistory(currentUrl, tab.Title);

                if (tab == _viewModel.ActiveTab
                    && tab.MoveFocusToPage
                    && !_viewModel.IsSettingsOpen
                    && browserError.Visibility != Visibility.Visible)
                {
                    Dispatcher.BeginInvoke(() => FocusPage(tab), DispatcherPriority.Input);
                }
            };

            wv.ZoomFactorChanged += (_, _) =>
            {
                tab.ZoomPercent = (int)Math.Round(wv.ZoomFactor * 100.0);
            };

            core.HistoryChanged += (_, _) =>
            {
                tab.CanGoBack = wv.CanGoBack;
                tab.CanGoForward = wv.CanGoForward;
                var currentUrl = wv.Source?.ToString();
                if (!string.IsNullOrEmpty(currentUrl))
                    tab.Url = currentUrl;
            };

            core.DocumentTitleChanged += (_, _) =>
            {
                var docTitle = core.DocumentTitle;
                if (!string.IsNullOrWhiteSpace(docTitle))
                    tab.Title = docTitle;
            };

            core.IsDocumentPlayingAudioChanged += (_, _) =>
            {
                tab.IsPlayingAudio = core.IsDocumentPlayingAudio;
            };

            core.IsMutedChanged += (_, _) =>
            {
                tab.IsMuted = core.IsMuted;
            };

            core.ContainsFullScreenElementChanged += (_, _) =>
            {
                if (tab == _viewModel.ActiveTab)
                    SetFullScreen(core.ContainsFullScreenElement);
            };

            core.FaviconChanged += (_, _) =>
            {
                _ = LoadFaviconAsync(tab, core);
            };

            core.DownloadStarting += WebView_DownloadStarting;

            try
            {
                core.DefaultDownloadDialogCornerAlignment = CoreWebView2DefaultDownloadDialogCornerAlignment.TopRight;
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException)
            {
            }

            core.NewWindowRequested += (_, e) =>
            {
                if (_viewModel.BlockPopups && !e.IsUserInitiated)
                {
                    e.Handled = true;
                    _viewModel.BlockedPopupUri = e.Uri ?? string.Empty;
                    _viewModel.PopupBlockedText = "팝업이 차단되었습니다: " + _viewModel.BlockedPopupUri;
                    _viewModel.HasPopupBlocked = true;
                    return;
                }

                e.Handled = true;
                var deferral = e.GetDeferral();
                _ = OpenNewTabAsync(null, selectTab: true, newWindowArgs: e, newWindowDeferral: deferral);
            };

            core.PermissionRequested += (_, e) =>
            {
                if (!_viewModel.AskPermissionPrompts)
                    return;

                CompletePendingPermission(CoreWebView2PermissionState.Default);

                var deferral = e.GetDeferral();
                _pendingPermission = (e, deferral);

                var host = TryGetHost(e.Uri);
                var kindLabel = GetPermissionLabel(e.PermissionKind);
                _viewModel.PermissionPromptText = $"'{host}' 사이트에서 [{kindLabel}] 권한을 요청합니다.";
                _viewModel.HasPermissionPrompt = true;
            };

            core.ProcessFailed += (_, e) =>
            {
                BrowserLog.Write("ProcessFailed " + e.ProcessFailedKind);
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                    or CoreWebView2ProcessFailedKind.FrameRenderProcessExited)
                {
                    try { wv.Reload(); } catch (InvalidOperationException) { }
                    return;
                }

                ShowBrowserError("브라우저 프로세스가 중지되었습니다 (" + e.ProcessFailedKind + "). 창을 닫고 다시 열어주세요.");
            };

            try
            {
                core.Find.MatchCountChanged += (_, _) => UpdateFindStatus(tab);
                core.Find.ActiveMatchIndexChanged += (_, _) => UpdateFindStatus(tab);
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException)
            {
            }
        }

        private async Task LoadFaviconAsync(BrowserTabItem tab, CoreWebView2 core)
        {
            try
            {
                using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (stream == null || stream.Length == 0 || tab.IsDisposed)
                    return;

                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory);
                memory.Position = 0;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = memory;
                bitmap.EndInit();
                bitmap.Freeze();

                tab.Favicon = bitmap;
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException or IOException or NotSupportedException)
            {
            }
        }

        private void SelectTab(BrowserTabItem tab)
        {
            if (!_viewModel.Tabs.Contains(tab))
                return;

            CloseSettings();
            if (_viewModel.IsFindBarOpen)
                StopFindInActiveTab();

            _viewModel.ActiveTab = tab;
            UpdateTabVisibility();

            if (_viewModel.IsFindBarOpen && !string.IsNullOrEmpty(_viewModel.FindQuery))
                _ = StartFindInActiveTabAsync();
        }

        private void UpdateTabVisibility()
        {
            var hideWebViews = _viewModel.IsSettingsOpen || browserError.Visibility == Visibility.Visible;
            tabHostGrid.Visibility = hideWebViews ? Visibility.Hidden : Visibility.Visible;

            foreach (var item in _viewModel.Tabs)
            {
                item.WebView.Visibility = !hideWebViews && item == _viewModel.ActiveTab
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void CloseTab(BrowserTabItem tab)
        {
            var index = _viewModel.Tabs.IndexOf(tab);
            if (index < 0)
                return;

            if (!string.IsNullOrWhiteSpace(tab.Url) && !tab.Url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                _closedTabUrls.Push(tab.Url);

            var wasActive = tab == _viewModel.ActiveTab;
            _viewModel.Tabs.RemoveAt(index);
            DisposeTab(tab);

            if (_viewModel.Tabs.Count == 0)
            {
                Close();
                return;
            }

            if (wasActive)
            {
                var nextIndex = Math.Min(index, _viewModel.Tabs.Count - 1);
                SelectTab(_viewModel.Tabs[nextIndex]);
            }
        }

        private void DisposeTab(BrowserTabItem tab)
        {
            if (tab.IsDisposed)
                return;

            tab.IsDisposed = true;
            tabHostGrid.Children.Remove(tab.WebView);
            try
            {
                tab.WebView.Dispose();
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void ReopenClosedTab()
        {
            if (_closedTabUrls.Count == 0)
            {
                ShowToast("다시 열 닫힌 탭이 없습니다.");
                return;
            }

            var url = _closedTabUrls.Pop();
            _ = OpenNewTabAsync(url, selectTab: true);
        }

        private void SwitchTabRelative(int delta)
        {
            if (_viewModel.Tabs.Count <= 1 || _viewModel.ActiveTab == null)
                return;

            var index = _viewModel.Tabs.IndexOf(_viewModel.ActiveTab);
            var next = (index + delta + _viewModel.Tabs.Count) % _viewModel.Tabs.Count;
            SelectTab(_viewModel.Tabs[next]);
        }

        private void OnNavigationRequested(string url)
        {
            CloseSettings();
            var tab = _viewModel.ActiveTab;
            if (tab == null)
            {
                _ = OpenNewTabAsync(url, selectTab: true);
                return;
            }

            tab.MoveFocusToPage = true;
            NavigateTab(tab, url);
        }

        private void NavigateTab(BrowserTabItem tab, string url)
        {
            if (Volatile.Read(ref _closed) != 0 || tab.IsDisposed)
                return;

            if (!NavigationAddress.ResolveInput(url, _viewModel.SearchEngine, out var normalized))
                return;

            if (!tab.IsReady || tab.WebView.CoreWebView2 == null)
            {
                tab.PendingInitialUrl = normalized;
                return;
            }

            tab.WebView.CoreWebView2.Navigate(normalized);
        }

        private void OnGoBack()
        {
            CloseSettings();
            var tab = _viewModel.ActiveTab;
            if (tab is { IsReady: true } && tab.WebView.CanGoBack)
                tab.WebView.GoBack();
        }

        private void OnGoForward()
        {
            CloseSettings();
            var tab = _viewModel.ActiveTab;
            if (tab is { IsReady: true } && tab.WebView.CanGoForward)
                tab.WebView.GoForward();
        }

        private void OnReloadOrStop()
        {
            CloseSettings();
            var tab = _viewModel.ActiveTab;
            if (tab is not { IsReady: true } || tab.WebView.CoreWebView2 == null)
                return;

            if (tab.IsLoading)
                tab.WebView.CoreWebView2.Stop();
            else
                tab.WebView.Reload();
        }

        // ===== 설정 적용 =====
        private void ApplyThemeEverywhere()
        {
            ThemeManager.Apply(Application.Current.Resources, _viewModel.Theme, _isExplicitPrivateMode, _windowHandle);
            var bg = ThemeManager.GetWebViewBackgroundColor(_viewModel.Theme);
            foreach (var tab in _viewModel.Tabs)
            {
                tab.WebView.DefaultBackgroundColor = bg;
                ApplyProfileSettings(tab);
            }
        }

        private void ApplyWebViewSettingsToAllTabs()
        {
            foreach (var tab in _viewModel.Tabs)
                ApplySettingsToTab(tab);
        }

        private void ApplyDefaultZoomToAllTabs(int zoomPercent)
        {
            foreach (var tab in _viewModel.Tabs)
                ApplyZoomToTab(tab, zoomPercent);
        }

        private void ApplySettingsToTab(BrowserTabItem tab)
        {
            var core = tab.WebView.CoreWebView2;
            if (core == null)
                return;

            try
            {
                var settings = core.Settings;
                settings.IsStatusBarEnabled = _viewModel.ShowStatusBar;
                settings.IsScriptEnabled = _viewModel.EnableJavaScript;
                settings.AreDevToolsEnabled = _viewModel.EnableDevTools;
                settings.AreDefaultContextMenusEnabled = _viewModel.EnableContextMenus;
                settings.IsGeneralAutofillEnabled = _viewModel.EnableAutofill;
                settings.IsPasswordAutosaveEnabled = _viewModel.EnablePasswordAutosave;
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException)
            {
            }

            ApplyProfileSettings(tab);
        }

        private void ApplyProfileSettings(BrowserTabItem tab)
        {
            var core = tab.WebView.CoreWebView2;
            if (core?.Profile == null)
                return;

            var profile = core.Profile;
            try
            {
                profile.PreferredColorScheme = _isExplicitPrivateMode
                    ? CoreWebView2PreferredColorScheme.Dark
                    : ThemeManager.ToWebViewColorScheme(_viewModel.Theme);
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException) { }

            try
            {
                profile.PreferredTrackingPreventionLevel = _viewModel.TrackingPrevention switch
                {
                    TrackingPreventionLevel.None => CoreWebView2TrackingPreventionLevel.None,
                    TrackingPreventionLevel.Basic => CoreWebView2TrackingPreventionLevel.Basic,
                    TrackingPreventionLevel.Strict => CoreWebView2TrackingPreventionLevel.Strict,
                    _ => CoreWebView2TrackingPreventionLevel.Balanced
                };
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException) { }

            try
            {
                profile.IsGeneralAutofillEnabled = _viewModel.EnableAutofill;
                profile.IsPasswordAutosaveEnabled = _viewModel.EnablePasswordAutosave;
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException) { }

            try
            {
                var downloadFolder = _viewModel.EffectiveDownloadFolder;
                Directory.CreateDirectory(downloadFolder);
                profile.DefaultDownloadFolderPath = downloadFolder;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotImplementedException or COMException) { }
        }

        private static void ApplyZoomToTab(BrowserTabItem tab, int zoomPercent)
        {
            var clamped = Math.Clamp(zoomPercent, 25, 500);
            tab.ZoomPercent = clamped;
            if (tab.WebView.CoreWebView2 != null)
                tab.WebView.ZoomFactor = clamped / 100.0;
        }

        private void AdjustActiveTabZoom(int deltaPercent)
        {
            var tab = _viewModel.ActiveTab;
            if (tab == null)
                return;

            ApplyZoomToTab(tab, tab.ZoomPercent + deltaPercent);
        }

        private void ResetActiveTabZoom()
        {
            var tab = _viewModel.ActiveTab;
            if (tab == null)
                return;

            ApplyZoomToTab(tab, _viewModel.DefaultZoomPercent);
        }

        // ===== 다운로드 처리 (WebView2 기본 다운로드 팝업 사용 + 매번 저장 위치 선택) =====
        private void WebView_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
        {
            var folder = _viewModel.EffectiveDownloadFolder;
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                Directory.CreateDirectory(folder);
            }

            var suggestedName = !string.IsNullOrWhiteSpace(e.ResultFilePath)
                ? Path.GetFileName(e.ResultFilePath)
                : "download";

            var deferral = e.GetDeferral();
            try
            {
                var ext = Path.GetExtension(suggestedName);
                var dialog = new SaveFileDialog
                {
                    InitialDirectory = folder,
                    FileName = suggestedName,
                    DefaultExt = ext,
                    Filter = string.IsNullOrEmpty(ext)
                        ? "모든 파일 (*.*)|*.*"
                        : $"{ext.TrimStart('.').ToUpperInvariant()} 파일 (*{ext})|*{ext}|모든 파일 (*.*)|*.*",
                    Title = "다운로드 파일 저장 위치 선택"
                };

                if (dialog.ShowDialog(this) == true)
                {
                    e.ResultFilePath = dialog.FileName;
                }
                else
                {
                    e.Cancel = true;
                }
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void ToggleDownloadDialog()
        {
            CloseSettings();
            var core = _viewModel.ActiveTab?.WebView.CoreWebView2;
            if (core == null)
                return;

            try
            {
                if (core.IsDefaultDownloadDialogOpen)
                    core.CloseDefaultDownloadDialog();
                else
                    core.OpenDefaultDownloadDialog();
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException or InvalidOperationException)
            {
                ShowToast("다운로드 팝업을 열 수 없습니다.");
            }
        }

        private void BrowseDownloadFolder()
        {
            var dialog = new OpenFolderDialog
            {
                Title = "기본 다운로드 폴더 선택",
                InitialDirectory = Directory.Exists(_viewModel.EffectiveDownloadFolder)
                    ? _viewModel.EffectiveDownloadFolder
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };

            if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                _viewModel.DownloadFolder = dialog.FolderName;
                ShowToast("다운로드 폴더가 변경되었습니다.");
            }
        }

        private void OpenDownloadFolder()
        {
            var folder = _viewModel.EffectiveDownloadFolder;
            try
            {
                Directory.CreateDirectory(folder);
                OpenDirectoryInExplorer(folder);
            }
            catch
            {
            }
        }

        // ===== 인터넷 사용 기록 삭제 =====
        private async Task ClearBrowsingDataAsync()
        {
            CoreWebView2BrowsingDataKinds kinds = 0;
            if (_viewModel.ClearCache)
                kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
            if (_viewModel.ClearCookies)
                kinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllDomStorage;
            if (_viewModel.ClearHistory)
                kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
            if (_viewModel.ClearDownloads)
                kinds |= CoreWebView2BrowsingDataKinds.DownloadHistory;
            if (_viewModel.ClearAutofillAndPasswords)
                kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill | CoreWebView2BrowsingDataKinds.PasswordAutosave;

            if (kinds == 0)
            {
                ShowToast("삭제할 항목을 하나 이상 선택해주세요.");
                return;
            }

            var profile = _viewModel.ActiveTab?.WebView.CoreWebView2?.Profile
                ?? _viewModel.Tabs.Select(t => t.WebView.CoreWebView2?.Profile).FirstOrDefault(p => p != null);

            DateTimeOffset? localSince = _viewModel.ClearTimeRange switch
            {
                ClearDataTimeRange.LastHour => DateTimeOffset.Now.AddHours(-1),
                ClearDataTimeRange.Last24Hours => DateTimeOffset.Now.AddHours(-24),
                ClearDataTimeRange.Last7Days => DateTimeOffset.Now.AddDays(-7),
                _ => null
            };

            try
            {
                if (profile != null)
                {
                    if (localSince == null)
                        await profile.ClearBrowsingDataAsync(kinds);
                    else
                        await profile.ClearBrowsingDataAsync(kinds, localSince.Value.UtcDateTime, DateTime.UtcNow);
                }

                if (_viewModel.ClearHistory)
                    _viewModel.ClearLocalHistory(localSince);

                ShowToast("선택한 인터넷 사용 기록을 삭제했습니다.");
            }
            catch (Exception ex) when (ex is COMException or NotImplementedException or InvalidOperationException)
            {
                ShowToast("일부 데이터를 삭제하지 못했습니다: " + ex.Message);
            }
        }

        // ===== 페이지 내 찾기 (WebView2 Find API) =====
        private void OpenFindBar()
        {
            CloseSettings();
            _viewModel.IsFindBarOpen = true;
            Dispatcher.BeginInvoke(() =>
            {
                findTextBox.Focus();
                findTextBox.SelectAll();
            }, DispatcherPriority.Input);

            if (!string.IsNullOrEmpty(_viewModel.FindQuery))
                _ = StartFindInActiveTabAsync();
        }

        private void CloseFindBar()
        {
            StopFindInActiveTab();
            _viewModel.IsFindBarOpen = false;
            _viewModel.FindMatchText = string.Empty;
        }

        private async Task StartFindInActiveTabAsync()
        {
            var tab = _viewModel.ActiveTab;
            var core = tab?.WebView.CoreWebView2;
            if (core == null || _environment == null)
                return;

            if (string.IsNullOrEmpty(_viewModel.FindQuery))
            {
                StopFindInActiveTab();
                _viewModel.FindMatchText = string.Empty;
                return;
            }

            try
            {
                var options = _environment.CreateFindOptions();
                options.FindTerm = _viewModel.FindQuery;
                options.IsCaseSensitive = _viewModel.FindCaseSensitive;
                options.ShouldHighlightAllMatches = true;
                options.SuppressDefaultFindDialog = true;
                await core.Find.StartAsync(options);
                UpdateFindStatus(tab!);
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException or InvalidOperationException)
            {
                _viewModel.FindMatchText = "지원되지 않는 런타임";
            }
        }

        private void StopFindInActiveTab()
        {
            var core = _viewModel.ActiveTab?.WebView.CoreWebView2;
            if (core == null)
                return;

            try
            {
                core.Find.Stop();
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException or InvalidOperationException)
            {
            }
        }

        private void UpdateFindStatus(BrowserTabItem tab)
        {
            if (tab != _viewModel.ActiveTab || !_viewModel.IsFindBarOpen)
                return;

            var core = tab.WebView.CoreWebView2;
            if (core == null)
                return;

            try
            {
                var total = core.Find.MatchCount;
                var active = core.Find.ActiveMatchIndex;
                _viewModel.FindMatchText = total > 0 ? $"{active} / {total}" : "0 / 0";
            }
            catch (Exception ex) when (ex is NotImplementedException or COMException)
            {
            }
        }

        // ===== 도구 (인쇄 / PDF / 캡처 / DevTools / 프라이빗 창) =====
        private void PrintActiveTab()
        {
            CloseSettings();
            var core = _viewModel.ActiveTab?.WebView.CoreWebView2;
            if (core == null)
                return;

            try
            {
                core.ShowPrintUI();
            }
            catch (Exception ex) when (ex is COMException or NotImplementedException)
            {
                ShowToast("인쇄 대화상자를 열 수 없습니다.");
            }
        }

        private async Task SaveActiveTabAsPdfAsync()
        {
            var core = _viewModel.ActiveTab?.WebView.CoreWebView2;
            if (core == null)
                return;

            var dialog = new SaveFileDialog
            {
                Title = "현재 페이지를 PDF로 저장",
                Filter = "PDF 파일 (*.pdf)|*.pdf",
                DefaultExt = ".pdf",
                FileName = SanitizeFileName(_viewModel.ActiveTab?.DisplayTitle ?? "page") + ".pdf",
                InitialDirectory = Directory.Exists(_viewModel.EffectiveDownloadFolder)
                    ? _viewModel.EffectiveDownloadFolder
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            if (dialog.ShowDialog(this) != true)
                return;

            try
            {
                var ok = await core.PrintToPdfAsync(dialog.FileName);
                ShowToast(ok ? "PDF로 저장했습니다." : "PDF 저장을 완료하지 못했습니다.");
            }
            catch (Exception ex) when (ex is COMException or IOException or NotImplementedException)
            {
                ShowToast("PDF 저장 중 오류: " + ex.Message);
            }
        }

        private async Task CaptureActiveTabAsync()
        {
            CloseSettings();
            var core = _viewModel.ActiveTab?.WebView.CoreWebView2;
            if (core == null)
                return;

            var dialog = new SaveFileDialog
            {
                Title = "현재 화면 캡처 저장",
                Filter = "PNG 이미지 (*.png)|*.png",
                DefaultExt = ".png",
                FileName = SanitizeFileName(_viewModel.ActiveTab?.DisplayTitle ?? "capture") + ".png",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            };

            if (dialog.ShowDialog(this) != true)
                return;

            try
            {
                await using var stream = File.Create(dialog.FileName);
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
                ShowToast("화면 캡처를 저장했습니다.");
            }
            catch (Exception ex) when (ex is COMException or IOException or NotImplementedException)
            {
                ShowToast("화면 캡처 중 오류: " + ex.Message);
            }
        }

        private void OpenDevTools()
        {
            if (!_viewModel.EnableDevTools)
            {
                ShowToast("설정에서 개발자 도구(F12)가 비활성화되어 있습니다.");
                return;
            }

            var core = _viewModel.ActiveTab?.WebView.CoreWebView2;
            if (core == null)
                return;

            try
            {
                core.OpenDevToolsWindow();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
            }
        }

        private void LaunchPrivateWindow()
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return;

            try
            {
                Process.Start(new ProcessStartInfo(exePath, "--private")
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory
                });
            }
            catch (Exception ex)
            {
                ShowToast("프라이빗 창을 열지 못했습니다: " + ex.Message);
            }
        }

        // ===== 설정 / 권한 / UI 이벤트 핸들러 =====
        private void OpenSettings(SettingsSection? section = null)
        {
            if (section != null)
                _viewModel.SelectedSettingsSection = section.Value;
            _viewModel.IsSettingsOpen = true;
            UpdateTabVisibility();
        }

        private void CloseSettings()
        {
            if (!_viewModel.IsSettingsOpen)
                return;

            _viewModel.IsSettingsOpen = false;
            UpdateTabVisibility();
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel.IsSettingsOpen)
                CloseSettings();
            else
                OpenSettings();
        }

        private void SetCurrentPageAsHomepage()
        {
            var currentUrl = _viewModel.ActiveTab?.Url;
            if (string.IsNullOrWhiteSpace(currentUrl) || !NavigationAddress.TryNormalize(currentUrl, out var normalized))
            {
                ShowToast("현재 페이지 주소를 홈페이지로 지정할 수 없습니다.");
                return;
            }

            _viewModel.Homepage = normalized;
            ShowToast("현재 페이지를 홈페이지로 설정했습니다.");
        }

        private void ResetAllSettings()
        {
            var result = MessageBox.Show(
                this,
                "모든 브라우저 설정을 기본값으로 초기화할까요?\n(저장된 북마크는 유지됩니다.)",
                "설정 초기화",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
                return;

            _viewModel.ResetSettingsToDefaults();
            ShowToast("모든 설정이 기본값으로 초기화되었습니다.");
        }

        private void ToggleBookmarkWithToast()
        {
            var added = _viewModel.ToggleCurrentPageBookmark();
            ShowToast(added ? "북마크에 추가했습니다." : "북마크에서 제거했습니다.");
        }

        private void ShowToast(string message)
        {
            _toastTimer.Stop();
            _viewModel.ToastMessage = message;
            _toastTimer.Start();
        }

        private void CompletePendingPermission(CoreWebView2PermissionState state)
        {
            if (_pendingPermission == null)
                return;

            var (args, deferral) = _pendingPermission.Value;
            _pendingPermission = null;
            _viewModel.HasPermissionPrompt = false;
            _viewModel.PermissionPromptText = string.Empty;

            try
            {
                args.State = state;
                if (state != CoreWebView2PermissionState.Default)
                    args.SavesInProfile = true;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void AllowPermission_Click(object sender, RoutedEventArgs e) => CompletePendingPermission(CoreWebView2PermissionState.Allow);
        private void DenyPermission_Click(object sender, RoutedEventArgs e) => CompletePendingPermission(CoreWebView2PermissionState.Deny);
        private void DismissPermission_Click(object sender, RoutedEventArgs e) => CompletePendingPermission(CoreWebView2PermissionState.Default);

        private void OpenBlockedPopup_Click(object sender, RoutedEventArgs e)
        {
            var uri = _viewModel.BlockedPopupUri;
            _viewModel.HasPopupBlocked = false;
            if (!string.IsNullOrWhiteSpace(uri))
                _ = OpenNewTabAsync(uri, selectTab: true);
        }

        private void DismissBlockedPopup_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.HasPopupBlocked = false;
        }

        private void DismissToast_Click(object sender, RoutedEventArgs e)
        {
            _toastTimer.Stop();
            _viewModel.ToastMessage = string.Empty;
        }

        private void Tab_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BrowserTabItem tab })
            {
                SelectTab(tab);
                e.Handled = true;
            }
        }

        private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { DataContext: BrowserTabItem tab })
            {
                CloseTab(tab);
                e.Handled = true;
            }
        }

        private void TabStrip_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is ScrollViewer scroll)
            {
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
                e.Handled = true;
            }
        }

        private void CloseTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BrowserTabItem tab })
                CloseTab(tab);
            e.Handled = true;
        }

        private void TabMute_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BrowserTabItem tab } && tab.WebView.CoreWebView2 != null)
            {
                tab.WebView.CoreWebView2.IsMuted = !tab.WebView.CoreWebView2.IsMuted;
                tab.IsMuted = tab.WebView.CoreWebView2.IsMuted;
            }
            e.Handled = true;
        }

        private void NewTab_Click(object sender, RoutedEventArgs e)
        {
            _ = OpenNewTabAsync(_viewModel.GetEffectiveHomepage(), selectTab: true);
        }

        private void ToggleBookmark_Click(object sender, RoutedEventArgs e) => ToggleBookmarkWithToast();
        private void ResetZoom_Click(object sender, RoutedEventArgs e) => ResetActiveTabZoom();
        private void BookmarksPanel_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleBookmarksPanel();

        private void BookmarkBarItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BookmarkItem item })
                _viewModel.RequestNavigation(item.Url);
        }

        private void BookmarkBarItem_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { DataContext: BookmarkItem item })
            {
                _ = OpenNewTabAsync(item.Url, selectTab: true);
                e.Handled = true;
            }
        }

        private void BookmarkBarOpenNewTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BookmarkItem item })
                _ = OpenNewTabAsync(item.Url, selectTab: true);
        }

        private void BookmarkBarRemove_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BookmarkItem item })
                _viewModel.RemoveBookmark(item);
        }

        private void FindTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_viewModel.IsFindBarOpen)
                _ = StartFindInActiveTabAsync();
        }

        private void FindOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_viewModel.IsFindBarOpen)
                _ = StartFindInActiveTabAsync();
        }

        private void FindTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                    FindPrevious();
                else
                    FindNext();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CloseFindBar();
                e.Handled = true;
            }
        }

        private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext();
        private void FindPrevious_Click(object sender, RoutedEventArgs e) => FindPrevious();
        private void CloseFindBar_Click(object sender, RoutedEventArgs e) => CloseFindBar();

        private void FindNext()
        {
            try { _viewModel.ActiveTab?.WebView.CoreWebView2?.Find.FindNext(); }
            catch (Exception ex) when (ex is NotImplementedException or COMException) { }
        }

        private void FindPrevious()
        {
            try { _viewModel.ActiveTab?.WebView.CoreWebView2?.Find.FindPrevious(); }
            catch (Exception ex) when (ex is NotImplementedException or COMException) { }
        }

        // ===== 주소창 포커스 / 페이지 포커스 =====
        private void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_viewModel.ActiveTab != null)
                _viewModel.ActiveTab.MoveFocusToPage = false;
            addressBar.SelectAll();
        }

        private void AddressBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!addressBar.IsKeyboardFocusWithin)
            {
                addressBar.Focus();
                e.Handled = true;
            }
        }

        private void FocusAddressBar()
        {
            CloseSettings();
            addressBar.Focus();
            addressBar.SelectAll();
        }

        private void FocusPage(BrowserTabItem tab)
        {
            if (!tab.MoveFocusToPage || Volatile.Read(ref _closed) != 0 || tab.IsDisposed || tab.WebView.CoreWebView2 == null)
                return;

            if (tab != _viewModel.ActiveTab || _viewModel.IsSettingsOpen)
                return;

            Keyboard.Focus(tab.WebView);
            tab.WebView.Focus();
            _ = FocusPageContentAsync(tab);
        }

        private static async Task FocusPageContentAsync(BrowserTabItem tab)
        {
            try
            {
                await tab.WebView.ExecuteScriptAsync(
                    "(function(){" +
                    "var active=document.activeElement;" +
                    "if(active&&(active.tagName==='INPUT'||active.tagName==='TEXTAREA'||active.isContentEditable))return;" +
                    "var box=document.querySelector('[autofocus], textarea[name=\"q\"], input[name=\"q\"]');" +
                    "if(box)box.focus();" +
                    "})();");
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
            }
        }

        // ===== 전역 키보드 단축키 =====
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;

            if (key == Key.F11 && mods == ModifierKeys.None)
            {
                ToggleFullScreen();
                e.Handled = true;
                return;
            }

            if (key == Key.F5 && (mods == ModifierKeys.None || mods == ModifierKeys.Control))
            {
                OnReloadOrStop();
                e.Handled = true;
                return;
            }

            if (key == Key.F12 && mods == ModifierKeys.None)
            {
                OpenDevTools();
                e.Handled = true;
                return;
            }

            if (key == Key.Escape && mods == ModifierKeys.None)
            {
                if (_viewModel.IsFindBarOpen)
                {
                    CloseFindBar();
                    e.Handled = true;
                    return;
                }
                if (_viewModel.IsSettingsOpen)
                {
                    CloseSettings();
                    e.Handled = true;
                    return;
                }
                if (_viewModel.ActiveTab is { IsLoading: true })
                {
                    OnReloadOrStop();
                    e.Handled = true;
                    return;
                }
            }

            if (mods == ModifierKeys.Alt)
            {
                switch (key)
                {
                    case Key.Left:
                        OnGoBack();
                        e.Handled = true;
                        return;
                    case Key.Right:
                        OnGoForward();
                        e.Handled = true;
                        return;
                    case Key.D:
                        FocusAddressBar();
                        e.Handled = true;
                        return;
                }
            }

            if (mods == ModifierKeys.Control)
            {
                switch (key)
                {
                    case Key.T:
                        _ = OpenNewTabAsync(_viewModel.GetEffectiveHomepage(), selectTab: true);
                        e.Handled = true;
                        return;
                    case Key.W:
                        if (_viewModel.ActiveTab != null)
                            CloseTab(_viewModel.ActiveTab);
                        e.Handled = true;
                        return;
                    case Key.Tab:
                        SwitchTabRelative(1);
                        e.Handled = true;
                        return;
                    case Key.L:
                        FocusAddressBar();
                        e.Handled = true;
                        return;
                    case Key.R:
                        OnReloadOrStop();
                        e.Handled = true;
                        return;
                    case Key.F:
                        OpenFindBar();
                        e.Handled = true;
                        return;
                    case Key.H:
                        if (_viewModel.IsSettingsOpen && _viewModel.SelectedSettingsSection == SettingsSection.History)
                            CloseSettings();
                        else
                            OpenSettings(SettingsSection.History);
                        e.Handled = true;
                        return;
                    case Key.J:
                        ToggleDownloadDialog();
                        e.Handled = true;
                        return;
                    case Key.P:
                        PrintActiveTab();
                        e.Handled = true;
                        return;
                    case Key.OemComma:
                        if (_viewModel.IsSettingsOpen) CloseSettings();
                        else OpenSettings();
                        e.Handled = true;
                        return;
                    case Key.OemPlus:
                    case Key.Add:
                        AdjustActiveTabZoom(10);
                        e.Handled = true;
                        return;
                    case Key.OemMinus:
                    case Key.Subtract:
                        AdjustActiveTabZoom(-10);
                        e.Handled = true;
                        return;
                    case Key.D0:
                    case Key.NumPad0:
                        ResetActiveTabZoom();
                        e.Handled = true;
                        return;
                }
            }

            if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                switch (key)
                {
                    case Key.T:
                        ReopenClosedTab();
                        e.Handled = true;
                        return;
                    case Key.Tab:
                        SwitchTabRelative(-1);
                        e.Handled = true;
                        return;
                    case Key.N:
                        LaunchPrivateWindow();
                        e.Handled = true;
                        return;
                }
            }
        }

        // ===== 창 크롬 / 전체 화면 / 진단 도우미 =====
        private void ToggleFullScreen()
        {
            SetFullScreen(!_isFullScreen);
        }

        private void SetFullScreen(bool enter)
        {
            if (enter == _isFullScreen)
                return;

            if (enter)
            {
                _restoreState = WindowState;
                _restoreLeft = Left;
                _restoreTop = Top;
                _restoreWidth = Width;
                _restoreHeight = Height;
                _restoreBorderThickness = mainBorder.BorderThickness;
                _restoreResizeMode = ResizeMode;
                _restoreWindowChrome = WindowChrome.GetWindowChrome(this);

                Win32Rect monitorRect = default;
                var hasMonitor = false;
                if (_windowHandle != IntPtr.Zero)
                {
                    _restoreStyle = GetWindowLongPtr(_windowHandle, GwlStyle).ToInt64();
                    _restoreExStyle = GetWindowLongPtr(_windowHandle, GwlExStyle).ToInt64();
                    _hasRestoreStyle = true;
                    _hasRestoreRect = _restoreState == WindowState.Normal
                        && GetWindowRect(_windowHandle, out _restoreRect);
                    hasMonitor = TryGetCurrentMonitorInfo(out var info);
                    if (hasMonitor)
                        monitorRect = info.rcMonitor;
                }
                else
                {
                    _hasRestoreStyle = false;
                    _hasRestoreRect = false;
                }

                _isFullScreen = true;
                titleBarRow.Height = new GridLength(0);
                navigationBarRow.Height = new GridLength(0);
                bookmarksBarRow.Height = new GridLength(0);
                mainBorder.BorderThickness = new Thickness(0);

                // WindowChrome과 WS_MAXIMIZE/프레임 스타일을 제거해 순수 borderless 전체화면으로 전환한다.
                WindowChrome.SetWindowChrome(this, null);
                ResizeMode = ResizeMode.NoResize;
                if (WindowState != WindowState.Normal)
                    WindowState = WindowState.Normal;

                if (_windowHandle != IntPtr.Zero)
                {
                    var corner = DwmWindowCornerDoNotRound;
                    _ = DwmSetWindowAttribute(_windowHandle, DwmWindowCornerPreference, ref corner, sizeof(int));

                    var currentStyle = GetWindowLongPtr(_windowHandle, GwlStyle).ToInt64();
                    var fullStyle = currentStyle & ~(WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu | WsMaximize);
                    _ = SetWindowLongPtr(_windowHandle, GwlStyle, new IntPtr(fullStyle));

                    var currentExStyle = GetWindowLongPtr(_windowHandle, GwlExStyle).ToInt64();
                    var fullExStyle = currentExStyle & ~(WsExDlgModalFrame | WsExWindowEdge | WsExClientEdge | WsExStaticEdge);
                    _ = SetWindowLongPtr(_windowHandle, GwlExStyle, new IntPtr(fullExStyle));

                    if (hasMonitor)
                    {
                        var source = PresentationSource.FromVisual(this);
                        if (source?.CompositionTarget != null)
                        {
                            var toDip = source.CompositionTarget.TransformFromDevice;
                            var topLeft = toDip.Transform(new Point(monitorRect.left, monitorRect.top));
                            var bottomRight = toDip.Transform(new Point(monitorRect.right, monitorRect.bottom));
                            Left = topLeft.X;
                            Top = topLeft.Y;
                            Width = bottomRight.X - topLeft.X;
                            Height = bottomRight.Y - topLeft.Y;
                        }

                        _ = SetWindowPos(
                            _windowHandle,
                            HwndTop,
                            monitorRect.left,
                            monitorRect.top,
                            monitorRect.right - monitorRect.left,
                            monitorRect.bottom - monitorRect.top,
                            SwpFrameChanged | SwpShowWindow);
                        UpdateLayout();
                    }

                    MarkTaskbarFullscreen(_windowHandle, true);
                }
                return;
            }

            _isFullScreen = false;
            if (_windowHandle != IntPtr.Zero)
            {
                MarkTaskbarFullscreen(_windowHandle, false);

                var corner = DwmWindowCornerRound;
                _ = DwmSetWindowAttribute(_windowHandle, DwmWindowCornerPreference, ref corner, sizeof(int));

                if (_hasRestoreStyle)
                {
                    _ = SetWindowLongPtr(_windowHandle, GwlStyle, new IntPtr(_restoreStyle & ~WsMaximize));
                    _ = SetWindowLongPtr(_windowHandle, GwlExStyle, new IntPtr(_restoreExStyle));
                    _hasRestoreStyle = false;
                }
            }

            if (_restoreWindowChrome != null)
            {
                WindowChrome.SetWindowChrome(this, _restoreWindowChrome);
                _restoreWindowChrome = null;
            }

            titleBarRow.Height = new GridLength(38);
            navigationBarRow.Height = new GridLength(46);
            bookmarksBarRow.Height = GridLength.Auto;
            mainBorder.BorderThickness = _restoreBorderThickness;
            ResizeMode = _restoreResizeMode;

            if (_restoreState == WindowState.Maximized)
            {
                Left = _restoreLeft;
                Top = _restoreTop;
                Width = _restoreWidth;
                Height = _restoreHeight;
                WindowState = WindowState.Maximized;
                ApplyMonitorBoundsToWindow(useFullMonitor: false);
            }
            else
            {
                WindowState = _restoreState;
                Left = _restoreLeft;
                Top = _restoreTop;
                Width = _restoreWidth;
                Height = _restoreHeight;
                if (_hasRestoreRect && _windowHandle != IntPtr.Zero)
                {
                    _ = SetWindowPos(
                        _windowHandle,
                        IntPtr.Zero,
                        _restoreRect.left,
                        _restoreRect.top,
                        _restoreRect.right - _restoreRect.left,
                        _restoreRect.bottom - _restoreRect.top,
                        SwpNoZOrder | SwpFrameChanged | SwpShowWindow);
                }
            }
            UpdateLayout();
        }

        private void OnWindowActivated(object? sender, EventArgs e)
        {
            if (_isFullScreen && _windowHandle != IntPtr.Zero)
                MarkTaskbarFullscreen(_windowHandle, true);
        }

        private bool TryGetCurrentMonitorInfo(out MonitorInfo info)
        {
            info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (_windowHandle == IntPtr.Zero)
                return false;

            var monitor = MonitorFromWindow(_windowHandle, MonitorDefaultToNearest);
            return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
        }

        private static void MarkTaskbarFullscreen(IntPtr hwnd, bool isFullScreen)
        {
            if (hwnd == IntPtr.Zero)
                return;

            object? instance = null;
            try
            {
                var type = Type.GetTypeFromCLSID(ClsidTaskbarList);
                if (type == null)
                    return;

                instance = Activator.CreateInstance(type);
                if (instance is ITaskbarList2 taskbar)
                {
                    _ = taskbar.HrInit();
                    _ = taskbar.MarkFullscreenWindow(hwnd, isFullScreen);
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException)
            {
            }
            finally
            {
                if (instance != null && Marshal.IsComObject(instance))
                    _ = Marshal.FinalReleaseComObject(instance);
            }
        }

        private void ApplyMonitorBoundsToWindow(bool useFullMonitor)
        {
            if (!TryGetCurrentMonitorInfo(out var info))
                return;

            var target = useFullMonitor ? info.rcMonitor : info.rcWork;
            _ = SetWindowPos(
                _windowHandle,
                useFullMonitor ? HwndTop : IntPtr.Zero,
                target.left,
                target.top,
                target.right - target.left,
                target.bottom - target.top,
                (useFullMonitor ? 0u : SwpNoZOrder) | SwpFrameChanged | SwpShowWindow);
        }

        private void OnWindowStateChanged(object? sender, EventArgs e)
        {
            maximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        }

        private void ShowBrowserError(Exception exception)
        {
            BrowserLog.Write(exception.ToString());
            ShowBrowserError(exception.Message);
        }

        private void ShowBrowserError(string message)
        {
            browserErrorText.Text = message + Environment.NewLine + Environment.NewLine
                + "자세한 내용은 %LocalAppData%\\WPFWeb\\logs\\browser.log 에 기록되었습니다.";
            browserError.Visibility = Visibility.Visible;
            UpdateTabVisibility();
        }

        private void OpenDirectoryInExplorer(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                ShowToast("폴더를 찾을 수 없습니다.");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + directory + "\"") { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private void OpenLogFile()
        {
            var path = _dataStore.LogPath;
            if (!File.Exists(path))
            {
                ShowToast("아직 생성된 로그 파일이 없습니다.");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private static string TryGetHost(string? uri)
        {
            if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && !string.IsNullOrWhiteSpace(parsed.Host))
                return parsed.Host;
            return uri ?? "웹사이트";
        }

        private static string GetPermissionLabel(CoreWebView2PermissionKind kind)
        {
            return kind switch
            {
                CoreWebView2PermissionKind.Camera => "카메라",
                CoreWebView2PermissionKind.Microphone => "마이크",
                CoreWebView2PermissionKind.Geolocation => "위치 정보",
                CoreWebView2PermissionKind.Notifications => "알림",
                CoreWebView2PermissionKind.ClipboardRead => "클립보드 읽기",
                CoreWebView2PermissionKind.FileReadWrite => "파일 읽기/쓰기",
                CoreWebView2PermissionKind.Autoplay => "자동 재생",
                CoreWebView2PermissionKind.LocalFonts => "로컬 글꼴",
                CoreWebView2PermissionKind.WindowManagement => "창 관리",
                _ => kind.ToString()
            };
        }

        private static string SanitizeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(name.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray()).Trim();
            if (cleaned.Length > 80)
                cleaned = cleaned.Substring(0, 80);
            return string.IsNullOrWhiteSpace(cleaned) ? "page" : cleaned;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _windowHandle = new WindowInteropHelper(this).Handle;
            if (_windowHandle == IntPtr.Zero)
                return;

            HwndSource.FromHwnd(_windowHandle)?.AddHook(RemoveSystemCaption);
            var preference = DwmWindowCornerRound;
            _ = DwmSetWindowAttribute(_windowHandle, DwmWindowCornerPreference, ref preference, sizeof(int));
            ThemeManager.Apply(Application.Current.Resources, _viewModel.Theme, _isExplicitPrivateMode, _windowHandle);
        }

        private IntPtr RemoveSystemCaption(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmGetMinMaxInfo && lParam != IntPtr.Zero)
            {
                var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                    var target = _isFullScreen ? info.rcMonitor : info.rcWork;
                    mmi.ptMaxPosition.x = target.left - info.rcMonitor.left;
                    mmi.ptMaxPosition.y = target.top - info.rcMonitor.top;
                    mmi.ptMaxSize.x = target.right - target.left;
                    mmi.ptMaxSize.y = target.bottom - target.top;
                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
                return IntPtr.Zero;
            }

            if (msg != WmNcCalcSize || wParam == IntPtr.Zero)
                return IntPtr.Zero;

            if (!_isFullScreen && WindowState == WindowState.Maximized)
            {
                var parameters = Marshal.PtrToStructure<NcCalcSizeParams>(lParam);
                var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    parameters.rgrc0 = info.rcWork;
                    Marshal.StructureToPtr(parameters, lParam, false);
                }
            }

            handled = true;
            return IntPtr.Zero;
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
                return;

            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                return;
            }

            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void OnClosed(object? sender, EventArgs e)
        {
            Interlocked.Exchange(ref _closed, 1);
            if (_isFullScreen && _windowHandle != IntPtr.Zero)
                MarkTaskbarFullscreen(_windowHandle, false);
            _toastTimer.Stop();
            CompletePendingPermission(CoreWebView2PermissionState.Default);

            if (_session?.Kind == BrowserProfileKind.Shared && !_isExplicitPrivateMode)
            {
                _viewModel.SaveLastSessionUrls(_viewModel.Tabs.Select(t => t.Url));
            }

            ReleaseBrowser();
        }

        private void ReleaseBrowser()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
                return;

            var privateFolder = _session?.Kind == BrowserProfileKind.Private ? _session.UserDataFolder : null;
            foreach (var tab in _viewModel.Tabs.ToArray())
            {
                DisposeTab(tab);
            }
            _viewModel.Tabs.Clear();

            if (privateFolder != null)
                BrowserSession.TryDeleteDirectory(privateFolder);

            _session?.Dispose();
            _session = null;
            _environment = null;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern IntPtr GetWindowLong32(IntPtr hwnd, int index);

        private static IntPtr GetWindowLongPtr(IntPtr hwnd, int index) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : GetWindowLong32(hwnd, index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr newLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern IntPtr SetWindowLong32(IntPtr hwnd, int index, IntPtr newLong);

        private static IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr newLong) =>
            IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, index, newLong) : SetWindowLong32(hwnd, index, newLong);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out Win32Rect rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo info);

        [ComImport]
        [Guid("602D4995-B13A-429B-A66E-1935E44F4317")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList2
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr hwnd);
            [PreserveSig] int DeleteTab(IntPtr hwnd);
            [PreserveSig] int ActivateTab(IntPtr hwnd);
            [PreserveSig] int SetActiveAlt(IntPtr hwnd);
            [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Win32Point
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public Win32Point ptReserved;
            public Win32Point ptMaxSize;
            public Win32Point ptMaxPosition;
            public Win32Point ptMinTrackSize;
            public Win32Point ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Win32Rect
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NcCalcSizeParams
        {
            public Win32Rect rgrc0;
            public Win32Rect rgrc1;
            public Win32Rect rgrc2;
            public IntPtr lppos;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int cbSize;
            public Win32Rect rcMonitor;
            public Win32Rect rcWork;
            public uint dwFlags;
        }
    }
}
