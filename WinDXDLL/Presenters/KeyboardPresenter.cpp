#include "../Views/KeyboardView.h"

#include <atomic>
static std::atomic<DWORD> lastBatch{0};
void NoteBatch(DWORD time){lastBatch.store(time);}
DWORD WINAPI WD_LastBatch(){return lastBatch.load();}
int WINAPI WD_Idle(){return PointerView::Idle();}
int WINAPI WD_Keys(HWND hwnd,DWORD pid,HWND focus,int command,const WCHAR* text,int length,Permission valid){
    KeyboardModel target{hwnd,pid,focus};
    return target.Current() && KeyboardView::Send(target,command,text,length,valid);
}

int WINAPI WD_SelectRange(HWND hwnd,DWORD pid,HWND focus,int offset,int count,int collapse,Permission valid){
    return KeyboardView::Select({hwnd,pid,focus},offset,count,collapse!=0,valid);
}
