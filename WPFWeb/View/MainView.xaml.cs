using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using WPFWeb.Services;
using WPFWeb.ViewModel;

namespace WPFWeb.View
{
    public partial class MainView : Window
    {
        private const int DwmWindowCornerPreference = 33;
        private const int DwmWindowCornerRound = 2;
        private const int WmNcCalcSize = 0x0083;
        private const uint MonitorDefaultToNearest = 2;

        private readonly MainViewModel _viewModel;
        private readonly ObservableCollection<DownloadEntry> _downloads = new();
        private BrowserSession? _session;
        private bool _webViewReady;
        private bool _moveFocusToPage = true;
        private bool _isFullScreen;
        private int _closed;
        private int _released;
        private WindowState _restoreState;

        public MainView()
            : this(null)
        {
        }

        public MainView(string? initialUrl)
        {
            InitializeComponent();
            downloadList.ItemsSource = _downloads;
            webView.DefaultBackgroundColor = System.Drawing.Color.White;
            _viewModel = new MainViewModel(initialUrl);
            DataContext = _viewModel;
            _viewModel.GoBackRequested += OnGoBack;
            _viewModel.GoForwardRequested += OnGoForward;
            _viewModel.ReloadRequested += OnReload;
            _viewModel.NavigationRequested += OnNavigationRequested;
            Loaded += OnLoaded;
            Closed += OnClosed;
            SourceInitialized += OnSourceInitialized;
        }

        // Source stays unset until EnsureCoreWebView2Async(environment) finishes.
        // A Source value in XAML initializes WebView2 against the default folder
        // next to the executable before a custom environment can be supplied.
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

        private async System.Threading.Tasks.Task StartBrowserAsync()
        {
            _session = BrowserSession.OpenDefault();
            CoreWebView2Environment environment;
            try
            {
                environment = await WebViewEnvironmentBootstrap.CreateAsync(_session);
            }
            catch (Exception ex) when (_session.Kind == BrowserProfileKind.Shared && ex is not OutOfMemoryException)
            {
                BrowserLog.Write("Shared profile failed; starting a private profile. " + ex);
                var failed = _session;
                _session = BrowserSession.OpenPrivateDefault();
                failed.Dispose();
                environment = await WebViewEnvironmentBootstrap.CreateAsync(_session);
            }

            if (Volatile.Read(ref _closed) != 0)
                return;

            webView.NavigationStarting += WebView_NavigationStarting;
            webView.NavigationCompleted += WebView_NavigationCompleted;
            await webView.EnsureCoreWebView2Async(environment);
            if (Volatile.Read(ref _closed) != 0 || webView.CoreWebView2 == null)
                return;

            webView.CoreWebView2.HistoryChanged += CoreWebView2_HistoryChanged;
            webView.CoreWebView2.ProcessFailed += CoreWebView2_ProcessFailed;
            webView.CoreWebView2.DocumentTitleChanged += CoreWebView2_DocumentTitleChanged;
            webView.CoreWebView2.DownloadStarting += WebView_DownloadStarting;
            _webViewReady = true;
            _moveFocusToPage = true;
            Navigate(_viewModel.Url);
        }

        private void OnNavigationRequested(string url)
        {
            _moveFocusToPage = true;
            Navigate(url);
        }

        private void Navigate(string url)
        {
            if (!_webViewReady || Volatile.Read(ref _closed) != 0 || webView.CoreWebView2 == null)
                return;

            if (!NavigationAddress.TryNormalize(url, out var normalized))
                return;

            webView.CoreWebView2.Navigate(normalized);
        }

        private void CoreWebView2_HistoryChanged(object? sender, object e)
        {
            _viewModel.UpdateNavigationState(webView.CanGoBack, webView.CanGoForward);
        }

        private void CoreWebView2_DocumentTitleChanged(object? sender, object e)
        {
            var title = webView.CoreWebView2?.DocumentTitle;
            _viewModel.TitleText = string.IsNullOrWhiteSpace(title) ? "WPF Web Browser" : title;
        }

        private void CoreWebView2_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
        {
            BrowserLog.Write("ProcessFailed " + e.ProcessFailedKind);
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                or CoreWebView2ProcessFailedKind.FrameRenderProcessExited)
            {
                try { webView.Reload(); } catch (InvalidOperationException) { }
                return;
            }

            ShowBrowserError("The browser process stopped (" + e.ProcessFailedKind + "). Close this window and open it again.");
        }

        private void WebView_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            _viewModel.IsLoading = true;
        }

        private void WebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            _viewModel.IsLoading = false;
            _viewModel.UpdateUrl(webView.Source?.ToString() ?? string.Empty);
            _viewModel.UpdateNavigationState(webView.CanGoBack, webView.CanGoForward);
            CoreWebView2_DocumentTitleChanged(sender, EventArgs.Empty);
            if (_moveFocusToPage && browserError.Visibility != Visibility.Visible)
                Dispatcher.BeginInvoke(FocusPage, DispatcherPriority.Input);
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            settingsPanel.Visibility = settingsPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void WebView_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
        {
            e.Handled = true;
            if (string.IsNullOrWhiteSpace(e.ResultFilePath))
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                Directory.CreateDirectory(folder);
                e.ResultFilePath = Path.Combine(folder, "download");
            }

            var entry = new DownloadEntry(e.DownloadOperation);
            e.DownloadOperation.BytesReceivedChanged += (_, _) => Dispatcher.BeginInvoke(entry.Refresh);
            e.DownloadOperation.StateChanged += (_, _) => Dispatcher.BeginInvoke(entry.Refresh);
            _downloads.Insert(0, entry);
            downloadEmpty.Visibility = Visibility.Collapsed;
            settingsPanel.Visibility = Visibility.Visible;
        }

        private void OpenDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: DownloadEntry entry })
                return;
            if (!File.Exists(entry.FilePath))
                return;
            Process.Start(new ProcessStartInfo(entry.FilePath) { UseShellExecute = true });
        }

        private void ShowDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: DownloadEntry entry })
                return;
            if (string.IsNullOrWhiteSpace(entry.FilePath))
                return;
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + entry.FilePath + "\"") { UseShellExecute = true });
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: DownloadEntry entry })
                entry.Operation.Cancel();
        }

        private void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            _moveFocusToPage = false;
        }

        private void FocusPage()
        {
            if (!_moveFocusToPage || Volatile.Read(ref _closed) != 0 || webView.CoreWebView2 == null)
                return;

            Keyboard.Focus(webView);
            webView.Focus();
            _ = FocusPageContentAsync();
        }

        private async System.Threading.Tasks.Task FocusPageContentAsync()
        {
            try
            {
                await webView.ExecuteScriptAsync(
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

        private void OnGoBack()
        {
            if (_webViewReady && webView.CanGoBack)
                webView.GoBack();
        }

        private void OnGoForward()
        {
            if (_webViewReady && webView.CanGoForward)
                webView.GoForward();
        }

        private void OnReload()
        {
            if (_webViewReady)
                webView.Reload();
        }

        private void ShowBrowserError(Exception exception)
        {
            BrowserLog.Write(exception.ToString());
            ShowBrowserError(exception.Message);
        }

        private void ShowBrowserError(string message)
        {
            browserErrorText.Text = message + Environment.NewLine + Environment.NewLine
                + "Details were written to %LocalAppData%\\WPFWeb\\logs\\browser.log";
            browserError.Visibility = Visibility.Visible;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
                return;

            // AllowsTransparency had to stay off for WebView2. On Windows 11 that
            // puts the system caption back on a WindowStyle=None window unless the
            // non-client area is removed here.
            HwndSource.FromHwnd(handle)?.AddHook(RemoveSystemCaption);
            var preference = DwmWindowCornerRound;
            _ = DwmSetWindowAttribute(handle, DwmWindowCornerPreference, ref preference, sizeof(int));
        }

        private IntPtr RemoveSystemCaption(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WmNcCalcSize || wParam == IntPtr.Zero)
                return IntPtr.Zero;

            if (WindowState == WindowState.Maximized)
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

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.F11)
                return;

            ToggleFullScreen();
            e.Handled = true;
        }

        private void ToggleFullScreen()
        {
            if (!_isFullScreen)
            {
                _restoreState = WindowState;
                titleBarRow.Height = new GridLength(0);
                navigationBarRow.Height = new GridLength(0);
                WindowState = WindowState.Maximized;
                _isFullScreen = true;
                return;
            }

            titleBarRow.Height = new GridLength(40);
            navigationBarRow.Height = new GridLength(50);
            WindowState = _restoreState == WindowState.Maximized ? WindowState.Normal : _restoreState;
            _isFullScreen = false;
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

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            Interlocked.Exchange(ref _closed, 1);
            ReleaseBrowser();
        }

        private void ReleaseBrowser()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
                return;

            _webViewReady = false;
            var privateFolder = _session?.Kind == BrowserProfileKind.Private ? _session.UserDataFolder : null;
            try
            {
                webView.Dispose();
            }
            catch (InvalidOperationException)
            {
            }

            if (privateFolder != null)
                BrowserSession.TryDeleteDirectory(privateFolder);

            _session?.Dispose();
            _session = null;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo info);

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

        private sealed class DownloadEntry : INotifyPropertyChanged
        {
            public DownloadEntry(CoreWebView2DownloadOperation operation)
            {
                Operation = operation;
                FilePath = operation.ResultFilePath ?? string.Empty;
                Name = string.IsNullOrWhiteSpace(FilePath) ? operation.Uri : Path.GetFileName(FilePath);
                Refresh();
            }

            public CoreWebView2DownloadOperation Operation { get; }
            public string Name { get; }
            public string FilePath { get; private set; }
            public string Status { get; private set; } = string.Empty;
            public bool CanOpen { get; private set; }
            public bool CanShow { get; private set; }
            public bool CanCancel { get; private set; }

            public event PropertyChangedEventHandler? PropertyChanged;

            public void Refresh()
            {
                FilePath = Operation.ResultFilePath ?? FilePath;
                var state = Operation.State;
                CanCancel = state == CoreWebView2DownloadState.InProgress;
                CanOpen = state == CoreWebView2DownloadState.Completed && File.Exists(FilePath);
                CanShow = !string.IsNullOrWhiteSpace(FilePath);
                Status = state switch
                {
                    CoreWebView2DownloadState.InProgress => FormatProgress(Operation.BytesReceived, Operation.TotalBytesToReceive),
                    CoreWebView2DownloadState.Completed => "Completed",
                    CoreWebView2DownloadState.Interrupted => "Interrupted",
                    _ => state.ToString()
                };
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanOpen)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanShow)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanCancel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }

            private static string FormatProgress(long received, ulong? total)
            {
                if (total is > 0)
                    return FormatSize(received) + " / " + FormatSize((long)total.Value);
                return FormatSize(received);
            }

            private static string FormatSize(long bytes)
            {
                if (bytes < 1024)
                    return bytes + " B";
                if (bytes < 1024 * 1024)
                    return (bytes / 1024d).ToString("0.#") + " KB";
                return (bytes / 1024d / 1024d).ToString("0.#") + " MB";
            }
        }
    }
}
