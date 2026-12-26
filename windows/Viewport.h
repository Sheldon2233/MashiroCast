// Both players use this geometry. The encoded canvas may already contain
// padding from the Android display mirror. Never infer borders from dark pixels.
#pragma once
#ifndef MC_VIEW_API
#define MC_VIEW_API static
#endif
struct mc_view_state { float zoom, cx, cy; };
struct mc_rect { float x, y, w, h; };

static float mc_between(float t,float lo,float hi) {
    return t<lo ? lo : t>hi ? hi : t;
}

// Keep the portrait presentation unchanged. Only trim a known aspect-fit
// border, ignoring single-pixel rounding and transitional rotation metadata.
MC_VIEW_API void mc_visible(int w,int h,int sw,int sh,int *cw,int *ch) {
    *cw=w; *ch=h;
    if (w<=h || h<2 || sw<=sh || sh<2 || sw>32767 || w>32767) return;
    int fh=(w*sh+sw/2)/sw, fw=(h*sw+sh/2)/sh;
    if (fh>=2 && fh<h-2) *ch=fh;
    else if (fw>=2 && fw<w-2) *cw=fw;
}

// Command 0 reflows, 1 restores automatic landscape fill, 2 fits the whole
// picture, 3 zooms about a physical cursor position. Zoom is relative to fit.
MC_VIEW_API void mc_layout(struct mc_view_state *s,int w,int h,int cw,int ch,
                           int mode,float factor,float px,float py,struct mc_rect *dst) {
    if (w<=0 || h<=0 || cw<=0 || ch<=0) return;
    if (mode==1 || mode==2) {
        s->zoom=mode==2?1:0;
        s->cx=s->cy=0.5f;
    }
    float sx=(float)w/cw,sy=(float)h/ch;
    float fit=sx<sy?sx:sy,cover=sx>sy?sx:sy;
    float initial=cw>ch && w>=h?cover:fit;
    float z=s->zoom>0?s->zoom:initial/fit;
    if (!s->zoom) s->cx=s->cy=0.5f;
    float dw=cw*fit*z,dh=ch*fit*z;
    float x=dw>w?mc_between(w*.5f-s->cx*dw,w-dw,0):(w-dw)*.5f;
    float y=dh>h?mc_between(h*.5f-s->cy*dh,h-dh,0):(h-dh)*.5f;
    if (mode==3 && factor>0) {
        float next=mc_between(z*factor,.5f,6.f);
        if ((z>1 && next<1) || (z<1 && next>1)) next=1;
        px=mc_between(px,0,(float)w); py=mc_between(py,0,(float)h);
        x=px-(px-x)*(next/z); y=py-(py-y)*(next/z);
        dw=cw*fit*next; dh=ch*fit*next;
        x=dw>w?mc_between(x,w-dw,0):(w-dw)*.5f;
        y=dh>h?mc_between(y,h-dh,0):(h-dh)*.5f;
        s->zoom=next;
        s->cx=(w*.5f-x)/dw; s->cy=(h*.5f-y)/dh;
    }
    dst->w=(int)(dw+.5f); dst->h=(int)(dh+.5f);
    dst->x=(int)(x+(x<0?-.5f:.5f)); dst->y=(int)(y+(y<0?-.5f:.5f));
}
