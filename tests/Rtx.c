// Unit tests for driver feedback. Never load NVAPI or change GPU settings.
#include "../windows/Rtx.c"
#include <stdio.h>
#include <assert.h>

static unsigned calls;
static int __cdecl test_begin(IUnknown *unused) {
    (void)unused;
    return ++calls==301 ? -3 : 0;
}
static int __cdecl test_read(IUnknown *unused,struct status *s) {
    (void)unused;
    assert(s->version==VERSION(struct status,1));
    s->enabled=calls>=26;
    return 0;
}
int main(void) {
    assert(rtx_name(L"NVIDIA GeForce RTX 3060 Ti"));
    assert(rtx_name(L"NVIDIA GeForce RTX 4070 Laptop GPU"));
    assert(rtx_name(L"NVIDIA GeForce RTX 5090"));
    assert(!rtx_name(L"NVIDIA GeForce RTX 2050"));
    assert(!rtx_name(L"NVIDIA GeForce GTX 1660"));
    assert(!rtx_name(L"RTX 30"));
    assert(!rtx_name(L"RTX 30600"));
    assert(!request_mode(NULL) && !request_mode("0") && !request_mode("auto"));
    assert(request_mode("1") && request_mode("sleep"));
    assert(mc_rtx_open(NULL)==-1);
    mc_rtx_close();
    rt.state=2;
    rt.begin=test_begin;
    for(int i=1;i<8;i++)assert(mc_rtx_next(NULL)==2 && calls==0);
    rt.calls=0;
    rt.sleep=1;
    rt.get=test_read;
    for(unsigned i=1;i<=300;i++) {
        assert(mc_rtx_next(NULL)==(i<30?2:1));
        assert(mc_rtx_calls()==i && calls==i);
    }
    assert(!mc_rtx_next(NULL) && mc_rtx_error()==-3);
    assert(!mc_rtx_next(NULL) && calls==301);
    mc_rtx_close();
    assert(!mc_rtx_calls());
    puts("PASS RTX model gate, delayed confirmation, no extra wait by default, explicit pacing and driver failure");
    return 0;
}
