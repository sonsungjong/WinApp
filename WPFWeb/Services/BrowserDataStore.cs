using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WPFWeb.Model;

namespace WPFWeb.Services
{
    public sealed class BrowserDataStore
    {
        private const int MaxHistoryEntries = 500;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly string _rootDirectory;

        public BrowserDataStore()
            : this(BrowserSession.AppRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)))
        {
        }

        public BrowserDataStore(string rootDirectory)
        {
            _rootDirectory = rootDirectory;
        }

        public string RootDirectory => _rootDirectory;
        public string SettingsPath => Path.Combine(_rootDirectory, "settings.json");
        public string BookmarksPath => Path.Combine(_rootDirectory, "bookmarks.json");
        public string HistoryPath => Path.Combine(_rootDirectory, "history.json");
        public string LogPath => Path.Combine(_rootDirectory, "logs", "browser.log");

        public BrowserSettings LoadSettings()
        {
            return LoadJson(SettingsPath, BrowserSettings.CreateDefault).Normalize();
        }

        public void SaveSettings(BrowserSettings settings)
        {
            SaveJson(SettingsPath, settings.Normalize());
        }

        public List<BookmarkItem> LoadBookmarks()
        {
            return LoadJson(BookmarksPath, () => new List<BookmarkItem>());
        }

        public void SaveBookmarks(IReadOnlyCollection<BookmarkItem> bookmarks)
        {
            SaveJson(BookmarksPath, bookmarks);
        }

        public List<HistoryItem> LoadHistory()
        {
            return LoadJson(HistoryPath, () => new List<HistoryItem>());
        }

        public void SaveHistory(IReadOnlyList<HistoryItem> history)
        {
            if (history.Count > MaxHistoryEntries)
            {
                var trimmed = new List<HistoryItem>(MaxHistoryEntries);
                for (var i = 0; i < MaxHistoryEntries; i++)
                    trimmed.Add(history[i]);
                SaveJson(HistoryPath, trimmed);
                return;
            }

            SaveJson(HistoryPath, history);
        }

        private T LoadJson<T>(string path, Func<T> fallback)
        {
            try
            {
                if (!File.Exists(path))
                    return fallback();

                var json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json))
                    return fallback();

                return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? fallback();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                BrowserLog.Write("Could not read " + Path.GetFileName(path) + ": " + ex.Message);
                return fallback();
            }
        }

        private void SaveJson<T>(string path, T value)
        {
            try
            {
                Directory.CreateDirectory(_rootDirectory);
                var tempPath = path + ".tmp";
                var json = JsonSerializer.Serialize(value, JsonOptions);
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                BrowserLog.Write("Could not write " + Path.GetFileName(path) + ": " + ex.Message);
            }
        }
    }
}

