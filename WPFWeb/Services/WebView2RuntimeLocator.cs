using System.IO;

namespace WPFWeb.Services
{
    public static class WebView2RuntimeLocator
    {
        public const string FolderName = "WebView2Runtime";

        /// <summary>
        /// Returns the bundled fixed-version runtime folder, or null when this
        /// build should use the machine's Evergreen runtime.
        /// </summary>
        public static string? Find(string baseDirectory)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
                return null;

            var folder = Path.Combine(baseDirectory, FolderName);
            var executable = Path.Combine(folder, "msedgewebview2.exe");
            return File.Exists(executable) ? folder : null;
        }
    }
}
