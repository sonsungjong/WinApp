using System;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;
using WPFWeb.Services;

namespace WPFWeb.ViewModel
{
    public sealed class BrowserTabItem : ViewModelBase
    {
        private string _title = "새 탭";
        private string _url = string.Empty;
        private ImageSource? _favicon;
        private bool _isLoading;
        private bool _canGoBack;
        private bool _canGoForward;
        private bool _isPlayingAudio;
        private bool _isMuted;
        private int _zoomPercent = 100;
        private bool _isSelected;
        private bool _isReady;
        private AddressSecurityKind _securityKind = AddressSecurityKind.Blank;

        public BrowserTabItem(WebView2 webView, string? pendingUrl = null)
        {
            WebView = webView;
            PendingInitialUrl = pendingUrl;
            if (!string.IsNullOrWhiteSpace(pendingUrl))
            {
                _url = pendingUrl;
                _securityKind = NavigationAddress.GetSecurityKind(pendingUrl);
            }
        }

        public Guid Id { get; } = Guid.NewGuid();
        public WebView2 WebView { get; }
        public string? PendingInitialUrl { get; set; }
        public bool MoveFocusToPage { get; set; } = true;
        public bool IsDisposed { get; set; }

        public string Title
        {
            get => _title;
            set
            {
                if (SetField(ref _title, value))
                    OnPropertyChanged(nameof(DisplayTitle));
            }
        }

        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Title))
                    return Title;
                if (!string.IsNullOrWhiteSpace(Url))
                    return Url;
                return "새 탭";
            }
        }

        public string Url
        {
            get => _url;
            set
            {
                if (SetField(ref _url, value))
                {
                    SecurityKind = NavigationAddress.GetSecurityKind(value);
                    OnPropertyChanged(nameof(DisplayTitle));
                }
            }
        }

        public ImageSource? Favicon
        {
            get => _favicon;
            set
            {
                if (SetField(ref _favicon, value))
                    OnPropertyChanged(nameof(HasFavicon));
            }
        }

        public bool HasFavicon => Favicon != null;

        public bool IsLoading
        {
            get => _isLoading;
            set => SetField(ref _isLoading, value);
        }

        public bool CanGoBack
        {
            get => _canGoBack;
            set => SetField(ref _canGoBack, value);
        }

        public bool CanGoForward
        {
            get => _canGoForward;
            set => SetField(ref _canGoForward, value);
        }

        public bool IsPlayingAudio
        {
            get => _isPlayingAudio;
            set
            {
                if (SetField(ref _isPlayingAudio, value))
                {
                    OnPropertyChanged(nameof(ShowAudioIndicator));
                    OnPropertyChanged(nameof(AudioIcon));
                    OnPropertyChanged(nameof(AudioTooltip));
                }
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (SetField(ref _isMuted, value))
                {
                    OnPropertyChanged(nameof(ShowAudioIndicator));
                    OnPropertyChanged(nameof(AudioIcon));
                    OnPropertyChanged(nameof(AudioTooltip));
                }
            }
        }

        public bool ShowAudioIndicator => IsPlayingAudio || IsMuted;
        public string AudioIcon => IsMuted ? "🔇" : "🔊";
        public string AudioTooltip => IsMuted ? "음소거 해제" : "탭 음소거";

        public int ZoomPercent
        {
            get => _zoomPercent;
            set
            {
                var clamped = Math.Clamp(value, 25, 500);
                if (SetField(ref _zoomPercent, clamped))
                {
                    OnPropertyChanged(nameof(ShowZoomBadge));
                    OnPropertyChanged(nameof(ZoomText));
                }
            }
        }

        public bool ShowZoomBadge => ZoomPercent != 100;
        public string ZoomText => ZoomPercent + "%";

        public bool IsSelected
        {
            get => _isSelected;
            set => SetField(ref _isSelected, value);
        }

        public bool IsReady
        {
            get => _isReady;
            set => SetField(ref _isReady, value);
        }

        public AddressSecurityKind SecurityKind
        {
            get => _securityKind;
            private set => SetField(ref _securityKind, value);
        }
    }
}

