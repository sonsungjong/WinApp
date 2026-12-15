#pragma once
#include "../WinDX.h"
#include <array>
struct DrawingModel {
    int width{},height{},count{};
    std::array<Shape,128> items{};
    HRESULT Update(int w,int h,const Shape* batch,int size,int bufferBytes) noexcept {
        if(w<1||h<1||w>4096||h>4096||bufferBytes<w*h*4||size<0||size>128||(size&&!batch))return E_INVALIDARG;
        for(int i=0;i<size;++i){
            const auto& s=batch[i];
            if(s.kind<0||s.kind>4||!(s.stroke>=1&&s.stroke<=40))return E_INVALIDARG;
            for(float n:{s.x1,s.y1,s.x2,s.y2})if(!(n>=0&&n<=1))return E_INVALIDARG;
        }
        width=w;height=h;count=size;
        for(int i=0;i<size;++i)items[i]=batch[i];
        return S_OK;
    }
};
