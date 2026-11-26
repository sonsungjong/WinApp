#pragma once

#include "framework.h"
#include "Models/MediaHistoryService.h"
#include <functional>
#include <string>

class BookmarkDialog
{
public:
    static void ShowModal(
        HINSTANCE hInstance,
        HWND parentHwnd,
        const std::wstring& mediaFilePath,
        std::function<bool()> isCurrentMedia,
        std::function<double()> currentPositionProvider,
        MediaHistoryService& history,
        std::function<void(double)> onJumpToPosition,
        bool focusNoteInput = false);
};

