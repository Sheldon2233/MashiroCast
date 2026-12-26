// Ctrl+drag selects pixels of this renderer, never the Windows desktop.
// Read back once, on Ctrl+C, before drawing the outline or presenting.
#pragma once
static struct {
    bool dragging,selected;
    uint32_t copy;
    SDL_Point first,last;
    SDL_FRect view;
    struct sc_size content;
} region;

static SDL_Rect mc_bounds(struct sc_screen *s) {
    struct sc_size w=sc_sdl_get_window_size_in_pixels(s->window);
    SDL_Rect viewport={0,0,w.width,w.height};
    SDL_Rect video={(int)ceilf(s->rect.x),(int)ceilf(s->rect.y),
        (int)floorf(s->rect.w),(int)floorf(s->rect.h)};
    SDL_Rect area={0};
    SDL_GetRectIntersection(&viewport,&video,&area);
    return area;
}
static SDL_Point mc_point(struct sc_screen *s,float x,float y) {
    float scale=sc_sdl_get_window_pixel_density(s->window);
    SDL_Rect area=mc_bounds(s);
    return (SDL_Point){CLAMP((int)(x*scale),area.x,area.x+area.w),
                       CLAMP((int)(y*scale),area.y,area.y+area.h)};
}
static SDL_Rect mc_selection_rect(void) {
    SDL_Point a=region.first,b=region.last;
    return (SDL_Rect){MIN(a.x,b.x),MIN(a.y,b.y),abs(a.x-b.x),abs(a.y-b.y)};
}
static void mc_deselect(void) {
    if(region.copy)mc_copy_cancel();
    memset(&region,0,sizeof(region));
}
static bool mc_region_input(struct sc_screen *s,const SDL_Event *ev) {
    if(!s->controller || !s->video || !s->window_shown || !s->window || s->disconnected || s->is_icon_active)return false;
    if(ev->type==SDL_EVENT_MOUSE_BUTTON_DOWN){
        mc_deselect();
        SDL_Keymod mods=SDL_GetModState();
        if(ev->button.button!=SDL_BUTTON_LEFT || !(mods&SDL_KMOD_CTRL) ||
           mods&(SDL_KMOD_ALT|SDL_KMOD_GUI|SDL_KMOD_SHIFT) || mc_edit.unfocused ||
           !sc_screen_content_contains(s,ev->button.x,ev->button.y))return false;
        mc_end_preedit(s,true);
        region.view=s->rect;
        region.content=s->content_size;
        region.first=region.last=mc_point(s,ev->button.x,ev->button.y);
        region.dragging=true;
        return true;
    }
    if(!region.dragging && !region.selected)return false;
    if(ev->type==SDL_EVENT_MOUSE_MOTION && region.dragging){
        region.last=mc_point(s,ev->motion.x,ev->motion.y);
        return true;
    }
    if(ev->type==SDL_EVENT_MOUSE_BUTTON_UP && ev->button.button==SDL_BUTTON_LEFT && region.dragging){
        region.last=mc_point(s,ev->button.x,ev->button.y);
        region.dragging=false;
        SDL_Rect r=mc_selection_rect();
        region.selected=r.w>=3 && r.h>=3;
        return true;
    }
    if(ev->type==SDL_EVENT_KEY_DOWN){
        bool copy=ev->key.key==SDLK_C && (ev->key.mod&SDL_KMOD_CTRL) &&
                  !(ev->key.mod&(SDL_KMOD_ALT|SDL_KMOD_GUI|SDL_KMOD_SHIFT));
        if(copy)mc_edit.echoed_c=true;
        if(copy || ev->key.key==SDLK_ESCAPE){
            unsigned sc=ev->key.scancode;
            if(sc<SDL_SCANCODE_COUNT)mc_edit.consumed[sc]=true;
            if(!copy)mc_deselect();
            else if(!ev->key.repeat && region.selected)region.copy=mc_copy_begin();
            return true;
        }
    }
    if(ev->type==SDL_EVENT_WINDOW_FOCUS_LOST || ev->type==SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED ||
       ev->type==SDL_EVENT_MOUSE_WHEEL || ev->type==SC_EVENT_DEVICE_DISCONNECTED)mc_deselect();
    return false;
}
static void mc_region_draw(struct sc_screen *s) {
    if(!region.dragging && !region.selected)return;
    if(!s->controller || s->disconnected || s->is_icon_active ||
       s->content_size.width!=region.content.width || s->content_size.height!=region.content.height ||
       memcmp(&s->rect,&region.view,sizeof(region.view))!=0){mc_deselect();return;}
    SDL_Rect clip=mc_selection_rect();
    if(clip.w<=0 || clip.h<=0)return;
    if(region.copy){
        SDL_Surface *pixels=(uint64_t)clip.w*clip.h<=24u*1024*1024 ?
            SDL_RenderReadPixels(s->renderer,&clip):NULL;
        mc_copy_pixels(region.copy,pixels);
        if(pixels)SDL_DestroySurface(pixels);
        region.copy=0;
        mc_deselect();
        return;
    }
    SDL_FRect r={(float)clip.x,(float)clip.y,(float)clip.w,(float)clip.h};
    SDL_SetRenderDrawColor(s->renderer,92,59,178,255);
    SDL_RenderRect(s->renderer,&r);
    if(r.w>3 && r.h>3){
        r.x++;r.y++;r.w-=2;r.h-=2;
        SDL_SetRenderDrawColor(s->renderer,247,242,255,255);
        SDL_RenderRect(s->renderer,&r);
    }
}
