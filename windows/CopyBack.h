// Included from DropTarget.c. Only an explicit Ctrl+C in this player
// can arm a request. Never poll or fetch the current Windows clipboard.
#pragma once
#include "events.h"
#include <initguid.h>
#include <wincodec.h>

struct mc_selection {
    uint32_t id;
    HGLOBAL content,original;
    UINT format;
    bool protected_content;
};
static volatile LONG pending_copy;
static DWORD local_sequence;
static ULONGLONG requested_at;
static uint32_t ticket;
static bool mc_pending(uint32_t id) {
    return id && (uint32_t)InterlockedCompareExchange(&pending_copy,0,0)==id;
}
uint32_t mc_copy_begin(void) {
    if(!owner || GetForegroundWindow()!=owner || GetFocus()!=owner)return 0;
    if(!++ticket)++ticket;
    requested_at=GetTickCount64();
    local_sequence=GetClipboardSequenceNumber();
    InterlockedExchange(&pending_copy,(LONG)ticket);
    return ticket;
}
void mc_copy_cancel(void) {
    InterlockedExchange(&pending_copy,0);
}
static HGLOBAL mc_copy_text(const uint8_t *p,int len) {
    if(!len || len>131072 || memchr(p,0,len))return NULL;
    int n=MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,(LPCSTR)p,len,NULL,0);
    if(!n)return NULL;
    HGLOBAL h=GlobalAlloc(GMEM_MOVEABLE|GMEM_ZEROINIT,(2*n+1)*sizeof(WCHAR));
    WCHAR *w=h?GlobalLock(h):NULL;
    if(!w){if(h)GlobalFree(h);return NULL;}
    // Decode into the last half and normalize lone LF/CR for Windows.
    WCHAR *src=w+n;
    bool ok=MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,(LPCSTR)p,len,src,n)==n;
    int k=0;
    for(int i=0;ok && i<n;i++){
        WCHAR c=src[i];
        if(c=='\r' || c=='\n'){
            if(c=='\r' && i+1<n && src[i+1]=='\n')i++;
            w[k++]='\r';w[k++]='\n';
        }else w[k++]=c;
    }
    SecureZeroMemory(w+k,(2*n+1-k)*sizeof(WCHAR));
    GlobalUnlock(h);
    if(!ok){GlobalFree(h);return NULL;}
    return h;
}
static HGLOBAL mc_dib(UINT width,UINT height) {
    if(!width || !height || width>16384 || height>16384 || (uint64_t)width*height>24u*1024*1024)return NULL;
    DWORD size=width*height*4;
    HGLOBAL h=GlobalAlloc(GMEM_MOVEABLE|GMEM_ZEROINIT,sizeof(BITMAPINFOHEADER)+size);
    BITMAPINFOHEADER *header=h?GlobalLock(h):NULL;
    if(!header){if(h)GlobalFree(h);return NULL;}
    header->biSize=sizeof(*header);
    header->biWidth=width;
    header->biHeight=-(LONG)height;
    header->biPlanes=1;
    header->biBitCount=32;
    header->biCompression=BI_RGB;
    header->biSizeImage=size;
    GlobalUnlock(h);
    return h;
}
// Run WIC on the receiver thread. Neither the SDL event loop nor the video
// worker decodes a photo. Only publish after all the bytes validate.
static HGLOBAL mc_decode_image(BYTE *p,DWORD n) {
    IWICImagingFactory *factory=NULL;
    IWICStream *stream=NULL;
    IWICBitmapDecoder *decoder=NULL;
    IWICBitmapFrameDecode *frame=NULL;
    IWICFormatConverter *convert=NULL;
    HGLOBAL h=NULL;
    UINT w=0,v=0;
    if(FAILED(CoInitializeEx(NULL,COINIT_MULTITHREADED)))return NULL;
    if(SUCCEEDED(CoCreateInstance(&CLSID_WICImagingFactory,NULL,CLSCTX_INPROC_SERVER,
                &IID_IWICImagingFactory,(void **)&factory)) &&
       SUCCEEDED(IWICImagingFactory_CreateStream(factory,&stream)) &&
       SUCCEEDED(IWICStream_InitializeFromMemory(stream,p,n)) &&
       SUCCEEDED(IWICImagingFactory_CreateDecoderFromStream(factory,(IStream *)stream,NULL,
                 WICDecodeMetadataCacheOnDemand,&decoder)) &&
       SUCCEEDED(IWICBitmapDecoder_GetFrame(decoder,0,&frame)) &&
       SUCCEEDED(IWICBitmapFrameDecode_GetSize(frame,&w,&v)) &&
       SUCCEEDED(IWICImagingFactory_CreateFormatConverter(factory,&convert)) &&
       SUCCEEDED(IWICFormatConverter_Initialize(convert,(IWICBitmapSource *)frame,&GUID_WICPixelFormat32bppBGRA,
                 WICBitmapDitherTypeNone,NULL,0,WICBitmapPaletteTypeCustom))){
        h=mc_dib(w,v);
        BITMAPINFOHEADER *header=h?GlobalLock(h):NULL;
        bool ok=header && SUCCEEDED(IWICFormatConverter_CopyPixels(convert,NULL,w*4,w*v*4,(BYTE *)(header+1)));
        if(header)GlobalUnlock(h);
        if(h && !ok){GlobalFree(h);h=NULL;}
    }
    if(convert)IWICFormatConverter_Release(convert);
    if(frame)IWICBitmapFrameDecode_Release(frame);
    if(decoder)IWICBitmapDecoder_Release(decoder);
    if(stream)IWICStream_Release(stream);
    if(factory)IWICImagingFactory_Release(factory);
    CoUninitialize();
    return h;
}
static void mc_selection_free(struct mc_selection *item) {
    if(item->content)GlobalFree(item->content);
    if(item->original)GlobalFree(item->original);
    free(item);
}
static void SDLCALL mc_publish(void *ptr) {
    struct mc_selection *item=ptr;
    if(owner && mc_pending(item->id)){
        mc_copy_cancel();
        ULONGLONG age=GetTickCount64()-requested_at;
        if(!item->content && copy_window && age<1500 && (!preview.count || preview.notice)){
            // Reuse the non-activating IME indicator for failed requests only.
            // Never replace live preedit or show a popup over another app.
            mc_preedit(copy_window,item->protected_content ?
                u8"\u5f53\u524d\u5185\u5bb9\u4e0d\u5141\u8bb8\u590d\u5236" :
                u8"\u672a\u590d\u5236 \u00b7 \u53ef\u6309\u4f4f Ctrl \u62d6\u52a8\u6846\u9009\u56fe\u7247",-2);
        }
        if(item->content && age<=(item->format==CF_DIB?12500:1600)){
            // The user may already have switched to the destination app.
            // If they copied something more recent, their new copy wins.
            for(int i=0;i<4;i++){
                if(OpenClipboard(owner)){
                    if(GetClipboardSequenceNumber()==local_sequence && EmptyClipboard()){
                        if(SetClipboardData(item->format,item->content))item->content=NULL;
                        if(!item->content && item->original && png && SetClipboardData(png,item->original))
                            item->original=NULL;
                    }
                    CloseClipboard();
                    break;
                }
                Sleep(1);
            }
        }
    }
    mc_selection_free(item);
}

// Single receiver, one bounded buffer, never append different replies.
static struct {
    uint32_t id,size,capacity;
    BYTE *data;
    bool invalid;
} pieces;
void mc_copy_reset_stream(void) {
    free(pieces.data);
    memset(&pieces,0,sizeof(pieces));
}
void mc_copy_receive(uint32_t id,uint8_t kind,const uint8_t *p,uint32_t n) {
    if(pieces.id!=id || !mc_pending(id))mc_copy_reset_stream();
    if(!mc_pending(id))return;
    if(kind==2){
        pieces.id=id;
        if(pieces.invalid)return;
        if(!n || n>32768 || n>MAX_IMAGE-pieces.size){pieces.invalid=true;return;}
        if(pieces.size+n>pieces.capacity){
            uint32_t cap=pieces.capacity?pieces.capacity*2:32768;
            BYTE *b=realloc(pieces.data,cap);
            if(!b){pieces.invalid=true;return;}
            pieces.capacity=cap;pieces.data=b;
        }
        memcpy(pieces.data+pieces.size,p,n);
        pieces.size+=n;
        return;
    }
    struct mc_selection *item=calloc(1,sizeof(*item));
    if(!item){mc_copy_reset_stream();return;}
    item->id=id;
    item->protected_content=kind==4;
    if(kind==1 && !pieces.id && n && n<=MAX_TEXT){
        item->format=CF_UNICODETEXT;
        item->content=mc_copy_text(p,(int)n);
    }else if(kind==3 && !n && pieces.size && !pieces.invalid){
        item->format=CF_DIB;
        item->content=mc_decode_image(pieces.data,pieces.size);
        if(item->content && pieces.size>=8 && !memcmp(pieces.data,"\x89PNG\r\n\x1a\n",8)){
            item->original=GlobalAlloc(GMEM_MOVEABLE,pieces.size);
            void *dst=item->original?GlobalLock(item->original):NULL;
            if(dst){
                memcpy(dst,pieces.data,pieces.size);
                GlobalUnlock(item->original);
            }else if(item->original){GlobalFree(item->original);item->original=NULL;}
        }
    }
    mc_copy_reset_stream();
    if(!sc_run_on_main_thread(mc_publish,item,false))mc_selection_free(item);
}

void mc_copy_pixels(uint32_t id,SDL_Surface *surface) {
    if(!mc_pending(id))return;
    struct mc_selection *item=calloc(1,sizeof(*item));
    if(!item){mc_copy_cancel();return;}
    item->id=id;
    item->format=CF_DIB;
    SDL_Surface *b=surface?SDL_ConvertSurface(surface,SDL_PIXELFORMAT_BGRA32):NULL;
    if(b){
        HGLOBAL h=mc_dib(b->w,b->h);
        BITMAPINFOHEADER *info=h?GlobalLock(h):NULL;
        if(info){
            BYTE *dst=(BYTE *)(info+1);
            for(int i=0;i<b->h;i++){
                memcpy(dst+i*b->w*4,(BYTE *)b->pixels+i*b->pitch,b->w*4);
                for(int j=0;j<b->w;j++)dst[(i*b->w+j)*4+3]=255;
            }
            GlobalUnlock(h);
            item->content=h;
        }else if(h)GlobalFree(h);
        SDL_DestroySurface(b);
    }
    mc_publish(item);
}
