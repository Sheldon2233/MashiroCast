// NVIDIA low-latency mode for our private D3D11 device. No machine or driver
// profile changes. Entry points and ABI from NVIDIA's public NVAPI headers:
// https://github.com/NVIDIA/nvapi/blob/main/nvapi_interface.h
// https://github.com/NVIDIA/nvapi/blob/main/nvapi.h
#define WIN32_LEAN_AND_MEAN
#define COBJMACROS
#include <windows.h>
#include <d3d11.h>
#include <stdint.h>
#include <stdlib.h>
#include <wchar.h>
#include "Rtx.h"

#define VERSION(type, n) ((uint32_t)(sizeof(type) | ((n)<<16)))
#define NVIDIA 0x10deu
#define AMPERE 0x170u
typedef uint32_t u32;
typedef uint8_t u8;
// Only V1 public fields are used. All optional/reserved fields stay zero.
struct mode { u32 version; u8 enabled,boost; u32 interval; u8 other[32]; };
struct status { u32 version; u8 enabled,vrr,vsync; u32 interval; u8 explicitSleep,other[123]; };
struct logical { u32 version; LUID *luid; u32 count; void *gpu[64]; u32 reserved[8]; };
struct arch { u32 version, family, chip, revision; };
_Static_assert(sizeof(struct mode)==44 && sizeof(struct status)==136, "NVAPI mode ABI");
_Static_assert(sizeof(struct logical)==568 && sizeof(struct arch)==16, "NVAPI GPU ABI");
typedef void *(__cdecl *Query)(u32);
typedef int (__cdecl *Lifecycle)(void);
typedef int (__cdecl *Enumerate)(void **,u32 *);
typedef int (__cdecl *MapGpu)(void *,struct logical *);
typedef int (__cdecl *Identify)(void *,struct arch *);
typedef int (__cdecl *SetMode)(IUnknown *,struct mode *);
typedef int (__cdecl *GetStatus)(IUnknown *,struct status *);
typedef int (__cdecl *BeginFrame)(IUnknown *);

static struct {
    HMODULE library;
    IUnknown *device;
    Lifecycle unload;
    SetMode set;
    GetStatus get;
    BeginFrame begin;
    int state,error,arch,initialized,changed,sleep;
    unsigned calls;
} rt;

static int describe(ID3D11Device *device,DXGI_ADAPTER_DESC *desc) {
    static const GUID iid={0x54ec77fa,0x1377,0x44e6,{0x8c,0x32,0x88,0xfd,0x5f,0x44,0xc8,0x4c}};
    IDXGIDevice *dxgi=NULL;
    IDXGIAdapter *adapter=NULL;
    if(!device || FAILED(ID3D11Device_QueryInterface(device,&iid,(void**)&dxgi)))return 0;
    HRESULT hr=IDXGIDevice_GetAdapter(dxgi,&adapter);
    IDXGIDevice_Release(dxgi);
    if(FAILED(hr))return 0;
    hr=IDXGIAdapter_GetDesc(adapter,desc);
    IDXGIAdapter_Release(adapter);
    return SUCCEEDED(hr);
}

// Match the device LUID. A second installed GPU says nothing about which
// GPU SDL actually selected on a hybrid laptop.
static int architecture(Query query,LUID target) {
    Enumerate list=(Enumerate)query(0x48b3ea59);
    MapGpu map=(MapGpu)query(0x842b066e);
    Identify info=(Identify)query(0xd8265d24);
    void *gpus[64]={0};
    u32 count=0;
    if(!list || !map || !info || list(gpus,&count) || count>64)return 0;
    for(u32 i=0;i<count;i++) {
        LUID luid={0};
        struct logical gpu={.version=VERSION(struct logical,1),.luid=&luid};
        if(map(gpus[i],&gpu) || !gpu.count || !gpu.gpu[0] ||
           target.LowPart!=luid.LowPart || target.HighPart!=luid.HighPart)continue;
        struct arch data={.version=VERSION(struct arch,2)};
        if(!info(gpu.gpu[0],&data))return (int)data.family;
    }
    return 0;
}

static int rtx_name(const wchar_t *name) {
    const wchar_t *s=wcsstr(name,L"RTX ");
    if(!s)return 0;
    s+=4;
    // Fall back to the GeForce model only when the driver query is unavailable.
    if(s[0]<L'3'||s[0]>L'9')return 0;
    for(int i=1;i<4;i++)if(s[i]<L'0'||s[i]>L'9')return 0;
    return s[4]==0||s[4]==L' ';
}

// Opt in only when deliberately comparing driver behaviour. With an
// audio-clocked stream A/B tests found no consistent improvement.
static int request_mode(const char *policy) {
    return policy && (!strcmp(policy,"1") || !strcmp(policy,"sleep"));
}
static int check_mode(void) {
    struct status s={.version=VERSION(struct status,1)};
    int rc=rt.get(rt.device,&s);
    rt.error=rc;
    rt.state=(!rc && s.enabled)?1:2;
    return rt.state;
}

MC_RTX_API void mc_rtx_close(void) {
    if(rt.changed) {
        struct mode off={.version=VERSION(struct mode,1)};
        rt.set(rt.device,&off);
    }
    if(rt.device)IUnknown_Release(rt.device);
    if(rt.initialized && rt.unload)rt.unload();
    if(rt.library)FreeLibrary(rt.library);
    ZeroMemory(&rt,sizeof(rt));
}

MC_RTX_API int mc_rtx_open(void *graphics) {
    mc_rtx_close();
    DXGI_ADAPTER_DESC desc;
    if(!describe((ID3D11Device*)graphics,&desc) || desc.VendorId!=NVIDIA)
        return rt.state=-1;
    rt.device=(IUnknown*)graphics;
    IUnknown_AddRef(rt.device);
    rt.library=LoadLibraryExW(L"nvapi64.dll",NULL,LOAD_LIBRARY_SEARCH_SYSTEM32);
    Query q=rt.library?(Query)GetProcAddress(rt.library,"nvapi_QueryInterface"):NULL;
    Lifecycle init=q?(Lifecycle)q(0x0150e828):NULL;
    if(init && !(rt.error=init())) {
        rt.initialized=1;
        rt.unload=(Lifecycle)q(0xd22bdd7e);
        rt.arch=architecture(q,desc.AdapterLuid);
    }
    // Some entry-level RTX 20 laptop parts also use an Ampere chip.
    if((rt.arch && (unsigned)rt.arch<AMPERE) ||
       ((!rt.arch || wcsstr(desc.Description,L"GeForce")) && !rtx_name(desc.Description)))
        return rt.state=-2;
    const char *policy=getenv("MASHIROCAST_NV_LOW_LATENCY");
    if(!rt.initialized || !request_mode(policy))return 0;
    // Media already runs against the playback clock. Do not insert a
    // second, driver-paced wait. The explicit test policy may request Sleep.
    rt.sleep=!strcmp(policy,"sleep");
    rt.get=(GetStatus)q(0xaef96ca1);
    rt.set=(SetMode)q(0xac1ca9e0);
    rt.begin=(BeginFrame)q(0x852cd1d2);
    if(!rt.get || !rt.set || (rt.sleep&&!rt.begin))return 0;
    struct status original={.version=VERSION(struct status,1)};
    if(!(rt.error=rt.get(rt.device,&original)) && original.enabled)
        return rt.state=1;
    struct mode request={.version=VERSION(struct mode,1),.enabled=1};
    if((rt.error=rt.set(rt.device,&request))!=0)return 0;
    rt.changed=1;
    return check_mode();
}

// Observe the mode after a successful Present. Only the explicit comparison
// path calls Sleep. The audio and network threads never call either API.
MC_RTX_API int mc_rtx_next(void *graphics) {
    if(graphics!=(void*)rt.device)return mc_rtx_open(graphics);
    if(rt.state<=0)return rt.state;
    ++rt.calls;
    int rc=rt.sleep?rt.begin(rt.device):0;
    if(rc) {
        rt.error=rc;
        return rt.state=0;
    }
    // Driver confirmation may lag initialization by several presents.
    if(rt.calls==8 || rt.calls==30 || (rt.state==2 && rt.calls%60==0) ||
       rt.calls%300==0)return check_mode();
    return rt.state;
}
MC_RTX_API int mc_rtx_error(void){return rt.error;}
MC_RTX_API int mc_rtx_arch(void){return rt.arch;}
MC_RTX_API unsigned mc_rtx_calls(void){return rt.calls;}
