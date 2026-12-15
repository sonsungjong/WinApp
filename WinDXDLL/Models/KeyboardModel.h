#pragma once
#include "../WinDX.h"
struct KeyboardModel {
    HWND window;
    DWORD pid;
    HWND focus;
    bool Current() const noexcept {
        DWORD owner{};
        const DWORD tid=GetWindowThreadProcessId(window,&owner);
        GUITHREADINFO info{sizeof(GUITHREADINFO)};
        return tid && owner==pid && pid!=GetCurrentProcessId() && window==GetForegroundWindow() &&
            IsWindowVisible(window) && IsWindowEnabled(window) && !IsIconic(window) &&
            GetGUIThreadInfo(tid,&info) && focus && info.hwndFocus==focus &&
            GetAncestor(focus,GA_ROOT)==window && !info.hwndCapture && !info.hwndMenuOwner &&
            !(info.flags & (GUI_INMENUMODE|GUI_INMOVESIZE|GUI_POPUPMENUMODE));
    }
};
