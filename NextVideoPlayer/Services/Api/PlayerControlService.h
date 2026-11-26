#pragma once
#include "Models/ConfigService.h"
#include "Models/IVideoModel.h"
#include "Models/PlaylistModel.h"
#include "Presenters/PlaylistPresenter.h"
#include "Views/IMainView.h"
#include "Services/Api/ApiTypes.h"

// UI-thread application facade. No WebSocket/library types cross this interface.
class PlayerControlService
{
  public:
    PlayerControlService(IVideoModel &, PlaylistModel &, PlaylistPresenter &, IMainView &, AppConfig &,
                         std::function<void(bool)> changed);
    Api::Result Execute(const Api::Command &);
    Api::State Capture(bool includeFiles = false) const;

  private:
    IVideoModel &m_video;
    PlaylistModel &m_playlist;
    PlaylistPresenter &m_playlistPresenter;
    IMainView &m_window;
    AppConfig &m_config;
    std::function<void(bool)> m_changed;
    std::string m_instanceId;
};
