#include "Presenters/VideoPlayerPresenter.h"
#include "Models/UiLanguage.h"
#include "Resource.h"
#include "Views/BookmarkDialog.h"
#include <algorithm>
#include <cwctype>
#include <filesystem>

VideoPlayerPresenter::VideoPlayerPresenter(IVideoPlayerView& player, IMainView& shell, IVideoModel& video, AppConfig& config,
    ConfigService& configService, ControlBarPresenter& controlBar, SettingsPresenter& settings, PlaylistPresenter& playlist,
    MediaHistoryService& history)
    : m_player(player), m_shell(shell), m_model(video), m_config(config), m_configService(configService),
      m_controlBarPresenter(controlBar), m_settingsPresenter(settings), m_playlistPresenter(playlist), m_history(history) {}

VideoPlayerPresenter::~VideoPlayerPresenter()
{
    if (m_initialized)
    {
        SaveActiveAutoBookmark();
        SaveConfig();
    }
    m_shell.SetContextMenuDataProvider({});
    m_model.SetOnMediaLoaded({});
    m_playlistPresenter.SetOnChanged({});
    m_playlistPresenter.SetOnFilesDropped({});
    m_controlBarPresenter.SetOnStateChanged({});
    m_controlBarPresenter.SetOnOpenFileRequested({});
    m_controlBarPresenter.SetOnPrevRequested({});
    m_controlBarPresenter.SetOnNextRequested({});
    m_controlBarPresenter.SetOnBookmarksRequested({});
    m_controlBarPresenter.SetOnPlaylistRequested({});
    m_controlBarPresenter.SetOnSettingsRequested({});
    m_player.SetOnOpenFileRequested({});
    m_player.SetOnOpenSubtitleRequested({});
    m_player.SetOnScreenshotRequested({});
    m_player.SetOnFilesDropped({});
    m_player.SetOnPlayPauseRequested({});
    m_player.SetOnStopRequested({});
    m_player.SetOnPrevRequested({});
    m_player.SetOnNextRequested({});
    m_player.SetOnSeekDirection({});
    m_player.SetOnVolumeStep({});
    m_player.SetOnRepeatToggled({});
    m_player.SetOnABLoopAction({});
    m_player.SetOnSubtitleToggle({});
    m_player.SetOnSubtitleDelayStep({});
    m_player.SetOnSubtitleScaleStep({});
    m_player.SetOnSubtitlePosStep({});
    m_player.SetOnTopMostToggled({});
    m_player.SetOnSettingsRequested({});
    m_player.SetOnPlaylistRequested({});
    m_player.SetOnFullscreenToggleRequested({});
    m_player.SetOnBookmarkAddRequested({});
    m_player.SetOnBookmarkManageRequested({});
}

bool VideoPlayerPresenter::Initialize()
{
    if (!m_model.Initialize(m_player.GetVideoHwnd()) ||
        !m_playlistPresenter.Initialize(m_player.GetInstance(), m_shell.GetHwnd())) return false;
    m_controlBarPresenter.Initialize();
    ApplyConfig();

    m_shell.SetContextMenuDataProvider([this]() { return BuildContextMenuData(); });
    m_model.SetOnMediaLoaded([this]() { OnMediaLoaded(); });

    m_player.SetOnOpenFileRequested([this]() { OnOpenFileRequested(); });
    m_player.SetOnOpenSubtitleRequested([this]() { OnOpenSubtitleRequested(); });
    m_player.SetOnScreenshotRequested([this]() { OnScreenshotRequested(); });
    m_player.SetOnFilesDropped([this](const auto& files) { OnFilesDropped(files); });
    m_player.SetOnPlayPauseRequested([this]() { m_controlBarPresenter.PlayPause(); });
    m_player.SetOnStopRequested([this]() {
        SaveActiveAutoBookmark();
        m_controlBarPresenter.Stop();
    });
    m_player.SetOnPrevRequested([this]() { m_playlistPresenter.PlayPrevious(); });
    m_player.SetOnNextRequested([this]() { m_playlistPresenter.PlayNext(); });
    m_player.SetOnSeekDirection([this](int direction) { m_controlBarPresenter.SeekRelative(direction * m_config.seekStepSeconds); });
    m_player.SetOnVolumeStep([this](int delta) { m_controlBarPresenter.StepVolume(delta); });
    m_player.SetOnRepeatToggled([this]() { m_controlBarPresenter.ToggleRepeat(); });
    m_player.SetOnABLoopAction([this](int action) { m_controlBarPresenter.SetABLoop(action); });
    m_player.SetOnSubtitleToggle([this]() { m_controlBarPresenter.ToggleSubtitle(); });
    m_player.SetOnSubtitleDelayStep([this](double delta) { m_controlBarPresenter.StepSubtitleDelay(delta); });
    m_player.SetOnSubtitleScaleStep([this](double delta) { m_controlBarPresenter.StepSubtitleScale(delta); });
    m_player.SetOnSubtitlePosStep([this](int delta) { m_controlBarPresenter.StepSubtitlePosition(delta); });
    m_player.SetOnTopMostToggled([this]() { OnTopMostToggled(); });
    m_player.SetOnSettingsRequested([this]() { OnSettingsRequested(); });
    m_player.SetOnPlaylistRequested([this]() { m_playlistPresenter.Toggle(); });
    m_player.SetOnFullscreenToggleRequested([this]() { m_shell.ToggleFullscreen(); });
    m_player.SetOnBookmarkAddRequested([this]() { OpenBookmarksDialog(true); });
    m_player.SetOnBookmarkManageRequested([this]() { OpenBookmarksDialog(false); });

    m_controlBarPresenter.SetOnOpenFileRequested([this]() {
        if (!m_playlistPresenter.PlayCurrentOrFirst()) OnOpenFileRequested();
    });
    m_controlBarPresenter.SetOnPrevRequested([this]() { m_playlistPresenter.PlayPrevious(); });
    m_controlBarPresenter.SetOnNextRequested([this]() { m_playlistPresenter.PlayNext(); });
    m_controlBarPresenter.SetOnBookmarksRequested([this]() { OpenBookmarksDialog(false); });
    m_controlBarPresenter.SetOnPlaylistRequested([this]() { m_playlistPresenter.Toggle(); });
    m_controlBarPresenter.SetOnSettingsRequested([this]() { OnSettingsRequested(); });
    m_controlBarPresenter.SetOnStateChanged([this](bool save) { OnPlaybackChanged(save); });
    m_playlistPresenter.SetOnChanged([this]() { UpdateView(); });
    m_playlistPresenter.SetOnFilesDropped([this](const auto& files) { OnPlaylistFilesDropped(files); });
    m_initialized = true;
    UpdateView();
    return true;
}

void VideoPlayerPresenter::Tick()
{
    if (!m_initialized || m_ticking) return;
    m_ticking = true;
    struct Reset { bool& flag; ~Reset() { flag = false; } } reset{ m_ticking };
    m_model.ProcessEvents();
    m_player.UpdateFullscreenAutoHide();

    if (m_model.ConsumeNaturalEnd() && !m_lastTrackedFile.empty())
    {
        m_history.ClearResumePosition(m_lastTrackedFile);
        m_lastTrackedFile.clear();
        m_lastTrackedPos = 0.0;
        m_lastTrackedDur = 0.0;
    }

    const std::uint64_t currentGen = m_model.GetMediaGeneration();
    if (currentGen != m_lastTrackedMediaGen)
    {
        if (!m_lastTrackedFile.empty())
        {
            SaveAutoBookmark(m_lastTrackedFile, m_lastTrackedPos, m_lastTrackedDur);
        }
        m_lastTrackedMediaGen = currentGen;
        m_lastTrackedFile = m_model.GetFilePath();
        m_lastTrackedPos = m_model.IsMediaReady() ? m_model.GetPosition() : 0.0;
        m_lastTrackedDur = m_model.IsMediaReady() ? m_model.GetDuration() : 0.0;
    }
    else if (m_model.IsMediaReady() && !m_model.GetFilePath().empty())
    {
        m_lastTrackedFile = m_model.GetFilePath();
        m_lastTrackedPos = m_model.GetPosition();
        m_lastTrackedDur = m_model.GetDuration();
    }

    if (m_settingsDirty && GetTickCount64() - m_lastSettingsChange >= 300) SaveConfig();
    UpdateView();
}

void VideoPlayerPresenter::HandleShellCommand(int commandId)
{
    if (commandId == IDM_RECENT_CLEAR)
    {
        m_history.ClearRecentFiles();
        return;
    }
    if (commandId >= IDM_RECENT_BASE && commandId < IDM_RECENT_BASE + 50)
    {
        const std::size_t idx = static_cast<std::size_t>(commandId - IDM_RECENT_BASE);
        if (idx < m_menuRecentFiles.size())
        {
            const std::wstring target = m_menuRecentFiles[idx];
            std::error_code ec;
            if (!std::filesystem::exists(target, ec))
            {
                MessageBoxW(
                    m_shell.GetHwnd(),
                    (std::wstring(UiLanguage::Pick(L"파일을 찾을 수 없습니다:\n", L"File not found:\n")) + target).c_str(),
                    UiLanguage::Pick(L"최근 연 파일", L"Recent Files"),
                    MB_OK | MB_ICONWARNING);
                return;
            }
            SaveActiveAutoBookmark();
            m_playlistPresenter.OpenFile(target);
            UpdateView();
        }
        return;
    }
    if (commandId == IDM_AUDIO_TRACK_NONE)
    {
        m_model.SelectAudioTrack(0);
        UpdateView();
        return;
    }
    if (commandId >= IDM_AUDIO_TRACK_BASE && commandId < IDM_AUDIO_TRACK_BASE + 100)
    {
        const std::size_t idx = static_cast<std::size_t>(commandId - IDM_AUDIO_TRACK_BASE);
        if (idx < m_menuAudioTrackIds.size())
        {
            m_model.SelectAudioTrack(m_menuAudioTrackIds[idx]);
            UpdateView();
        }
        return;
    }
    if (commandId == IDM_SUB_TRACK_NONE)
    {
        m_model.SelectSubtitleTrack(0);
        OnPlaybackChanged(true);
        return;
    }
    if (commandId >= IDM_SUB_TRACK_BASE && commandId < IDM_SUB_TRACK_BASE + 100)
    {
        const std::size_t idx = static_cast<std::size_t>(commandId - IDM_SUB_TRACK_BASE);
        if (idx < m_menuSubTrackIds.size())
        {
            m_model.SelectSubtitleTrack(m_menuSubTrackIds[idx]);
            OnPlaybackChanged(true);
        }
        return;
    }
    if (commandId >= IDM_BOOKMARK_JUMP_BASE && commandId < IDM_BOOKMARK_JUMP_BASE + 100)
    {
        const std::size_t idx = static_cast<std::size_t>(commandId - IDM_BOOKMARK_JUMP_BASE);
        if (idx < m_menuBookmarkPositions.size() && m_model.HasMedia())
        {
            m_controlBarPresenter.SeekAbsolute(m_menuBookmarkPositions[idx]);
            UpdateView();
        }
        return;
    }
    m_player.HandleCommand(commandId);
}

void VideoPlayerPresenter::HandleShellKeyDown(WPARAM key)
{
    m_player.HandleKeyDown(key);
}

void VideoPlayerPresenter::HandleShellMouseWheel(int delta)
{
    m_player.HandleMouseWheel(delta);
}

void VideoPlayerPresenter::HandleShellDropFiles(HDROP hDrop)
{
    m_player.HandleDropFiles(hDrop);
}

void VideoPlayerPresenter::OnShellFullscreenChanged(bool fullscreen)
{
    m_player.SetFullscreenActive(fullscreen);
    m_playlistPresenter.SyncOwnerZOrder();
}

void VideoPlayerPresenter::OnShellActivationChanged(bool active)
{
    m_player.SetWindowActive(active);
    if (active) m_playlistPresenter.SyncOwnerZOrder();
}

void VideoPlayerPresenter::ApplyConfig()
{
    UiLanguage::Set(m_config.language);
    m_model.SetRepeat(m_config.repeatEnabled);
    m_model.SetVolume(m_config.volume);
    m_model.SetMuted(m_config.muted);
    m_model.SetSpeed(m_config.speed);
    m_model.SetSubtitleVisible(m_config.subtitleVisible);
    m_model.SetSubtitleScale(m_config.subtitleScale);
    m_shell.SetTopMost(m_config.topMost);
    m_playlistPresenter.SyncOwnerZOrder();
}

void VideoPlayerPresenter::SyncConfig()
{
    m_config.repeatEnabled = m_model.IsRepeatEnabled();
    m_config.volume = m_model.GetVolume();
    m_config.muted = m_model.IsMuted();
    m_config.speed = m_model.GetSpeed();
    m_config.subtitleVisible = m_model.IsSubtitleVisible();
    m_config.subtitleScale = m_model.GetSubtitleScale();
}

void VideoPlayerPresenter::SaveConfig()
{
    SyncConfig();
    m_configService.Save(m_config);
    m_settingsDirty = false;
}

void VideoPlayerPresenter::OnPlaybackChanged(bool saveSettings)
{
    if (m_model.IsMediaReady() && !m_model.GetFilePath().empty())
    {
        m_lastTrackedFile = m_model.GetFilePath();
        m_lastTrackedPos = m_model.GetPosition();
        m_lastTrackedDur = m_model.GetDuration();
    }
    else if (m_model.GetState() == PlaybackState::Stopped && !m_lastTrackedFile.empty())
    {
        SaveAutoBookmark(m_lastTrackedFile, m_lastTrackedPos, m_lastTrackedDur);
        m_lastTrackedFile.clear();
        m_lastTrackedPos = 0.0;
        m_lastTrackedDur = 0.0;
    }
    if (saveSettings)
    {
        SyncConfig();
        m_settingsDirty = true;
        m_lastSettingsChange = GetTickCount64();
    }
    UpdateView();
}

void VideoPlayerPresenter::OnOpenFileRequested()
{
    const auto files = m_player.PromptOpenVideoFiles();
    if (!files.empty())
    {
        SaveActiveAutoBookmark();
        m_playlistPresenter.OpenFiles(files);
    }
}

void VideoPlayerPresenter::OnOpenSubtitleRequested()
{
    if (!m_model.HasMedia())
    {
        HWND owner = GetActiveWindow();
        if (!owner || !IsWindow(owner))
        {
            owner = m_shell.GetHwnd();
        }
        MessageBoxW(
            owner,
            UiLanguage::Pick(L"동영상을 먼저 연 뒤 자막 파일을 불러올 수 있습니다.", L"Please open a video file before loading subtitles."),
            UiLanguage::Pick(L"자막 열기", L"Open Subtitle"),
            MB_OK | MB_ICONINFORMATION);
        return;
    }
    const auto path = m_player.PromptOpenSubtitleFile();
    if (!path.empty()) m_model.LoadSubtitleFile(path);
    UpdateView();
}

void VideoPlayerPresenter::OnScreenshotRequested()
{
    if (m_model.GetState() == PlaybackState::Stopped) return;
    const auto path = m_player.PromptSaveScreenshotFile();
    if (!path.empty()) m_model.TakeScreenshot(path);
}

void VideoPlayerPresenter::OnFilesDropped(const std::vector<std::wstring>& files)
{
    std::vector<std::wstring> videos;
    for (const auto& file : files)
    {
        if (!IsSubtitleExtension(file))
        {
            videos.push_back(file);
        }
    }
    if (!videos.empty())
    {
        SaveActiveAutoBookmark();
        m_playlistPresenter.OpenFiles(videos);
    }
    for (const auto& file : files)
        if (IsSubtitleExtension(file)) m_model.LoadSubtitleFile(file);
    UpdateView();
}

void VideoPlayerPresenter::OnPlaylistFilesDropped(const std::vector<std::wstring>& files)
{
    std::vector<std::wstring> videos;
    for (const auto& file : files)
    {
        if (!IsSubtitleExtension(file))
        {
            videos.push_back(file);
        }
        else if (m_model.HasMedia())
        {
            m_model.LoadSubtitleFile(file);
        }
    }
    if (!videos.empty())
    {
        m_playlistPresenter.AddFiles(videos);
    }
    UpdateView();
}

void VideoPlayerPresenter::OnMediaLoaded()
{
    const std::wstring path = m_model.GetFilePath();
    if (!path.empty())
    {
        m_history.RecordRecentFile(path);
        m_lastTrackedMediaGen = m_model.GetMediaGeneration();
        m_lastTrackedFile = path;
        m_lastTrackedPos = m_model.GetPosition();
        m_lastTrackedDur = m_model.GetDuration();
    }
    UpdateView();
}

void VideoPlayerPresenter::SaveAutoBookmark(const std::wstring& path, double pos, double dur)
{
    if (!m_config.resumePlayback || path.empty())
    {
        return;
    }
    m_history.SetResumePosition(path, pos, dur);
}

void VideoPlayerPresenter::SaveActiveAutoBookmark()
{
    if (m_model.IsMediaReady() && !m_model.GetFilePath().empty())
    {
        SaveAutoBookmark(m_model.GetFilePath(), m_model.GetPosition(), m_model.GetDuration());
        m_lastTrackedFile.clear();
        m_lastTrackedPos = 0.0;
        m_lastTrackedDur = 0.0;
    }
    else if (!m_lastTrackedFile.empty())
    {
        SaveAutoBookmark(m_lastTrackedFile, m_lastTrackedPos, m_lastTrackedDur);
        m_lastTrackedFile.clear();
        m_lastTrackedPos = 0.0;
        m_lastTrackedDur = 0.0;
    }
}

MainContextMenuData VideoPlayerPresenter::BuildContextMenuData()
{
    MainContextMenuData data;
    data.hasMedia = m_model.HasMedia();
    data.recentFiles = m_history.GetRecentFiles();
    m_menuRecentFiles = data.recentFiles;

    m_menuAudioTrackIds.clear();
    m_menuSubTrackIds.clear();
    m_menuBookmarkPositions.clear();

    if (data.hasMedia)
    {
        data.audioTracks = m_model.GetAudioTracks();
        for (const auto& track : data.audioTracks)
        {
            m_menuAudioTrackIds.push_back(track.id);
        }

        data.subtitleTracks = m_model.GetSubtitleTracks();
        for (const auto& track : data.subtitleTracks)
        {
            m_menuSubTrackIds.push_back(track.id);
        }

        data.bookmarks = m_history.GetCombinedBookmarks(m_model.GetFilePath());
        for (const auto& bm : data.bookmarks)
        {
            m_menuBookmarkPositions.push_back(bm.positionSeconds);
        }
    }
    return data;
}

void VideoPlayerPresenter::OpenBookmarksDialog(bool focusNoteInput)
{
    if (!m_model.HasMedia())
    {
        MessageBoxW(
            m_shell.GetHwnd(),
            UiLanguage::Pick(L"동영상을 먼저 연 뒤 북마크와 메모를 사용할 수 있습니다.", L"Please open a video file before adding bookmarks or notes."),
            UiLanguage::Pick(L"북마크 및 메모", L"Bookmarks & Notes"),
            MB_OK | MB_ICONINFORMATION);
        return;
    }

    BookmarkDialog::ShowModal(
        m_player.GetInstance(),
        m_shell.GetHwnd(),
        m_model.GetFilePath(),
        [this]() { return m_model.GetPosition(); },
        m_history,
        [this](double pos)
        {
            m_controlBarPresenter.SeekAbsolute(pos);
            UpdateView();
        },
        focusNoteInput);
}

void VideoPlayerPresenter::OnTopMostToggled()
{
    m_config.topMost = !m_config.topMost;
    m_shell.SetTopMost(m_config.topMost);
    m_playlistPresenter.SyncOwnerZOrder();
    SaveConfig();
    UpdateView();
}

void VideoPlayerPresenter::OnSettingsRequested()
{
    SyncConfig();
    if (m_settingsPresenter.ShowSettingsDialog(m_player.GetInstance(), m_shell.GetHwnd(), m_config))
    {
        ApplyConfig();
        m_settingsDirty = false;
        UpdateView();
    }
}

bool VideoPlayerPresenter::IsSubtitleExtension(const std::wstring& path)
{
    auto extension = std::filesystem::path(path).extension().wstring();
    std::transform(extension.begin(), extension.end(), extension.begin(), ::towlower);
    return extension == L".smi" || extension == L".srt" || extension == L".ass" || extension == L".ssa" || extension == L".vtt" || extension == L".sub";
}

void VideoPlayerPresenter::UpdateView()
{
    m_playlistPresenter.Refresh();
    m_shell.UpdateMenuState(m_model.IsRepeatEnabled(), m_model.IsSubtitleVisible(), m_config.topMost);
    m_controlBarPresenter.Refresh(m_config.topMost, m_playlistPresenter.IsVisible());
    if (!m_model.HasMedia())
    {
        m_player.SetVideoVisible(false);
        m_shell.SetWindowTitle(L"NextVideoPlayer");
        m_player.SetStatusText(UiLanguage::Pick(
            L"동영상 파일을 열거나 창으로 드래그하세요.",
            L"Open a video file or drag and drop it here."));
        return;
    }
    auto state = m_model.GetState();
    m_player.SetVideoVisible(state != PlaybackState::Stopped);
    const wchar_t* label = state == PlaybackState::Playing
        ? UiLanguage::Pick(L"재생 중", L"Playing")
        : state == PlaybackState::Paused
            ? UiLanguage::Pick(L"일시정지", L"Paused")
            : UiLanguage::Pick(L"정지", L"Stopped");
    auto name = std::filesystem::path(m_model.GetFilePath()).filename().wstring();
    auto text = name + L" (" + label + L")" +
        (m_model.IsRepeatEnabled() ? UiLanguage::Pick(L" [반복 ON]", L" [Repeat ON]") : L"");
    m_shell.SetWindowTitle(L"NextVideoPlayer - " + text);
    m_player.SetStatusText(text);
}
