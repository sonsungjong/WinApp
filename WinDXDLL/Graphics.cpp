#include "Presenters/CanvasPresenter.h"
struct Canvas { CanvasPresenter presenter; };
HRESULT WINAPI WD_Create(Canvas** out,BOOL* hw){
    if(!out||!hw)return E_POINTER;
    *out=nullptr;
    auto c=new(std::nothrow) Canvas();
    if(!c)return E_OUTOFMEMORY;
    const auto hr=c->presenter.Initialize(hw);
    if(FAILED(hr)){delete c;return hr;}
    *out=c;return S_OK;
}
HRESULT WINAPI WD_Render(Canvas* c,int w,int h,const Shape* shapes,int count,BYTE* bgra,int length){
    return c?c->presenter.Render(w,h,shapes,count,bgra,length):E_POINTER;
}
void WINAPI WD_Destroy(Canvas* c){delete c;}
