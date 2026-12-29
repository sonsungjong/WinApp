using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using WPFWeb.ViewModel;

namespace WPFWeb.Model
{
    public sealed class DownloadItem : ViewModelBase
    {
        private string _name = string.Empty;
        private string _filePath = string.Empty;
        private string _status = string.Empty;
        private double _progressPercent;
        private bool _isInProgress;
        private bool _isIndeterminate;
        private bool _canOpen;
        private bool _canShow;
        private bool _canCancel;

        public DownloadItem(CoreWebView2DownloadOperation operation, string? initialFilePath = null)
        {
            Operation = operation;
            Uri = operation.Uri ?? string.Empty;
            _filePath = !string.IsNullOrWhiteSpace(initialFilePath)
                ? initialFilePath
                : (operation.ResultFilePath ?? string.Empty);
            _name = string.IsNullOrWhiteSpace(_filePath) ? Uri : Path.GetFileName(_filePath);
            Refresh();
        }

        public CoreWebView2DownloadOperation Operation { get; }
        public string Uri { get; }

        public string Name
        {
            get => _name;
            private set => SetField(ref _name, value);
        }

        public string FilePath
        {
            get => _filePath;
            private set => SetField(ref _filePath, value);
        }

        public string Status
        {
            get => _status;
            private set => SetField(ref _status, value);
        }

        public double ProgressPercent
        {
            get => _progressPercent;
            private set => SetField(ref _progressPercent, value);
        }

        public bool IsInProgress
        {
            get => _isInProgress;
            private set => SetField(ref _isInProgress, value);
        }

        public bool IsIndeterminate
        {
            get => _isIndeterminate;
            private set => SetField(ref _isIndeterminate, value);
        }

        public bool CanOpen
        {
            get => _canOpen;
            private set => SetField(ref _canOpen, value);
        }

        public bool CanShow
        {
            get => _canShow;
            private set => SetField(ref _canShow, value);
        }

        public bool CanCancel
        {
            get => _canCancel;
            private set => SetField(ref _canCancel, value);
        }

        public bool IsCompletedOrStopped => !IsInProgress;

        public void Refresh()
        {
            CoreWebView2DownloadState state;
            long bytesReceived;
            ulong? totalBytes;

            try
            {
                if (!string.IsNullOrWhiteSpace(Operation.ResultFilePath))
                {
                    FilePath = Operation.ResultFilePath;
                    Name = Path.GetFileName(FilePath);
                }

                state = Operation.State;
                bytesReceived = Operation.BytesReceived;
                totalBytes = Operation.TotalBytesToReceive;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                IsInProgress = false;
                IsIndeterminate = false;
                CanCancel = false;
                CanOpen = !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);
                CanShow = !string.IsNullOrWhiteSpace(FilePath);
                OnPropertyChanged(nameof(IsCompletedOrStopped));
                return;
            }

            IsInProgress = state == CoreWebView2DownloadState.InProgress;
            CanCancel = IsInProgress;
            CanOpen = state == CoreWebView2DownloadState.Completed && !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);
            CanShow = !string.IsNullOrWhiteSpace(FilePath);

            if (IsInProgress)
            {
                if (totalBytes is > 0)
                {
                    IsIndeterminate = false;
                    ProgressPercent = Math.Clamp(bytesReceived * 100.0 / totalBytes.Value, 0, 100);
                }
                else
                {
                    IsIndeterminate = true;
                    ProgressPercent = 0;
                }
                Status = FormatProgress(bytesReceived, totalBytes);
            }
            else if (state == CoreWebView2DownloadState.Completed)
            {
                IsIndeterminate = false;
                ProgressPercent = 100;
                Status = "완료됨";
            }
            else if (state == CoreWebView2DownloadState.Interrupted)
            {
                IsIndeterminate = false;
                Status = "취소 또는 중단됨";
            }
            else
            {
                IsIndeterminate = false;
                Status = state.ToString();
            }

            OnPropertyChanged(nameof(IsCompletedOrStopped));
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
            if (bytes < 1024L * 1024 * 1024)
                return (bytes / 1024d / 1024d).ToString("0.#") + " MB";
            return (bytes / 1024d / 1024d / 1024d).ToString("0.##") + " GB";
        }
    }
}
