using System;
using System.Collections.Generic;
using System.Net;
using WPFWeb.Model;

namespace WPFWeb.Services
{
    public enum AddressSecurityKind
    {
        Blank,
        Https,
        Http,
        Local
    }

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

        public static bool HasPrivateFlag(IReadOnlyList<string>? args)
        {
            if (args == null)
                return false;

            foreach (var arg in args)
            {
                if (arg.Equals("--private", StringComparison.OrdinalIgnoreCase)
                    || arg.Equals("--inprivate", StringComparison.OrdinalIgnoreCase)
                    || arg.Equals("-p", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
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

            if (text.Contains("://", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(text, UriKind.Absolute, out var explicitUri))
                    return false;

                if (explicitUri.Scheme != Uri.UriSchemeHttp && explicitUri.Scheme != Uri.UriSchemeHttps)
                    return false;

                url = explicitUri.ToString();
                return true;
            }

            if (!LooksLikeHostOrUrl(text))
                return false;

            var scheme = IsLocalHostInput(text) ? "http://" : "https://";
            if (!Uri.TryCreate(scheme + text, UriKind.Absolute, out var uri))
                return false;

            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                return false;

            url = uri.ToString();
            return true;
        }

        public static bool ResolveInput(string? input, SearchEngineKind searchEngine, out string url)
        {
            url = string.Empty;
            if (string.IsNullOrWhiteSpace(input))
                return false;

            var text = input.Trim();
            if (TryNormalize(text, out url))
                return true;

            url = BuildSearchUrl(text, searchEngine);
            return true;
        }

        public static string BuildSearchUrl(string query, SearchEngineKind searchEngine)
        {
            var encoded = Uri.EscapeDataString(query.Trim());
            return searchEngine switch
            {
                SearchEngineKind.Naver => "https://search.naver.com/search.naver?query=" + encoded,
                SearchEngineKind.Bing => "https://www.bing.com/search?q=" + encoded,
                SearchEngineKind.DuckDuckGo => "https://duckduckgo.com/?q=" + encoded,
                _ => "https://www.google.com/search?q=" + encoded
            };
        }

        public static AddressSecurityKind GetSecurityKind(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                return AddressSecurityKind.Blank;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return AddressSecurityKind.Blank;

            if (uri.IsLoopback)
                return AddressSecurityKind.Local;

            if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return AddressSecurityKind.Https;

            if (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
                return AddressSecurityKind.Http;

            return AddressSecurityKind.Blank;
        }

        private static bool LooksLikeHostOrUrl(string text)
        {
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch))
                    return false;
            }

            if (IsLocalHostInput(text))
                return true;

            var authority = text;
            var slashIndex = authority.IndexOfAny(new[] { '/', '?', '#' });
            if (slashIndex >= 0)
                authority = authority.Substring(0, slashIndex);

            var host = authority;
            var colonIndex = authority.LastIndexOf(':');
            if (colonIndex > 0 && !authority.Contains(']'))
            {
                var portPart = authority.Substring(colonIndex + 1);
                if (int.TryParse(portPart, out var port) && port is > 0 and <= 65535)
                    host = authority.Substring(0, colonIndex);
            }

            if (IPAddress.TryParse(host.Trim('[', ']'), out _))
                return true;

            if (!host.Contains('.'))
                return false;

            if (host.StartsWith('.') || host.EndsWith('.'))
                return false;

            var lastDot = host.LastIndexOf('.');
            var tld = host.Substring(lastDot + 1);
            if (tld.Length < 2)
                return false;

            foreach (var ch in tld)
            {
                if (char.IsLetter(ch))
                    return true;
            }

            return false;
        }

        private static bool IsLocalHostInput(string text)
        {
            return text.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("127.0.0.1", StringComparison.Ordinal);
        }
    }
}
