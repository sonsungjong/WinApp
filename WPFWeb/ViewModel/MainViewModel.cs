using System;
using System.Windows.Input;
using WPFWeb.Services;

namespace WPFWeb.ViewModel
{
    public class MainViewModel : ViewModelBase
    {
        public event Action? GoBackRequested;
        public event Action? GoForwardRequested;
        public event Action? ReloadRequested;
        public event Action<string>? NavigationRequested;

        private string _url;
        private string _addressBarText;
        private bool _canGoBack;
        private bool _canGoForward;
        private bool _isLoading;
        private string _titleText = "WPF Web Browser";

        public MainViewModel()
            : this(null)
        {
        }

        public MainViewModel(string? initialUrl)
        {
            NavigateCommand = new ViewModelCommand(ExecuteNavigate);
            GoBackCommand = new ViewModelCommand(ExecuteGoBack, CanExecuteGoBack);
            GoForwardCommand = new ViewModelCommand(ExecuteGoForward, CanExecuteGoForward);
            ReloadCommand = new ViewModelCommand(ExecuteReload);
            HomeCommand = new ViewModelCommand(ExecuteHome);

            var start = NavigationAddress.TryNormalize(initialUrl, out var url)
                ? url
                : "https://www.google.com";
            _url = start;
            _addressBarText = start;
        }

        public ICommand NavigateCommand { get; }
        public ICommand GoBackCommand { get; }
        public ICommand GoForwardCommand { get; }
        public ICommand ReloadCommand { get; }
        public ICommand HomeCommand { get; }

        public string Url
        {
            get => _url;
            private set => SetField(ref _url, value);
        }

        public string AddressBarText
        {
            get => _addressBarText;
            set => SetField(ref _addressBarText, value);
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
            set => SetField(ref _isLoading, value);
        }

        public string TitleText
        {
            get => _titleText;
            set => SetField(ref _titleText, value);
        }

        public void UpdateNavigationState(bool canGoBack, bool canGoForward)
        {
            CanGoBack = canGoBack;
            CanGoForward = canGoForward;
            CommandManager.InvalidateRequerySuggested();
        }

        public void UpdateUrl(string url)
        {
            AddressBarText = url;
        }

        private void ExecuteNavigate(object? parameter)
        {
            RequestNavigation(AddressBarText);
        }

        private void ExecuteGoBack(object? parameter)
        {
            GoBackRequested?.Invoke();
        }

        private bool CanExecuteGoBack(object? parameter)
        {
            return CanGoBack;
        }

        private void ExecuteGoForward(object? parameter)
        {
            GoForwardRequested?.Invoke();
        }

        private bool CanExecuteGoForward(object? parameter)
        {
            return CanGoForward;
        }

        private void ExecuteReload(object? parameter)
        {
            ReloadRequested?.Invoke();
        }

        private void ExecuteHome(object? parameter)
        {
            RequestNavigation("https://www.google.com");
        }

        private void RequestNavigation(string? input)
        {
            if (!NavigationAddress.TryNormalize(input, out var url))
                return;

            Url = url;
            AddressBarText = url;
            NavigationRequested?.Invoke(url);
        }
    }
}
