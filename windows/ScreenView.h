// Compiled into scrcpy screen.c. Each process owns exactly one view.
#pragma once
#include "Viewport.h"
#include <math.h>

static struct mc_view_state mc_view;
static struct sc_size mc_content(struct sc_size size) {
    uint32_t source=mc_source_size();
    int w,h;
    mc_visible(size.width,size.height,source>>16,(source>>1)&32767,&w,&h);
    return (struct sc_size){w,h};
}

static void mc_place(struct sc_screen *screen,int command,float factor,float px,float py) {
    struct sc_size win=sc_sdl_get_window_size_in_pixels(screen->window);
    struct sc_size size=screen->content_size;
    if (!win.width || !win.height || !size.width || !size.height) return;
    struct mc_rect rect;
    mc_layout(&mc_view,win.width,win.height,size.width,size.height,command,factor,px,py,&rect);
    screen->rect=(SDL_FRect){rect.x,rect.y,rect.w,rect.h};
}

#include "DesktopInput.h"
#include "SelectRegion.h"

static bool mc_transfer_input(struct sc_screen *s,const SDL_Event *ev) {
    if (mc_desktop_input(s,ev)) return true;
    // Consume even early drops before the upstream APK installer. A drop
    // doesn't change the viewport and should not present an extra frame.
    if (ev->type==SDL_EVENT_DROP_FILE)
        return !s->controller || mc_file_event(ev->drop.data);
    if (s->controller && s->window_shown && (ev->type==SDL_EVENT_KEY_DOWN || ev->type==SDL_EVENT_KEY_UP)
            && (ev->key.mod&SDL_KMOD_CTRL) && (ev->key.mod&SDL_KMOD_SHIFT) && ev->key.key==SDLK_F) {
        return ev->type==SDL_EVENT_KEY_UP || ev->key.repeat || mc_file_event(NULL);
    }
    return false;
}

static bool mc_local_input(struct sc_screen *s,const SDL_Event *ev) {
    if (!s->video || !s->window_shown || s->is_icon_active) return false;
    if (ev->type==SDL_EVENT_MOUSE_WHEEL && (SDL_GetModState()&SDL_KMOD_CTRL)) {
        float d=ev->wheel.y;
        if (ev->wheel.direction==SDL_MOUSEWHEEL_FLIPPED) d=-d;
        float scale=sc_sdl_get_window_pixel_density(s->window);
        mc_place(s,3,powf(1.12f,mc_between(d,-12,12)),ev->wheel.mouse_x*scale,ev->wheel.mouse_y*scale);
        return true;
    }
    if ((ev->type==SDL_EVENT_KEY_DOWN || ev->type==SDL_EVENT_KEY_UP) && (ev->key.mod&SDL_KMOD_CTRL)) {
        SDL_Keycode key=ev->key.key;
        bool fit=key==SDLK_0 || key==SDLK_KP_0;
        if (fit || key==SDLK_1 || key==SDLK_KP_1) {
            if (ev->type==SDL_EVENT_KEY_DOWN) mc_place(s,fit?2:1,1,0,0);
            return true;
        }
    }
    return false;
}
