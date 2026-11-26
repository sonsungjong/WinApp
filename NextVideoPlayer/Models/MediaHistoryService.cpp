#include "Models/MediaHistoryService.h"
#include <cJSON.h>
#include <algorithm>
#include <cmath>
#include <cwctype>
#include <filesystem>
#include <fstream>
#include <memory>
#include <system_error>

namespace
{
    constexpr std::size_t kMaxRecentFiles = 15;
    constexpr std::size_t kMaxResumeEntries = 200;
    constexpr double kMinResumeSeconds = 3.0;
    constexpr double kEndMarginSeconds = 5.0;
    constexpr double kEndMarginRatio = 0.98;
    constexpr std::size_t kMaxHistoryBytes = 8u * 1024u * 1024u;
    constexpr std::uint64_t kMaxJsonId = (1ULL << 53) - 1;

    // Serialize a complete read/modify/replace across player processes. Lock a
    // separate file because replacing the JSON changes its file identity.
    class HistoryLock
    {
    public:
        explicit HistoryLock(const std::filesystem::path& path)
        {
            std::error_code ec;
            if (path.has_parent_path()) std::filesystem::create_directories(path.parent_path(), ec);
            if (ec) return;
            m_file = CreateFileW((path.wstring() + L".lock").c_str(), GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            OVERLAPPED offset{};
            if (m_file != INVALID_HANDLE_VALUE && !LockFileEx(m_file, LOCKFILE_EXCLUSIVE_LOCK, 0, 1, 0, &offset))
            {
                CloseHandle(m_file);
                m_file = INVALID_HANDLE_VALUE;
            }
        }
        ~HistoryLock()
        {
            if (m_file == INVALID_HANDLE_VALUE) return;
            OVERLAPPED offset{};
            UnlockFileEx(m_file, 0, 1, 0, &offset);
            CloseHandle(m_file);
        }
        HistoryLock(const HistoryLock&) = delete;
        HistoryLock& operator=(const HistoryLock&) = delete;
        explicit operator bool() const { return m_file != INVALID_HANDLE_VALUE; }
    private:
        HANDLE m_file = INVALID_HANDLE_VALUE;
    };

    bool BookmarkLess(const BookmarkItem& a, const BookmarkItem& b)
    {
        if (a.positionSeconds != b.positionSeconds) return a.positionSeconds < b.positionSeconds;
        if (a.isAuto != b.isAuto) return a.isAuto;
        return a.id < b.id;
    }

    bool IsBookmarkId(const cJSON* node)
    {
        return cJSON_IsNumber(node) && node->valuedouble >= 1 && node->valuedouble <= kMaxJsonId &&
            std::floor(node->valuedouble) == node->valuedouble;
    }
}

MediaHistoryService::MediaHistoryService(std::wstring filePath)
    : m_filePath(std::move(filePath))
{
}

std::wstring MediaHistoryService::NormalizeKey(const std::wstring& path)
{
    if (path.empty())
    {
        return {};
    }
    std::wstring normalized = std::filesystem::path(path).lexically_normal().wstring();
    std::transform(normalized.begin(), normalized.end(), normalized.begin(), ::towlower);
    return normalized;
}

std::string MediaHistoryService::ToUtf8(const std::wstring& wide)
{
    if (wide.empty())
    {
        return {};
    }
    const int size = WideCharToMultiByte(
        CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), nullptr, 0, nullptr, nullptr);
    if (size <= 0)
    {
        return {};
    }
    std::string utf8(static_cast<std::size_t>(size), '\0');
    WideCharToMultiByte(
        CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), utf8.data(), size, nullptr, nullptr);
    return utf8;
}

std::wstring MediaHistoryService::FromUtf8(const char* utf8)
{
    if (!utf8 || *utf8 == '\0')
    {
        return {};
    }
    const int size = MultiByteToWideChar(CP_UTF8, 0, utf8, -1, nullptr, 0);
    if (size <= 1)
    {
        return {};
    }
    std::wstring wide(static_cast<std::size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8, -1, wide.data(), size);
    wide.pop_back();
    return wide;
}

void MediaHistoryService::Load()
{
    if (m_filePath.empty()) return;
    HistoryLock lock(m_filePath);
    if (lock) ReadFromDisk();
}

bool MediaHistoryService::Update(const std::function<bool()>& change)
{
    if (m_filePath.empty()) return change();
    HistoryLock lock(m_filePath);
    if (!lock || !ReadFromDisk() || !change()) return false;
    if (WriteToDisk()) return true;
    ReadFromDisk();
    return false;
}

bool MediaHistoryService::ReadFromDisk()
{
    m_recentFiles.clear();
    m_resumePositions.clear();
    m_bookmarks.clear();
    m_nextBookmarkId = 1;

    std::error_code ec;
    const std::filesystem::path fsPath(m_filePath);
    const auto fileSize = std::filesystem::file_size(fsPath, ec);
    if (ec) return ec == std::errc::no_such_file_or_directory;
    if (fileSize == 0) return true;
    if (fileSize > kMaxHistoryBytes) return false;

    std::ifstream in(fsPath, std::ios::binary);
    if (!in.is_open())
    {
        return false;
    }

    std::string json(static_cast<std::size_t>(fileSize), '\0');
    in.read(json.data(), static_cast<std::streamsize>(fileSize));
    const std::streamsize readCount = in.gcount();
    if (readCount != static_cast<std::streamsize>(fileSize))
    {
        return false;
    }
    json.resize(static_cast<std::size_t>(readCount));

    std::unique_ptr<cJSON, decltype(&cJSON_Delete)> root(
        cJSON_ParseWithLength(json.data(), json.size()), &cJSON_Delete);
    if (!root || !cJSON_IsObject(root.get()))
    {
        return true; // Retain the empty-history recovery behavior for malformed JSON.
    }
    const cJSON* nextId = cJSON_GetObjectItemCaseSensitive(root.get(), "nextBookmarkId");
    if (IsBookmarkId(nextId)) m_nextBookmarkId = static_cast<std::uint64_t>(nextId->valuedouble);

    const cJSON* recentArr = cJSON_GetObjectItemCaseSensitive(root.get(), "recentFiles");
    if (cJSON_IsArray(recentArr))
    {
        for (const cJSON* item = recentArr->child; item && m_recentFiles.size() < kMaxRecentFiles; item = item->next)
        {
            if (cJSON_IsString(item) && item->valuestring)
            {
                const std::wstring path = FromUtf8(item->valuestring);
                if (!path.empty())
                {
                    m_recentFiles.push_back(path);
                }
            }
        }
    }

    const cJSON* resumeObj = cJSON_GetObjectItemCaseSensitive(root.get(), "resumePositions");
    if (cJSON_IsObject(resumeObj))
    {
        for (const cJSON* entry = resumeObj->child; entry && m_resumePositions.size() < kMaxResumeEntries; entry = entry->next)
        {
            if (entry->string && cJSON_IsNumber(entry) && std::isfinite(entry->valuedouble) && entry->valuedouble >= kMinResumeSeconds)
            {
                const std::wstring key = NormalizeKey(FromUtf8(entry->string));
                if (!key.empty())
                {
                    m_resumePositions[key] = entry->valuedouble;
                }
            }
        }
    }

    const cJSON* bookmarksObj = cJSON_GetObjectItemCaseSensitive(root.get(), "bookmarks");
    if (cJSON_IsObject(bookmarksObj))
    {
        for (const cJSON* fileEntry = bookmarksObj->child; fileEntry; fileEntry = fileEntry->next)
        {
            if (!fileEntry->string || !cJSON_IsArray(fileEntry))
            {
                continue;
            }
            const std::wstring key = NormalizeKey(FromUtf8(fileEntry->string));
            if (key.empty())
            {
                continue;
            }

            std::vector<BookmarkItem> items;
            for (const cJSON* bNode = fileEntry->child; bNode; bNode = bNode->next)
            {
                if (!cJSON_IsObject(bNode))
                {
                    continue;
                }
                const cJSON* idNode = cJSON_GetObjectItemCaseSensitive(bNode, "id");
                const cJSON* posNode = cJSON_GetObjectItemCaseSensitive(bNode, "pos");
                const cJSON* noteNode = cJSON_GetObjectItemCaseSensitive(bNode, "note");
                if (!cJSON_IsNumber(posNode) || !std::isfinite(posNode->valuedouble))
                {
                    continue;
                }

                BookmarkItem bm;
                bm.id = IsBookmarkId(idNode)
                    ? static_cast<std::uint64_t>(idNode->valuedouble)
                    : m_nextBookmarkId++;
                m_nextBookmarkId = (std::max)(m_nextBookmarkId, bm.id + 1);
                bm.positionSeconds = (std::max)(0.0, posNode->valuedouble);
                if (cJSON_IsString(noteNode) && noteNode->valuestring)
                {
                    bm.note = FromUtf8(noteNode->valuestring);
                }
                items.push_back(std::move(bm));
            }

            if (!items.empty())
            {
                std::sort(items.begin(), items.end(), BookmarkLess);
                m_bookmarks[key] = std::move(items);
            }
        }
    }
    return true;
}

bool MediaHistoryService::WriteToDisk() const
{
    std::error_code ec;
    const std::filesystem::path targetPath(m_filePath);
    std::unique_ptr<cJSON, decltype(&cJSON_Delete)> root(cJSON_CreateObject(), &cJSON_Delete);
    if (!root)
    {
        return false;
    }
    cJSON_AddNumberToObject(root.get(), "version", 1);
    cJSON_AddNumberToObject(root.get(), "nextBookmarkId", static_cast<double>(m_nextBookmarkId));

    cJSON* recentArr = cJSON_AddArrayToObject(root.get(), "recentFiles");
    if (recentArr)
    {
        for (const auto& path : m_recentFiles)
        {
            const std::string utf8 = ToUtf8(path);
            if (!utf8.empty())
            {
                cJSON_AddItemToArray(recentArr, cJSON_CreateString(utf8.c_str()));
            }
        }
    }

    cJSON* resumeObj = cJSON_AddObjectToObject(root.get(), "resumePositions");
    if (resumeObj)
    {
        for (const auto& [key, pos] : m_resumePositions)
        {
            const std::string utf8Key = ToUtf8(key);
            if (!utf8Key.empty())
            {
                cJSON_AddNumberToObject(resumeObj, utf8Key.c_str(), pos);
            }
        }
    }

    cJSON* bookmarksObj = cJSON_AddObjectToObject(root.get(), "bookmarks");
    if (bookmarksObj)
    {
        for (const auto& [key, items] : m_bookmarks)
        {
            if (items.empty())
            {
                continue;
            }
            const std::string utf8Key = ToUtf8(key);
            if (utf8Key.empty())
            {
                continue;
            }
            cJSON* arr = cJSON_CreateArray();
            if (!arr)
            {
                continue;
            }
            for (const auto& item : items)
            {
                cJSON* obj = cJSON_CreateObject();
                if (!obj)
                {
                    continue;
                }
                cJSON_AddNumberToObject(obj, "id", static_cast<double>(item.id));
                cJSON_AddNumberToObject(obj, "pos", item.positionSeconds);
                cJSON_AddStringToObject(obj, "note", ToUtf8(item.note).c_str());
                cJSON_AddItemToArray(arr, obj);
            }
            cJSON_AddItemToObject(bookmarksObj, utf8Key.c_str(), arr);
        }
    }

    std::unique_ptr<char, decltype(&cJSON_free)> printed(cJSON_PrintUnformatted(root.get()), &cJSON_free);
    if (!printed)
    {
        return false;
    }
    const std::size_t len = std::strlen(printed.get());
    if (len > kMaxHistoryBytes) return false;

    const std::filesystem::path tempPath = targetPath.wstring() + L".tmp";
    std::ofstream out(tempPath, std::ios::binary | std::ios::trunc);
    if (!out.is_open())
    {
        return false;
    }
    out.write(printed.get(), static_cast<std::streamsize>(len));
    out.close();
    if (out && MoveFileExW(tempPath.c_str(), targetPath.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
        return true;
    std::filesystem::remove(tempPath, ec);
    return false;
}

void MediaHistoryService::RecordRecentFile(const std::wstring& path)
{
    if (path.empty())
    {
        return;
    }
    const std::wstring targetKey = NormalizeKey(path);
    Update([&]() {
        std::erase_if(m_recentFiles, [&](const std::wstring& existing) {
            return NormalizeKey(existing) == targetKey;
        });
        m_recentFiles.insert(m_recentFiles.begin(), path);
        if (m_recentFiles.size() > kMaxRecentFiles) m_recentFiles.resize(kMaxRecentFiles);
        return true;
    });
}

const std::vector<std::wstring>& MediaHistoryService::GetRecentFiles() const
{
    return m_recentFiles;
}

void MediaHistoryService::ClearRecentFiles()
{
    Update([&]() {
        if (m_recentFiles.empty()) return false;
        m_recentFiles.clear();
        return true;
    });
}

void MediaHistoryService::SetResumePosition(const std::wstring& path, double positionSeconds, double durationSeconds)
{
    const std::wstring key = NormalizeKey(path);
    if (key.empty())
    {
        return;
    }

    const bool tooNearStart = positionSeconds < kMinResumeSeconds;
    if (tooNearStart)
    {
        return;
    }

    const bool nearEnd = (durationSeconds > 0.0) &&
        (positionSeconds >= durationSeconds - kEndMarginSeconds ||
         (positionSeconds / durationSeconds) >= kEndMarginRatio);

    if (nearEnd)
    {
        ClearResumePosition(path);
        return;
    }

    Update([&]() {
        auto existing = m_resumePositions.find(key);
        if (existing != m_resumePositions.end() && std::abs(existing->second - positionSeconds) < 0.5)
            return false;
        if (existing == m_resumePositions.end() && m_resumePositions.size() >= kMaxResumeEntries)
            m_resumePositions.erase(m_resumePositions.begin());
        m_resumePositions[key] = positionSeconds;
        return true;
    });
}

void MediaHistoryService::ClearResumePosition(const std::wstring& path)
{
    const std::wstring key = NormalizeKey(path);
    if (key.empty())
    {
        return;
    }
    Update([&]() { return m_resumePositions.erase(key) > 0; });
}

std::optional<double> MediaHistoryService::GetResumePosition(const std::wstring& path) const
{
    const std::wstring key = NormalizeKey(path);
    if (key.empty())
    {
        return std::nullopt;
    }
    const auto it = m_resumePositions.find(key);
    if (it == m_resumePositions.end())
    {
        return std::nullopt;
    }
    return it->second;
}

std::vector<BookmarkItem> MediaHistoryService::GetBookmarks(const std::wstring& path) const
{
    const std::wstring key = NormalizeKey(path);
    if (key.empty())
    {
        return {};
    }
    const auto it = m_bookmarks.find(key);
    if (it == m_bookmarks.end())
    {
        return {};
    }
    return it->second;
}

std::vector<BookmarkItem> MediaHistoryService::GetCombinedBookmarks(const std::wstring& path) const
{
    std::vector<BookmarkItem> combined = GetBookmarks(path);
    const auto autoPos = GetResumePosition(path);
    if (autoPos.has_value())
    {
        BookmarkItem autoItem;
        autoItem.id = 0;
        autoItem.positionSeconds = *autoPos;
        autoItem.note.clear();
        autoItem.isAuto = true;
        combined.push_back(std::move(autoItem));
    }
    std::sort(combined.begin(), combined.end(), BookmarkLess);
    return combined;
}

BookmarkItem MediaHistoryService::AddBookmark(const std::wstring& path, double positionSeconds, const std::wstring& note)
{
    BookmarkItem item;
    const std::wstring key = NormalizeKey(path);
    if (key.empty())
    {
        return item;
    }

    const bool saved = Update([&]() {
        if (m_nextBookmarkId >= kMaxJsonId) return false;
        item.id = m_nextBookmarkId++;
        item.positionSeconds = (std::max)(0.0, positionSeconds);
        item.note = note;
        auto& list = m_bookmarks[key];
        list.insert(std::lower_bound(list.begin(), list.end(), item, BookmarkLess), item);
        return true;
    });
    return saved ? item : BookmarkItem{};
}

bool MediaHistoryService::UpdateBookmarkNote(const std::wstring& path, std::uint64_t id, const std::wstring& note)
{
    const std::wstring key = NormalizeKey(path);
    return Update([&]() {
        const auto it = m_bookmarks.find(key);
        if (it == m_bookmarks.end()) return false;
        for (auto& item : it->second)
        {
            if (item.id == id)
            {
                item.note = note;
                return true;
            }
        }
        return false;
    });
}

bool MediaHistoryService::RemoveBookmark(const std::wstring& path, std::uint64_t id)
{
    const std::wstring key = NormalizeKey(path);
    return Update([&]() {
        const auto it = m_bookmarks.find(key);
        if (it == m_bookmarks.end()) return false;
        auto& list = it->second;
        if (std::erase_if(list, [id](const BookmarkItem& item) { return item.id == id; }) == 0)
            return false;
        if (list.empty()) m_bookmarks.erase(it);
        return true;
    });
}

void MediaHistoryService::ClearBookmarks(const std::wstring& path)
{
    const std::wstring key = NormalizeKey(path);
    Update([&]() { return m_bookmarks.erase(key) > 0; });
}

