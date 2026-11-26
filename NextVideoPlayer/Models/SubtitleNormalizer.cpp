#include "Models/SubtitleNormalizer.h"
#include <algorithm>
#include <cctype>
#include <cwctype>
#include <filesystem>
#include <fstream>
#include <limits>
#include <memory>
#include <system_error>
#include <vector>

namespace
{
    constexpr std::size_t kMaxSmiBytes = 16u * 1024u * 1024u;
    constexpr std::size_t kHeaderScanBytes = 4096u;
    constexpr UINT kKoreanCodePage = 949u;

    std::wstring ToLowerWide(std::wstring text)
    {
        std::transform(text.begin(), text.end(), text.begin(), ::towlower);
        return text;
    }

    bool IsAsciiWhitespace(char ch)
    {
        return ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n';
    }

    char ToLowerAscii(char ch)
    {
        return static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
    }

    bool IsTagBoundary(char ch)
    {
        return ch == '>' || ch == '/' || IsAsciiWhitespace(ch);
    }

    bool StartsWithTag(const std::string& text, std::size_t pos, const char* tag)
    {
        const std::size_t len = std::strlen(tag);
        if (pos + 1 + len > text.size() || text[pos] != '<')
        {
            return false;
        }
        for (std::size_t i = 0; i < len; ++i)
        {
            if (ToLowerAscii(text[pos + 1 + i]) != ToLowerAscii(tag[i]))
            {
                return false;
            }
        }
        if (pos + 1 + len == text.size())
        {
            return false;
        }
        return IsTagBoundary(text[pos + 1 + len]);
    }

    std::size_t FindTagInRange(const std::string& text, std::size_t startPos, std::size_t maxSpan, const char* tag)
    {
        const std::size_t limit = (std::min)(text.size(), startPos + maxSpan);
        for (std::size_t i = startPos; i < limit; ++i)
        {
            if (text[i] == '<' && StartsWithTag(text, i, tag))
            {
                return i;
            }
        }
        return std::string::npos;
    }

    bool IsValidUtf8(const char* data, std::size_t size)
    {
        if (size == 0)
        {
            return true;
        }
        if (size > static_cast<std::size_t>((std::numeric_limits<int>::max)()))
        {
            return false;
        }
        return MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, data, static_cast<int>(size), nullptr, 0) > 0;
    }

    std::string WideToUtf8(const std::wstring& wide)
    {
        if (wide.empty() || wide.size() > static_cast<std::size_t>((std::numeric_limits<int>::max)()))
        {
            return {};
        }
        const int utf8Len = WideCharToMultiByte(
            CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), nullptr, 0, nullptr, nullptr);
        if (utf8Len <= 0)
        {
            return {};
        }
        std::string utf8(static_cast<std::size_t>(utf8Len), '\0');
        WideCharToMultiByte(
            CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), utf8.data(), utf8Len, nullptr, nullptr);
        return utf8;
    }

    std::string MultiByteToUtf8(const char* data, std::size_t size, UINT codePage)
    {
        if (size == 0 || size > static_cast<std::size_t>((std::numeric_limits<int>::max)()))
        {
            return {};
        }
        int wideLen = MultiByteToWideChar(codePage, 0, data, static_cast<int>(size), nullptr, 0);
        if (wideLen <= 0 && codePage != CP_ACP)
        {
            codePage = CP_ACP;
            wideLen = MultiByteToWideChar(codePage, 0, data, static_cast<int>(size), nullptr, 0);
        }
        if (wideLen <= 0)
        {
            return std::string(data, size);
        }
        std::wstring wide(static_cast<std::size_t>(wideLen), L'\0');
        MultiByteToWideChar(codePage, 0, data, static_cast<int>(size), wide.data(), wideLen);
        return WideToUtf8(wide);
    }

    std::string DecodeToUtf8WithoutBom(const std::string& rawBytes)
    {
        if (rawBytes.empty())
        {
            return {};
        }

        const auto* u = reinterpret_cast<const unsigned char*>(rawBytes.data());
        const std::size_t size = rawBytes.size();

        // UTF-8 BOM
        if (size >= 3 && u[0] == 0xEF && u[1] == 0xBB && u[2] == 0xBF)
        {
            if (IsValidUtf8(rawBytes.data() + 3, size - 3))
            {
                return rawBytes.substr(3);
            }
            return MultiByteToUtf8(rawBytes.data() + 3, size - 3, kKoreanCodePage);
        }

        // UTF-16 LE BOM
        if (size >= 2 && u[0] == 0xFF && u[1] == 0xFE)
        {
            std::wstring wide;
            wide.reserve((size - 2) / 2);
            for (std::size_t i = 2; i + 1 < size; i += 2)
            {
                const wchar_t ch = static_cast<wchar_t>(u[i] | (static_cast<unsigned int>(u[i + 1]) << 8));
                wide.push_back(ch);
            }
            return WideToUtf8(wide);
        }

        // UTF-16 BE BOM
        if (size >= 2 && u[0] == 0xFE && u[1] == 0xFF)
        {
            std::wstring wide;
            wide.reserve((size - 2) / 2);
            for (std::size_t i = 2; i + 1 < size; i += 2)
            {
                const wchar_t ch = static_cast<wchar_t>((static_cast<unsigned int>(u[i]) << 8) | u[i + 1]);
                wide.push_back(ch);
            }
            return WideToUtf8(wide);
        }

        if (IsValidUtf8(rawBytes.data(), size))
        {
            return rawBytes;
        }
        return MultiByteToUtf8(rawBytes.data(), size, kKoreanCodePage);
    }

    bool ReadFileBytesBounded(const std::wstring& path, std::string& outBytes)
    {
        outBytes.clear();
        std::error_code ec;
        const std::filesystem::path fsPath(path);
        const auto fileSize = std::filesystem::file_size(fsPath, ec);
        if (ec || fileSize == 0 || fileSize > kMaxSmiBytes)
        {
            return false;
        }

        std::ifstream stream(fsPath, std::ios::binary);
        if (!stream.is_open())
        {
            return false;
        }

        outBytes.resize(static_cast<std::size_t>(fileSize));
        stream.read(outBytes.data(), static_cast<std::streamsize>(fileSize));
        const std::streamsize readCount = stream.gcount();
        if (readCount <= 0)
        {
            outBytes.clear();
            return false;
        }
        outBytes.resize(static_cast<std::size_t>(readCount));
        return true;
    }
}

namespace SubtitleNormalizer
{
    bool IsSmiPath(const std::wstring& path)
    {
        if (path.empty())
        {
            return false;
        }
        const auto ext = ToLowerWide(std::filesystem::path(path).extension().wstring());
        return ext == L".smi";
    }

    bool NeedsSmiNormalization(const std::wstring& smiPath)
    {
        if (!IsSmiPath(smiPath))
        {
            return false;
        }

        std::string rawBytes;
        if (!ReadFileBytesBounded(smiPath, rawBytes))
        {
            return false;
        }

        const auto* u = reinterpret_cast<const unsigned char*>(rawBytes.data());
        const std::size_t size = rawBytes.size();
        if ((size >= 2 && u[0] == 0xFF && u[1] == 0xFE) ||
            (size >= 2 && u[0] == 0xFE && u[1] == 0xFF))
        {
            return true;
        }

        std::size_t offset = 0;
        if (size >= 3 && u[0] == 0xEF && u[1] == 0xBB && u[2] == 0xBF)
        {
            offset = 3;
        }

        if (!IsValidUtf8(rawBytes.data() + offset, size - offset))
        {
            return true;
        }

        return !StartsWithTag(rawBytes, offset, "sami");
    }

    std::string NormalizeSmiBytes(const std::string& rawBytes)
    {
        std::string utf8 = DecodeToUtf8WithoutBom(rawBytes);
        std::size_t pos = 0;
        while (pos < utf8.size())
        {
            while (pos < utf8.size() && IsAsciiWhitespace(utf8[pos]))
            {
                ++pos;
            }
            if (utf8.compare(pos, 4, "<!--") == 0)
            {
                const std::size_t endComment = utf8.find("-->", pos + 4);
                if (endComment == std::string::npos)
                {
                    break;
                }
                pos = endComment + 3;
                continue;
            }
            if (utf8.compare(pos, 2, "<?") == 0)
            {
                const std::size_t endProc = utf8.find("?>", pos + 2);
                if (endProc == std::string::npos)
                {
                    break;
                }
                pos = endProc + 2;
                continue;
            }
            if (StartsWithTag(utf8, pos, "!doctype"))
            {
                const std::size_t endTag = utf8.find('>', pos + 8);
                if (endTag == std::string::npos)
                {
                    break;
                }
                pos = endTag + 1;
                continue;
            }
            break;
        }

        std::string body;
        if (StartsWithTag(utf8, pos, "sami"))
        {
            body = utf8.substr(pos);
        }
        else
        {
            const std::size_t samiPos = FindTagInRange(utf8, pos, kHeaderScanBytes, "sami");
            if (samiPos != std::string::npos)
            {
                body = utf8.substr(samiPos);
            }
            else if (FindTagInRange(utf8, pos, kHeaderScanBytes, "body") != std::string::npos)
            {
                body = "<SAMI>\r\n" + utf8.substr(pos) + "\r\n</SAMI>\r\n";
            }
            else
            {
                body = "<SAMI>\r\n<BODY>\r\n" + utf8.substr(pos) + "\r\n</BODY>\r\n</SAMI>\r\n";
            }
        }

        return "\xEF\xBB\xBF" + body;
    }

    std::wstring WriteNormalizedSmiTempFile(const std::wstring& originalPath, std::uint64_t uniqueId)
    {
        std::string rawBytes;
        if (!ReadFileBytesBounded(originalPath, rawBytes))
        {
            return {};
        }

        const std::string normalized = NormalizeSmiBytes(rawBytes);
        if (normalized.empty())
        {
            return {};
        }

        WCHAR tempDirBuf[MAX_PATH]{};
        const DWORD tempLen = GetTempPathW(MAX_PATH, tempDirBuf);
        if (tempLen == 0 || tempLen >= MAX_PATH)
        {
            return {};
        }

        std::error_code ec;
        const std::filesystem::path subDir = std::filesystem::path(tempDirBuf) / L"NextVideoPlayer" / L"subs";
        std::filesystem::create_directories(subDir, ec);
        if (ec)
        {
            return {};
        }

        const std::wstring fileName = L"sub_" + std::to_wstring(GetCurrentProcessId()) + L"_" + std::to_wstring(uniqueId) + L".smi";
        const std::filesystem::path targetPath = subDir / fileName;
        std::ofstream out(targetPath, std::ios::binary | std::ios::trunc);
        if (!out.is_open())
        {
            return {};
        }

        out.write(normalized.data(), static_cast<std::streamsize>(normalized.size()));
        out.close();
        if (!out)
        {
            std::filesystem::remove(targetPath, ec);
            return {};
        }

        return targetPath.wstring();
    }

    std::wstring FindMatchingSmiForVideo(const std::wstring& videoPath)
    {
        if (videoPath.empty())
        {
            return {};
        }

        std::error_code ec;
        const std::filesystem::path videoFsPath(videoPath);
        const std::filesystem::path parentDir = videoFsPath.parent_path();
        if (parentDir.empty() || !std::filesystem::exists(parentDir, ec))
        {
            return {};
        }

        const std::wstring videoStemLower = ToLowerWide(videoFsPath.stem().wstring());
        if (videoStemLower.empty())
        {
            return {};
        }

        std::wstring fuzzyMatch;
        for (const auto& entry : std::filesystem::directory_iterator(parentDir, std::filesystem::directory_options::skip_permission_denied, ec))
        {
            if (ec)
            {
                break;
            }
            if (!entry.is_regular_file(ec))
            {
                continue;
            }

            const std::filesystem::path& candidate = entry.path();
            if (!IsSmiPath(candidate.wstring()))
            {
                continue;
            }

            const std::wstring subStemLower = ToLowerWide(candidate.stem().wstring());
            if (subStemLower == videoStemLower)
            {
                return candidate.wstring();
            }
            if (fuzzyMatch.empty() && subStemLower.size() > videoStemLower.size() &&
                subStemLower.rfind(videoStemLower, 0) == 0 &&
                !std::iswalnum(subStemLower[videoStemLower.size()]))
            {
                fuzzyMatch = candidate.wstring();
            }
        }

        return fuzzyMatch;
    }
}

