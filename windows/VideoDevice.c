// Build against the bundled FFmpeg 9.1 headers. Ownership of device transfers to AVCodecContext.
#include <libavcodec/avcodec.h>
#define MC_VIEW_API __declspec(dllexport)
#include "Viewport.h"
#include "Cadence.h"
static enum AVPixelFormat pick(AVCodecContext *ctx,const enum AVPixelFormat *formats){
    const enum AVPixelFormat *p;
    for(p=formats;*p!=AV_PIX_FMT_NONE;++p)if(*p==AV_PIX_FMT_D3D11)return *p;
    for(p=formats;*p!=AV_PIX_FMT_NONE;++p)if(*p==AV_PIX_FMT_YUV420P)return *p;
    return AV_PIX_FMT_NONE;
}
__declspec(dllexport) void attach(AVCodecContext *ctx,AVBufferRef *device){
    ctx->hw_device_ctx=device;
    ctx->get_format=pick;
}
__declspec(dllexport) int is_d3d11(AVFrame *frame){return frame->format==AV_PIX_FMT_D3D11;}
__declspec(dllexport) int is_nv12(AVFrame *frame){return frame->format==AV_PIX_FMT_NV12;}


#define COBJMACROS
#include <d3d11_4.h>
#include <libavutil/hwcontext_d3d11va.h>

#include "Presentation.h"
#include <immintrin.h>

__declspec(dllexport) int limit_queue(ID3D11Device *device) {
    return mc_limit_present_queue(device);
}

// FFmpeg retains a reference when the decoder still needs a packet. The
// caller checks av_buffer_is_writable() before every reuse. Only the tail
// padding must be zero, including after a smaller packet replaces a large one.
__declspec(dllexport) uint8_t *packet_storage(AVPacket *packet, int size) {
    if(!packet || !packet->buf || size<=0 || packet->data!=packet->buf->data ||
       packet->buf->size<(size_t)size+AV_INPUT_BUFFER_PADDING_SIZE)return NULL;
    _Static_assert(AV_INPUT_BUFFER_PADDING_SIZE==64,"Check FFmpeg padding");
    packet->size=size;
    __m256i zero=_mm256_setzero_si256();
    _mm256_storeu_si256((__m256i*)(packet->data+size),zero);
    _mm256_storeu_si256((__m256i*)(packet->data+size+32),zero);
    return packet->data;
}

// SDL3 colorspace constants match the bundled SDL 3.4 headers. Match ADB's
// HD default when a mobile encoder omits the matrix in the bitstream.
__declspec(dllexport) uint32_t video_color(const AVFrame *frame) {
    int full=frame->color_range==AVCOL_RANGE_JPEG;
    switch(frame->colorspace) {
        case AVCOL_SPC_BT470BG:case AVCOL_SPC_SMPTE170M:
            return full?0x221018c6u:0x211018c6u;
        case AVCOL_SPC_BT2020_CL:case AVCOL_SPC_BT2020_NCL:
            return full?0x22102609u:0x21102609u;
        default:return full?0x22100421u:0x21100421u;
    }
}

// Only share the renderer's adapter when it can safely serve concurrent video decoders.
__declspec(dllexport) int share_device(AVBufferRef *ref,ID3D11Device *device){
    static const GUID dxgi_iid={0x54ec77fa,0x1377,0x44e6,{0x8c,0x32,0x88,0xfd,0x5f,0x44,0xc8,0x4c}};
    static const GUID mt_iid={0x9b7e4e00,0x342c,0x4106,{0xa1,0x9f,0x4f,0x27,0x04,0xf6,0x89,0xf0}};
    if(!device||!ref||(ID3D11Device_GetCreationFlags(device)&D3D11_CREATE_DEVICE_SINGLETHREADED))return 0;
    IDXGIDevice *dxgi=NULL;
    IDXGIAdapter *adapter=NULL;
    DXGI_ADAPTER_DESC desc;
    if(FAILED(ID3D11Device_QueryInterface(device,&dxgi_iid,(void**)&dxgi)))return 0;
    HRESULT result=IDXGIDevice_GetAdapter(dxgi,&adapter);
    IDXGIDevice_Release(dxgi);
    if(FAILED(result))return 0;
    result=IDXGIAdapter_GetDesc(adapter,&desc);
    IDXGIAdapter_Release(adapter);
    if(FAILED(result)||desc.VendorId!=0x10de)return 0;
    ID3D11DeviceContext *context=NULL;
    ID3D11Device_GetImmediateContext(device,&context);
    if(!context)return 0;
    ID3D11Multithread *mt=NULL;
    result=ID3D11DeviceContext_QueryInterface(context,&mt_iid,(void**)&mt);
    ID3D11DeviceContext_Release(context);
    if(FAILED(result))return 0;
    ID3D11Multithread_SetMultithreadProtected(mt,TRUE);
    BOOL safe=ID3D11Multithread_GetMultithreadProtected(mt);
    ID3D11Multithread_Release(mt);
    if(!safe)return 0;
    AVHWDeviceContext *hw=(AVHWDeviceContext*)ref->data;
    AVD3D11VADeviceContext *d3d=(AVD3D11VADeviceContext*)hw->hwctx;
    ID3D11Device_AddRef(device);
    d3d->device=device;
    return (int)desc.VendorId;
}

// The NV12 texture stays in GPU memory throughout. Crop the hardware decoder's padding.
__declspec(dllexport) int blit_nv12(const AVFrame *frame,ID3D11Texture2D *dst){
    if(!dst||frame->format!=AV_PIX_FMT_D3D11||!frame->data[0])return 0;
    ID3D11Texture2D *src=(ID3D11Texture2D*)frame->data[0];
    D3D11_TEXTURE2D_DESC a,b;
    ID3D11Texture2D_GetDesc(src,&a);
    ID3D11Texture2D_GetDesc(dst,&b);
    UINT index=(UINT)(uintptr_t)frame->data[1];
    if(a.Format!=DXGI_FORMAT_NV12||b.Format!=a.Format||index>=a.ArraySize||
       b.Usage!=D3D11_USAGE_DEFAULT||a.SampleDesc.Count!=b.SampleDesc.Count||
       frame->width!=b.Width||frame->height!=b.Height||a.Width<b.Width||a.Height<b.Height)return 0;
    ID3D11Device *d1,*d2;
    ID3D11Texture2D_GetDevice(src,&d1);
    ID3D11Texture2D_GetDevice(dst,&d2);
    ID3D11DeviceContext *context=NULL;
    if(d1==d2)ID3D11Device_GetImmediateContext(d1,&context);
    ID3D11Device_Release(d1);ID3D11Device_Release(d2);
    if(!context)return 0;
    D3D11_BOX crop={0,0,0,b.Width,b.Height,1};
    ID3D11DeviceContext_CopySubresourceRegion(context,(ID3D11Resource*)dst,0,0,0,0,
        (ID3D11Resource*)src,index*a.MipLevels,&crop);
    ID3D11DeviceContext_Release(context);
    return 1;
}
