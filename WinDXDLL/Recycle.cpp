#include "WinDX.h"
#include <shellapi.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <wrl/client.h>
#include <cwchar>
#pragma comment(lib,"shell32.lib")
#pragma comment(lib,"uuid.lib")

// Called from the STA only. No wildcard, directory walk, forced elevation
// or permanent deletion fallback. Let the Shell handle its own policy.
HRESULT WINAPI WD_RecycleFile(const WCHAR* path,Permission valid){
    if(!path||!valid||!*path||wcslen(path)<4||path[1]!=L':'||path[2]!=L'\\'||
       wcspbrk(path+2,L"*?:"))return E_INVALIDARG;
    const WCHAR drive[]{path[0],L':',L'\\',0};
    if(GetDriveTypeW(drive)!=DRIVE_FIXED)return E_ACCESSDENIED;
    DWORD attrs=GetFileAttributesW(path);
    if(attrs==INVALID_FILE_ATTRIBUTES || attrs &
        (FILE_ATTRIBUTE_DIRECTORY|FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_SYSTEM|FILE_ATTRIBUTE_HIDDEN|FILE_ATTRIBUTE_READONLY))
        return E_ACCESSDENIED;
    using Microsoft::WRL::ComPtr;
    ComPtr<IShellItem> item;
    HRESULT hr=SHCreateItemFromParsingName(path,nullptr,IID_PPV_ARGS(item.GetAddressOf()));
    if(FAILED(hr))return hr;
    ComPtr<IFileOperation> op;
    hr=CoCreateInstance(CLSID_FileOperation,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(op.GetAddressOf()));
    if(FAILED(hr))return hr;
    hr=op->SetOperationFlags(FOFX_RECYCLEONDELETE|FOF_ALLOWUNDO|FOF_WANTNUKEWARNING|FOF_NOERRORUI|
        FOFX_EARLYFAILURE|FOF_SILENT);
    if(FAILED(hr))return hr;
    hr=op->DeleteItem(item.Get(),nullptr);
    if(FAILED(hr))return hr;
    if(!valid())return E_ABORT;
    hr=op->PerformOperations();
    if(FAILED(hr))return hr;
    BOOL aborted=TRUE;
    hr=op->GetAnyOperationsAborted(&aborted);
    return FAILED(hr)?hr:(aborted?E_ABORT:S_OK);
}
