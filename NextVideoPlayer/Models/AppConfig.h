#pragma once

#include "Models/ApiSettings.h"
#include "Models/UiLanguage.h"

struct AppConfig
{
    AppLanguage language = UiLanguage::DetectSystemLanguage();
    bool repeatEnabled = false;
    bool resumePlayback = true;
    int seekStepSeconds = 5;
    int volume = 100;
    bool muted = false;
    double speed = 1.0;
    bool topMost = false;
    bool subtitleVisible = true;
    double subtitleScale = 1.0;
    ApiSettings api;
};

