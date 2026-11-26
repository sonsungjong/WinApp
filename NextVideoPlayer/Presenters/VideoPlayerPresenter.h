#pragma once
#include "Models/ConfigService.h"
#include "Models/IVideoModel.h"
#include "Models/MediaHistoryService.h"
#include "Presenters/ControlBarPresenter.h"
#include "Presenters/PlaylistPresenter.h"
#include "Presenters/SettingsPresenter.h"
#include "Views/IMainView.h"
#include "Views/IVideoPlayerView.h"
#include <cstdint>
#include <vector>

class VideoPlayerPresenter
{
public:
    VideoPlayerPresenter(IVideoPlayerView& player, IMainView& shell, IVideoModel& video, AppConfig& config,
        ConfigService& configService, ControlBarPresenter& controlBar, SettingsPresenter& settings,
        PlaylistPresenter& playlist, MediaHistoryService& history);
    ~VideoPlayerPresenter();
    bool Initialize();
    void Tick();
    void HandleShellCommand(int commandId);
    void HandleShellKeyDown(WPARAM key);
    void HandleShellMouseWheel(int delta);
    void HandleShellDropFiles(HDROP hDrop);
    void OnShellFullscreenChanged(bool fullscreen);
    void OnShellActivationChanged(bool active);
    void RefreshFromExternalControl(bool saveSettings) { OnPlaybackChanged(saveSettings); }

private:
    void ApplyConfig();
    void SyncConfig();
    void SaveConfig();
    void OnPlaybackChanged(bool saveSettings);
    void OnOpenFileRequested();
    void OnOpenSubtitleRequested();
    void OnScreenshotRequested();
    void OnFilesDropped(const std::vector<std::wstring>& files);
    void OnPlaylistFilesDropped(const std::vector<std::wstring>& files);
    void OnMediaLoaded();
    void SaveAutoBookmark(const std::wstring& path, double pos, double dur);
    void SaveActiveAutoBookmark();
    MainContextMenuData BuildContextMenuData();
    void OpenBookmarksDialog(bool focusNoteInput);
    void OnTopMostToggled();
    void OnSettingsRequested();
    static bool IsSubtitleExtension(const std::wstring& path);
    void UpdateView();

    IVideoPlayerView& m_player;
    IMainView& m_shell;
    IVideoModel& m_model;
    AppConfig& m_config;
    ConfigService& m_configService;
    ControlBarPresenter& m_controlBarPresenter;
    SettingsPresenter& m_settingsPresenter;
    PlaylistPresenter& m_playlistPresenter;
    MediaHistoryService& m_history;
    bool m_initialized = false;
    bool m_ticking = false;
    bool m_settingsDirty = false;
    ULONGLONG m_lastSettingsChange = 0;
    std::uint64_t m_lastTrackedMediaGen = 0;
    std::wstring m_lastTrackedFile;
    double m_lastTrackedPos = 0.0;
    double m_lastTrackedDur = 0.0;
    std::vector<std::wstring> m_menuRecentFiles;
    std::vector<std::int64_t> m_menuAudioTrackIds;
    std::vector<std::int64_t> m_menuSubTrackIds;
    std::vector<double> m_menuBookmarkPositions;
};
