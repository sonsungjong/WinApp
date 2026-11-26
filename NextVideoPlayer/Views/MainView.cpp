#include "Views/MainView.h"
#include "Views/FontHelper.h"
#include "Models/UiLanguage.h"
#include "Resource.h"
#include <dwmapi.h>
#include <imm.h>
#include <cmath>
#include <cwchar>
#include <filesystem>

#pragma comment(lib, "dwmapi.lib")
#pragma comment(lib, "imm32.lib")

namespace
{
    constexpr int kMaxLoadString = 100;
    constexpr int kDefaultWidth = 1280;
    constexpr int kDefaultHeight = 760;

    // Windowed mode keeps a normal overlapped frame. Fullscreen uses WS_POPUP.
    constexpr DWORD kWindowedStyle =
        WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN | WS_VISIBLE;
    constexpr DWORD kFullscreenStyle = WS_POPUP | WS_VISIBLE | WS_CLIPCHILDREN;

    std::wstring TruncateMenuText(const std::wstring& text, std::size_t maxChars = 48)
    {
        if (text.size() <= maxChars)
        {
            return text;
        }
        return text.substr(0, maxChars - 3) + L"...";
    }

    std::wstring EscapeMenuMnemonics(const std::wstring& text)
    {
        std::wstring escaped;
        escaped.reserve(text.size());
        for (wchar_t ch : text)
        {
            if (ch == L'&')
            {
                escaped += L"&&";
            }
            else
            {
                escaped.push_back(ch);
            }
        }
        return escaped;
    }

    std::wstring FormatMenuTime(double seconds)
    {
        if (seconds < 0.0 || !std::isfinite(seconds)) seconds = 0.0;
        const int total = static_cast<int>(seconds);
        const int h = total / 3600;
        const int m = (total % 3600) / 60;
        const int s = total % 60;
        WCHAR buf[32]{};
        if (h > 0) swprintf_s(buf, L"%02d:%02d:%02d", h, m, s);
        else swprintf_s(buf, L"%02d:%02d", m, s);
        return buf;
    }

    std::wstring FormatTrackLabel(const MediaTrackInfo& track)
    {
        std::wstring label = track.external
            ? UiLanguage::Pick(L"[외부] ", L"[Ext] ")
            : UiLanguage::Pick(L"[내장] ", L"[Int] ");
        if (!track.title.empty())
        {
            label += track.title;
            if (!track.lang.empty())
            {
                label += L" (" + track.lang + L")";
            }
        }
        else if (!track.lang.empty())
        {
            label += UiLanguage::Pick(L"트랙 ", L"Track ") + std::to_wstring(track.id) + L" (" + track.lang + L")";
        }
        else
        {
            label += UiLanguage::Pick(L"트랙 #", L"Track #") + std::to_wstring(track.id);
        }
        return EscapeMenuMnemonics(TruncateMenuText(label));
    }
}

MainView::MainView() = default;

MainView::~MainView()
{
    if (m_hWnd && IsWindow(m_hWnd))
    {
        DestroyWindow(m_hWnd);
    }
}

bool MainView::Initialize(HINSTANCE hInstance)
{
    m_hInstance = hInstance;

    WCHAR titleBuffer[kMaxLoadString]{};
    WCHAR classBuffer[kMaxLoadString]{};
    LoadStringW(hInstance, IDS_APP_TITLE, titleBuffer, kMaxLoadString);
    LoadStringW(hInstance, IDC_NEXTVIDEOPLAYER, classBuffer, kMaxLoadString);

    m_defaultTitle = titleBuffer;
    m_windowClass = classBuffer;
    RegisterWindowClass(hInstance);

    const UINT dpi = FontHelper::GetWindowDpi(nullptr);
    m_hWnd = CreateWindowExW(
        WS_EX_ACCEPTFILES,
        m_windowClass.c_str(),
        m_defaultTitle.c_str(),
        kWindowedStyle & ~WS_VISIBLE,
        CW_USEDEFAULT,
        CW_USEDEFAULT,
        FontHelper::ScaleDipToPx(kDefaultWidth, dpi),
        FontHelper::ScaleDipToPx(kDefaultHeight, dpi),
        nullptr,
        nullptr,
        hInstance,
        this);

    if (!m_hWnd)
    {
        return false;
    }

    ImmAssociateContext(m_hWnd, nullptr);

    m_hMenu = GetMenu(m_hWnd);
    SetMenu(m_hWnd, nullptr);

    BOOL darkMode = TRUE;
    DwmSetWindowAttribute(m_hWnd, 20, &darkMode, sizeof(darkMode));
    DwmSetWindowAttribute(m_hWnd, 19, &darkMode, sizeof(darkMode));

    if (SUCCEEDED(CoCreateInstance(CLSID_TaskbarList, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&m_taskbarList))))
    {
        m_taskbarList->HrInit();
    }

    return true;
}

void MainView::Show(int cmdShow)
{
    if (m_hWnd)
    {
        ShowWindow(m_hWnd, cmdShow);
        UpdateWindow(m_hWnd);
    }
}

HINSTANCE MainView::GetInstance() const { return m_hInstance; }
HWND MainView::GetHwnd() const { return m_hWnd; }

void MainView::SetPlayerHwnd(HWND playerHwnd)
{
    m_playerHwnd = playerHwnd;
    LayoutPlayer();
}

void MainView::SetWindowTitle(const std::wstring& title)
{
    std::wstring targetTitle = title.empty() ? m_defaultTitle : title;
    if (m_currentTitle == targetTitle)
    {
        return;
    }

    m_currentTitle = targetTitle;
    if (m_hWnd)
    {
        SetWindowTextW(m_hWnd, m_currentTitle.c_str());
    }
}

void MainView::UpdateMenuState(bool repeatEnabled, bool subtitleVisible, bool topMost)
{
    const bool changed = !m_hasMenuState ||
        (m_menuRepeat != repeatEnabled) ||
        (m_menuSubVisible != subtitleVisible) ||
        (m_menuTopMost != topMost);

    m_menuRepeat = repeatEnabled;
    m_menuSubVisible = subtitleVisible;
    m_menuTopMost = topMost;
    m_hasMenuState = true;

    if (m_hMenu && changed)
    {
        CheckMenuItem(m_hMenu, IDM_REPEAT_TOGGLE, MF_BYCOMMAND | (repeatEnabled ? MF_CHECKED : MF_UNCHECKED));
        CheckMenuItem(m_hMenu, IDM_SUB_TOGGLE, MF_BYCOMMAND | (subtitleVisible ? MF_CHECKED : MF_UNCHECKED));
        CheckMenuItem(m_hMenu, IDM_VIEW_TOPMOST, MF_BYCOMMAND | (topMost ? MF_CHECKED : MF_UNCHECKED));
    }
}

void MainView::SetTopMost(bool topMost)
{
    m_topMost = topMost;
    if (m_hWnd)
    {
        SetWindowPos(
            m_hWnd,
            (m_isFullscreen || topMost) ? HWND_TOPMOST : HWND_NOTOPMOST,
            0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }
}

void MainView::ToggleFullscreen()
{
    if (!m_hWnd)
    {
        return;
    }

    if (!m_isFullscreen)
    {
        m_savedStyle = GetWindowLongPtrW(m_hWnd, GWL_STYLE);
        m_savedExStyle = GetWindowLongPtrW(m_hWnd, GWL_EXSTYLE);
        GetWindowPlacement(m_hWnd, &m_savedPlacement);

        HMONITOR hMonitor = MonitorFromWindow(m_hWnd, MONITOR_DEFAULTTONEAREST);
        MONITORINFO mi{ sizeof(MONITORINFO) };
        GetMonitorInfoW(hMonitor, &mi);

        const int screenW = mi.rcMonitor.right - mi.rcMonitor.left;
        const int screenH = mi.rcMonitor.bottom - mi.rcMonitor.top;

        m_isFullscreen = true;
        SetMenu(m_hWnd, nullptr);
        SetWindowLongPtrW(m_hWnd, GWL_STYLE, kFullscreenStyle);
        SetWindowLongPtrW(
            m_hWnd,
            GWL_EXSTYLE,
            m_savedExStyle & ~(WS_EX_DLGMODALFRAME | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_STATICEDGE | WS_EX_TOPMOST));

        SetWindowPos(
            m_hWnd,
            HWND_TOPMOST,
            mi.rcMonitor.left,
            mi.rcMonitor.top,
            screenW,
            screenH,
            SWP_FRAMECHANGED | SWP_SHOWWINDOW);

        if (m_taskbarList)
        {
            m_taskbarList->MarkFullscreenWindow(m_hWnd, TRUE);
        }

        LayoutPlayer();
        SetForegroundWindow(m_hWnd);
        SetFocus(m_hWnd);
        if (m_onFullscreenChanged)
        {
            m_onFullscreenChanged(true);
        }
        RedrawWindow(m_hWnd, nullptr, nullptr, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW | RDW_FRAME);
    }
    else
    {
        ExitFullscreen();
    }
}

void MainView::ExitFullscreen()
{
    if (!m_hWnd || !m_isFullscreen)
    {
        return;
    }

    m_isFullscreen = false;

    if (m_taskbarList)
    {
        m_taskbarList->MarkFullscreenWindow(m_hWnd, FALSE);
    }

    SetMenu(m_hWnd, nullptr);
    SetWindowLongPtrW(m_hWnd, GWL_STYLE, m_savedStyle);
    SetWindowLongPtrW(m_hWnd, GWL_EXSTYLE, m_savedExStyle & ~WS_EX_TOPMOST);
    SetWindowPlacement(m_hWnd, &m_savedPlacement);
    SetWindowPos(
        m_hWnd,
        m_topMost ? HWND_TOPMOST : HWND_NOTOPMOST,
        0, 0, 0, 0,
        SWP_NOMOVE | SWP_NOSIZE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);

    LayoutPlayer();
    if (m_onFullscreenChanged)
    {
        m_onFullscreenChanged(false);
    }
    RedrawWindow(m_hWnd, nullptr, nullptr, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW | RDW_FRAME);
}

bool MainView::IsFullscreen() const
{
    return m_isFullscreen;
}

void MainView::SetOnTimer(std::function<void(UINT_PTR)> handler) { m_onTimer = std::move(handler); }
void MainView::SetOnCommand(std::function<void(int)> handler) { m_onCommand = std::move(handler); }
void MainView::SetOnKeyDown(std::function<void(WPARAM)> handler) { m_onKeyDown = std::move(handler); }
void MainView::SetOnMouseWheel(std::function<void(int)> handler) { m_onMouseWheel = std::move(handler); }
void MainView::SetOnFilesDropped(std::function<void(HDROP)> handler) { m_onFilesDropped = std::move(handler); }
void MainView::SetOnFullscreenChanged(std::function<void(bool)> handler) { m_onFullscreenChanged = std::move(handler); }
void MainView::SetOnActivationChanged(std::function<void(bool)> handler) { m_onActivationChanged = std::move(handler); }
void MainView::SetContextMenuDataProvider(std::function<MainContextMenuData()> provider) { m_contextMenuDataProvider = std::move(provider); }

ATOM MainView::RegisterWindowClass(HINSTANCE hInstance) const
{
    WNDCLASSEXW wcex{};
    wcex.cbSize = sizeof(WNDCLASSEXW);
    wcex.style = CS_HREDRAW | CS_VREDRAW | CS_DBLCLKS;
    wcex.lpfnWndProc = MainView::WindowProc;
    wcex.hInstance = hInstance;
    wcex.hIcon = LoadIconW(hInstance, MAKEINTRESOURCEW(IDI_NEXTVIDEOPLAYER));
    wcex.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wcex.hbrBackground = reinterpret_cast<HBRUSH>(GetStockObject(BLACK_BRUSH));
    wcex.lpszMenuName = MAKEINTRESOURCEW(IDC_NEXTVIDEOPLAYER);
    wcex.lpszClassName = m_windowClass.c_str();
    wcex.hIconSm = LoadIconW(hInstance, MAKEINTRESOURCEW(IDI_NEXTVIDEOPLAYER));
    return RegisterClassExW(&wcex);
}

void MainView::LayoutPlayer()
{
    if (!m_hWnd || !m_playerHwnd || !IsWindow(m_playerHwnd))
    {
        return;
    }

    RECT rc{};
    GetClientRect(m_hWnd, &rc);
    SetWindowPos(
        m_playerHwnd,
        nullptr,
        0,
        0,
        rc.right - rc.left,
        rc.bottom - rc.top,
        SWP_NOZORDER | SWP_NOACTIVATE);
}

void MainView::OnResize()
{
    LayoutPlayer();
}

LRESULT CALLBACK MainView::WindowProc(HWND hWnd, UINT message, WPARAM wParam, LPARAM lParam)
{
    MainView* view = nullptr;
    if (message == WM_NCCREATE)
    {
        auto* createStruct = reinterpret_cast<CREATESTRUCTW*>(lParam);
        view = static_cast<MainView*>(createStruct->lpCreateParams);
        SetWindowLongPtrW(hWnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(view));
        view->m_hWnd = hWnd;
    }
    else
    {
        view = reinterpret_cast<MainView*>(GetWindowLongPtrW(hWnd, GWLP_USERDATA));
    }

    if (view)
    {
        return view->HandleMessage(message, wParam, lParam);
    }
    return DefWindowProcW(hWnd, message, wParam, lParam);
}

LRESULT MainView::HandleMessage(UINT message, WPARAM wParam, LPARAM lParam)
{
    switch (message)
    {
    case WM_TIMER:
        if (m_onTimer) m_onTimer(static_cast<UINT_PTR>(wParam));
        return 0;

    case WM_CLOSE:
        // libmpv loses the current position when its video window is destroyed.
        if (m_onCommand) m_onCommand(IDM_EXIT);
        DestroyWindow(m_hWnd);
        return 0;

    case WM_COMMAND:
    {
        const int commandId = LOWORD(wParam);
        if (commandId == IDM_VIEW_FULLSCREEN)
        {
            ToggleFullscreen();
            return 0;
        }
        if (commandId == IDM_EXIT)
        {
            SendMessageW(m_hWnd, WM_CLOSE, 0, 0);
            return 0;
        }
        if (m_onCommand) m_onCommand(commandId);
        return 0;
    }

    case WM_CONTEXTMENU:
    {
        const MainContextMenuData menuData = m_contextMenuDataProvider
            ? m_contextMenuDataProvider()
            : MainContextMenuData{};

        HMENU hPopup = CreatePopupMenu();
        if (hPopup)
        {
            HMENU hFile = CreatePopupMenu();
            HMENU hRecent = CreatePopupMenu();
            HMENU hPlay = CreatePopupMenu();
            HMENU hAudio = CreatePopupMenu();
            HMENU hBookmark = CreatePopupMenu();
            HMENU hSub = CreatePopupMenu();
            HMENU hSubTrack = CreatePopupMenu();
            HMENU hView = CreatePopupMenu();

            if (hFile && hRecent && hPlay && hAudio && hBookmark && hSub && hSubTrack && hView)
            {
                // Recent Files submenu
                if (menuData.recentFiles.empty())
                {
                    AppendMenuW(hRecent, MF_STRING | MF_GRAYED, 0,
                        UiLanguage::Pick(L"(최근 기록 없음)", L"(No recent files)"));
                }
                else
                {
                    const std::size_t count = (std::min<std::size_t>)(menuData.recentFiles.size(), 15);
                    for (std::size_t i = 0; i < count; ++i)
                    {
                        const std::wstring name = EscapeMenuMnemonics(
                            TruncateMenuText(std::filesystem::path(menuData.recentFiles[i]).filename().wstring()));
                        AppendMenuW(hRecent, MF_STRING, IDM_RECENT_BASE + static_cast<UINT>(i), name.c_str());
                    }
                    AppendMenuW(hRecent, MF_SEPARATOR, 0, nullptr);
                    AppendMenuW(hRecent, MF_STRING, IDM_RECENT_CLEAR,
                        UiLanguage::Pick(L"최근 기록 지우기", L"Clear Recent Files"));
                }

                // Audio Tracks submenu
                if (!menuData.hasMedia || menuData.audioTracks.empty())
                {
                    AppendMenuW(hAudio, MF_STRING | MF_GRAYED, 0,
                        UiLanguage::Pick(L"(사용 가능한 트랙 없음)", L"(No audio tracks)"));
                }
                else
                {
                    bool anyAudioSelected = false;
                    for (const auto& tr : menuData.audioTracks)
                    {
                        if (tr.selected) { anyAudioSelected = true; break; }
                    }
                    AppendMenuW(hAudio, MF_STRING | (!anyAudioSelected ? MF_CHECKED : MF_UNCHECKED),
                        IDM_AUDIO_TRACK_NONE, UiLanguage::Pick(L"오디오 끄기", L"Disable Audio"));
                    AppendMenuW(hAudio, MF_SEPARATOR, 0, nullptr);
                    const std::size_t count = (std::min<std::size_t>)(menuData.audioTracks.size(), 32);
                    for (std::size_t i = 0; i < count; ++i)
                    {
                        const auto& tr = menuData.audioTracks[i];
                        AppendMenuW(hAudio, MF_STRING | (tr.selected ? MF_CHECKED : MF_UNCHECKED),
                            IDM_AUDIO_TRACK_BASE + static_cast<UINT>(i),
                            FormatTrackLabel(tr).c_str());
                    }
                }

                // Subtitle Tracks submenu
                if (!menuData.hasMedia || menuData.subtitleTracks.empty())
                {
                    AppendMenuW(hSubTrack, MF_STRING | MF_GRAYED, 0,
                        UiLanguage::Pick(L"(사용 가능한 트랙 없음)", L"(No subtitle tracks)"));
                }
                else
                {
                    bool anySubSelected = false;
                    for (const auto& tr : menuData.subtitleTracks)
                    {
                        if (tr.selected) { anySubSelected = true; break; }
                    }
                    AppendMenuW(hSubTrack, MF_STRING | (!anySubSelected ? MF_CHECKED : MF_UNCHECKED),
                        IDM_SUB_TRACK_NONE, UiLanguage::Pick(L"트랙 선택 해제", L"None (Off)"));
                    AppendMenuW(hSubTrack, MF_SEPARATOR, 0, nullptr);
                    const std::size_t count = (std::min<std::size_t>)(menuData.subtitleTracks.size(), 48);
                    for (std::size_t i = 0; i < count; ++i)
                    {
                        const auto& tr = menuData.subtitleTracks[i];
                        AppendMenuW(hSubTrack, MF_STRING | (tr.selected ? MF_CHECKED : MF_UNCHECKED),
                            IDM_SUB_TRACK_BASE + static_cast<UINT>(i),
                            FormatTrackLabel(tr).c_str());
                    }
                }

                // Bookmarks & Notes submenu
                AppendMenuW(hBookmark, MF_STRING | (menuData.hasMedia ? MF_ENABLED : MF_GRAYED),
                    IDM_BOOKMARK_ADD, UiLanguage::Pick(L"현재 위치에 북마크 추가...\tCtrl+B", L"Add Bookmark Here...\tCtrl+B"));
                AppendMenuW(hBookmark, MF_STRING | (menuData.hasMedia ? MF_ENABLED : MF_GRAYED),
                    IDM_BOOKMARK_MANAGE, UiLanguage::Pick(L"북마크 및 메모 관리...\tF4", L"Bookmarks & Notes...\tF4"));
                if (menuData.hasMedia && !menuData.bookmarks.empty())
                {
                    AppendMenuW(hBookmark, MF_SEPARATOR, 0, nullptr);
                    const std::size_t count = (std::min<std::size_t>)(menuData.bookmarks.size(), 25);
                    for (std::size_t i = 0; i < count; ++i)
                    {
                        const auto& bm = menuData.bookmarks[i];
                        std::wstring bmLabel = L"[" + FormatMenuTime(bm.positionSeconds) + L"] ";
                        if (bm.isAuto)
                        {
                            bmLabel += UiLanguage::Pick(L"[자동] 마지막 위치", L"[Auto] Last Position");
                        }
                        else
                        {
                            bmLabel += bm.note.empty()
                                ? std::wstring(UiLanguage::Pick(L"(메모 없음)", L"(No note)"))
                                : bm.note;
                        }
                        bmLabel = EscapeMenuMnemonics(TruncateMenuText(bmLabel));
                        AppendMenuW(hBookmark, MF_STRING, IDM_BOOKMARK_JUMP_BASE + static_cast<UINT>(i), bmLabel.c_str());
                    }
                }

                AppendMenuW(hFile, MF_STRING, IDM_FILE_OPEN, UiLanguage::Pick(L"동영상 열기(&O)...\tCtrl+O", L"&Open Video...\tCtrl+O"));
                AppendMenuW(hFile, MF_POPUP, reinterpret_cast<UINT_PTR>(hRecent), UiLanguage::Pick(L"최근 연 파일(&R)", L"&Recent Files"));
                AppendMenuW(hFile, MF_STRING, IDM_SUBTITLE_OPEN, UiLanguage::Pick(L"자막 열기(&S)...\tCtrl+Shift+O", L"Open &Subtitle...\tCtrl+Shift+O"));
                AppendMenuW(hFile, MF_STRING, IDM_SCREENSHOT, UiLanguage::Pick(L"화면 캡처(&C)", L"&Capture Screenshot"));
                AppendMenuW(hFile, MF_SEPARATOR, 0, nullptr);
                AppendMenuW(hFile, MF_STRING, IDM_EXIT, UiLanguage::Pick(L"끝내기(&X)", L"E&xit"));

                AppendMenuW(hPlay, MF_STRING, IDM_PLAY_PAUSE, UiLanguage::Pick(L"재생/일시정지(&P)\tSpace", L"&Play/Pause\tSpace"));
                AppendMenuW(hPlay, MF_STRING, IDM_STOP, UiLanguage::Pick(L"정지(&S)", L"&Stop"));
                AppendMenuW(hPlay, MF_STRING, IDM_PREV_FILE, UiLanguage::Pick(L"이전 파일(&V)", L"Pre&vious File"));
                AppendMenuW(hPlay, MF_STRING, IDM_NEXT_FILE, UiLanguage::Pick(L"다음 파일(&N)", L"&Next File"));
                AppendMenuW(hPlay, MF_SEPARATOR, 0, nullptr);
                AppendMenuW(hPlay, MF_POPUP, reinterpret_cast<UINT_PTR>(hAudio), UiLanguage::Pick(L"오디오 트랙(&A)", L"&Audio Track"));
                AppendMenuW(hPlay, MF_POPUP, reinterpret_cast<UINT_PTR>(hBookmark), UiLanguage::Pick(L"북마크 및 메모(&M)", L"&Bookmarks & Notes"));
                AppendMenuW(hPlay, MF_SEPARATOR, 0, nullptr);
                AppendMenuW(hPlay, MF_STRING | (m_menuRepeat ? MF_CHECKED : MF_UNCHECKED),
                    IDM_REPEAT_TOGGLE, UiLanguage::Pick(L"반복 재생(&R)", L"&Repeat"));
                AppendMenuW(hPlay, MF_STRING, IDM_AB_SET_A, UiLanguage::Pick(L"구간 반복 시작점(&A)\t[", L"Set A-B &Start\t["));
                AppendMenuW(hPlay, MF_STRING, IDM_AB_SET_B, UiLanguage::Pick(L"구간 반복 종료점(&B)\t]", L"Set A-B &End\t]"));
                AppendMenuW(hPlay, MF_STRING, IDM_AB_CLEAR, UiLanguage::Pick(L"구간 반복 해제(&C)\t\\", L"&Clear A-B Loop\t\\"));

                AppendMenuW(hSub, MF_STRING, IDM_SUBTITLE_OPEN, UiLanguage::Pick(L"자막 열기(&O)...\tCtrl+Shift+O", L"&Open Subtitle...\tCtrl+Shift+O"));
                AppendMenuW(hSub, MF_POPUP, reinterpret_cast<UINT_PTR>(hSubTrack), UiLanguage::Pick(L"자막 트랙(&T)", L"Subtitle &Track"));
                AppendMenuW(hSub, MF_SEPARATOR, 0, nullptr);
                AppendMenuW(hSub, MF_STRING | (m_menuSubVisible ? MF_CHECKED : MF_UNCHECKED),
                    IDM_SUB_TOGGLE, UiLanguage::Pick(L"자막 표시(&V)\tS", L"Show &Subtitles\tS"));
                AppendMenuW(hSub, MF_SEPARATOR, 0, nullptr);
                AppendMenuW(hSub, MF_STRING, IDM_SUB_DELAY_MINUS, UiLanguage::Pick(L"싱크 0.5초 빠름(&E)", L"Sync -0.5s (&Earlier)"));
                AppendMenuW(hSub, MF_STRING, IDM_SUB_DELAY_PLUS, UiLanguage::Pick(L"싱크 0.5초 느림(&L)", L"Sync +0.5s (&Later)"));
                AppendMenuW(hSub, MF_SEPARATOR, 0, nullptr);
                AppendMenuW(hSub, MF_STRING, IDM_SUB_SCALE_PLUS, UiLanguage::Pick(L"글자 크기 확대(&I)", L"&Increase Font Size"));
                AppendMenuW(hSub, MF_STRING, IDM_SUB_SCALE_MINUS, UiLanguage::Pick(L"글자 크기 축소(&D)", L"&Decrease Font Size"));
                AppendMenuW(hSub, MF_STRING, IDM_SUB_POS_UP, UiLanguage::Pick(L"위치 위로(&U)", L"Move &Up"));
                AppendMenuW(hSub, MF_STRING, IDM_SUB_POS_DOWN, UiLanguage::Pick(L"위치 아래로(&W)", L"Move Do&wn"));

                AppendMenuW(hView, MF_STRING | (m_isFullscreen ? MF_CHECKED : MF_UNCHECKED),
                    IDM_VIEW_FULLSCREEN, UiLanguage::Pick(L"전체화면(&F)\tEnter", L"&Fullscreen\tEnter"));
                AppendMenuW(hView, MF_STRING | (m_menuTopMost ? MF_CHECKED : MF_UNCHECKED),
                    IDM_VIEW_TOPMOST, UiLanguage::Pick(L"항상 위(&T)", L"Always on &Top"));
                AppendMenuW(hView, MF_STRING, IDM_VIEW_PLAYLIST, UiLanguage::Pick(L"재생목록(&L)...\tF3", L"Play&list...\tF3"));
                AppendMenuW(hView, MF_STRING | (menuData.hasMedia ? MF_ENABLED : MF_GRAYED),
                    IDM_BOOKMARK_MANAGE, UiLanguage::Pick(L"북마크 및 메모(&B)...\tF4", L"&Bookmarks & Notes...\tF4"));
                AppendMenuW(hView, MF_SEPARATOR, 0, nullptr);
                AppendMenuW(hView, MF_STRING, IDM_VIEW_SETTINGS, UiLanguage::Pick(L"환경설정(&S)...", L"&Settings..."));

                AppendMenuW(hPopup, MF_POPUP, reinterpret_cast<UINT_PTR>(hFile), UiLanguage::Pick(L"파일(&F)", L"&File"));
                AppendMenuW(hPopup, MF_POPUP, reinterpret_cast<UINT_PTR>(hPlay), UiLanguage::Pick(L"재생(&P)", L"&Playback"));
                AppendMenuW(hPopup, MF_POPUP, reinterpret_cast<UINT_PTR>(hSub), UiLanguage::Pick(L"자막(&S)", L"&Subtitles"));
                AppendMenuW(hPopup, MF_POPUP, reinterpret_cast<UINT_PTR>(hView), UiLanguage::Pick(L"보기(&V)", L"&View"));

                int x = GET_X_LPARAM(lParam);
                int y = GET_Y_LPARAM(lParam);
                if (x == -1 && y == -1)
                {
                    RECT rc{};
                    GetClientRect(m_hWnd, &rc);
                    POINT pt{ rc.left + 50, rc.top + 50 };
                    ClientToScreen(m_hWnd, &pt);
                    x = pt.x;
                    y = pt.y;
                }
                TrackPopupMenuEx(hPopup, TPM_LEFTALIGN | TPM_TOPALIGN | TPM_RIGHTBUTTON, x, y, m_hWnd, nullptr);
            }
            else
            {
                if (hRecent) DestroyMenu(hRecent);
                if (hAudio) DestroyMenu(hAudio);
                if (hBookmark) DestroyMenu(hBookmark);
                if (hSubTrack) DestroyMenu(hSubTrack);
                if (hFile) DestroyMenu(hFile);
                if (hPlay) DestroyMenu(hPlay);
                if (hSub) DestroyMenu(hSub);
                if (hView) DestroyMenu(hView);
            }
            DestroyMenu(hPopup);
        }
        return 0;
    }

    case WM_DROPFILES:
        if (m_onFilesDropped) m_onFilesDropped(reinterpret_cast<HDROP>(wParam));
        else DragFinish(reinterpret_cast<HDROP>(wParam));
        return 0;

    case WM_KEYDOWN:
        if (wParam == VK_PROCESSKEY)
        {
            wParam = ImmGetVirtualKey(m_hWnd);
        }
        if (wParam == VK_RETURN)
        {
            ToggleFullscreen();
            return 0;
        }
        if (wParam == VK_ESCAPE)
        {
            if (m_isFullscreen) ExitFullscreen();
            return 0;
        }
        if (m_onKeyDown) m_onKeyDown(wParam);
        return 0;

    case WM_MOUSEWHEEL:
        if (m_onMouseWheel) m_onMouseWheel(GET_WHEEL_DELTA_WPARAM(wParam));
        return 0;

    case WM_LBUTTONDBLCLK:
        ToggleFullscreen();
        return 0;

    case WM_ACTIVATE:
        if (LOWORD(wParam) != WA_INACTIVE)
        {
            SetFocus(m_hWnd);
        }
        if (m_onActivationChanged) m_onActivationChanged(LOWORD(wParam) != WA_INACTIVE);
        break;

    case WM_ACTIVATEAPP:
        if (m_isFullscreen && m_hWnd)
        {
            if (wParam == TRUE)
            {
                SetWindowPos(m_hWnd, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOSENDCHANGING);
            }
            else if (!(m_savedExStyle & WS_EX_TOPMOST))
            {
                SetWindowPos(m_hWnd, HWND_NOTOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOSENDCHANGING);
            }
        }
        break;

    case WM_SIZE:
        OnResize();
        return 0;

    case WM_DPICHANGED:
    {
        const auto* suggested = reinterpret_cast<const RECT*>(lParam);
        if (suggested && !m_isFullscreen)
        {
            SetWindowPos(
                m_hWnd, nullptr,
                suggested->left, suggested->top,
                suggested->right - suggested->left,
                suggested->bottom - suggested->top,
                SWP_NOZORDER | SWP_NOACTIVATE);
        }
        OnResize();
        return 0;
    }

    case WM_ERASEBKGND:
        return 1;

    case WM_DESTROY:
        if (m_hMenu && GetMenu(m_hWnd) != m_hMenu)
        {
            DestroyMenu(m_hMenu);
        }
        m_hMenu = nullptr;
        PostQuitMessage(0);
        return 0;

    case WM_NCDESTROY:
    {
        HWND hwnd = m_hWnd;
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
        m_hWnd = nullptr;
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }
    }

    return DefWindowProcW(m_hWnd, message, wParam, lParam);
}
