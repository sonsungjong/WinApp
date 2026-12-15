#pragma once
#include "../Models/KeyboardModel.h"
#include "PointerView.h"

struct KeyboardView {
    static bool Select(const KeyboardModel& owner,int offset,int count,bool collapse,Permission valid) noexcept {
        if(offset< -180||offset>180||count<1||count>180||!valid||!valid()||!owner.Current()||!PointerView::Idle())return false;
        INPUT batch[724]{};UINT n=0;
        auto key=[&](WORD vk,bool up){
            auto& e=batch[n++]; e.type=INPUT_KEYBOARD; e.ki.wVk=vk;
            e.ki.dwFlags=(vk==VK_SHIFT?0:KEYEVENTF_EXTENDEDKEY)|(up?KEYEVENTF_KEYUP:0);
        };
        auto tap=[&](WORD vk){key(vk,false);key(vk,true);};
        if(collapse)tap(VK_LEFT);
        for(int i=0;i<(offset<0?-offset:offset);i++)tap(offset<0?VK_LEFT:VK_RIGHT);
        key(VK_SHIFT,false);
        for(int i=0;i<count;i++)tap(VK_RIGHT);
        key(VK_SHIFT,true);
        if(!valid()||!owner.Current()||!PointerView::Idle())return false;
        const DWORD stamp=GetTickCount();
        for(UINT i=0;i<n;i++)batch[i].ki.time=stamp;
        const UINT sent=SendInput(n,batch,sizeof(INPUT));
        if(sent==n){NoteBatch(stamp);return true;}
        if(sent&&sent<n){
            const auto& last=batch[sent-1].ki;
            if(!(last.dwFlags&KEYEVENTF_KEYUP)&&last.wVk!=VK_SHIFT)SendInput(1,batch+sent,sizeof(INPUT));
            if(sent>=n-2*count-1)SendInput(1,batch+n-1,sizeof(INPUT));
        }
        return false;
    }
    static bool Send(const KeyboardModel& owner,int command,const WCHAR* text,int len,Permission valid) noexcept {
        INPUT input[360]{};
        UINT n=0;
        auto emit=[&](WORD vk,WORD scan,DWORD flags){
            auto& e=input[n++];
            e.type=INPUT_KEYBOARD; e.ki.wVk=vk; e.ki.wScan=scan; e.ki.dwFlags=flags;
        };
        if(command==0){
            if(!text||len<1||len>180)return false;
            for(int i=0;i<len;i++){
                if(text[i]<32||text[i]==127)return false;
                emit(0,text[i],KEYEVENTF_UNICODE);
                emit(0,text[i],KEYEVENTF_UNICODE|KEYEVENTF_KEYUP);
            }
        }else{
            // Numeric command indexes only, never arbitrary virtual keys.
            constexpr WORD keys[]={0,VK_LEFT,VK_RIGHT,VK_UP,VK_DOWN,VK_HOME,VK_END,
                VK_PRIOR,VK_NEXT,VK_TAB,VK_ESCAPE,'F'};
            if(command<1||command>11||len!=0)return false;
            const DWORD flags=command<=8?KEYEVENTF_EXTENDEDKEY:0;
            if(command==11)emit(VK_CONTROL,0,0);
            emit(keys[command],0,flags);emit(keys[command],0,flags|KEYEVENTF_KEYUP);
            if(command==11)emit(VK_CONTROL,0,KEYEVENTF_KEYUP);
        }
        if(!valid||!owner.Current()||!PointerView::Idle()||!valid()||!owner.Current())return false;
        const auto stamp=GetTickCount();
        for(UINT i=0;i<n;i++)input[i].ki.time=stamp;
        const UINT done=SendInput(n,input,sizeof(INPUT));
        if(done==n)NoteBatch(stamp);
        if(done && done<n){
            if(command==11){
                if(done==2)SendInput(1,input+2,sizeof(INPUT));
                SendInput(1,input+3,sizeof(INPUT));
            }else if(done&1)SendInput(1,input+done,sizeof(INPUT));
        }
        return done==n;
    }
};
