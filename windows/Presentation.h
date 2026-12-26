// Both players use a private SDL D3D11 renderer. Never change the system's
// graphics settings. This is a limit on queued presents, not a vsync switch.
#pragma once
#include <dxgi.h>
static int mc_limit_present_queue(ID3D11Device *device) {
    static const GUID iid={0x77db970f,0x6276,0x48ba,{0xba,0x28,0x07,0x01,0x43,0xb4,0x39,0x2c}};
    IDXGIDevice1 *dxgi=NULL;
    if(!device || FAILED(ID3D11Device_QueryInterface(device,&iid,(void**)&dxgi)))return 0;
    UINT queue=0;
    // SDL normally already requests a one-frame limit.
    IDXGIDevice1_GetMaximumFrameLatency(dxgi,&queue);
    if(queue!=1 && SUCCEEDED(IDXGIDevice1_SetMaximumFrameLatency(dxgi,1)))
        IDXGIDevice1_GetMaximumFrameLatency(dxgi,&queue);
    IDXGIDevice1_Release(dxgi);
    return queue==1;
}
