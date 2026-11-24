using System;
using System.Collections.Generic;

namespace WPFWeb.Services
{
    public static class NavigationAddress
    {
        public static string? FromArguments(IReadOnlyList<string>? args)
        {
            if (args == null)
                return null;

            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                if (arg is "--url" or "-u")
                    return i + 1 < args.Count ? args[i + 1] : null;

                const string prefix = "--url=";
                if (arg.StartsWith(prefix, StringComparison.Ordinal))
                    return arg.Substring(prefix.Length);
            }

            return null;
        }

        public static bool TryNormalize(string? input, out string url)
        {
            url = string.Empty;
            if (string.IsNullOrWhiteSpace(input))
                return false;

            var text = input.Trim();
            if (text.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            {
                url = "about:blank";
                return true;
            }

            if (!text.Contains("://", StringComparison.Ordinal))
                text = "https://" + text;

            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
                return false;

            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                return false;

            url = uri.ToString();
            return true;
        }
    }
}
