#pragma once

#include "framework.h"
#include <cstdint>
#include <string>

namespace SubtitleNormalizer
{
    bool IsSmiPath(const std::wstring& path);
    bool NeedsSmiNormalization(const std::wstring& smiPath);
    std::string NormalizeSmiBytes(const std::string& rawBytes);
    std::wstring WriteNormalizedSmiTempFile(const std::wstring& originalPath, std::uint64_t uniqueId);
    std::wstring FindMatchingSmiForVideo(const std::wstring& videoPath);
}

