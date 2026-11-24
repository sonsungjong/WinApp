using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace WPFWeb.Services
{
    public enum BrowserProfileKind
    {
        Shared,
        Private
    }

    /// <summary>
    /// Picks a writable WebView2 user-data folder.
    /// The first live process keeps <see cref="BrowserProfileKind.Shared"/>.
    /// Every additional process gets a private folder so it starts its own
    /// browser process instead of attaching to the one that has already been
    /// running. That attachment fails more often the longer the first browser
    /// has been alive (HRESULT 0x800700AA / 0x8007139F) and used to tear the
    /// new window down.
    /// </summary>
    public sealed class BrowserSession : IDisposable
    {
        public const string MutexName = @"Local\WPFWeb.SharedProfile.v1";

        private static readonly Regex InstanceFolderName = new(
            @"^p(?<pid>\d+)-(?<id>[0-9a-fA-F]{32})$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private readonly Mutex? _mutex;
        private bool _disposed;

        private BrowserSession(BrowserProfileKind kind, string userDataFolder, Mutex? mutex)
        {
            Kind = kind;
            UserDataFolder = userDataFolder;
            _mutex = mutex;
        }

        public BrowserProfileKind Kind { get; }

        public string UserDataFolder { get; }

        public static string AppRoot(string localApplicationData)
        {
            return Path.Combine(localApplicationData, "WPFWeb");
        }

        public static BrowserSession OpenDefault()
        {
            return Open(AppRoot(LocalAppData()), MutexName);
        }

        public static BrowserSession OpenPrivateDefault()
        {
            return OpenPrivate(AppRoot(LocalAppData()));
        }

        public static BrowserSession Open(string root, string mutexName, Func<int, bool>? isProcessRunning = null)
        {
            if (string.IsNullOrWhiteSpace(root))
                throw new ArgumentException("A profile root is required.", nameof(root));

            Directory.CreateDirectory(root);
            var instances = Path.Combine(root, "Instances");
            Directory.CreateDirectory(instances);
            DeleteStaleInstanceFolders(instances, isProcessRunning ?? IsLiveWpfWebProcess);

            var mutex = new Mutex(false, mutexName);
            var ownsShared = false;
            try
            {
                try
                {
                    ownsShared = mutex.WaitOne(TimeSpan.Zero);
                }
                catch (AbandonedMutexException)
                {
                    ownsShared = true;
                }

                if (!ownsShared)
                {
                    mutex.Dispose();
                    return CreatePrivate(instances);
                }

                var shared = Path.Combine(root, "UserData");
                Directory.CreateDirectory(shared);
                return new BrowserSession(BrowserProfileKind.Shared, shared, mutex);
            }
            catch
            {
                if (ownsShared)
                {
                    try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
                }

                mutex.Dispose();
                throw;
            }
        }

        public static BrowserSession OpenPrivate(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                throw new ArgumentException("A profile root is required.", nameof(root));

            var instances = Path.Combine(root, "Instances");
            Directory.CreateDirectory(instances);
            return CreatePrivate(instances);
        }

        public static void DeleteStaleInstanceFolders(string instancesRoot, Func<int, bool> isProcessRunning)
        {
            if (!Directory.Exists(instancesRoot))
                return;

            foreach (var directory in Directory.GetDirectories(instancesRoot))
            {
                if (!TryReadOwnerProcessId(Path.GetFileName(directory), out var processId))
                    continue;

                if (isProcessRunning(processId))
                    continue;

                TryDeleteDirectory(directory);
            }
        }

        public static bool TryReadOwnerProcessId(string? folderName, out int processId)
        {
            processId = 0;
            if (string.IsNullOrEmpty(folderName))
                return false;

            var match = InstanceFolderName.Match(folderName);
            if (!match.Success)
                return false;

            return int.TryParse(match.Groups["pid"].Value, out processId) && processId > 0;
        }

        public static void TryDeleteDirectory(string path)
        {
            try
            {
                if (!Directory.Exists(path))
                    return;

                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);

                Directory.Delete(path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (_mutex == null)
                return;

            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
            _mutex.Dispose();
        }

        private static BrowserSession CreatePrivate(string instancesRoot)
        {
            var folder = Path.Combine(
                instancesRoot,
                FormattableString.Invariant($"p{Environment.ProcessId}-{Guid.NewGuid():N}"));
            Directory.CreateDirectory(folder);
            return new BrowserSession(BrowserProfileKind.Private, folder, mutex: null);
        }

        private static string LocalAppData()
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        private static bool IsLiveWpfWebProcess(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                return !process.HasExited
                    && process.ProcessName.Equals("WPFWeb", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return false;
            }
        }
    }
}
