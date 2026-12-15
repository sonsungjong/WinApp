#pragma once
#include "../WinDX.h"

// Physical screen coordinates, including negative monitor origins. Never accept
// a point outside the confirmed rectangle or on a different window.
struct PointerModel {
    HWND window;
    DWORD pid;
    RECT bounds;
    POINT point;

    bool Matches() const noexcept {
        DWORD actual{};
        return window && pid && PtInRect(&bounds, point) &&
            MonitorFromPoint(point, MONITOR_DEFAULTTONULL) &&
            GetWindowThreadProcessId(window, &actual) && actual == pid &&
            IsWindowVisible(window) && IsWindowEnabled(window) &&
            !IsIconic(GetAncestor(window, GA_ROOT)) && WindowFromPoint(point) == window;
    }
};
