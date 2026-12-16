#pragma once
#include <windows.h>
#include <stdint.h>
#ifdef WINDX_EXPORTS
#define WD extern "C" __declspec(dllexport)
#else
#define WD extern "C" __declspec(dllimport)
#endif

// Coordinates are normalized to the top-left of the destination. Colors: 0xAARRGGBB.
struct Shape { int kind; float x1,y1,x2,y2,stroke; uint32_t argb; };
static_assert(sizeof(Shape)==28);
struct Canvas;
WD int WINAPI WD_List(HWND* windows,int capacity);
WD int WINAPI WD_Info(HWND hwnd,DWORD* pid,RECT* bounds,WCHAR* name,int capacity);
// Null hwnd means the entire virtual desktop. Pixel output: packed BGRA, top-down; no file or network I/O.
WD HRESULT WINAPI WD_Capture(HWND hwnd,DWORD pid,BYTE* pixels,int maxWidth,int maxHeight,int* width,int* height);
WD int WINAPI WD_Window(HWND hwnd,DWORD pid,int action);
WD HRESULT WINAPI WD_Create(Canvas** canvas,BOOL* hardware);
WD HRESULT WINAPI WD_Render(Canvas* canvas,int w,int h,const Shape* shapes,int count,BYTE* bgra,int length);
WD void WINAPI WD_Destroy(Canvas* canvas);
// Physical coordinates, not WPF device-independent pixels.
struct MouseTarget { HWND window; DWORD pid; RECT bounds; POINT point; };
WD int WINAPI WD_Icon(const WCHAR* name,MouseTarget* result);
WD int WINAPI WD_Point(HWND root,DWORD pid,int x,int y,MouseTarget* result);
using Permission = int (WINAPI*)();
WD int WINAPI WD_Click(const MouseTarget* expected,int count,const WCHAR* iconName,Permission valid);
WD void WINAPI WD_ClickTiming(int64_t* start,int64_t* end);
WD int WINAPI WD_Raise(HWND hwnd,DWORD pid);
WD int WINAPI WD_TextDrag(const MouseTarget* from,const MouseTarget* to,Permission valid);
WD int WINAPI WD_MoveDisplay(HWND hwnd,DWORD pid,const RECT* screen,Permission valid);
WD HRESULT WINAPI WD_RecycleFile(const WCHAR* path,Permission valid);
WD int WINAPI WD_Idle();
WD DWORD WINAPI WD_LastBatch();
void NoteBatch(DWORD time);
WD int WINAPI WD_Keys(HWND hwnd,DWORD pid,HWND focus,int command,const WCHAR* text,int length,Permission valid);

WD int WINAPI WD_SelectRange(HWND hwnd,DWORD pid,HWND focus,int offset,int count,int collapse,Permission valid);
