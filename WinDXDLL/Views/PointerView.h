#pragma once
#include "../Models/PointerModel.h"

struct PointerView {
    inline static thread_local LARGE_INTEGER sendStart{},sendEnd{};
    static bool Idle() noexcept {
        // No hooks, keyboard contents or logging. Check only the current held state.
        for(int k=1;k<255;k++) if(GetAsyncKeyState(k)&0x8000) return false;
        return true;
    }
    static bool Click(POINT p,int count,Permission valid) noexcept {
        RECT clip{};
        if(!GetClipCursor(&clip)||!PtInRect(&clip,p))return false;
        const int x=GetSystemMetrics(SM_XVIRTUALSCREEN),y=GetSystemMetrics(SM_YVIRTUALSCREEN);
        const int w=GetSystemMetrics(SM_CXVIRTUALSCREEN),h=GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if(w<=0||h<=0||w>65536||h>65536||p.x<x||p.y<y||p.x>=x+w||p.y>=y+h)return false;
        // Move + clicks in a single ordered batch so user input cannot split them.
        INPUT mouse[5]{};
        mouse[0].type=INPUT_MOUSE;
        mouse[0].mi.dx=static_cast<LONG>(((p.x-x)*65536LL+32768)/w);
        mouse[0].mi.dy=static_cast<LONG>(((p.y-y)*65536LL+32768)/h);
        mouse[0].mi.dwFlags=MOUSEEVENTF_MOVE|MOUSEEVENTF_ABSOLUTE|MOUSEEVENTF_VIRTUALDESK;
        const bool swapped=GetSystemMetrics(SM_SWAPBUTTON)!=0;
        const DWORD down=swapped?MOUSEEVENTF_RIGHTDOWN:MOUSEEVENTF_LEFTDOWN;
        const DWORD up=swapped?MOUSEEVENTF_RIGHTUP:MOUSEEVENTF_LEFTUP;
        for(int i=1;i<5;i++){mouse[i].type=INPUT_MOUSE; mouse[i].mi.dwFlags=(i&1)?down:up;}
        if(!Idle()||!valid||!valid()||!Idle())return false;
        const UINT size=1u+static_cast<UINT>(2*count);
        const auto stamp=GetTickCount();
        for(UINT i=0;i<size;i++)mouse[i].mi.time=stamp;
        QueryPerformanceCounter(&sendStart);
        const UINT sent=SendInput(size,mouse,sizeof(INPUT));
        QueryPerformanceCounter(&sendEnd);
        if(sent==size)NoteBatch(stamp);
        if(sent==2||sent==4)SendInput(1,mouse+2,sizeof(INPUT));
        return sent==size;
    }
};
