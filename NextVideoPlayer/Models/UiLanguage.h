#pragma once

#include "framework.h"
#include <algorithm>
#include <atomic>
#include <cwctype>
#include <string>

enum class AppLanguage
{
    Korean = 0,
    English = 1
};

namespace UiLanguage
{
    inline std::atomic<int> g_current{ static_cast<int>(AppLanguage::Korean) };

    inline AppLanguage Get() noexcept
    {
        return g_current.load(std::memory_order_relaxed) == static_cast<int>(AppLanguage::English)
            ? AppLanguage::English
            : AppLanguage::Korean;
    }

    inline bool IsEnglish() noexcept
    {
        return Get() == AppLanguage::English;
    }

    inline void Set(AppLanguage language) noexcept
    {
        g_current.store(
            static_cast<int>(language == AppLanguage::English ? AppLanguage::English : AppLanguage::Korean),
            std::memory_order_relaxed);
    }

    inline const wchar_t* Pick(AppLanguage lang, const wchar_t* ko, const wchar_t* en) noexcept
    {
        return lang == AppLanguage::English ? en : ko;
    }

    inline const wchar_t* Pick(const wchar_t* ko, const wchar_t* en) noexcept
    {
        return Pick(Get(), ko, en);
    }

    inline const wchar_t* ToConfigValue(AppLanguage language) noexcept
    {
        return language == AppLanguage::English ? L"en" : L"ko";
    }

    inline AppLanguage FromConfigValue(const std::wstring& value) noexcept
    {
        std::wstring lower = value;
        std::transform(lower.begin(), lower.end(), lower.begin(), ::towlower);
        if (lower == L"en" || lower == L"en-us" || lower == L"english")
        {
            return AppLanguage::English;
        }
        return AppLanguage::Korean;
    }

    inline AppLanguage DetectSystemLanguage() noexcept
    {
        return PRIMARYLANGID(GetUserDefaultUILanguage()) == LANG_KOREAN
            ? AppLanguage::Korean
            : AppLanguage::English;
    }
}

