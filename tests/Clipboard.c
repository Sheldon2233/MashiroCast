// Exercise the production OLE conversion with an in-memory IDataObject.
// Never open or change the desktop clipboard.
#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <ole2.h>
#include <shellapi.h>
#include <shlobj.h>
static DWORD serial=17;
static HWND foreground,focused;
static int emptied;
static HANDLE saved[3];
static HANDLE record_clip(UINT type,HANDLE memory){
    saved[type==CF_UNICODETEXT?0:type==CF_DIB?1:2]=memory;
    return memory;
}
#define GetClipboardSequenceNumber() serial
#define GetForegroundWindow() foreground
#define GetFocus() focused
#define OpenClipboard(w) TRUE
#define EmptyClipboard() (++emptied, TRUE)
#define CloseClipboard() TRUE
#define SetClipboardData record_clip
#include "DropTarget.c"
#include <assert.h>
#include <stdio.h>
#ifdef NDEBUG
#error Clipboard tests need assertions
#endif
bool sc_run_on_main_thread(sc_runnable_fn run,void *data,bool wait_complete) {
    run(data);
    return true;
}
static unsigned received;
static const char *expected;
static bool check(void *context,const char *text) {
    assert(context==&received && !strcmp(text,expected));
    ++received;
    return true;
}
static void add_blob(IDataObject *o,CLIPFORMAT type,const void *data,size_t size) {
    FORMATETC format={type,NULL,DVASPECT_CONTENT,-1,TYMED_HGLOBAL};
    STGMEDIUM m={0};
    m.tymed=TYMED_HGLOBAL;
    m.hGlobal=GlobalAlloc(GMEM_MOVEABLE|GMEM_ZEROINIT,size);
    void *buffer=GlobalLock(m.hGlobal);
    assert(buffer);
    memcpy(buffer,data,size);
    GlobalUnlock(m.hGlobal);
    assert(SUCCEEDED(IDataObject_SetData(o,&format,&m,TRUE)));
}
static void test_return(void) {
    // One RGB pixel (0e b8 5b) encoded as an ordinary PNG.
    static const uint8_t image[]={
        137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,1,0,0,0,1,
        8,2,0,0,0,144,119,83,222,0,0,0,12,73,68,65,84,120,156,99,224,219,17,13,
        0,1,249,1,34,83,131,253,127,0,0,0,0,73,69,78,68,174,66,96,130};
    static const uint8_t text[]="A\n\n\xe4\xb8\xad\xf0\x9f\x8c\x8f\r\nB\rC";
    assert(!mc_copy_begin());
    foreground=owner=(HWND)(uintptr_t)1;
    assert(!mc_copy_begin());
    focused=owner;
    png=0xc001;
    uint32_t one=mc_copy_begin(),two=mc_copy_begin();
    assert(two!=one && one && two);
    mc_copy_receive(one,1,text,sizeof(text)-1);
    assert(!emptied);
    ++serial;  // local copy after the request
    mc_copy_receive(two,1,text,sizeof(text)-1);
    assert(!emptied);
    one=mc_copy_begin();
    mc_copy_receive(one,4,NULL,0);
    mc_copy_receive(one,1,text,sizeof(text)-1);
    assert(!emptied);
    one=mc_copy_begin();
    mc_copy_cancel();
    mc_copy_receive(one,1,text,sizeof(text)-1);
    assert(!emptied);
    one=mc_copy_begin();
    mc_copy_receive(one,1,(const uint8_t *)"\xc0\x80",2);
    assert(!emptied);
    one=mc_copy_begin();
    foreground=NULL; // switching apps is allowed after a deliberate copy
    mc_copy_receive(one,1,text,sizeof(text)-1);
    assert(emptied==1 && saved[0]);
    assert(!wcscmp(GlobalLock(saved[0]),L"A\r\n\r\n\x4e2d\xd83c\xdf0f\r\nB\r\nC"));
    GlobalUnlock(saved[0]); GlobalFree(saved[0]);saved[0]=NULL;
    foreground=owner;
    one=mc_copy_begin();
    mc_copy_receive(one,2,image,6);
    mc_copy_receive(one,0,NULL,0);
    assert(!pieces.data && emptied==1);
    one=mc_copy_begin();
    mc_copy_receive(one,2,image,11);
    mc_copy_receive(one,2,image+11,sizeof(image)-11);
    assert(emptied==1);
    mc_copy_receive(one,3,NULL,0);
    assert(!pieces.data && emptied==2 && saved[1] && saved[2]);
    BITMAPINFOHEADER *dib=GlobalLock(saved[1]);
    assert(dib && dib->biWidth==1 && dib->biHeight==-1 && *(DWORD *)(dib+1)==0xff0eb85b);
    GlobalUnlock(saved[1]);GlobalFree(saved[1]);saved[1]=NULL;
    assert(!memcmp(GlobalLock(saved[2]),image,sizeof(image)));
    GlobalUnlock(saved[2]);GlobalFree(saved[2]);saved[2]=NULL;
    assert(!mc_dib(10000,10000));
    mc_copy_receive(mc_copy_begin(),2,image,32769);
    mc_copy_receive(ticket,3,NULL,0);
    assert(emptied==2 && !pieces.data);
    owner=foreground=focused=NULL;
    puts("PASS return copy: focus, request order, protected, cancel, local changes, Unicode and multipart PNG + BGRA");
}
int main(void) {
    assert(SUCCEEDED(OleInitialize(NULL)));
    IDataObject *o=NULL;
    assert(SUCCEEDED(SHCreateDataObject(NULL,0,NULL,NULL,&IID_IDataObject,(void **)&o)));
    BITMAPINFOHEADER preview_image={.biSize=sizeof(BITMAPINFOHEADER)};
    add_blob(o,CF_DIB,&preview_image,sizeof(preview_image));
    WCHAR sample[]=L"AB\x4f60\x597d\xd83c\xdf0f\r\n\r\nC\rD";
    add_blob(o,CF_UNICODETEXT,sample,sizeof(sample));
    expected="AB\xe4\xbd\xa0\xe5\xa5\xbd\xf0\x9f\x8c\x8f\n\nC\nD";
    assert(deliver(o,&received,check) && received==1);
    IDataObject_Release(o);
    WCHAR invalid[]={0xd800,0};
    assert(!paste_text(NULL,&received,check));
    HGLOBAL h=GlobalAlloc(GMEM_MOVEABLE|GMEM_ZEROINIT,sizeof(invalid));
    memcpy(GlobalLock(h),invalid,sizeof(invalid));
    GlobalUnlock(h);
    assert(!paste_text(h,&received,check) && received==1);
    GlobalFree(h);
    OleUninitialize();
    test_return();
    puts("PASS memory clipboard: text before bitmap, Unicode, emoji, CRLF, empty lines and malformed UTF-16");
    return 0;
}
