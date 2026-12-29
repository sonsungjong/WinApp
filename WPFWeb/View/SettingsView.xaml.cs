using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WPFWeb.Model;
using WPFWeb.ViewModel;

namespace WPFWeb.View
{
    public partial class SettingsView : UserControl
    {
        public event Action? CloseRequested;
        public event Action? SetCurrentPageAsHomepageRequested;
        public event Action? GoHomeRequested;
        public event Action? OpenPrivateWindowRequested;
        public event Action? ClearBrowsingDataRequested;
        public event Action<string, bool>? NavigateRequested;
        public event Action<HistoryItem>? RemoveHistoryRequested;
        public event Action? ClearAllHistoryRequested;
        public event Action? BrowseDownloadFolderRequested;
        public event Action? ResetDownloadFolderRequested;
        public event Action? OpenDownloadFolderRequested;
        public event Action? OpenDownloadsPanelRequested;
        public event Action? PrintRequested;
        public event Action? SavePdfRequested;
        public event Action? CaptureScreenshotRequested;
        public event Action? OpenDevToolsRequested;
        public event Action? OpenFindBarRequested;
        public event Action? OpenProfileFolderRequested;
        public event Action? OpenDataFolderRequested;
        public event Action? OpenLogFileRequested;
        public event Action? ResetAllSettingsRequested;

        public SettingsView()
        {
            InitializeComponent();
        }

        private MainViewModel? ViewModel => DataContext as MainViewModel;

        private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

        private void SelectGeneral_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SelectedSettingsSection = SettingsSection.General;
        }

        private void SelectAppearance_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SelectedSettingsSection = SettingsSection.Appearance;
        }

        private void SelectPrivacy_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SelectedSettingsSection = SettingsSection.Privacy;
        }

        private void SelectHistory_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SelectedSettingsSection = SettingsSection.History;
        }

        private void SelectDownloads_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SelectedSettingsSection = SettingsSection.Downloads;
        }

        private void SelectTools_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SelectedSettingsSection = SettingsSection.Tools;
        }

        private void SelectAbout_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SelectedSettingsSection = SettingsSection.About;
        }

        private void HomepageTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
                return;

            homepageTextBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            Keyboard.ClearFocus();
            e.Handled = true;
        }

        private void SetCurrentPageAsHomepage_Click(object sender, RoutedEventArgs e) => SetCurrentPageAsHomepageRequested?.Invoke();

        private void GoHome_Click(object sender, RoutedEventArgs e)
        {
            homepageTextBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            GoHomeRequested?.Invoke();
        }

        private void OpenPrivateWindow_Click(object sender, RoutedEventArgs e) => OpenPrivateWindowRequested?.Invoke();
        private void ClearBrowsingData_Click(object sender, RoutedEventArgs e) => ClearBrowsingDataRequested?.Invoke();

        private void OpenHistory_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: HistoryItem item })
                NavigateRequested?.Invoke(item.Url, false);
        }

        private void OpenHistoryNewTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: HistoryItem item })
                NavigateRequested?.Invoke(item.Url, true);
        }

        private void RemoveHistory_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: HistoryItem item })
                RemoveHistoryRequested?.Invoke(item);
        }

        private void ClearAllHistory_Click(object sender, RoutedEventArgs e) => ClearAllHistoryRequested?.Invoke();

        private void BrowseDownloadFolder_Click(object sender, RoutedEventArgs e) => BrowseDownloadFolderRequested?.Invoke();
        private void ResetDownloadFolder_Click(object sender, RoutedEventArgs e) => ResetDownloadFolderRequested?.Invoke();
        private void OpenDownloadFolder_Click(object sender, RoutedEventArgs e) => OpenDownloadFolderRequested?.Invoke();
        private void OpenDownloadsPanel_Click(object sender, RoutedEventArgs e) => OpenDownloadsPanelRequested?.Invoke();
        private void Print_Click(object sender, RoutedEventArgs e) => PrintRequested?.Invoke();
        private void SavePdf_Click(object sender, RoutedEventArgs e) => SavePdfRequested?.Invoke();
        private void CaptureScreenshot_Click(object sender, RoutedEventArgs e) => CaptureScreenshotRequested?.Invoke();
        private void OpenDevTools_Click(object sender, RoutedEventArgs e) => OpenDevToolsRequested?.Invoke();
        private void OpenFindBar_Click(object sender, RoutedEventArgs e) => OpenFindBarRequested?.Invoke();
        private void OpenProfileFolder_Click(object sender, RoutedEventArgs e) => OpenProfileFolderRequested?.Invoke();
        private void OpenDataFolder_Click(object sender, RoutedEventArgs e) => OpenDataFolderRequested?.Invoke();
        private void OpenLogFile_Click(object sender, RoutedEventArgs e) => OpenLogFileRequested?.Invoke();
        private void ResetAllSettings_Click(object sender, RoutedEventArgs e) => ResetAllSettingsRequested?.Invoke();
    }
}
