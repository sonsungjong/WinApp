using System;
using System.Windows;
using System.Windows.Controls;
using WPFWeb.Model;
using WPFWeb.ViewModel;

namespace WPFWeb.View
{
    public partial class SidePanelView : UserControl
    {
        public event Action? CloseRequested;
        public event Action<string, bool>? NavigateRequested;
        public event Action? AddCurrentBookmarkRequested;
        public event Action<BookmarkItem>? RemoveBookmarkRequested;
        public event Action<HistoryItem>? RemoveHistoryRequested;
        public event Action? ClearAllHistoryRequested;
        public event Action<DownloadItem>? OpenDownloadRequested;
        public event Action<DownloadItem>? ShowDownloadInFolderRequested;
        public event Action<DownloadItem>? CancelDownloadRequested;
        public event Action? OpenDownloadFolderRequested;
        public event Action? ClearCompletedDownloadsRequested;

        public SidePanelView()
        {
            InitializeComponent();
        }

        private MainViewModel? ViewModel => DataContext as MainViewModel;

        private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

        private void SwitchBookmarks_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SidePanelMode = SidePanelMode.Bookmarks;
        }

        private void SwitchHistory_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SidePanelMode = SidePanelMode.History;
        }

        private void SwitchDownloads_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.SidePanelMode = SidePanelMode.Downloads;
        }

        private void AddCurrentBookmark_Click(object sender, RoutedEventArgs e) => AddCurrentBookmarkRequested?.Invoke();

        private void OpenBookmark_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BookmarkItem item })
                NavigateRequested?.Invoke(item.Url, false);
        }

        private void OpenBookmarkNewTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BookmarkItem item })
                NavigateRequested?.Invoke(item.Url, true);
        }

        private void RemoveBookmark_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: BookmarkItem item })
                RemoveBookmarkRequested?.Invoke(item);
        }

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

        private void OpenDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: DownloadItem item })
                OpenDownloadRequested?.Invoke(item);
        }

        private void ShowDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: DownloadItem item })
                ShowDownloadInFolderRequested?.Invoke(item);
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: DownloadItem item })
                CancelDownloadRequested?.Invoke(item);
        }

        private void OpenDownloadFolder_Click(object sender, RoutedEventArgs e) => OpenDownloadFolderRequested?.Invoke();
        private void ClearCompletedDownloads_Click(object sender, RoutedEventArgs e) => ClearCompletedDownloadsRequested?.Invoke();
    }
}

