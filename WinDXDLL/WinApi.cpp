#include "WinDX.h"
#include <dwmapi.h>
#include <algorithm>
#include <cmath>

static bool visible(HWND h,DWORD& pid,RECT& rect) {
    if(!IsWindow(h)|| !IsWindowVisible(h) || IsIconic(h) || IsHungAppWindow(h) ||
       GetAncestor(h,GA_ROOT)!=h || !GetWindowThreadProcessId(h,&pid) ||
       pid==GetCurrentProcessId() || !GetWindowRect(h,&rect))return false;
    DWORD cloaked=0;
    DwmGetWindowAttribute(h,DWMWA_CLOAKED,&cloaked,sizeof(cloaked));
    return !cloaked && rect.right>rect.left && rect.bottom>rect.top;
}
static bool dialog(HWND h){
    if(GetWindow(h,GW_OWNER) && (GetForegroundWindow()==h || !IsWindowEnabled(GetWindow(h,GW_OWNER))))return true;
    WCHAR cls[80]{};
    return GetClassNameW(h,cls,80)>0 && lstrcmpW(cls,L"#32770")==0;
}
struct Entries { HWND* items; int n,capacity; };
static BOOL CALLBACK collect(HWND h,LPARAM value){
    auto& e=*reinterpret_cast<Entries*>(value); DWORD pid=0;RECT r{};
    if(visible(h,pid,r) && (GetWindowTextLengthW(h)>0 || dialog(h)) && h!=GetShellWindow()) e.items[e.n++]=h;
    return e.n<e.capacity;
}
int WINAPI WD_List(HWND* items,int capacity){
    if(!items || capacity<1)return 0;
    Entries e{items,0,capacity};EnumWindows(collect,reinterpret_cast<LPARAM>(&e));return e.n;
}
int WINAPI WD_Info(HWND h,DWORD* pid,RECT* r,WCHAR* name,int capacity){
    if(!pid||!r||!name||capacity<=1||!visible(h,*pid,*r))return 0;
    if(GetWindowTextW(h,name,capacity)>0)return 1;
    if(!dialog(h))return 0;
    return lstrcpynW(name,L"[Dialog]",capacity)!=nullptr;
}
int WINAPI WD_Window(HWND h,DWORD pid,int action){
    DWORD check=0; RECT r{};
    if(!visible(h,check,r)||pid!=check)return 0;
    switch(action){
        case 1:return SetForegroundWindow(h);
        case 2:return ShowWindowAsync(h,SW_MAXIMIZE);
        case 3:return ShowWindowAsync(h,SW_RESTORE);
        case 4:return ShowWindowAsync(h,SW_MINIMIZE);
        default:return 0;
    }
}
namespace {
struct ScreenDC { HDC dc=GetDC(nullptr); ~ScreenDC(){if(dc)ReleaseDC(nullptr,dc);} };
struct Buffer {
    HDC dc{}; HBITMAP bitmap{}; HGDIOBJ old{}; BYTE* data{};
    bool Init(HDC screen,int w,int h){
        BITMAPINFO desc{};auto& header=desc.bmiHeader;
        header.biSize=sizeof(header); header.biWidth=w;header.biHeight=-h;
        header.biPlanes=1;header.biBitCount=32;header.biCompression=BI_RGB;
        dc=CreateCompatibleDC(screen);if(!dc)return false;
        bitmap=CreateDIBSection(screen,&desc,DIB_RGB_COLORS,reinterpret_cast<void**>(&data),nullptr,0);
        if(!bitmap)return false;
        old=SelectObject(dc,bitmap);return old && old!=HGDI_ERROR;
    }
    ~Buffer(){if(dc && old)SelectObject(dc,old);if(bitmap)DeleteObject(bitmap);if(dc)DeleteDC(dc);}
};
}
HRESULT WINAPI WD_Capture(HWND h,DWORD pid,BYTE* pixels,int mw,int mh,int* width,int* height){
    if(!pixels||!width||!height||mw<1||mh<1||mw>4096||mh>4096)return E_INVALIDARG;
    int x=GetSystemMetrics(SM_XVIRTUALSCREEN),y=GetSystemMetrics(SM_YVIRTUALSCREEN); RECT r{x,y,x+GetSystemMetrics(SM_CXVIRTUALSCREEN),y+GetSystemMetrics(SM_CYVIRTUALSCREEN)};DWORD check=0;
    if(h && (!visible(h,check,r) || check!=pid))return E_ACCESSDENIED;
    if(!h && pid)return E_INVALIDARG;
    const int w=r.right-r.left, ht=r.bottom-r.top;
    if(w<8||ht<8||w>16384||ht>16384||static_cast<long long>(w)*ht>35000000)return E_INVALIDARG;
    const auto factor=std::min({1.,double(mw)/w,double(mh)/ht});
    const int tw=std::max(1,int(w*factor)),th=std::max(1,int(ht*factor));
    ScreenDC desktop;Buffer original,out;
    if(!desktop.dc||!out.Init(desktop.dc,tw,th))return E_OUTOFMEMORY;
    auto src=desktop.dc;
    if(h){
        if(!original.Init(desktop.dc,w,ht))return E_OUTOFMEMORY;
        if(!PrintWindow(h,original.dc,2) || !GetWindowThreadProcessId(h,&check)||check!=pid)return E_FAIL;
        src=original.dc;
    }
    SetStretchBltMode(out.dc,HALFTONE);SetBrushOrgEx(out.dc,0,0,nullptr);
    if(!StretchBlt(out.dc,0,0,tw,th,src,h?0:x,h?0:y,w,ht,SRCCOPY))return E_FAIL;
    GdiFlush();memcpy(pixels,out.data,size_t(tw)*th*4);
    for(int i=0;i<tw*th;i++)pixels[i*4+3]=255;
    *width=tw;*height=th;return S_OK;
}

// All coordinates are physical virtual-desktop pixels. Re-read the monitor
// geometry to reject disconnected/rearranged displays during inference.
int WINAPI WD_MoveDisplay(HWND h,DWORD pid,const RECT* screen,Permission valid){
    if(!screen||!valid||IsRectEmpty(screen))return 0;
    const POINT center{screen->left+(screen->right-screen->left)/2,
                       screen->top+(screen->bottom-screen->top)/2};
    const auto monitor=MonitorFromPoint(center,MONITOR_DEFAULTTONULL);
    MONITORINFO info{sizeof(MONITORINFO)};
    RECT rect{};
    DWORD actual{};
    auto current=[&](){
        return valid() && visible(h,actual,rect) && actual==pid && monitor &&
            GetMonitorInfoW(monitor,&info) && EqualRect(screen,&info.rcMonitor);
    };
    if(!current())return 0;
    const bool wasMaximized=IsZoomed(h)!=FALSE;
    if(wasMaximized&&MonitorFromWindow(h,MONITOR_DEFAULTTONULL)==monitor)return 1;
    if(wasMaximized){
        if(!ShowWindowAsync(h,SW_RESTORE))return 0;
        for(int i=0;i<60&&IsZoomed(h);i++)Sleep(20);
        if(!current()||IsZoomed(h))return 0;
    }
    for(int pass=0;pass<2;pass++){
        if(!current())return 0;
        const auto work=info.rcWork;
        const auto w=std::min(rect.right-rect.left,work.right-work.left);
        const auto height=std::min(rect.bottom-rect.top,work.bottom-work.top);
        const auto x=work.left+(work.right-work.left-w)/2;
        const auto y=work.top+(work.bottom-work.top-height)/2;
        if(w<=0||height<=0||!SetWindowPos(h,nullptr,x,y,w,height,
            SWP_NOACTIVATE|SWP_NOZORDER|SWP_NOOWNERZORDER|SWP_ASYNCWINDOWPOS))return 0;
        // A per-monitor DPI transition may change the size on the first pass.
        for(int i=0;i<25;i++){
            Sleep(20);
            if(!current())return 0;
            if(MonitorFromWindow(h,MONITOR_DEFAULTTONULL)==monitor &&
               std::abs(rect.left-x)<5 && std::abs(rect.top-y)<5)break;
        }
        if(rect.right-rect.left==w&&rect.bottom-rect.top==height)break;
    }
    if(!current()||MonitorFromWindow(h,MONITOR_DEFAULTTONULL)!=monitor)return 0;
    if(wasMaximized){
        if(!ShowWindowAsync(h,SW_MAXIMIZE))return 0;
        for(int i=0;i<60&&!IsZoomed(h);i++)Sleep(20);
    }
    return current() && MonitorFromWindow(h,MONITOR_DEFAULTTONULL)==monitor &&
        (IsZoomed(h)!=FALSE)==wasMaximized;
}
