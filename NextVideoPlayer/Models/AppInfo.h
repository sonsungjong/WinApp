#pragma once

#include "framework.h"
#include "Models/UiLanguage.h"

struct AppInfo
{
    std::wstring developer;
    std::wstring email;
    std::wstring youtubeUrl;
    std::wstring displayText;
    std::wstring displayTextEn;

    const std::wstring& GetDisplayText(AppLanguage lang) const
    {
        return lang == AppLanguage::English ? displayTextEn : displayText;
    }

    static AppInfo Load(HINSTANCE instance);
    static std::wstring LicenseText(HINSTANCE instance, AppLanguage lang = AppLanguage::Korean);
};
