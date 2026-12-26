#include "Viewport.h"
#include "Cadence.h"
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <math.h>

int main(void) {
    struct mc_view_state view={0};
    struct mc_rect r;
    int w,h;
    mc_visible(2560,1440,3200,1440,&w,&h);
    assert(w==2560 && h==1152);
    mc_layout(&view,1920,1080,w,h,1,1,0,0,&r);
    assert(r.x==-240 && r.y==0 && r.w==2400 && r.h==1080);
    mc_layout(&view,1920,1080,w,h,2,1,0,0,&r);
    assert(r.x==0 && r.y==108 && r.w==1920 && r.h==864);
    mc_layout(&view,1600,720,w,h,1,1,0,0,&r);
    assert(r.x==0 && r.y==0 && r.w==1600 && r.h==720);
    mc_layout(&view,1600,720,w,h,3,1.5f,400,180,&r);
    assert(r.x==-200 && r.y==-90 && r.w==2400 && r.h==1080);
    for(int i=0;i<100;i++)mc_layout(&view,1600,720,w,h,3,1.12f,1400,180,&r);
    assert(r.w==9600 && r.x<=0 && r.x+r.w>=1600 && r.y<=0 && r.y+r.h>=720);
    for(int i=0;i<100;i++)mc_layout(&view,1600,720,w,h,3,1/1.12f,100,300,&r);
    assert(r.w==800 && r.x==400);
    mc_visible(1440,3200,1440,3200,&w,&h);
    mc_layout(&view,1920,1080,w,h,1,1,0,0,&r);
    assert(r.w==486 && r.h==1080 && r.x==717);
    mc_visible(2560,1440,2440,1600,&w,&h);
    assert(w==2196 && h==1440);
    mc_visible(2560,1440,0,0,&w,&h);
    assert(w==2560 && h==1440);
    puts("PASS viewport: canvas padding, portrait, landscape, fit, cover, anchored zoom and limits");

    for(int hz=60;hz<=120;hz+=30){
        for(int sound=0;sound<2;sound++){
            struct mc_cadence p={0};
            long long prev=0, cycle=(1000000+hz/2)/hz;
            double error=0;
            for(int i=0;i<600;i++){
                int64_t pts=1000000+i*1000000LL/hz;
                int64_t now=pts+1000000+2000+(i%2?1400:0);
                int64_t target=sound?pts+1025000+(i%2?1500:-1500):now;
                int64_t next=mc_schedule(&p,pts,now,target,hz,sound);
                assert(next==mc_schedule(&p,pts,now+10,target,hz,sound));
                if(!sound)assert(next>=now && next<=now+6000);
                else assert(llabs(next-target)<=5600);
                if(i>30)error+=llabs(next-prev-cycle);
                prev=next;
            }
            assert(error/569<400);
            long long resumed=prev+1000000;
            assert(mc_schedule(&p,resumed-1000000,resumed,resumed,hz,0)==resumed);
        }
    }
    puts("PASS paced 60/90/120 Hz with alternating arrival jitter, clock jitter and idle resume");
    return 0;
}
