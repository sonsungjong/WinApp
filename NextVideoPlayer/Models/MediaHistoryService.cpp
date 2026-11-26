#include "Models/MediaHistoryService.h"
#include <cJSON.h>
#include <algorithm>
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
    m_recentFiles.clear();
    m_resumePositions.clear();
    m_bookmarks.clear();
    m_nextBookmarkId = 1;

    if (m_filePath.empty())
    {
        return;
    }

    std::error_code ec;
    const std::filesystem::path fsPath(m_filePath);
    const auto fileSize = std::filesystem::file_size(fsPath, ec);
    if (ec || fileSize == 0 || fileSize > 8u * 1024u * 1024u)
    {
        return;
    }

    std::ifstream in(fsPath, std::ios::binary);
    if (!in.is_open())
    {
        return;
    }

    std::string json(static_cast<std::size_t>(fileSize), '\0');
    in.read(json.data(), static_cast<std::streamsize>(fileSize));
    const std::streamsize readCount = in.gcount();
    if (readCount <= 0)
    {
        return;
    }
    json.resize(static_cast<std::size_t>(readCount));

    std::unique_ptr<cJSON, decltype(&cJSON_Delete)> root(
        cJSON_ParseWithLength(json.data(), json.size()), &cJSON_Delete);
    if (!root || !cJSON_IsObject(root.get()))
    {
        return;
    }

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
            if (entry->string && cJSON_IsNumber(entry) && entry->valuedouble >= kMinResumeSeconds)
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
                if (!cJSON_IsNumber(posNode))
                {
                    continue;
                }

                BookmarkItem bm;
                bm.id = (cJSON_IsNumber(idNode) && idNode->valuedouble >= 1.0)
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
                std::sort(items.begin(), items.end(), [](const BookmarkItem& a, const BookmarkItem& b) {
                    return a.positionSeconds < b.positionSeconds;
                });
                m_bookmarks[key] = std::move(items);
            }
        }
    }
}

void MediaHistoryService::Save() const
{
    if (m_filePath.empty())
    {
        return;
    }

    std::error_code ec;
    const std::filesystem::path targetPath(m_filePath);
    if (!targetPath.parent_path().empty())
    {
        std::filesystem::create_directories(targetPath.parent_path(), ec);
    }

    std::unique_ptr<cJSON, decltype(&cJSON_Delete)> root(cJSON_CreateObject(), &cJSON_Delete);
    if (!root)
    {
        return;
    }
    cJSON_AddNumberToObject(root.get(), "version", 1);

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
        return;
    }

    const std::filesystem::path tempPath = targetPath.wstring() + L".tmp";
    std::ofstream out(tempPath, std::ios::binary | std::ios::trunc);
    if (!out.is_open())
    {
        return;
    }
    const std::size_t len = std::strlen(printed.get());
    out.write(printed.get(), static_cast<std::streamsize>(len));
    out.close();
    if (!out)
    {
        std::filesystem::remove(tempPath, ec);
        return;
    }
    if (!MoveFileExW(tempPath.c_str(), targetPath.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
    {
        std::filesystem::copy_file(tempPath, targetPath, std::filesystem::copy_options::overwrite_existing, ec);
        std::filesystem::remove(tempPath, ec);
    }
}

void MediaHistoryService::RecordRecentFile(const std::wstring& path)
{
    if (path.empty())
    {
        return;
    }
    const std::wstring targetKey = NormalizeKey(path);
    m_recentFiles.erase(
        std::remove_if(m_recentFiles.begin(), m_recentFiles.end(), [&](const std::wstring& existing) {
            return NormalizeKey(existing) == targetKey;
        }),
        m_recentFiles.end());
    m_recentFiles.insert(m_recentFiles.begin(), path);
    if (m_recentFiles.size() > kMaxRecentFiles)
    {
        m_recentFiles.resize(kMaxRecentFiles);
    }
    Save();
}

const std::vector<std::wstring>& MediaHistoryService::GetRecentFiles() const
{
    return m_recentFiles;
}

void MediaHistoryService::ClearRecentFiles()
{
    if (m_recentFiles.empty())
    {
        return;
    }
    m_recentFiles.clear();
    Save();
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
        if (m_resumePositions.erase(key) > 0)
        {
            Save();
        }
        return;
    }

    auto existing = m_resumePositions.find(key);
    if (existing != m_resumePositions.end() && std::abs(existing->second - positionSeconds) < 0.5)
    {
        return;
    }

    if (existing == m_resumePositions.end() && m_resumePositions.size() >= kMaxResumeEntries)
    {
        m_resumePositions.erase(m_resumePositions.begin());
    }
    m_resumePositions[key] = positionSeconds;
    Save();
}

void MediaHistoryService::ClearResumePosition(const std::wstring& path)
{
    const std::wstring key = NormalizeKey(path);
    if (key.empty())
    {
        return;
    }
    if (m_resumePositions.erase(key) > 0)
    {
        Save();
    }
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
    std::sort(combined.begin(), combined.end(), [](const BookmarkItem& a, const BookmarkItem& b) {
        if (std::abs(a.positionSeconds - b.positionSeconds) > 0.001)
        {
            return a.positionSeconds < b.positionSeconds;
        }
        if (a.isAuto != b.isAuto)
        {
            return a.isAuto;
        }
        return a.id < b.id;
    });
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

    item.id = m_nextBookmarkId++;
    item.positionSeconds = (std::max)(0.0, positionSeconds);
    item.note = note;

    auto& list = m_bookmarks[key];
    list.push_back(item);
    std::sort(list.begin(), list.end(), [](const BookmarkItem& a, const BookmarkItem& b) {
        if (std::abs(a.positionSeconds - b.positionSeconds) > 0.001)
        {
            return a.positionSeconds < b.positionSeconds;
        }
        return a.id < b.id;
    });
    Save();
    return item;
}

bool MediaHistoryService::UpdateBookmarkNote(const std::wstring& path, std::uint64_t id, const std::wstring& note)
{
    const std::wstring key = NormalizeKey(path);
    const auto it = m_bookmarks.find(key);
    if (it == m_bookmarks.end())
    {
        return false;
    }
    for (auto& item : it->second)
    {
        if (item.id == id)
        {
            item.note = note;
            Save();
            return true;
        }
    }
    return false;
}

bool MediaHistoryService::RemoveBookmark(const std::wstring& path, std::uint64_t id)
{
    const std::wstring key = NormalizeKey(path);
    const auto it = m_bookmarks.find(key);
    if (it == m_bookmarks.end())
    {
        return false;
    }
    auto& list = it->second;
    const std::size_t before = list.size();
    list.erase(
        std::remove_if(list.begin(), list.end(), [id](const BookmarkItem& item) { return item.id == id; }),
        list.end());
    if (list.size() == before)
    {
        return false;
    }
    if (list.empty())
    {
        m_bookmarks.erase(it);
    }
    Save();
    return true;
}

void MediaHistoryService::ClearBookmarks(const std::wstring& path)
{
    const std::wstring key = NormalizeKey(path);
    if (m_bookmarks.erase(key) > 0)
    {
        Save();
    }
}

