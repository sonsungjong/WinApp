#pragma once

#include "framework.h"
#include <cstdint>
#include <functional>
#include <optional>
#include <string>
#include <unordered_map>
#include <vector>

struct BookmarkItem
{
    std::uint64_t id = 0;
    double positionSeconds = 0.0;
    std::wstring note;
    bool isAuto = false;
};

class MediaHistoryService
{
public:
    explicit MediaHistoryService(std::wstring filePath);

    void Load();

    void RecordRecentFile(const std::wstring& path);
    const std::vector<std::wstring>& GetRecentFiles() const;
    void ClearRecentFiles();

    void SetResumePosition(const std::wstring& path, double positionSeconds, double durationSeconds);
    void ClearResumePosition(const std::wstring& path);
    std::optional<double> GetResumePosition(const std::wstring& path) const;

    std::vector<BookmarkItem> GetBookmarks(const std::wstring& path) const;
    std::vector<BookmarkItem> GetCombinedBookmarks(const std::wstring& path) const;
    BookmarkItem AddBookmark(const std::wstring& path, double positionSeconds, const std::wstring& note);
    bool UpdateBookmarkNote(const std::wstring& path, std::uint64_t id, const std::wstring& note);
    bool RemoveBookmark(const std::wstring& path, std::uint64_t id);
    void ClearBookmarks(const std::wstring& path);

private:
    bool Update(const std::function<bool()>& change);
    bool ReadFromDisk();
    bool WriteToDisk() const;
    static std::wstring NormalizeKey(const std::wstring& path);
    static std::string ToUtf8(const std::wstring& wide);
    static std::wstring FromUtf8(const char* utf8);

    std::wstring m_filePath;
    std::vector<std::wstring> m_recentFiles;
    std::unordered_map<std::wstring, double> m_resumePositions;
    std::unordered_map<std::wstring, std::vector<BookmarkItem>> m_bookmarks;
    std::uint64_t m_nextBookmarkId = 1;
};

