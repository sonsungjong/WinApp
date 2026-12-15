#pragma once
#include "../Models/DrawingModel.h"
#include "../Views/Dx11View.h"
class CanvasPresenter final {
    DrawingModel model;
    Dx11View view;
public:
    HRESULT Initialize(BOOL* hardware){return InitView(&view,hardware);}
    HRESULT Render(int w,int h,const Shape* items,int count,BYTE* pixels,int length){
        if(!pixels)return E_POINTER;
        TRY(model.Update(w,h,items,count,length));
        return PresentView(&view,model.width,model.height,model.items.data(),model.count,pixels);
    }
};
