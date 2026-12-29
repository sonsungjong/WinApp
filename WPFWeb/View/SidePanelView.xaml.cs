using System;
using System.Windows;
using System.Windows.Controls;
using WPFWeb.Model;

namespace WPFWeb.View
{
    public partial class SidePanelView : UserControl
    {
        public event Action? CloseRequested;
        public event Action<string, bool>? NavigateRequested;
        public event Action? AddCurrentBookmarkRequested;
        public event Action<BookmarkItem>? RemoveBookmarkRequested;

        public SidePanelView()
        {
            InitializeComponent();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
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
    }
}
