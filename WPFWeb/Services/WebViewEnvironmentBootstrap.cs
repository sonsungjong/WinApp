using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace WPFWeb.Services
{
    public static class WebViewEnvironmentBootstrap
    {
        public static async Task<CoreWebView2Environment> CreateAsync(
            BrowserSession session,
            CancellationToken cancellationToken = default)
        {
            var runtimeFolder = WebView2RuntimeLocator.Find(AppContext.BaseDirectory);
            GrantAppContainerRead(runtimeFolder);
            BrowserLog.Write(
                "profile=" + session.Kind
                + "; runtime=" + (runtimeFolder ?? "evergreen")
                + "; folder=" + session.UserDataFolder);

            return await WebViewStartup.CreateWithRetryAsync(
                () => CoreWebView2Environment.CreateAsync(
                    runtimeFolder,
                    session.UserDataFolder,
                    new CoreWebView2EnvironmentOptions()),
                WebViewStartup.IsTransientFailure,
                attempts: 3,
                delay: attempt => Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken))
                .ConfigureAwait(false);
        }

        // A per-user install folder does not inherit the AppContainer read right that
        // Program Files has. The fixed runtime's renderer cannot start without it.
        private static void GrantAppContainerRead(string? runtimeFolder)
        {
            if (string.IsNullOrEmpty(runtimeFolder))
                return;

            try
            {
                var start = new ProcessStartInfo(
                    "icacls.exe",
                    "\"" + runtimeFolder + "\" /grant *S-1-15-2-1:(OI)(CI)(RX) /grant *S-1-15-2-2:(OI)(CI)(RX)")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var process = Process.Start(start);
                process?.WaitForExit(10000);
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
            }
        }
    }

    public static class BrowserLog
    {
        private static readonly object Gate = new();

        public static void Write(string message)
        {
            try
            {
                var directory = Path.Combine(
                    BrowserSession.AppRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                    "logs");
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "browser.log");
                var line = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", System.Globalization.CultureInfo.InvariantCulture)
                    + " pid=" + Environment.ProcessId
                    + " " + message
                    + Environment.NewLine;

                using var mutex = new System.Threading.Mutex(false, @"Local\WPFWeb.BrowserLog.v1");
                try
                {
                    mutex.WaitOne();
                }
                catch (System.Threading.AbandonedMutexException)
                {
                }

                try
                {
                    lock (Gate)
                    {
                        if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                        {
                            var text = File.ReadAllText(path);
                            File.WriteAllText(path, text.Length > 20000 ? text.Substring(text.Length - 20000) : text);
                        }

                        File.AppendAllText(path, line);
                    }
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch (System.ApplicationException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
