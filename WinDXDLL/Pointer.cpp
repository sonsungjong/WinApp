#include "Presenters/PointerPresenter.h"
#include <oleacc.h>
#include <wrl/client.h>
#include <commctrl.h>
#include <cwchar>

namespace {
struct ComScope {
    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    ~ComScope(){ if(SUCCEEDED(hr)) CoUninitialize(); }
};
struct ShellList { DWORD pid; HWND list{}; };
BOOL CALLBACK FindIcons(HWND h, LPARAM arg) {
    auto& shell = *reinterpret_cast<ShellList*>(arg);
    DWORD pid{};
    if(!GetWindowThreadProcessId(h,&pid) || pid != shell.pid) return TRUE;
    WCHAR cls[32]{};
    GetClassNameW(h,cls,32);
    if(wcscmp(cls,L"Progman") && wcscmp(cls,L"WorkerW")) return TRUE;
    const auto view = FindWindowExW(h,nullptr,L"SHELLDLL_DefView",nullptr);
    if(!view) return TRUE;
    const auto list = FindWindowExW(view,nullptr,L"SysListView32",nullptr);
    if(!list || !IsWindowVisible(list) || !GetWindowThreadProcessId(list,&pid) || pid!=shell.pid)
        return TRUE;
    shell.list=list;
    return FALSE;
}
bool Matches(IAccessible* items, VARIANT id, const WCHAR* name) {
    BSTR text{};
    const HRESULT hr=items->get_accName(id,&text);
    const bool match = SUCCEEDED(hr) && text && CompareStringOrdinal(text,-1,name,-1,TRUE)==CSTR_EQUAL;
    SysFreeString(text);
    return match;
}
}
int WINAPI WD_Icon(const WCHAR* name, MouseTarget* result){
    if(!name || !*name || !result) return 0;
    ComScope com;
    if(FAILED(com.hr) && com.hr!=RPC_E_CHANGED_MODE) return 0;
    ShellList shell{};
    if(!GetWindowThreadProcessId(GetShellWindow(),&shell.pid)) return 0;
    EnumWindows(FindIcons,reinterpret_cast<LPARAM>(&shell));
    if(!shell.list) return 0;
    Microsoft::WRL::ComPtr<IAccessible> items;
    if(FAILED(AccessibleObjectFromWindow(shell.list,static_cast<DWORD>(OBJID_CLIENT),IID_PPV_ARGS(items.GetAddressOf()))) || !items)
        return 0;
    long count{};
    if(FAILED(items->get_accChildCount(&count)) || count<1 || count>4096) return 0;
    VARIANT id{}; id.vt=VT_I4;
    long found=0;
    for(long i=1; i<=count; ++i){
        id.lVal=i;
        if(!Matches(items.Get(),id,name)) continue;
        if(found) return 0;
        found=i;
    }
    if(!found) return 0;
    id.lVal=found;
    long x{},y{},w{},h{};
    if(FAILED(items->accLocation(&x,&y,&w,&h,id)) || w<4 || h<4 || w>2048 || h>2048) return 0;
    const POINT pt{x+w/2,y+h/3}; // icon, not the editable label
    VARIANT hit{};
    const bool valid=SUCCEEDED(items->accHitTest(pt.x,pt.y,&hit)) && hit.vt==VT_I4 && hit.lVal==found;
    VariantClear(&hit);
    if(!valid || !Matches(items.Get(),id,name) || WindowFromPoint(pt)!=shell.list) return 0;
    DWORD_PTR selected{};
    if(!SendMessageTimeoutW(shell.list,LVM_GETSELECTEDCOUNT,0,0,SMTO_ABORTIFHUNG,200,&selected)
        || selected>1) return 0;
    *result={shell.list,shell.pid,{x,y,x+w,y+h},pt};
    return 1;
}

int WINAPI WD_Point(HWND root,DWORD pid,int x,int y,MouseTarget* result){
    const POINT pt{x,y};
    const HWND hit=WindowFromPoint(pt);
    DWORD owner{};
    RECT bounds{};
    if(!result || !root || !hit || pid==GetCurrentProcessId() || GetAncestor(hit,GA_ROOT)!=root ||
       !GetWindowThreadProcessId(hit,&owner) || owner!=pid || !GetWindowRect(hit,&bounds) ||
       !PtInRect(&bounds,pt)) return 0;
    *result={hit,pid,bounds,pt};
    return 1;
}
int WINAPI WD_Click(const MouseTarget* expected,int count,const WCHAR* iconName,Permission valid){
    PointerView::sendStart.QuadPart=PointerView::sendEnd.QuadPart=0;
    if(!expected) return 0;
    MouseTarget now{};
    const auto pt=expected->point;
    if(iconName){
        if(!WD_Icon(iconName,&now)) return 0;
    } else if(!WD_Point(GetAncestor(expected->window,GA_ROOT),expected->pid,pt.x,pt.y,&now)) return 0;
    if(now.window!=expected->window || now.pid!=expected->pid ||
       !EqualRect(&now.bounds,&expected->bounds) || now.point.x!=pt.x || now.point.y!=pt.y) return 0;
    return valid && valid() && PointerPresenter::Click({now.window,now.pid,now.bounds,pt},count,valid);
}
void WINAPI WD_ClickTiming(int64_t* start,int64_t* end){
    if(start) *start=PointerView::sendStart.QuadPart;
    if(end) *end=PointerView::sendEnd.QuadPart;
}
int WINAPI WD_Raise(HWND hwnd,DWORD pid) {
    DWORD owner{};
    if(!hwnd || !IsWindowVisible(hwnd) || GetAncestor(hwnd,GA_ROOT)!=hwnd ||
       !GetWindowThreadProcessId(hwnd,&owner) || owner!=pid || pid==GetCurrentProcessId()) return 0;
    if(IsIconic(hwnd)) ShowWindowAsync(hwnd,SW_RESTORE);
    if(GetForegroundWindow()!=hwnd) SetForegroundWindow(hwnd);
    return 1; // request only; caller verifies visibility and foreground asynchronously
}

// Text selection only. The complete stroke is one batch on one verified pane.
// Do not drag across a drop target or leave a held button after a partial send.
int WINAPI WD_TextDrag(const MouseTarget* a,const MouseTarget* b,Permission valid){
    if(!a||!b||a->window!=b->window||a->pid!=b->pid||!valid||!valid()||
       !EqualRect(&a->bounds,&b->bounds)||GetAncestor(a->window,GA_ROOT)!=GetForegroundWindow())return 0;
    const long dx=b->point.x-a->point.x,dy=b->point.y-a->point.y;
    if((dx<4&&dx>-4)||dy>60||dy< -60)return 0;
    const int x=GetSystemMetrics(SM_XVIRTUALSCREEN),y=GetSystemMetrics(SM_YVIRTUALSCREEN);
    const int w=GetSystemMetrics(SM_CXVIRTUALSCREEN),h=GetSystemMetrics(SM_CYVIRTUALSCREEN);
    RECT clip{};
    if(w<1||w>65536||h<1||h>65536||!GetClipCursor(&clip))return 0;
    const bool reverse=GetSystemMetrics(SM_SWAPBUTTON)!=0;
    INPUT events[27]{};
    unsigned n=0;
    auto button=[&](bool down){
        auto& e=events[n++];e.type=INPUT_MOUSE;
        e.mi.dwFlags=(down!=reverse)?(down?MOUSEEVENTF_LEFTDOWN:MOUSEEVENTF_RIGHTUP)
                                   :(down?MOUSEEVENTF_RIGHTDOWN:MOUSEEVENTF_LEFTUP);
    };
    for(long k=0;k<=24;k++){
        POINT pt{a->point.x+dx*k/24,a->point.y+dy*k/24};
        PointerModel model{a->window,a->pid,a->bounds,pt};
        if(!model.Matches()||!PtInRect(&clip,pt))return 0;
        auto& e=events[n++];e.type=INPUT_MOUSE;
        e.mi.dx=static_cast<LONG>(((pt.x-x)*65536LL+32768)/w);
        e.mi.dy=static_cast<LONG>(((pt.y-y)*65536LL+32768)/h);
        e.mi.dwFlags=MOUSEEVENTF_MOVE|MOUSEEVENTF_ABSOLUTE|MOUSEEVENTF_VIRTUALDESK|MOUSEEVENTF_MOVE_NOCOALESCE;
        if(k==0)button(true);
    }
    button(false);
    RECT r{};
    if(!GetWindowRect(a->window,&r)||!EqualRect(&r,&a->bounds)||!PointerView::Idle()||
       !valid()||GetAncestor(a->window,GA_ROOT)!=GetForegroundWindow())return 0;
    const auto stamp=GetTickCount();
    for(auto& e:events)e.mi.time=stamp;
    const UINT sent=SendInput(n,events,sizeof(INPUT));
    if(sent>=2&&sent<n)SendInput(1,&events[n-1],sizeof(INPUT));
    if(sent==n)NoteBatch(stamp);
    return sent==n;
}
