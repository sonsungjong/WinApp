using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WPFWeb.Services;
using WPFWeb.View;

namespace WPFWeb
{
    public partial class App : Application
    {
        public App()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception exception)
                    BrowserLog.Write(exception.ToString());
            };
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                BrowserLog.Write(args.Exception.ToString());
                args.SetObserved();
            };
        }

        private void Application_Startup(object sender, StartupEventArgs e)
        {
            var initialUrl = NavigationAddress.FromArguments(e.Args);
            var isPrivate = NavigationAddress.HasPrivateFlag(e.Args);
            var mainView = new MainView(initialUrl, isPrivate);
            mainView.Show();
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            BrowserLog.Write(e.Exception.ToString());
            MessageBox.Show(
                e.Exception.Message,
                "WPF Web Browser",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
