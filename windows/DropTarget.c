// Local OLE target for the controlled player. SDL's text decoder splits
// lines and drops blank lines. Get the original Unicode selection instead.
#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <ole2.h>
#include <shellapi.h>
#include <shlobj.h>
#include <SDL3/SDL.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

enum { MC_TEXT=-1, MC_ENCODED=-2, MC_DIB=-3, MC_SINGLE=-4, MC_ERROR=-5 };
#define MAX_IMAGE (32u*1024u*1024u)
#define MAX_TEXT (128u*1024u)
static HWND owner;
static SDL_Window *copy_window;
static bool registered;
#include "Preedit.h"
static UINT png, png_mime, jpeg_mime, gif_mime, webp_mime, bmp_mime, files_w, contents;
#include "CopyBack.h"

// Positive prefix: ordinary file (0 opens the panel). A negative prefix
// explicitly tags the following length and payload. Text can never be a path.
static bool send_bytes(int kind,const void *data,DWORD length) {
    const char *h=getenv("MC_FILE_PIPE");
    if (!h || !*h) return false;
    HANDLE pipe=(HANDLE)(uintptr_t)strtoull(h,NULL,10);
    DWORD n, header[2]={kind?(DWORD)kind:length,length},bytes=kind?8:4;
    if (!pipe || GetFileType(pipe)!=FILE_TYPE_PIPE ||
        !WriteFile(pipe,header,bytes,&n,NULL) || n!=bytes) return false;
    return !length || (WriteFile(pipe,data,length,&n,NULL) && n==length);
}

bool mc_file_event(const char *path) {
    if (!getenv("MC_FILE_PIPE")) return false;
    size_t n=path?strlen(path):0;
    if (n<=MAX_TEXT)send_bytes(0,path,(DWORD)n);
    return true;
}
static bool utf8(int kind,const WCHAR *s,int chars) {
    if (chars<1 || chars>MAX_TEXT)return false;
    int n=WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,s,chars,NULL,0,NULL,NULL);
    if (n<=0 || n>MAX_TEXT) return false;
    char *buf=malloc((size_t)n);
    if(!buf)return false;
    bool sent=WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,s,chars,buf,n,NULL,NULL)==n &&
              send_bytes(kind,buf,(DWORD)n);
    free(buf);
    return sent;
}
static bool get(IDataObject *src,UINT format,LONG index,DWORD types,STGMEDIUM *m){
    FORMATETC f={(CLIPFORMAT)format,NULL,DVASPECT_CONTENT,index,types};
    return SUCCEEDED(IDataObject_GetData(src,&f,m));
}
static bool available(IDataObject *src,UINT format) {
    FORMATETC f={(CLIPFORMAT)format,NULL,DVASPECT_CONTENT,-1,TYMED_HGLOBAL};
    return IDataObject_QueryGetData(src,&f)==S_OK;
}
static bool image_name(const WCHAR *path) {
    const WCHAR *ext=wcsrchr(path,L'.');
    return ext && (!_wcsicmp(ext,L".png") || !_wcsicmp(ext,L".jpg") || !_wcsicmp(ext,L".jpeg") ||
                   !_wcsicmp(ext,L".gif") || !_wcsicmp(ext,L".webp") || !_wcsicmp(ext,L".bmp") ||
                   !_wcsicmp(ext,L".avif") || !_wcsicmp(ext,L".heic") || !_wcsicmp(ext,L".heif"));
}
static bool send_files(HDROP drop,bool paste) {
    UINT count=DragQueryFileW(drop,0xffffffff,NULL,0);
    if(count<1 || count>512 || (paste && count!=1))return false;
    bool ok=true;
    for(UINT i=0;i<count;i++) {
        UINT len=DragQueryFileW(drop,i,NULL,0);
        if(!len || len>32767){ok=false;continue;}
        WCHAR *path=malloc((len+1)*sizeof(*path));
        if(!path || DragQueryFileW(drop,i,path,len+1)!=len || (paste && !image_name(path)) ||
            !utf8(count==1?MC_SINGLE:0,path,len))ok=false;
        free(path);
    }
    return ok;
}
static bool send_global(HGLOBAL block,int kind) {
    SIZE_T n=GlobalSize(block);
    if(!n || n>MAX_IMAGE)return false;
    void *data=GlobalLock(block);
    if(!data)return false;
    bool sent=false;
    if(kind==MC_TEXT) {
        const WCHAR *w=data;
        size_t count=0;
        while(count<n/sizeof(*w) && w[count])count++;
        sent=utf8(kind,w,(int)count);
    } else sent=send_bytes(kind,data,(DWORD)n);
    GlobalUnlock(block);
    return sent;
}
// Browsers can supply a virtual image as FileContents. Never follow a
// dropped URL, parse HTML, or resolve a path from a virtual file name.
static bool virtual_image(IDataObject *src) {
    STGMEDIUM m;
    if(!get(src,files_w,-1,TYMED_HGLOBAL,&m))return false;
    FILEGROUPDESCRIPTORW *g=GlobalLock(m.hGlobal);
    bool image=false;
    if(g && GlobalSize(m.hGlobal)>=sizeof(*g) && g->cItems==1) {
        const WCHAR *name=g->fgd[0].cFileName;
        if(wmemchr(name,0,MAX_PATH)){
            const WCHAR *ext=wcsrchr(name,L'.');
            image=ext&&(!_wcsicmp(ext,L".png")||!_wcsicmp(ext,L".jpg")||!_wcsicmp(ext,L".jpeg")||
                        !_wcsicmp(ext,L".gif")||!_wcsicmp(ext,L".webp")||!_wcsicmp(ext,L".bmp"));
        }
    }
    if(g)GlobalUnlock(m.hGlobal);
    ReleaseStgMedium(&m);
    if(!image)return false;
    if(!get(src,contents,0,TYMED_HGLOBAL|TYMED_ISTREAM,&m))return false;
    bool sent=false;
    if(m.tymed==TYMED_HGLOBAL)sent=send_global(m.hGlobal,MC_ENCODED);
    else if(m.tymed==TYMED_ISTREAM && m.pstm) {
        DWORD used=0,cap=65536;
        unsigned char *data=malloc(cap);
        while(data){
            ULONG n=0;
            HRESULT hr=IStream_Read(m.pstm,data+used,cap-used,&n);
            if(FAILED(hr)||n>cap-used)break;
            used+=n;
            if(hr==S_FALSE || !n){
                sent=used>0 && used<=MAX_IMAGE && send_bytes(MC_ENCODED,data,used);
                break;
            }
            if(used==cap){
                if(cap>MAX_IMAGE)break;
                cap=cap==MAX_IMAGE?MAX_IMAGE+1:cap*2;
                void *bigger=realloc(data,cap);
                if(!bigger)break;
                data=bigger;
            }
        }
        free(data);
    }
    ReleaseStgMedium(&m);
    return sent;
}
static bool has_bitmap(IDataObject *src) {
    FORMATETC f={CF_BITMAP,NULL,DVASPECT_CONTENT,-1,TYMED_GDI};
    return IDataObject_QueryGetData(src,&f)==S_OK;
}
// A drawing app may expose only a device-dependent bitmap.
static bool bitmap(HBITMAP image) {
    BITMAP info;
    if(!image || GetObjectW(image,sizeof(info),&info)!=sizeof(info) ||
       info.bmWidth<=0 || info.bmWidth>16384 || info.bmHeight<=0 || info.bmHeight>16384)return false;
    DWORD size=(DWORD)info.bmWidth*info.bmHeight*4;
    if(size>MAX_IMAGE-sizeof(BITMAPINFOHEADER))return false;
    BITMAPINFOHEADER *header=calloc(1,sizeof(*header)+size);
    if(!header)return false;
    header->biSize=sizeof(*header);
    header->biWidth=info.bmWidth;
    header->biHeight=info.bmHeight;
    header->biPlanes=1;
    header->biBitCount=32;
    header->biCompression=BI_RGB;
    HDC dc=CreateCompatibleDC(NULL);
    bool ok=dc && GetDIBits(dc,image,0,info.bmHeight,header+1,(BITMAPINFO *)header,DIB_RGB_COLORS)==info.bmHeight
            && send_bytes(MC_DIB,header,(DWORD)sizeof(*header)+size);
    if(dc)DeleteDC(dc);
    free(header);
    return ok;
}
// Ctrl+V reads exactly one clipboard snapshot, owned by OLE on this
// foreground window's thread. A text selection, even a path, stays text.
static bool paste_text(HGLOBAL block,void *context,bool (*submit)(void *,const char *)) {
    SIZE_T n=GlobalSize(block);
    if(!n||n>2*(MAX_TEXT+1))return false;
    const WCHAR *w=GlobalLock(block);
    if(!w)return false;
    size_t length=0;
    while(length<n/sizeof(*w) && w[length])length++;
    int count=WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,w,(int)length,NULL,0,NULL,NULL);
    char *text=count>0 && count<=MAX_TEXT ? malloc((size_t)count+1):NULL;
    bool ok=text && WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,w,(int)length,text,count,NULL,NULL)==count;
    GlobalUnlock(block);
    if(ok){
        int dest=0;
        for(int i=0;i<count;i++){
            if(text[i]=='\r'){
                if(i+1<count&&text[i+1]=='\n')i++;
                text[dest++]='\n';
            } else text[dest++]=text[i];
        }
        text[dest]=0;
        ok=submit(context,text);
    }
    if(text){SecureZeroMemory(text,count+1);free(text);}
    return ok;
}
static bool deliver(IDataObject *src,void *context,bool (*submit)(void *,const char *)) {
    STGMEDIUM m;
    if(get(src,CF_HDROP,-1,TYMED_HGLOBAL,&m)){
        bool sent=send_files((HDROP)m.hGlobal,submit!=NULL);
        ReleaseStgMedium(&m);
        return sent;
    }
    // Office and spreadsheet selections often include a preview bitmap.
    // Prefer their Unicode text for keyboard paste. Drag keeps its formats.
    if(submit && get(src,CF_UNICODETEXT,-1,TYMED_HGLOBAL,&m)){
        bool sent=paste_text(m.hGlobal,context,submit);
        ReleaseStgMedium(&m);
        return sent;
    }
    UINT encoded[]={png,png_mime,jpeg_mime,gif_mime,webp_mime,bmp_mime};
    for(unsigned i=0;i<sizeof(encoded)/sizeof(*encoded);i++)if(get(src,encoded[i],-1,TYMED_HGLOBAL,&m)){
        bool sent=send_global(m.hGlobal,MC_ENCODED);
        ReleaseStgMedium(&m);
        if(sent)return true;
    }
    if(!submit && available(src,files_w)&&virtual_image(src))return true;
    if(get(src,CF_DIBV5,-1,TYMED_HGLOBAL,&m)||get(src,CF_DIB,-1,TYMED_HGLOBAL,&m)){
        bool sent=send_global(m.hGlobal,MC_DIB);
        ReleaseStgMedium(&m);
        return sent;
    }
    if(has_bitmap(src)&&get(src,CF_BITMAP,-1,TYMED_GDI,&m)){
        bool sent=bitmap(m.hBitmap);
        ReleaseStgMedium(&m);
        return sent;
    }
    if(!submit && get(src,CF_UNICODETEXT,-1,TYMED_HGLOBAL,&m)){
        bool sent=send_global(m.hGlobal,MC_TEXT);
        ReleaseStgMedium(&m);
        return sent;
    }
    return false;
}

bool mc_paste_clipboard(void *context,bool (*submit)(void *,const char *)) {
    if(!owner||!submit||GetForegroundWindow()!=owner||GetFocus()!=owner)return false;
    IDataObject *src=NULL;
    if(FAILED(OleGetClipboard(&src))||!src)return false;
    bool ok=deliver(src,context,submit);
    IDataObject_Release(src);
    return ok;
}

static HRESULT STDMETHODCALLTYPE query(IDropTarget *t,REFIID iid,void **out) {
    if(!out)return E_POINTER;
    if(IsEqualIID(iid,&IID_IDropTarget)||IsEqualIID(iid,&IID_IUnknown)){
        *out=t;IDropTarget_AddRef(t);return S_OK;
    }
    *out=NULL;return E_NOINTERFACE;
}
static ULONG STDMETHODCALLTYPE add(IDropTarget *t){(void)t;return 2;}
static ULONG STDMETHODCALLTYPE release(IDropTarget *t){(void)t;return 1;}
static bool accept;
static HRESULT STDMETHODCALLTYPE enter(IDropTarget *t,IDataObject *src,DWORD keys,POINTL pos,DWORD *effect) {
    accept=available(src,CF_HDROP)||available(src,CF_UNICODETEXT)||available(src,CF_DIB)||
           available(src,CF_DIBV5)||available(src,png)||available(src,png_mime)||
           available(src,jpeg_mime)||available(src,gif_mime)||available(src,webp_mime)||
           available(src,bmp_mime)||available(src,files_w)||has_bitmap(src);
    *effect&=accept?DROPEFFECT_COPY:0;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE over(IDropTarget *t,DWORD keys,POINTL pos,DWORD *effect){
    *effect&=accept?DROPEFFECT_COPY:0;return S_OK;
}
static HRESULT STDMETHODCALLTYPE leave(IDropTarget *t){accept=false;return S_OK;}
static HRESULT STDMETHODCALLTYPE drop(IDropTarget *t,IDataObject *src,DWORD keys,POINTL pos,DWORD *effect) {
    if(!accept || !(*effect&DROPEFFECT_COPY)) {*effect=DROPEFFECT_NONE;return S_OK;}
    accept=false;
    bool ok=deliver(src,NULL,NULL);
    if(!ok)send_bytes(MC_ERROR,NULL,0);
    *effect=ok?DROPEFFECT_COPY:DROPEFFECT_NONE;
    return S_OK;
}
static IDropTargetVtbl methods={query,add,release,enter,over,leave,drop};
static IDropTarget target={&methods};

void mc_drop_attach(SDL_Window *window) {
    if(!getenv("MC_FILE_PIPE"))return;
    HWND hwnd=SDL_GetPointerProperty(SDL_GetWindowProperties(window),SDL_PROP_WINDOW_WIN32_HWND_POINTER,NULL);
    if(!hwnd||FAILED(OleInitialize(NULL)))return;
    SDL_SetEventEnabled(SDL_EVENT_DROP_FILE,false);
    SDL_SetEventEnabled(SDL_EVENT_DROP_TEXT,false);
    png=RegisterClipboardFormatW(L"PNG");
    png_mime=RegisterClipboardFormatW(L"image/png");
    jpeg_mime=RegisterClipboardFormatW(L"image/jpeg");
    gif_mime=RegisterClipboardFormatW(L"image/gif");
    webp_mime=RegisterClipboardFormatW(L"image/webp");
    bmp_mime=RegisterClipboardFormatW(L"image/bmp");
    files_w=RegisterClipboardFormatW(L"FileGroupDescriptorW");
    contents=RegisterClipboardFormatW(L"FileContents");
    // Keep keyboard paste available even if another drag target is present.
    owner=hwnd;
    copy_window=window;
    registered=SUCCEEDED(RegisterDragDrop(hwnd,&target));
    if(!registered)SDL_SetEventEnabled(SDL_EVENT_DROP_FILE,true);
}
void mc_drop_detach(void) {
    mc_copy_cancel();
    copy_window=NULL;
    mc_preview_close();
    if(owner){
        if(registered)RevokeDragDrop(owner);
        registered=false;
        owner=NULL;
        OleUninitialize();
    }
}
