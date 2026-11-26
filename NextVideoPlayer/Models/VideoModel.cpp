#include "Models/VideoModel.h"
#include "Models/PlaybackSpeed.h"
#include "Models/SubtitleNormalizer.h"
#include "Models/UiLanguage.h"
#include <algorithm>
#include <clocale>
#include <cstring>
#include <cwctype>
#include <filesystem>
#include <system_error>
#include <mpv/client.h>

#pragma comment(lib, "libmpv.lib")

namespace
{
    struct MpvNodeGuard
    {
        mpv_node& node;
        ~MpvNodeGuard() { mpv_free_node_contents(&node); }
    };

    const mpv_node* FindMapValue(const mpv_node& mapNode, const char* key)
    {
        if (mapNode.format != MPV_FORMAT_NODE_MAP || !mapNode.u.list)
        {
            return nullptr;
        }
        const auto* list = mapNode.u.list;
        for (int i = 0; i < list->num; ++i)
        {
            if (list->keys && list->keys[i] && std::strcmp(list->keys[i], key) == 0)
            {
                return &list->values[i];
            }
        }
        return nullptr;
    }

    const char* GetMapString(const mpv_node& mapNode, const char* key)
    {
        const mpv_node* val = FindMapValue(mapNode, key);
        if (val && val->format == MPV_FORMAT_STRING && val->u.string)
        {
            return val->u.string;
        }
        return "";
    }

    bool GetMapFlag(const mpv_node& mapNode, const char* key)
    {
        const mpv_node* val = FindMapValue(mapNode, key);
        return val && val->format == MPV_FORMAT_FLAG && val->u.flag != 0;
    }

    std::int64_t GetMapInt64(const mpv_node& mapNode, const char* key, std::int64_t fallback = -1)
    {
        const mpv_node* val = FindMapValue(mapNode, key);
        if (val && val->format == MPV_FORMAT_INT64)
        {
            return val->u.int64;
        }
        return fallback;
    }
}

VideoModel::~VideoModel()
{
    if (m_mpv)
    {
        mpv_terminate_destroy(m_mpv);
        m_mpv = nullptr;
    }
    CleanupTempSubtitles();
}

bool VideoModel::Initialize(HWND videoHwnd)
{
    if (m_mpv)
    {
        return true;
    }

    std::setlocale(LC_NUMERIC, "C");

    m_mpv = mpv_create();
    if (!m_mpv)
    {
        return false;
    }

    int64_t wid = reinterpret_cast<int64_t>(videoHwnd);
    mpv_set_option(m_mpv, "wid", MPV_FORMAT_INT64, &wid);
    mpv_set_option_string(m_mpv, "vo", "gpu");
    mpv_set_option_string(m_mpv, "gpu-api", "d3d11");
    mpv_set_option_string(m_mpv, "d3d11-flip", "no");
    mpv_set_option_string(m_mpv, "hwdec", "auto");
    // Losing an audio device must not interrupt unattended video playback.
    mpv_set_option_string(m_mpv, "audio-fallback-to-null", "yes");
    mpv_set_option_string(m_mpv, "keep-open", "no");
    mpv_set_option_string(m_mpv, "force-window", "yes");
    mpv_set_option_string(m_mpv, "loop-file", "no");
    mpv_set_option_string(m_mpv, "sub-auto", "fuzzy");
    mpv_set_option_string(m_mpv, "sub-codepage", "auto");
    mpv_set_option_string(m_mpv, "input-default-bindings", "no");
    mpv_set_option_string(m_mpv, "input-vo-keyboard", "no");
    // The view owns cursor visibility and its fullscreen inactivity timer.
    mpv_set_option_string(m_mpv, "cursor-autohide", "no");

    if (mpv_initialize(m_mpv) < 0)
    {
        mpv_terminate_destroy(m_mpv);
        m_mpv = nullptr;
        return false;
    }

    SetVolume(m_volume);
    SetMuted(m_isMuted);
    SetSpeed(m_speed);
    SetSubtitleVisible(m_subtitleVisible);
    SetSubtitleScale(m_subtitleScale);

    return true;
}

bool VideoModel::OpenFile(const std::wstring& filePath)
{
    return LoadFileInternal(filePath);
}

bool VideoModel::LoadFileInternal(const std::wstring& filePath)
{
    if (!m_mpv || filePath.empty())
    {
        return false;
    }

    DWORD attributes = GetFileAttributesW(filePath.c_str());
    if (attributes == INVALID_FILE_ATTRIBUTES || (attributes & FILE_ATTRIBUTE_DIRECTORY))
    {
        return false;
    }

    // The previous file's time-pos and duration are available until loadfile.
    if (m_mediaReady && m_onMediaClosing) m_onMediaClosing(false);
    ClearABLoop();
    m_subtitleDelay = 0.0;
    mpv_set_property(m_mpv, "sub-delay", MPV_FORMAT_DOUBLE, &m_subtitleDelay);
    m_pendingSubtitles.clear();
    CleanupTempSubtitles();
    m_normalizedPathToTitle.clear();

    std::string utf8Path = ToUtf8(filePath);
    const char* cmd[] = { "loadfile", utf8Path.c_str(), "replace", nullptr };
    if (mpv_command(m_mpv, cmd) < 0)
    {
        return false;
    }

    // A replaced file may still have pending events in libmpv's event queue.
    if (mpv_get_property(m_mpv, "playlist/0/id", MPV_FORMAT_INT64, &m_playbackEntryId) < 0)
    {
        Stop();
        return false;
    }

    int pauseFlag = 0;
    mpv_set_property(m_mpv, "pause", MPV_FORMAT_FLAG, &pauseFlag);

    m_filePath = filePath;
    ++m_mediaGeneration;
    m_pendingSeek.reset();
    m_state = PlaybackState::Playing;
    m_mediaReady = false;
    m_loading = true;
    m_mediaError.clear();
    return true;
}

void VideoModel::Play()
{
    if (!m_mpv || !HasMedia())
    {
        return;
    }

    if (m_state == PlaybackState::Stopped)
    {
        LoadFileInternal(m_filePath);
        return;
    }

    int pauseFlag = 0;
    mpv_set_property(m_mpv, "pause", MPV_FORMAT_FLAG, &pauseFlag);
    m_state = PlaybackState::Playing;
}

void VideoModel::Pause()
{
    if (!m_mpv || m_state != PlaybackState::Playing)
    {
        return;
    }

    int pauseFlag = 1;
    mpv_set_property(m_mpv, "pause", MPV_FORMAT_FLAG, &pauseFlag);
    m_state = PlaybackState::Paused;
}

void VideoModel::Stop()
{
    if (m_mediaReady && m_onMediaClosing) m_onMediaClosing(false);
    m_mediaReady = false;
    m_loading = false;
    m_playbackEntryId = -1;
    m_pendingSeek.reset();
    if (m_mpv)
    {
        const char* cmd[] = { "stop", nullptr };
        mpv_command(m_mpv, cmd);
    }

    m_state = PlaybackState::Stopped;
}

void VideoModel::ProcessEvents()
{
    while (m_mpv)
    {
        mpv_event* event = mpv_wait_event(m_mpv, 0.0);
        if (!event || event->event_id == MPV_EVENT_NONE)
        {
            break;
        }

        if (event->event_id == MPV_EVENT_START_FILE)
        {
            const auto* start = static_cast<const mpv_event_start_file*>(event->data);
            m_eventEntryId = start ? start->playlist_entry_id : -1;
        }
        else if (event->event_id == MPV_EVENT_FILE_LOADED && m_eventEntryId == m_playbackEntryId && m_playbackEntryId >= 0)
        {
            m_mediaReady = true;
            m_loading = false;
            if (m_pendingSeek)
            {
                SeekAbsolute(*m_pendingSeek);
                m_pendingSeek.reset();
            }
            if (!m_pendingSubtitles.empty())
            {
                auto pending = std::move(m_pendingSubtitles);
                m_pendingSubtitles.clear();
                for (const auto& subPath : pending)
                {
                    LoadSubtitleFileNow(subPath);
                }
            }
            else
            {
                TryAutoNormalizeOrLoadSmi();
            }
            if (m_onMediaLoaded)
            {
                m_onMediaLoaded();
            }
        }
        else if (event->event_id == MPV_EVENT_END_FILE)
        {
            auto* endFile = static_cast<mpv_event_end_file*>(event->data);
            if (!endFile || m_playbackEntryId < 0 || endFile->playlist_entry_id != m_playbackEntryId)
            {
                continue;
            }

            m_playbackEntryId = -1;
            m_pendingSeek.reset();
            m_mediaReady = false;
            m_loading = false;
            if (endFile->reason == MPV_END_FILE_REASON_EOF)
            {
                m_state = PlaybackState::Stopped;
                if (m_onMediaClosing) m_onMediaClosing(true);
                if (m_onPlaybackEnded) m_onPlaybackEnded();
            }
            else if (endFile->reason == MPV_END_FILE_REASON_ERROR)
            {
                m_mediaError = mpv_error_string(endFile->error);
                m_state = PlaybackState::Stopped;
            }
        }
    }
}

void VideoModel::SeekAbsolute(double seconds)
{
    if (!m_mpv || m_state == PlaybackState::Stopped)
    {
        return;
    }

    if (m_loading)
    {
        m_pendingSeek = seconds;
        return;
    }
    double duration = GetDuration();
    if (duration > 0.0)
    {
        seconds = std::clamp(seconds, 0.0, duration);
    }
    else if (seconds < 0.0)
    {
        seconds = 0.0;
    }

    mpv_set_property(m_mpv, "time-pos", MPV_FORMAT_DOUBLE, &seconds);
}

void VideoModel::SeekRelative(double deltaSeconds)
{
    if (!m_mpv || m_state == PlaybackState::Stopped)
    {
        return;
    }

    double target = GetPosition() + deltaSeconds;
    SeekAbsolute(target);
}

double VideoModel::GetPosition() const
{
    if (!m_mpv || m_state == PlaybackState::Stopped)
    {
        return 0.0;
    }

    double pos = 0.0;
    if (mpv_get_property(m_mpv, "time-pos", MPV_FORMAT_DOUBLE, &pos) < 0)
    {
        return 0.0;
    }
    return std::max(0.0, pos);
}

double VideoModel::GetDuration() const
{
    if (!m_mpv || m_state == PlaybackState::Stopped)
    {
        return 0.0;
    }

    double duration = 0.0;
    if (mpv_get_property(m_mpv, "duration", MPV_FORMAT_DOUBLE, &duration) < 0)
    {
        return 0.0;
    }
    return std::max(0.0, duration);
}

void VideoModel::SetVolume(int volume)
{
    m_volume = std::clamp(volume, 0, 100);
    if (m_mpv)
    {
        double vol = static_cast<double>(m_volume);
        mpv_set_property(m_mpv, "volume", MPV_FORMAT_DOUBLE, &vol);
    }
}

int VideoModel::GetVolume() const
{
    return m_volume;
}

void VideoModel::SetMuted(bool muted)
{
    m_isMuted = muted;
    if (m_mpv)
    {
        int flag = muted ? 1 : 0;
        mpv_set_property(m_mpv, "mute", MPV_FORMAT_FLAG, &flag);
    }
}

bool VideoModel::IsMuted() const
{
    return m_isMuted;
}

void VideoModel::SetSpeed(double speed)
{
    m_speed = PlaybackSpeed::Clamp(speed);
    if (m_mpv)
    {
        mpv_set_property(m_mpv, "speed", MPV_FORMAT_DOUBLE, &m_speed);
    }
}

double VideoModel::GetSpeed() const
{
    return m_speed;
}

void VideoModel::SetRepeat(bool enabled)
{
    // PlaylistPresenter applies repeat to the active playback queue.
    m_isRepeatEnabled = enabled;
}

bool VideoModel::IsRepeatEnabled() const
{
    return m_isRepeatEnabled;
}

void VideoModel::SetABLoopA()
{
    if (!m_mpv || m_state == PlaybackState::Stopped)
    {
        return;
    }

    m_abLoopA = GetPosition();
    mpv_set_property(m_mpv, "ab-loop-a", MPV_FORMAT_DOUBLE, &m_abLoopA);
}

void VideoModel::SetABLoopB()
{
    if (!m_mpv || m_state == PlaybackState::Stopped)
    {
        return;
    }

    m_abLoopB = GetPosition();
    mpv_set_property(m_mpv, "ab-loop-b", MPV_FORMAT_DOUBLE, &m_abLoopB);
}

void VideoModel::ClearABLoop()
{
    m_abLoopA = -1.0;
    m_abLoopB = -1.0;
    if (m_mpv)
    {
        mpv_set_property_string(m_mpv, "ab-loop-a", "no");
        mpv_set_property_string(m_mpv, "ab-loop-b", "no");
    }
}

double VideoModel::GetABLoopA() const
{
    return m_abLoopA;
}

double VideoModel::GetABLoopB() const
{
    return m_abLoopB;
}

bool VideoModel::LoadSubtitleFile(const std::wstring& subFilePath)
{
    if (!m_mpv || !HasMedia() || subFilePath.empty())
    {
        return false;
    }

    if (m_loading && !m_mediaReady)
    {
        m_pendingSubtitles.push_back(subFilePath);
        return true;
    }

    return LoadSubtitleFileNow(subFilePath);
}

bool VideoModel::LoadSubtitleFileNow(const std::wstring& subFilePath)
{
    if (!m_mpv || !HasMedia() || subFilePath.empty())
    {
        return false;
    }

    const std::wstring originalTitle = std::filesystem::path(subFilePath).filename().wstring();
    std::wstring loadPath = subFilePath;
    if (SubtitleNormalizer::IsSmiPath(subFilePath) && SubtitleNormalizer::NeedsSmiNormalization(subFilePath))
    {
        const std::wstring tempPath = SubtitleNormalizer::WriteNormalizedSmiTempFile(subFilePath, ++m_subtitleTempCounter);
        if (!tempPath.empty())
        {
            loadPath = tempPath;
            m_tempSubtitleFiles.push_back(tempPath);
            m_normalizedPathToTitle[ToLowerPath(tempPath)] = originalTitle;
        }
    }

    const std::string utf8Path = ToUtf8(loadPath);
    const std::string utf8Title = ToUtf8(originalTitle);
    const char* cmd[] = {
        "sub-add",
        utf8Path.c_str(),
        "select",
        utf8Title.empty() ? nullptr : utf8Title.c_str(),
        nullptr
    };
    return mpv_command(m_mpv, cmd) >= 0;
}

void VideoModel::TryAutoNormalizeOrLoadSmi()
{
    if (!m_mpv || !HasMedia())
    {
        return;
    }

    mpv_node node{};
    bool hasSelectedSub = false;
    std::wstring externalSmiToNormalize;
    std::int64_t externalSmiOldId = -1;

    if (mpv_get_property(m_mpv, "track-list", MPV_FORMAT_NODE, &node) >= 0)
    {
        MpvNodeGuard guard{ node };
        if (node.format == MPV_FORMAT_NODE_ARRAY && node.u.list)
        {
            for (int i = 0; i < node.u.list->num; ++i)
            {
                const mpv_node& track = node.u.list->values[i];
                if (std::strcmp(GetMapString(track, "type"), "sub") != 0 || !GetMapFlag(track, "selected"))
                {
                    continue;
                }
                hasSelectedSub = true;
                if (GetMapFlag(track, "external"))
                {
                    const std::wstring extPath = FromUtf8(GetMapString(track, "external-filename"));
                    if (SubtitleNormalizer::IsSmiPath(extPath) &&
                        m_normalizedPathToTitle.find(ToLowerPath(extPath)) == m_normalizedPathToTitle.end() &&
                        SubtitleNormalizer::NeedsSmiNormalization(extPath))
                    {
                        externalSmiToNormalize = extPath;
                        externalSmiOldId = GetMapInt64(track, "id", -1);
                    }
                }
                break;
            }
        }
    }

    if (!externalSmiToNormalize.empty())
    {
        if (LoadSubtitleFileNow(externalSmiToNormalize) && externalSmiOldId >= 0)
        {
            const std::string idStr = std::to_string(externalSmiOldId);
            const char* cmd[] = { "sub-remove", idStr.c_str(), nullptr };
            mpv_command(m_mpv, cmd);
        }
        return;
    }

    if (!hasSelectedSub)
    {
        const std::wstring candidate = SubtitleNormalizer::FindMatchingSmiForVideo(m_filePath);
        if (!candidate.empty())
        {
            LoadSubtitleFileNow(candidate);
        }
    }
}

void VideoModel::CleanupTempSubtitles()
{
    std::error_code ec;
    for (const auto& tempPath : m_tempSubtitleFiles)
    {
        std::filesystem::remove(tempPath, ec);
    }
    m_tempSubtitleFiles.clear();
}

std::wstring VideoModel::GetActiveSubtitleName() const
{
    if (!m_mpv || !HasMedia())
    {
        return {};
    }

    mpv_node node{};
    if (mpv_get_property(m_mpv, "track-list", MPV_FORMAT_NODE, &node) >= 0)
    {
        MpvNodeGuard guard{ node };
        if (node.format == MPV_FORMAT_NODE_ARRAY && node.u.list)
        {
            for (int i = 0; i < node.u.list->num; ++i)
            {
                const mpv_node& track = node.u.list->values[i];
                if (std::strcmp(GetMapString(track, "type"), "sub") != 0 || !GetMapFlag(track, "selected"))
                {
                    continue;
                }

                const bool isExternal = GetMapFlag(track, "external");
                const std::wstring title = FromUtf8(GetMapString(track, "title"));
                const std::wstring extPath = FromUtf8(GetMapString(track, "external-filename"));
                const std::wstring lang = FromUtf8(GetMapString(track, "lang"));
                const std::int64_t trackId = GetMapInt64(track, "id", -1);

                if (isExternal)
                {
                    if (!extPath.empty())
                    {
                        const auto found = m_normalizedPathToTitle.find(ToLowerPath(extPath));
                        if (found != m_normalizedPathToTitle.end() && !found->second.empty())
                        {
                            return found->second;
                        }
                    }
                    if (!title.empty())
                    {
                        return title;
                    }
                    if (!extPath.empty())
                    {
                        return std::filesystem::path(extPath).filename().wstring();
                    }
                }
                else
                {
                    const wchar_t* embedded = UiLanguage::Pick(L"내장 자막", L"Embedded");
                    if (!title.empty())
                    {
                        return lang.empty()
                            ? (std::wstring(embedded) + L": " + title)
                            : (std::wstring(embedded) + L": " + title + L" (" + lang + L")");
                    }
                    if (!lang.empty())
                    {
                        return std::wstring(embedded) + L" (" + lang + L")";
                    }
                    if (trackId >= 0)
                    {
                        return std::wstring(embedded) + L" #" + std::to_wstring(trackId);
                    }
                }
                return {};
            }
        }
    }

    if (!m_pendingSubtitles.empty())
    {
        return std::filesystem::path(m_pendingSubtitles.back()).filename().wstring();
    }
    return {};
}

std::vector<MediaTrackInfo> VideoModel::QueryTracks(const char* trackType) const
{
    std::vector<MediaTrackInfo> tracks;
    if (!m_mpv || !HasMedia() || !trackType)
    {
        return tracks;
    }

    mpv_node node{};
    if (mpv_get_property(m_mpv, "track-list", MPV_FORMAT_NODE, &node) < 0)
    {
        return tracks;
    }

    MpvNodeGuard guard{ node };
    if (node.format != MPV_FORMAT_NODE_ARRAY || !node.u.list)
    {
        return tracks;
    }

    for (int i = 0; i < node.u.list->num; ++i)
    {
        const mpv_node& track = node.u.list->values[i];
        if (std::strcmp(GetMapString(track, "type"), trackType) != 0)
        {
            continue;
        }

        MediaTrackInfo info;
        info.id = GetMapInt64(track, "id", -1);
        if (info.id <= 0)
        {
            continue;
        }
        info.selected = GetMapFlag(track, "selected");
        info.external = GetMapFlag(track, "external");
        info.lang = FromUtf8(GetMapString(track, "lang"));
        info.title = FromUtf8(GetMapString(track, "title"));

        if (info.external)
        {
            const std::wstring extPath = FromUtf8(GetMapString(track, "external-filename"));
            if (!extPath.empty())
            {
                const auto found = m_normalizedPathToTitle.find(ToLowerPath(extPath));
                if (found != m_normalizedPathToTitle.end() && !found->second.empty())
                {
                    info.title = found->second;
                }
                else if (info.title.empty())
                {
                    info.title = std::filesystem::path(extPath).filename().wstring();
                }
            }
        }

        tracks.push_back(std::move(info));
    }

    return tracks;
}

std::vector<MediaTrackInfo> VideoModel::GetAudioTracks() const
{
    return QueryTracks("audio");
}

std::vector<MediaTrackInfo> VideoModel::GetSubtitleTracks() const
{
    return QueryTracks("sub");
}

bool VideoModel::SelectAudioTrack(std::int64_t trackId)
{
    if (!m_mpv || !HasMedia())
    {
        return false;
    }
    if (trackId <= 0)
    {
        return mpv_set_property_string(m_mpv, "aid", "no") >= 0;
    }
    return mpv_set_property(m_mpv, "aid", MPV_FORMAT_INT64, &trackId) >= 0;
}

bool VideoModel::SelectSubtitleTrack(std::int64_t trackId)
{
    if (!m_mpv || !HasMedia())
    {
        return false;
    }
    if (trackId <= 0)
    {
        return mpv_set_property_string(m_mpv, "sid", "no") >= 0;
    }
    SetSubtitleVisible(true);
    return mpv_set_property(m_mpv, "sid", MPV_FORMAT_INT64, &trackId) >= 0;
}

void VideoModel::SetSubtitleVisible(bool visible)
{
    m_subtitleVisible = visible;
    if (m_mpv)
    {
        int flag = visible ? 1 : 0;
        mpv_set_property(m_mpv, "sub-visibility", MPV_FORMAT_FLAG, &flag);
    }
}

bool VideoModel::IsSubtitleVisible() const
{
    return m_subtitleVisible;
}

void VideoModel::AdjustSubtitleDelay(double deltaSeconds)
{
    m_subtitleDelay += deltaSeconds;
    if (m_mpv)
    {
        mpv_set_property(m_mpv, "sub-delay", MPV_FORMAT_DOUBLE, &m_subtitleDelay);
    }
}

double VideoModel::GetSubtitleDelay() const
{
    return m_subtitleDelay;
}

void VideoModel::SetSubtitleScale(double scale)
{
    m_subtitleScale = std::clamp(scale, 0.3, 3.0);
    if (m_mpv)
    {
        mpv_set_property(m_mpv, "sub-scale", MPV_FORMAT_DOUBLE, &m_subtitleScale);
    }
}

double VideoModel::GetSubtitleScale() const
{
    return m_subtitleScale;
}

void VideoModel::AdjustSubtitlePos(int deltaPos)
{
    m_subtitlePos = std::clamp(m_subtitlePos + deltaPos, 10, 150);
    if (m_mpv)
    {
        int64_t pos = static_cast<int64_t>(m_subtitlePos);
        mpv_set_property(m_mpv, "sub-pos", MPV_FORMAT_INT64, &pos);
    }
}

bool VideoModel::TakeScreenshot(const std::wstring& filePath)
{
    if (!m_mpv || m_state == PlaybackState::Stopped || filePath.empty())
    {
        return false;
    }

    std::string utf8Path = ToUtf8(filePath);
    const char* cmd[] = { "screenshot-to-file", utf8Path.c_str(), "video", nullptr };
    return mpv_command(m_mpv, cmd) >= 0;
}

void VideoModel::SetOnMediaLoaded(std::function<void()> handler)
{
    m_onMediaLoaded = std::move(handler);
}

void VideoModel::SetOnMediaClosing(std::function<void(bool)> handler)
{
    m_onMediaClosing = std::move(handler);
}

void VideoModel::SetOnPlaybackEnded(std::function<void()> handler)
{
    m_onPlaybackEnded = std::move(handler);
}

PlaybackState VideoModel::GetState() const
{
    return m_state;
}

const std::wstring& VideoModel::GetFilePath() const
{
    return m_filePath;
}

bool VideoModel::HasMedia() const
{
    return !m_filePath.empty();
}

std::string VideoModel::ToUtf8(const std::wstring& wideStr)
{
    if (wideStr.empty())
    {
        return {};
    }

    int requiredSize = WideCharToMultiByte(
        CP_UTF8,
        0,
        wideStr.data(),
        static_cast<int>(wideStr.size()),
        nullptr,
        0,
        nullptr,
        nullptr);
    if (requiredSize <= 0)
    {
        return {};
    }

    std::string utf8Str(requiredSize, '\0');
    WideCharToMultiByte(
        CP_UTF8,
        0,
        wideStr.data(),
        static_cast<int>(wideStr.size()),
        utf8Str.data(),
        requiredSize,
        nullptr,
        nullptr);
    return utf8Str;
}

std::wstring VideoModel::FromUtf8(const char* utf8Str)
{
    if (!utf8Str || *utf8Str == '\0')
    {
        return {};
    }

    const int requiredSize = MultiByteToWideChar(CP_UTF8, 0, utf8Str, -1, nullptr, 0);
    if (requiredSize <= 1)
    {
        return {};
    }

    std::wstring wideStr(static_cast<std::size_t>(requiredSize), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8Str, -1, wideStr.data(), requiredSize);
    wideStr.pop_back();
    return wideStr;
}

std::wstring VideoModel::ToLowerPath(const std::wstring& path)
{
    std::wstring normalized = std::filesystem::path(path).lexically_normal().wstring();
    std::transform(normalized.begin(), normalized.end(), normalized.begin(), ::towlower);
    return normalized;
}
