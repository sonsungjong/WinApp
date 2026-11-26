#include "Models/AppInfo.h"
#include "Resource.h"
#include "Version.h"
#include <cJSON.h>
#include <memory>
#include <stdexcept>

namespace
{
    std::string ResourceText(HINSTANCE instance, int id)
    {
        const auto resource = FindResourceW(instance, MAKEINTRESOURCEW(id), RT_RCDATA);
        const auto loaded = resource ? LoadResource(instance, resource) : nullptr;
        const auto* data = loaded ? static_cast<const char*>(LockResource(loaded)) : nullptr;
        if (!data)
            throw std::runtime_error("App information resource is missing");
        return std::string(data, SizeofResource(instance, resource));
    }

    std::wstring WideText(const std::string& text)
    {
        if (text.empty())
            return {};
        const int size =
            MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text.data(), static_cast<int>(text.size()), nullptr, 0);
        if (!size)
            throw std::runtime_error("App information must use UTF-8");
        std::wstring result(size, L'\0');
        MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text.data(), static_cast<int>(text.size()), result.data(),
                            size);
        std::wstring normalized;
        normalized.reserve(result.size());
        // Native multiline edit controls use CRLF for line breaks.
        for (std::size_t index = 0; index < result.size(); ++index)
        {
            if (result[index] == L'\n' && (index == 0 || result[index - 1] != L'\r'))
                normalized += L'\r';
            normalized += result[index];
        }
        return normalized;
    }
} // namespace

AppInfo AppInfo::Load(HINSTANCE instance)
{
    const auto source = ResourceText(instance, IDR_APP_INFO);
    std::unique_ptr<cJSON, decltype(&cJSON_Delete)> root(cJSON_ParseWithLength(source.data(), source.size()),
                                                         &cJSON_Delete);
    if (!root || !cJSON_IsObject(root.get()))
        throw std::runtime_error("Invalid AppInfo.json");
    auto field = [&](const char* name) {
        const auto* value = cJSON_GetObjectItemCaseSensitive(root.get(), name);
        if (!cJSON_IsString(value))
            throw std::runtime_error("App information field is missing");
        return WideText(value->valuestring);
    };
    AppInfo info;
    info.developer = field("developer");
    info.email = field("email");
    info.youtubeUrl = field("youtubeUrl");
    info.displayText = L"NextVideoPlayer " + WideText(NVP_VERSION_STRING) + L"\r\n" + field("description") +
                       L"\r\n\r\n개발자  " + info.developer + L"\r\n문의  " + info.email + L"\r\nYouTube  " +
                       (info.youtubeUrl.empty() ? L"채널 주소 등록 예정" : info.youtubeUrl) + L"\r\n\r\n사용 안내\r\n" +
                       field("usage");
    auto section = [&](std::wstring& target, const wchar_t* title, const char* name) {
        target += std::wstring(L"\r\n\r\n") + title + L"\r\n";
        const auto* values = cJSON_GetObjectItemCaseSensitive(root.get(), name);
        if (!cJSON_IsArray(values))
            throw std::runtime_error("App information section is missing");
        for (const auto* value = values->child; value; value = value->next)
        {
            if (!cJSON_IsString(value))
                throw std::runtime_error("Invalid app information entry");
            target += WideText(value->valuestring) + L"\r\n";
        }
    };
    section(info.displayText, L"최소 사양 · 사용 안내안", "minimumRequirements");
    section(info.displayText, L"권장 사양 · 사용 안내안", "recommendedRequirements");
    info.displayText += L"\r\n" + field("requirementsNote");
    section(info.displayText, L"외부 구성요소 및 라이선스", "thirdPartyNotices");
    info.displayText += L"\r\n" + field("licenseNote");

    info.displayTextEn = L"NextVideoPlayer " + WideText(NVP_VERSION_STRING) + L"\r\n"
                         L"Free, lightweight video player for Windows\r\n\r\n"
                         L"Developer  " + info.developer + L"\r\nContact  " + info.email + L"\r\nYouTube  " +
                         (info.youtubeUrl.empty() ? L"Channel URL coming soon" : info.youtubeUrl) +
                         L"\r\n\r\nLicense & Usage\r\n"
                         L"NextVideoPlayer is free to use. Included third-party components remain subject to their respective open-source licenses.\r\n\r\n"
                         L"Minimum System Requirements (Draft Guide)\r\n"
                         L"OS  Windows 10 2004 (Build 19041) or later / Windows 11, x64\r\n"
                         L"Processor  x64 dual-core or better\r\n"
                         L"Memory  4 GB RAM or more\r\n"
                         L"Graphics  GPU and driver supporting Direct3D 11 rendering\r\n"
                         L"Storage  500 MB free space for installation and updates\r\n"
                         L"Display  1024 x 768 or higher\r\n\r\n"
                         L"Recommended System Requirements (Draft Guide)\r\n"
                         L"OS  Windows 11, x64\r\n"
                         L"Processor  x64 quad-core or better\r\n"
                         L"Memory  8 GB RAM or more (16 GB+ for multiple instances)\r\n"
                         L"Graphics  GPU supporting hardware decoding for target codecs and resolutions\r\n"
                         L"Storage  SSD with sufficient free space for video files\r\n"
                         L"Display  1920 x 1080 or higher\r\n\r\n"
                         L"OS and x64 architecture are enforced by the package manifest. CPU, RAM, and display figures are general guidelines; actual usage depends on resolution, codec, playback speed, and concurrent instances.\r\n\r\n"
                         L"Third-Party Components & Licenses\r\n"
                         L"Playback  libmpv, FFmpeg, and bundled media libraries (LGPL, ISC, etc.)\r\n"
                         L"JSON  cJSON (MIT)\r\n"
                         L"WebSocket  libwebsockets (MIT and included notice)\r\n"
                         L"Font  NanumSquare (SIL Open Font License 1.1)\r\n"
                         L"Runtime  Microsoft Visual C++ Runtime, Vulkan Loader\r\n\r\n"
                         L"Click Licenses below to view full license texts. Additional runtime notices and source information are also included in the licenses folder inside the installation directory.";
    return info;
}

std::wstring AppInfo::LicenseText(HINSTANCE instance, AppLanguage lang)
{
    std::wstring text = lang == AppLanguage::English
        ? L"NextVideoPlayer Third-Party Licenses\r\n\r\n"
          L"Additional runtime notices and source information are also available in the licenses folder inside the installation directory.\r\n\r\n"
        : L"NextVideoPlayer 외부 구성요소 라이선스\r\n\r\n"
          L"추가 런타임 고지와 출처 정보는 설치 폴더의 licenses 폴더에서도 확인할 수 있습니다.\r\n\r\n";
    for (const auto id : {IDR_OSS_LICENSE, IDR_CJSON_LICENSE, IDR_LWS_LICENSE, IDR_LWS_NOTICE, IDR_FONT_LICENSE,
                         IDR_FFMPEG_LGPL_LICENSE, IDR_GPL3_LICENSE})
    {
        text += L"\r\n============================================================\r\n\r\n";
        text += WideText(ResourceText(instance, id));
    }
    return text;
}
