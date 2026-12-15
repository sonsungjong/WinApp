#pragma once
#include "../WinDX.h"
#include <d3d11.h>
#include <d2d1.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <new>
using Microsoft::WRL::ComPtr;
#define TRY(call) do{HRESULT hr_=(call);if(FAILED(hr_))return hr_;}while(false)
struct Dx11View {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID2D1Factory> factory;
    ComPtr<ID3D11Texture2D> gpu,cpu;
    ComPtr<ID2D1RenderTarget> target;
    ComPtr<ID2D1SolidColorBrush> brush;
    int width=0,height=0;
    HRESULT Resize(int w,int h){
        if(brush && width==w && height==h)return S_OK;
        brush.Reset();target.Reset();cpu.Reset();gpu.Reset();
        D3D11_TEXTURE2D_DESC d{};d.Width=w;d.Height=h;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
        d.Format=DXGI_FORMAT_B8G8R8A8_UNORM;d.BindFlags=D3D11_BIND_RENDER_TARGET;
        TRY(device->CreateTexture2D(&d,nullptr,&gpu));
        d.BindFlags=0;d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        TRY(device->CreateTexture2D(&d,nullptr,&cpu));
        ComPtr<IDXGISurface> surface;TRY(gpu.As(&surface));
        const auto props=D2D1::RenderTargetProperties(D2D1_RENDER_TARGET_TYPE_DEFAULT,
            D2D1::PixelFormat(d.Format,D2D1_ALPHA_MODE_PREMULTIPLIED),96.f,96.f);
        TRY(factory->CreateDxgiSurfaceRenderTarget(surface.Get(),&props,&target));
        TRY(target->CreateSolidColorBrush(D2D1::ColorF(0xffffff),&brush));width=w;height=h;return S_OK;
    }
    void Draw(const Shape& s){
        auto a=D2D1::Point2F(s.x1*width,s.y1*height),b=D2D1::Point2F(s.x2*width,s.y2*height);
        auto bounds=D2D1::RectF(std::min(a.x,b.x),std::min(a.y,b.y),std::max(a.x,b.x),std::max(a.y,b.y));
        brush->SetColor(D2D1::ColorF(s.argb&0xffffff,(s.argb>>24)/255.f));
        auto ink=brush.Get();float pen=s.stroke;
        switch(s.kind){
        case 0:target->DrawRectangle(bounds,ink,pen);break;
        case 1:target->DrawEllipse(D2D1::Ellipse(D2D1::Point2F((a.x+b.x)/2,(a.y+b.y)/2),
            std::abs(b.x-a.x)/2,std::abs(b.y-a.y)/2),ink,pen);break;
        case 2:case 3:{
            target->DrawLine(a,b,ink,pen);
            if(s.kind==3){
                float angle=std::atan2(b.y-a.y,b.x-a.x);
                for(float f:{angle-.54f,angle+.54f})
                    target->DrawLine(b,D2D1::Point2F(b.x-pen*4*std::cos(f),b.y-pen*4*std::sin(f)),ink,pen);
            }
            break;
        }
        case 4:target->FillRectangle(bounds,ink);break;
        }
    }
};
inline HRESULT InitView(Dx11View* c,BOOL* hardware){


    HRESULT hr=E_FAIL;
    for(auto driver:{D3D_DRIVER_TYPE_HARDWARE,D3D_DRIVER_TYPE_WARP}){
        hr=D3D11CreateDevice(nullptr,driver,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,
            D3D11_SDK_VERSION,&c->device,nullptr,&c->context);
        if(SUCCEEDED(hr)){*hardware=driver==D3D_DRIVER_TYPE_HARDWARE;break;}
    }
    if(SUCCEEDED(hr))hr=D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED,c->factory.GetAddressOf());
    if(FAILED(hr))return hr;
    return S_OK;
}

inline HRESULT PresentView(Dx11View* c,int w,int h,const Shape* shapes,int count,BYTE* pixels){
    TRY(c->Resize(w,h));
    c->target->BeginDraw();c->target->Clear(D2D1::ColorF(0,0.f));
    for(int i=0;i<count;i++)c->Draw(shapes[i]);
    HRESULT hr=c->target->EndDraw();if(FAILED(hr)){c->brush.Reset();return hr;}
    c->context->CopyResource(c->cpu.Get(),c->gpu.Get());
    D3D11_MAPPED_SUBRESOURCE map{};
    TRY(c->context->Map(c->cpu.Get(),0,D3D11_MAP_READ,0,&map));
    for(int y=0;y<h;y++)memcpy(pixels+size_t(y)*w*4,static_cast<BYTE*>(map.pData)+size_t(y)*map.RowPitch,w*4);
    c->context->Unmap(c->cpu.Get(),0);return S_OK;
}
