using System;
using System.Threading.Tasks;

namespace WPFWeb.Services
{
    public static class WebViewStartup
    {
        // The second process hits these while the first browser process still
        // holds the profile: busy, invalid state, sharing/lock violation, abort.
        private static readonly int[] TransientHResults =
        {
            unchecked((int)0x800700AA),
            unchecked((int)0x8007139F),
            unchecked((int)0x80070020),
            unchecked((int)0x80070021),
            unchecked((int)0x80004004),
            unchecked((int)0x80004005)
        };

        public static bool IsTransientFailure(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                if (Array.IndexOf(TransientHResults, current.HResult) >= 0)
                    return true;
            }

            return false;
        }

        public static async Task<T> CreateWithRetryAsync<T>(
            Func<Task<T>> create,
            Func<Exception, bool> isTransient,
            int attempts,
            Func<int, Task>? delay)
        {
            if (attempts < 1)
                throw new ArgumentOutOfRangeException(nameof(attempts));

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await create().ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < attempts && isTransient(ex))
                {
                    if (delay != null)
                        await delay(attempt).ConfigureAwait(false);
                }
            }
        }
    }
}
