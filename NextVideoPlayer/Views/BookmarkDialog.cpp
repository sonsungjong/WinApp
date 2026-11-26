#include "Views/BookmarkDialog.h"
#include "Models/UiLanguage.h"
#include "Views/FontHelper.h"
#include "Resource.h"
#include <dwmapi.h>
#include <windowsx.h>
#include <d2d1.h>
#include <dwrite.h>
#include <dwrite_3.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cwchar>
#include <filesystem>
#include <vector>

#pragma comment(lib, "dwmapi.lib")
#pragma comment(lib, "d2d1.lib")
#pragma comment(lib, "dwrite.lib")

namespace
{
    constexpr wchar_t kBookmarkClassName[] = L"NextVideoPlayer_BookmarkWnd";
    constexpr int kDlgW = 600;
    constexpr int kDlgH = 470;
    constexpr float kHeaderH = 54.0f;
    constexpr float kRowH = 44.0f;
    constexpr float kRowGap = 6.0f;

    constexpr int kIdClose = 1;
    constexpr int kIdNoteEdit = 2;
    constexpr int kIdAddOrSave = 3;
    constexpr int kIdCancelEdit = 4;
    constexpr int kIdFooterClose = 5;
    constexpr int kIdScroll = 6;
    constexpr int kIdJumpBase = 1000;
    constexpr int kIdEditBase = 2000;
    constexpr int kIdDeleteBase = 3000;

    bool PtInRectF(const D2D1_RECT_F& r, float x, float y)
    {
        return x >= r.left && x <= r.right && y >= r.top && y <= r.bottom;
    }

    std::wstring FormatSeconds(double seconds)
    {
        if (seconds < 0.0 || !std::isfinite(seconds)) seconds = 0.0;
        const int total = static_cast<int>(seconds);
        const int h = total / 3600;
        const int m = (total % 3600) / 60;
        const int s = total % 60;
        WCHAR buf[32]{};
        swprintf_s(buf, L"%02d:%02d:%02d", h, m, s);
        return buf;
    }

    class DialogImpl
    {
    public:
        DialogImpl(
            HINSTANCE inst,
            HWND parent,
            std::wstring mediaPath,
            std::function<bool()> isCurrentMedia,
            std::function<double()> posProvider,
            MediaHistoryService& history,
            std::function<void(double)> onJump,
            bool focusInput)
            : m_inst(inst),
              m_parent(parent),
              m_mediaPath(std::move(mediaPath)),
              m_isCurrentMedia(std::move(isCurrentMedia)),
              m_posProvider(std::move(posProvider)),
              m_history(history),
              m_onJump(std::move(onJump)),
              m_focusInput(focusInput)
        {
            m_bookmarks = m_history.GetCombinedBookmarks(m_mediaPath);
        }

        ~DialogImpl()
        {
            if (m_editBg) DeleteObject(m_editBg);
            if (m_editFont) DeleteObject(m_editFont);
        }

        void Run()
        {
            WNDCLASSEXW wc{};
            wc.cbSize = sizeof(wc);
            if (!GetClassInfoExW(m_inst, kBookmarkClassName, &wc))
            {
                wc.lpfnWndProc = &DialogImpl::WndProc;
                wc.hInstance = m_inst;
                wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
                wc.hIcon = LoadIconW(m_inst, MAKEINTRESOURCEW(IDI_NEXTVIDEOPLAYER));
                wc.lpszClassName = kBookmarkClassName;
                if (!RegisterClassExW(&wc)) return;
            }

            const UINT dpi = FontHelper::GetWindowDpi(m_parent);
            m_dpi = dpi;
            const int w = FontHelper::ScaleDipToPx(kDlgW, dpi);
            const int h = FontHelper::ScaleDipToPx(kDlgH, dpi);

            RECT area{};
            if (m_parent && IsWindow(m_parent)) GetWindowRect(m_parent, &area);
            else SystemParametersInfoW(SPI_GETWORKAREA, 0, &area, 0);

            int x = area.left + ((area.right - area.left) - w) / 2;
            int y = area.top + ((area.bottom - area.top) - h) / 2;

            RECT wa{};
            HMONITOR mon = m_parent ? MonitorFromWindow(m_parent, MONITOR_DEFAULTTONEAREST) : MonitorFromPoint({ x, y }, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi{ sizeof(mi) };
            if (GetMonitorInfoW(mon, &mi)) wa = mi.rcWork;
            else wa = area;
            x = std::clamp(x, static_cast<int>(wa.left), (std::max)(static_cast<int>(wa.left), static_cast<int>(wa.right) - w));
            y = std::clamp(y, static_cast<int>(wa.top), (std::max)(static_cast<int>(wa.top), static_cast<int>(wa.bottom) - h));

            const bool parentEnabled = m_parent && IsWindow(m_parent) && IsWindowEnabled(m_parent);
            if (parentEnabled) EnableWindow(m_parent, FALSE);

            m_hwnd = CreateWindowExW(
                0,
                kBookmarkClassName,
                UiLanguage::Pick(L"북마크 및 메모", L"Bookmarks & Notes"),
                WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
                x, y, w, h,
                m_parent, nullptr, m_inst, this);

            if (!m_hwnd)
            {
                if (parentEnabled) EnableWindow(m_parent, TRUE);
                return;
            }

            if (m_parent && IsWindow(m_parent) && (GetWindowLongPtrW(m_parent, GWL_EXSTYLE) & WS_EX_TOPMOST))
            {
                SetWindowPos(m_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }

            m_editBg = CreateSolidBrush(RGB(18, 22, 32));
            m_noteEdit = CreateWindowExW(
                0, L"EDIT", L"",
                WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_LEFT | ES_AUTOHSCROLL,
                0, 0, 100, 24,
                m_hwnd, reinterpret_cast<HMENU>(static_cast<INT_PTR>(kIdNoteEdit)), m_inst, nullptr);
            SendMessageW(m_noteEdit, EM_SETLIMITTEXT, 200, 0);
            RefreshEditFont(dpi);
            LayoutEdit();

            BOOL dark = TRUE;
            DwmSetWindowAttribute(m_hwnd, 20, &dark, sizeof(dark));
            DWORD corner = 2;
            DwmSetWindowAttribute(m_hwnd, 33, &corner, sizeof(corner));
            COLORREF border = RGB(0x2E, 0x35, 0x48);
            DwmSetWindowAttribute(m_hwnd, 34, &border, sizeof(border));
            SetWindowPos(m_hwnd, nullptr, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

            SetTimer(m_hwnd, 1, 250, nullptr);
            ShowWindow(m_hwnd, SW_SHOW);
            UpdateWindow(m_hwnd);
            if (m_focusInput && m_noteEdit) SetFocus(m_noteEdit);

            m_running = true;
            MSG msg{};
            BOOL result = TRUE;
            while (m_running && (result = GetMessageW(&msg, nullptr, 0, 0)) > 0)
            {
                if (msg.message == WM_KEYDOWN && msg.wParam == VK_ESCAPE)
                {
                    if (m_editingId != 0)
                    {
                        CancelEdit();
                    }
                    else
                    {
                        Close();
                    }
                    continue;
                }
                if (msg.message == WM_KEYDOWN && msg.wParam == VK_RETURN &&
                    m_noteEdit && msg.hwnd == m_noteEdit)
                {
                    SubmitNote();
                    continue;
                }
                if (IsWindow(m_hwnd) && IsDialogMessageW(m_hwnd, &msg))
                {
                    continue;
                }
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
            if (result == 0) PostQuitMessage(static_cast<int>(msg.wParam));

            if (parentEnabled && IsWindow(m_parent))
            {
                EnableWindow(m_parent, TRUE);
                SetForegroundWindow(m_parent);
            }
            if (m_hwnd && IsWindow(m_hwnd))
            {
                KillTimer(m_hwnd, 1);
                DestroyWindow(m_hwnd);
            }
            m_hwnd = nullptr;
            m_noteEdit = nullptr;
        }

    private:
        struct RowHit
        {
            std::uint64_t id = 0;
            double pos = 0.0;
            bool isAuto = false;
            D2D1_RECT_F rowRc{};
            D2D1_RECT_F jumpRc{};
            D2D1_RECT_F editRc{};
            D2D1_RECT_F delRc{};
        };

        void Close()
        {
            m_running = false;
            PostMessageW(m_hwnd, WM_NULL, 0, 0);
        }

        void RefreshEditFont(UINT dpi)
        {
            HFONT f = CreateFontW(
                -FontHelper::ScaleDipToPx(13, dpi), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
                DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                DEFAULT_PITCH | FF_DONTCARE, L"NanumSquare");
            if (!f) f = static_cast<HFONT>(GetStockObject(DEFAULT_GUI_FONT));
            if (m_noteEdit && IsWindow(m_noteEdit))
            {
                SendMessageW(m_noteEdit, WM_SETFONT, reinterpret_cast<WPARAM>(f), TRUE);
            }
            if (m_editFont) DeleteObject(m_editFont);
            m_editFont = f;
        }

        D2D1_RECT_F GetEditFrameRect() const
        {
            const float right = (m_editingId != 0) ? 392.0f : 444.0f;
            return D2D1::RectF(126.0f, 114.0f, right, 148.0f);
        }

        D2D1_RECT_F GetPrimaryBtnRect() const
        {
            return (m_editingId != 0)
                ? D2D1::RectF(402.0f, 114.0f, 502.0f, 148.0f)
                : D2D1::RectF(454.0f, 114.0f, 564.0f, 148.0f);
        }

        D2D1_RECT_F GetCancelEditBtnRect() const
        {
            return D2D1::RectF(510.0f, 114.0f, 564.0f, 148.0f);
        }

        D2D1_RECT_F GetListRect() const
        {
            return D2D1::RectF(32.0f, 218.0f, 568.0f, 400.0f);
        }

        D2D1_RECT_F GetCloseBtnRect() const
        {
            return D2D1::RectF(static_cast<float>(kDlgW) - 44.0f, 12.0f, static_cast<float>(kDlgW) - 14.0f, 42.0f);
        }

        D2D1_RECT_F GetFooterCloseRect() const
        {
            return D2D1::RectF(492.0f, 428.0f, 580.0f, 460.0f);
        }

        void LayoutEdit()
        {
            if (!m_noteEdit || !IsWindow(m_noteEdit)) return;
            const D2D1_RECT_F rc = GetEditFrameRect();
            const int x = FontHelper::ScaleDipToPx(static_cast<int>(rc.left + 8.0f), m_dpi);
            const int y = FontHelper::ScaleDipToPx(static_cast<int>(rc.top + 8.0f), m_dpi);
            const int w = FontHelper::ScaleDipToPx(static_cast<int>((rc.right - rc.left) - 16.0f), m_dpi);
            const int h = FontHelper::ScaleDipToPx(19, m_dpi);
            SetWindowPos(m_noteEdit, nullptr, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
        }

        float GetTotalListHeight() const
        {
            if (m_bookmarks.empty()) return 0.0f;
            return static_cast<float>(m_bookmarks.size()) * kRowH +
                static_cast<float>(m_bookmarks.size() - 1) * kRowGap;
        }

        float GetMaxScroll() const
        {
            const D2D1_RECT_F list = GetListRect();
            const float viewH = list.bottom - list.top;
            return (std::max)(0.0f, GetTotalListHeight() - viewH);
        }

        void ClampScroll()
        {
            m_scroll = std::clamp(m_scroll, 0.0f, GetMaxScroll());
        }

        void SubmitNote()
        {
            if (!m_isCurrentMedia()) { Close(); return; }
            WCHAR buf[256]{};
            if (m_noteEdit && IsWindow(m_noteEdit))
            {
                GetWindowTextW(m_noteEdit, buf, 256);
            }
            std::wstring note = buf;
            if (m_editingId != 0)
            {
                m_history.UpdateBookmarkNote(m_mediaPath, m_editingId, note);
                m_editingId = 0;
            }
            else
            {
                const double pos = m_posProvider ? m_posProvider() : 0.0;
                m_history.AddBookmark(m_mediaPath, pos, note);
            }
            m_bookmarks = m_history.GetCombinedBookmarks(m_mediaPath);
            if (m_noteEdit) SetWindowTextW(m_noteEdit, L"");
            LayoutEdit();
            ClampScroll();
            InvalidateRect(m_hwnd, nullptr, FALSE);
        }

        void StartEdit(const BookmarkItem& item)
        {
            m_editingId = item.id;
            m_editingPos = item.positionSeconds;
            if (m_noteEdit)
            {
                SetWindowTextW(m_noteEdit, item.note.c_str());
                SetFocus(m_noteEdit);
                SendMessageW(m_noteEdit, EM_SETSEL, 0, -1);
            }
            LayoutEdit();
            InvalidateRect(m_hwnd, nullptr, FALSE);
        }

        void CancelEdit()
        {
            m_editingId = 0;
            if (m_noteEdit) SetWindowTextW(m_noteEdit, L"");
            LayoutEdit();
            InvalidateRect(m_hwnd, nullptr, FALSE);
        }

        std::vector<RowHit> BuildRows() const
        {
            std::vector<RowHit> rows;
            const D2D1_RECT_F list = GetListRect();
            const bool hasScroll = GetMaxScroll() > 0.5f;
            const float rightEdge = list.right - (hasScroll ? 12.0f : 0.0f);
            float y = list.top - m_scroll;
            for (const auto& bm : m_bookmarks)
            {
                RowHit r;
                r.id = bm.id;
                r.pos = bm.positionSeconds;
                r.isAuto = bm.isAuto;
                r.rowRc = D2D1::RectF(list.left, y, rightEdge, y + kRowH);
                r.delRc = D2D1::RectF(rightEdge - 52.0f, y + 8.0f, rightEdge - 8.0f, y + kRowH - 8.0f);
                if (bm.isAuto)
                {
                    r.editRc = D2D1::RectF(0.0f, 0.0f, 0.0f, 0.0f);
                    r.jumpRc = D2D1::RectF(r.delRc.left - 50.0f, y + 8.0f, r.delRc.left - 6.0f, y + kRowH - 8.0f);
                }
                else
                {
                    r.editRc = D2D1::RectF(r.delRc.left - 50.0f, y + 8.0f, r.delRc.left - 6.0f, y + kRowH - 8.0f);
                    r.jumpRc = D2D1::RectF(r.editRc.left - 50.0f, y + 8.0f, r.editRc.left - 6.0f, y + kRowH - 8.0f);
                }
                rows.push_back(r);
                y += kRowH + kRowGap;
            }
            return rows;
        }

        int HitTest(float x, float y) const
        {
            if (PtInRectF(GetCloseBtnRect(), x, y)) return kIdClose;
            if (PtInRectF(GetFooterCloseRect(), x, y)) return kIdFooterClose;
            if (PtInRectF(GetPrimaryBtnRect(), x, y)) return kIdAddOrSave;
            if (m_editingId != 0 && PtInRectF(GetCancelEditBtnRect(), x, y)) return kIdCancelEdit;

            const D2D1_RECT_F list = GetListRect();
            if (PtInRectF(list, x, y))
            {
                const auto rows = BuildRows();
                for (int i = 0; i < static_cast<int>(rows.size()); ++i)
                {
                    if (rows[i].rowRc.bottom < list.top || rows[i].rowRc.top > list.bottom) continue;
                    if (PtInRectF(rows[i].delRc, x, y)) return kIdDeleteBase + i;
                    if (!rows[i].isAuto && PtInRectF(rows[i].editRc, x, y)) return kIdEditBase + i;
                    if (PtInRectF(rows[i].jumpRc, x, y)) return kIdJumpBase + i;
                    if (PtInRectF(rows[i].rowRc, x, y)) return kIdJumpBase + i;
                }
            }
            return 0;
        }

        HRESULT EnsureResources()
        {
            if (!m_d2dFactory)
            {
                HRESULT hr = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, m_d2dFactory.GetAddressOf());
                if (FAILED(hr)) return hr;
            }
            if (!m_dwFactory)
            {
                HRESULT hr = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
                    reinterpret_cast<IUnknown**>(m_dwFactory.GetAddressOf()));
                if (FAILED(hr)) return hr;
            }
            if (!m_titleFmt)
            {
                const wchar_t* fontName = L"Segoe UI";
                FontHelper::CreateCustomFontCollection(m_dwFactory.Get(), m_fonts, fontName);
                auto mk = [&](float sz, DWRITE_FONT_WEIGHT w, DWRITE_TEXT_ALIGNMENT ha,
                              Microsoft::WRL::ComPtr<IDWriteTextFormat>& out, bool ellipsis = false) {
                    HRESULT hr = m_dwFactory->CreateTextFormat(fontName, m_fonts.Get(), w,
                        DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL, sz, L"ko-kr", out.ReleaseAndGetAddressOf());
                    if (SUCCEEDED(hr))
                    {
                        out->SetTextAlignment(ha);
                        out->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
                        out->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
                        if (ellipsis)
                        {
                            Microsoft::WRL::ComPtr<IDWriteInlineObject> sign;
                            if (SUCCEEDED(m_dwFactory->CreateEllipsisTrimmingSign(out.Get(), sign.GetAddressOf())))
                            {
                                const DWRITE_TRIMMING tr{ DWRITE_TRIMMING_GRANULARITY_CHARACTER, 0, 0 };
                                out->SetTrimming(&tr, sign.Get());
                            }
                        }
                    }
                    return hr;
                };
                mk(16.0f, DWRITE_FONT_WEIGHT_BOLD, DWRITE_TEXT_ALIGNMENT_LEADING, m_titleFmt);
                mk(12.0f, DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT_LEADING, m_subFmt, true);
                mk(12.5f, DWRITE_FONT_WEIGHT_BOLD, DWRITE_TEXT_ALIGNMENT_LEADING, m_cardFmt);
                mk(12.5f, DWRITE_FONT_WEIGHT_BOLD, DWRITE_TEXT_ALIGNMENT_CENTER, m_btnBoldFmt);
                mk(12.0f, DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT_CENTER, m_btnFmt);
                mk(12.5f, DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT_LEADING, m_noteFmt, true);
            }
            if (!m_rt)
            {
                RECT rc{};
                GetClientRect(m_hwnd, &rc);
                D2D1_SIZE_U sz = D2D1::SizeU((std::max)(1L, rc.right - rc.left), (std::max)(1L, rc.bottom - rc.top));
                HRESULT hr = m_d2dFactory->CreateHwndRenderTarget(
                    D2D1::RenderTargetProperties(),
                    D2D1::HwndRenderTargetProperties(m_hwnd, sz),
                    m_rt.GetAddressOf());
                if (FAILED(hr)) return hr;
                const float fDpi = static_cast<float>(FontHelper::GetWindowDpi(m_hwnd));
                m_rt->SetDpi(fDpi, fDpi);
                m_rt->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
            }
            if (!m_textBr)
            {
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x323A4E, 1.0f), m_borderBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x272D3C, 1.0f), m_dividerBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x1E222E, 1.0f), m_cardBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x2D3345, 1.0f), m_cardBorderBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x121620, 1.0f), m_insetBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x262C3C, 1.0f), m_btnBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x323A4F, 1.0f), m_btnHoverBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x374158, 1.0f), m_btnBorderBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0xEDF1FA, 1.0f), m_textBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x8893AA, 1.0f), m_mutedBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x3DE0ED, 1.0f), m_cyanBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x102836, 1.0f), m_cyanBgBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0xFFBE26, 1.0f), m_amberBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x2E2614, 1.0f), m_amberBgBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x0D1119, 1.0f), m_darkTextBr.ReleaseAndGetAddressOf());
                m_rt->CreateSolidColorBrush(D2D1::ColorF(0x45222C, 1.0f), m_delHoverBr.ReleaseAndGetAddressOf());
            }
            return S_OK;
        }

        void DiscardResources()
        {
            m_rt.Reset();
            m_borderBr.Reset();
            m_dividerBr.Reset();
            m_cardBr.Reset();
            m_cardBorderBr.Reset();
            m_insetBr.Reset();
            m_btnBr.Reset();
            m_btnHoverBr.Reset();
            m_btnBorderBr.Reset();
            m_textBr.Reset();
            m_mutedBr.Reset();
            m_cyanBr.Reset();
            m_cyanBgBr.Reset();
            m_amberBr.Reset();
            m_amberBgBr.Reset();
            m_darkTextBr.Reset();
            m_delHoverBr.Reset();
        }

        void Draw()
        {
            if (FAILED(EnsureResources())) return;
            m_rt->BeginDraw();
            m_rt->Clear(D2D1::ColorF(0x161922, 1.0f));
            const D2D1_SIZE_F sz = m_rt->GetSize();

            m_rt->DrawRoundedRectangle(
                D2D1::RoundedRect(D2D1::RectF(0.5f, 0.5f, sz.width - 0.5f, sz.height - 0.5f), 8.0f, 8.0f),
                m_borderBr.Get(), 1.0f);

            // Header
            const wchar_t* hdrTitle = UiLanguage::Pick(L"북마크 및 메모", L"Bookmarks & Notes");
            m_rt->DrawTextW(hdrTitle, static_cast<UINT32>(wcslen(hdrTitle)), m_titleFmt.Get(),
                D2D1::RectF(22.0f, 8.0f, 200.0f, kHeaderH - 4.0f), m_textBr.Get());

            const std::wstring fileName = std::filesystem::path(m_mediaPath).filename().wstring();
            m_rt->DrawTextW(fileName.c_str(), static_cast<UINT32>(fileName.length()), m_subFmt.Get(),
                D2D1::RectF(204.0f, 10.0f, sz.width - 52.0f, kHeaderH - 4.0f), m_mutedBr.Get(), D2D1_DRAW_TEXT_OPTIONS_CLIP);

            const D2D1_RECT_F rcClose = GetCloseBtnRect();
            if (m_hovered == kIdClose)
            {
                m_rt->FillRoundedRectangle(D2D1::RoundedRect(rcClose, 6.0f, 6.0f), m_delHoverBr.Get());
            }
            const float cx = (rcClose.left + rcClose.right) * 0.5f;
            const float cy = (rcClose.top + rcClose.bottom) * 0.5f;
            m_rt->DrawLine(D2D1::Point2F(cx - 5.0f, cy - 5.0f), D2D1::Point2F(cx + 5.0f, cy + 5.0f), m_textBr.Get(), 1.5f);
            m_rt->DrawLine(D2D1::Point2F(cx + 5.0f, cy - 5.0f), D2D1::Point2F(cx - 5.0f, cy + 5.0f), m_textBr.Get(), 1.5f);
            m_rt->DrawLine(D2D1::Point2F(20.0f, kHeaderH), D2D1::Point2F(sz.width - 20.0f, kHeaderH), m_dividerBr.Get(), 1.0f);

            // Input card
            const D2D1_ROUNDED_RECT topCard = D2D1::RoundedRect(D2D1::RectF(20.0f, 66.0f, 580.0f, 162.0f), 10.0f, 10.0f);
            m_rt->FillRoundedRectangle(topCard, m_cardBr.Get());
            m_rt->DrawRoundedRectangle(topCard, m_cardBorderBr.Get(), 1.0f);
            const wchar_t* addTitle = m_editingId != 0
                ? UiLanguage::Pick(L"메모 수정", L"Edit Bookmark Note")
                : UiLanguage::Pick(L"현재 위치에 북마크 추가", L"Add Bookmark at Current Time");
            m_rt->DrawTextW(addTitle, static_cast<UINT32>(wcslen(addTitle)), m_cardFmt.Get(),
                D2D1::RectF(36.0f, 74.0f, 564.0f, 102.0f), m_textBr.Get());
            m_rt->DrawLine(D2D1::Point2F(34.0f, 104.0f), D2D1::Point2F(566.0f, 104.0f), m_dividerBr.Get(), 1.0f);

            const double displayPos = (m_editingId != 0) ? m_editingPos : (m_posProvider ? m_posProvider() : 0.0);
            const std::wstring ts = FormatSeconds(displayPos);
            const D2D1_ROUNDED_RECT tsPill = D2D1::RoundedRect(D2D1::RectF(36.0f, 114.0f, 118.0f, 148.0f), 6.0f, 6.0f);
            m_rt->FillRoundedRectangle(tsPill, m_cyanBgBr.Get());
            m_rt->DrawRoundedRectangle(tsPill, m_cyanBr.Get(), 1.0f);
            m_rt->DrawTextW(ts.c_str(), static_cast<UINT32>(ts.length()), m_btnBoldFmt.Get(), tsPill.rect, m_cyanBr.Get());

            const D2D1_ROUNDED_RECT editFrame = D2D1::RoundedRect(GetEditFrameRect(), 6.0f, 6.0f);
            m_rt->FillRoundedRectangle(editFrame, m_insetBr.Get());
            m_rt->DrawRoundedRectangle(editFrame, m_editFocused ? m_cyanBr.Get() : m_btnBorderBr.Get(), m_editFocused ? 1.4f : 1.0f);

            const D2D1_RECT_F rcPrimary = GetPrimaryBtnRect();
            m_rt->FillRoundedRectangle(D2D1::RoundedRect(rcPrimary, 7.0f, 7.0f), m_cyanBr.Get());
            const wchar_t* primaryLbl = m_editingId != 0
                ? UiLanguage::Pick(L"메모 저장", L"Save Note")
                : UiLanguage::Pick(L"북마크 추가", L"Add Bookmark");
            m_rt->DrawTextW(primaryLbl, static_cast<UINT32>(wcslen(primaryLbl)), m_btnBoldFmt.Get(), rcPrimary, m_darkTextBr.Get());

            if (m_editingId != 0)
            {
                const D2D1_RECT_F rcCancel = GetCancelEditBtnRect();
                m_rt->FillRoundedRectangle(D2D1::RoundedRect(rcCancel, 7.0f, 7.0f),
                    m_hovered == kIdCancelEdit ? m_btnHoverBr.Get() : m_btnBr.Get());
                m_rt->DrawRoundedRectangle(D2D1::RoundedRect(rcCancel, 7.0f, 7.0f), m_btnBorderBr.Get(), 1.0f);
                const wchar_t* cancelLbl = UiLanguage::Pick(L"취소", L"Cancel");
                m_rt->DrawTextW(cancelLbl, static_cast<UINT32>(wcslen(cancelLbl)), m_btnFmt.Get(), rcCancel, m_textBr.Get());
            }

            // List card
            const D2D1_ROUNDED_RECT listCard = D2D1::RoundedRect(D2D1::RectF(20.0f, 174.0f, 580.0f, 412.0f), 10.0f, 10.0f);
            m_rt->FillRoundedRectangle(listCard, m_cardBr.Get());
            m_rt->DrawRoundedRectangle(listCard, m_cardBorderBr.Get(), 1.0f);

            WCHAR hdrBuf[64]{};
            swprintf_s(hdrBuf, UiLanguage::Pick(L"북마크 목록 (%zu)", L"Bookmarks (%zu)"), m_bookmarks.size());
            m_rt->DrawTextW(hdrBuf, static_cast<UINT32>(wcslen(hdrBuf)), m_cardFmt.Get(),
                D2D1::RectF(36.0f, 180.0f, 564.0f, 208.0f), m_textBr.Get());
            m_rt->DrawLine(D2D1::Point2F(34.0f, 210.0f), D2D1::Point2F(566.0f, 210.0f), m_dividerBr.Get(), 1.0f);

            const D2D1_RECT_F listRc = GetListRect();
            m_rt->PushAxisAlignedClip(listRc, D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
            if (m_bookmarks.empty())
            {
                const wchar_t* emptyTxt = UiLanguage::Pick(
                    L"등록된 북마크가 없습니다. 정지·영상 전환·종료 시 마지막 위치가 자동 저장됩니다.",
                    L"No bookmarks yet. Last position is saved automatically on stop, switch, or close.");
                m_rt->DrawTextW(emptyTxt, static_cast<UINT32>(wcslen(emptyTxt)), m_btnFmt.Get(), listRc, m_mutedBr.Get());
            }
            else
            {
                const auto rows = BuildRows();
                const wchar_t* jumpLbl = UiLanguage::Pick(L"이동", L"Jump");
                const wchar_t* editLbl = UiLanguage::Pick(L"수정", L"Edit");
                const wchar_t* delLbl = UiLanguage::Pick(L"삭제", L"Del");
                for (int i = 0; i < static_cast<int>(rows.size()); ++i)
                {
                    const auto& row = rows[i];
                    if (row.rowRc.bottom < listRc.top || row.rowRc.top > listRc.bottom) continue;
                    const auto& bm = m_bookmarks[i];

                    m_rt->FillRoundedRectangle(D2D1::RoundedRect(row.rowRc, 7.0f, 7.0f), m_insetBr.Get());
                    m_rt->DrawRoundedRectangle(D2D1::RoundedRect(row.rowRc, 7.0f, 7.0f),
                        (!bm.isAuto && bm.id == m_editingId)
                            ? m_cyanBr.Get()
                            : (bm.isAuto ? m_amberBr.Get() : m_dividerBr.Get()),
                        1.0f);

                    const D2D1_RECT_F tsRc = D2D1::RectF(row.rowRc.left + 8.0f, row.rowRc.top + 8.0f, row.rowRc.left + 86.0f, row.rowRc.bottom - 8.0f);
                    m_rt->FillRoundedRectangle(D2D1::RoundedRect(tsRc, 5.0f, 5.0f),
                        bm.isAuto ? m_amberBgBr.Get() : m_cyanBgBr.Get());
                    const std::wstring rowTs = FormatSeconds(bm.positionSeconds);
                    m_rt->DrawTextW(rowTs.c_str(), static_cast<UINT32>(rowTs.length()), m_btnBoldFmt.Get(), tsRc,
                        bm.isAuto ? m_amberBr.Get() : m_cyanBr.Get());

                    const D2D1_RECT_F noteRc = D2D1::RectF(tsRc.right + 10.0f, row.rowRc.top + 4.0f, row.jumpRc.left - 8.0f, row.rowRc.bottom - 4.0f);
                    const wchar_t* shownNote = bm.isAuto
                        ? UiLanguage::Pick(L"[자동] 마지막 위치", L"[Auto] Last Position")
                        : (bm.note.empty() ? UiLanguage::Pick(L"(메모 없음)", L"(No note)") : bm.note.c_str());
                    ID2D1SolidColorBrush* noteBrush = bm.isAuto
                        ? m_amberBr.Get()
                        : (bm.note.empty() ? m_mutedBr.Get() : m_textBr.Get());
                    m_rt->DrawTextW(shownNote, static_cast<UINT32>(wcslen(shownNote)), m_noteFmt.Get(), noteRc,
                        noteBrush, D2D1_DRAW_TEXT_OPTIONS_CLIP);

                    auto drawRowBtn = [&](const D2D1_RECT_F& rc, int id, const wchar_t* txt, bool danger = false) {
                        const bool hov = (m_hovered == id);
                        m_rt->FillRoundedRectangle(D2D1::RoundedRect(rc, 5.0f, 5.0f),
                            hov ? (danger ? m_delHoverBr.Get() : m_btnHoverBr.Get()) : m_btnBr.Get());
                        m_rt->DrawRoundedRectangle(D2D1::RoundedRect(rc, 5.0f, 5.0f),
                            hov ? (danger ? m_borderBr.Get() : m_cyanBr.Get()) : m_btnBorderBr.Get(), 1.0f);
                        m_rt->DrawTextW(txt, static_cast<UINT32>(wcslen(txt)), m_btnFmt.Get(), rc, m_textBr.Get());
                    };
                    drawRowBtn(row.jumpRc, kIdJumpBase + i, jumpLbl);
                    if (!bm.isAuto)
                    {
                        drawRowBtn(row.editRc, kIdEditBase + i, editLbl);
                    }
                    drawRowBtn(row.delRc, kIdDeleteBase + i, delLbl, true);
                }
            }
            m_rt->PopAxisAlignedClip();

            // Scrollbar
            const float maxScroll = GetMaxScroll();
            if (maxScroll > 0.5f)
            {
                const float trackH = listRc.bottom - listRc.top;
                const float thumbH = (std::max)(24.0f, trackH * (trackH / (trackH + maxScroll)));
                const float thumbTop = listRc.top + (m_scroll / maxScroll) * (trackH - thumbH);
                m_rt->FillRoundedRectangle(D2D1::RoundedRect(D2D1::RectF(listRc.right - 6.0f, thumbTop, listRc.right - 2.0f, thumbTop + thumbH), 2.0f, 2.0f), m_btnBorderBr.Get());
            }

            // Footer
            m_rt->DrawLine(D2D1::Point2F(20.0f, 420.0f), D2D1::Point2F(sz.width - 20.0f, 420.0f), m_dividerBr.Get(), 1.0f);
            const wchar_t* hint = UiLanguage::Pick(L"ESC 닫기  ·  Enter로 바로 추가/저장", L"ESC to close  ·  Press Enter to save");
            m_rt->DrawTextW(hint, static_cast<UINT32>(wcslen(hint)), m_subFmt.Get(),
                D2D1::RectF(20.0f, 428.0f, 480.0f, 460.0f), m_mutedBr.Get());

            const D2D1_RECT_F rcFooterClose = GetFooterCloseRect();
            m_rt->FillRoundedRectangle(D2D1::RoundedRect(rcFooterClose, 16.0f, 16.0f),
                m_hovered == kIdFooterClose ? m_btnHoverBr.Get() : m_btnBr.Get());
            m_rt->DrawRoundedRectangle(D2D1::RoundedRect(rcFooterClose, 16.0f, 16.0f),
                m_hovered == kIdFooterClose ? m_cyanBr.Get() : m_btnBorderBr.Get(), 1.0f);
            const wchar_t* closeLbl = UiLanguage::Pick(L"닫기", L"Close");
            m_rt->DrawTextW(closeLbl, static_cast<UINT32>(wcslen(closeLbl)), m_btnFmt.Get(), rcFooterClose, m_textBr.Get());

            if (m_rt->EndDraw() == D2DERR_RECREATE_TARGET)
            {
                DiscardResources();
            }
        }

        static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
        {
            DialogImpl* self = nullptr;
            if (msg == WM_NCCREATE)
            {
                auto* cs = reinterpret_cast<CREATESTRUCTW*>(lParam);
                self = static_cast<DialogImpl*>(cs->lpCreateParams);
                SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
                self->m_hwnd = hwnd;
            }
            else
            {
                self = reinterpret_cast<DialogImpl*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
            }
            return self ? self->HandleMsg(hwnd, msg, wParam, lParam) : DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        LRESULT HandleMsg(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
        {
            switch (msg)
            {
            case WM_NCCALCSIZE: return 0;
            case WM_NCPAINT: return 0;
            case WM_NCACTIVATE: return TRUE;
            case WM_TIMER:
                if (!m_isCurrentMedia()) { Close(); return 0; }
                if (wParam == 1 && m_editingId == 0)
                {
                    InvalidateRect(hwnd, nullptr, FALSE);
                }
                return 0;
            case WM_COMMAND:
                if (LOWORD(wParam) == kIdNoteEdit && (HIWORD(wParam) == EN_SETFOCUS || HIWORD(wParam) == EN_KILLFOCUS))
                {
                    m_editFocused = (HIWORD(wParam) == EN_SETFOCUS);
                    InvalidateRect(hwnd, nullptr, FALSE);
                    return 0;
                }
                break;
            case WM_CTLCOLOREDIT:
            case WM_CTLCOLORSTATIC:
                SetTextColor(reinterpret_cast<HDC>(wParam), RGB(238, 242, 250));
                SetBkColor(reinterpret_cast<HDC>(wParam), RGB(18, 22, 32));
                return reinterpret_cast<LRESULT>(m_editBg ? m_editBg : GetStockObject(BLACK_BRUSH));
            case WM_SIZE:
                if (m_rt && LOWORD(lParam) > 0 && HIWORD(lParam) > 0)
                {
                    m_rt->Resize(D2D1::SizeU(LOWORD(lParam), HIWORD(lParam)));
                }
                InvalidateRect(hwnd, nullptr, FALSE);
                return 0;
            case WM_DPICHANGED:
                m_dpi = HIWORD(wParam) ? HIWORD(wParam) : 96u;
                if (const auto* r = reinterpret_cast<const RECT*>(lParam))
                {
                    SetWindowPos(hwnd, nullptr, r->left, r->top, r->right - r->left, r->bottom - r->top, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                if (m_rt) m_rt->SetDpi(static_cast<float>(m_dpi), static_cast<float>(m_dpi));
                RefreshEditFont(m_dpi);
                LayoutEdit();
                InvalidateRect(hwnd, nullptr, FALSE);
                return 0;
            case WM_PAINT:
            {
                PAINTSTRUCT ps{};
                BeginPaint(hwnd, &ps);
                Draw();
                EndPaint(hwnd, &ps);
                return 0;
            }
            case WM_ERASEBKGND:
                return 1;
            case WM_MOUSEWHEEL:
                m_scroll -= (static_cast<float>(GET_WHEEL_DELTA_WPARAM(wParam)) / 120.0f) * 32.0f;
                ClampScroll();
                InvalidateRect(hwnd, nullptr, FALSE);
                return 0;
            case WM_MOUSEMOVE:
            {
                if (!m_tracking)
                {
                    TRACKMOUSEEVENT tme{ sizeof(tme), TME_LEAVE, hwnd, 0 };
                    TrackMouseEvent(&tme);
                    m_tracking = true;
                }
                const float x = FontHelper::PxToDip(GET_X_LPARAM(lParam), FontHelper::GetWindowDpi(hwnd));
                const float y = FontHelper::PxToDip(GET_Y_LPARAM(lParam), FontHelper::GetWindowDpi(hwnd));
                const int hit = HitTest(x, y);
                if (hit != m_hovered)
                {
                    m_hovered = hit;
                    InvalidateRect(hwnd, nullptr, FALSE);
                }
                return 0;
            }
            case WM_MOUSELEAVE:
                m_tracking = false;
                if (m_hovered != 0)
                {
                    m_hovered = 0;
                    InvalidateRect(hwnd, nullptr, FALSE);
                }
                return 0;
            case WM_LBUTTONDOWN:
            {
                const float x = FontHelper::PxToDip(GET_X_LPARAM(lParam), FontHelper::GetWindowDpi(hwnd));
                const float y = FontHelper::PxToDip(GET_Y_LPARAM(lParam), FontHelper::GetWindowDpi(hwnd));
                const int hit = HitTest(x, y);
                if (hit > 0)
                {
                    m_pressed = hit;
                    SetCapture(hwnd);
                    return 0;
                }
                if (y < kHeaderH)
                {
                    ReleaseCapture();
                    SendMessageW(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0);
                    return 0;
                }
                return 0;
            }
            case WM_LBUTTONUP:
            {
                const float x = FontHelper::PxToDip(GET_X_LPARAM(lParam), FontHelper::GetWindowDpi(hwnd));
                const float y = FontHelper::PxToDip(GET_Y_LPARAM(lParam), FontHelper::GetWindowDpi(hwnd));
                if (m_pressed > 0)
                {
                    const int pressed = m_pressed;
                    m_pressed = 0;
                    ReleaseCapture();
                    if (HitTest(x, y) == pressed)
                    {
                        if (pressed == kIdClose || pressed == kIdFooterClose) Close();
                        else if (pressed == kIdAddOrSave) SubmitNote();
                        else if (pressed == kIdCancelEdit) CancelEdit();
                        else if (pressed >= kIdJumpBase && pressed < kIdEditBase)
                        {
                            const int idx = pressed - kIdJumpBase;
                            if (idx >= 0 && idx < static_cast<int>(m_bookmarks.size()) && m_onJump && m_isCurrentMedia())
                            {
                                m_onJump(m_bookmarks[idx].positionSeconds);
                            }
                        }
                        else if (pressed >= kIdEditBase && pressed < kIdDeleteBase)
                        {
                            const int idx = pressed - kIdEditBase;
                            if (idx >= 0 && idx < static_cast<int>(m_bookmarks.size()) && !m_bookmarks[idx].isAuto)
                            {
                                StartEdit(m_bookmarks[idx]);
                            }
                        }
                        else if (pressed >= kIdDeleteBase)
                        {
                            const int idx = pressed - kIdDeleteBase;
                            if (idx >= 0 && idx < static_cast<int>(m_bookmarks.size()))
                            {
                                if (m_bookmarks[idx].isAuto)
                                {
                                    m_history.ClearResumePosition(m_mediaPath);
                                }
                                else
                                {
                                    const std::uint64_t id = m_bookmarks[idx].id;
                                    if (m_editingId == id) CancelEdit();
                                    m_history.RemoveBookmark(m_mediaPath, id);
                                }
                                m_bookmarks = m_history.GetCombinedBookmarks(m_mediaPath);
                                ClampScroll();
                                InvalidateRect(hwnd, nullptr, FALSE);
                            }
                        }
                    }
                    return 0;
                }
                return 0;
            }
            case WM_CLOSE:
                Close();
                return 0;
            case WM_DESTROY:
                m_running = false;
                DiscardResources();
                return 0;
            case WM_NCDESTROY:
                SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
                m_hwnd = nullptr;
                return DefWindowProcW(hwnd, msg, wParam, lParam);
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        HINSTANCE m_inst = nullptr;
        HWND m_parent = nullptr;
        HWND m_hwnd = nullptr;
        HWND m_noteEdit = nullptr;
        HBRUSH m_editBg = nullptr;
        HFONT m_editFont = nullptr;
        UINT m_dpi = 96;
        std::wstring m_mediaPath;
        std::function<bool()> m_isCurrentMedia;
        std::function<double()> m_posProvider;
        MediaHistoryService& m_history;
        std::function<void(double)> m_onJump;
        bool m_focusInput = false;
        bool m_running = false;
        bool m_editFocused = false;
        bool m_tracking = false;
        int m_hovered = 0;
        int m_pressed = 0;
        float m_scroll = 0.0f;
        std::uint64_t m_editingId = 0;
        double m_editingPos = 0.0;
        std::vector<BookmarkItem> m_bookmarks;

        Microsoft::WRL::ComPtr<ID2D1Factory> m_d2dFactory;
        Microsoft::WRL::ComPtr<IDWriteFactory> m_dwFactory;
        Microsoft::WRL::ComPtr<IDWriteFontCollection1> m_fonts;
        Microsoft::WRL::ComPtr<IDWriteTextFormat> m_titleFmt;
        Microsoft::WRL::ComPtr<IDWriteTextFormat> m_subFmt;
        Microsoft::WRL::ComPtr<IDWriteTextFormat> m_cardFmt;
        Microsoft::WRL::ComPtr<IDWriteTextFormat> m_btnBoldFmt;
        Microsoft::WRL::ComPtr<IDWriteTextFormat> m_btnFmt;
        Microsoft::WRL::ComPtr<IDWriteTextFormat> m_noteFmt;
        Microsoft::WRL::ComPtr<ID2D1HwndRenderTarget> m_rt;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_borderBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_dividerBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_cardBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_cardBorderBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_insetBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_btnBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_btnHoverBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_btnBorderBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_textBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_mutedBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_cyanBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_cyanBgBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_amberBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_amberBgBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_darkTextBr;
        Microsoft::WRL::ComPtr<ID2D1SolidColorBrush> m_delHoverBr;
    };
}

void BookmarkDialog::ShowModal(
    HINSTANCE hInstance,
    HWND parentHwnd,
    const std::wstring& mediaFilePath,
    std::function<bool()> isCurrentMedia,
    std::function<double()> currentPositionProvider,
    MediaHistoryService& history,
    std::function<void(double)> onJumpToPosition,
    bool focusNoteInput)
{
    if (mediaFilePath.empty())
    {
        return;
    }
    DialogImpl dlg(
        hInstance,
        parentHwnd,
        mediaFilePath,
        std::move(isCurrentMedia),
        std::move(currentPositionProvider),
        history,
        std::move(onJumpToPosition),
        focusNoteInput);
    dlg.Run();
}

