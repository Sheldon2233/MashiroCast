// Exercise the actual player state machine with SDL events, no system
// clipboard, Android connection, OS key injection or visible windows.
#include "screen.h"
#include "Playout.h"
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#ifdef NDEBUG
#error Desktop input tests need assertions
#endif

static struct sc_controller controller;
static struct sc_screen view;
static int reads, commits, clears, copies;
uint32_t mc_copy_begin(void){return 23;}
void mc_copy_cancel(void){assert(false);}
static const char *expected;
static bool fail_copy,preedit_visible;
static SDL_Rect area;

void mc_preedit(SDL_Window *win,const char *text,int cursor) {
    assert(win==view.window);
    preedit_visible=text && *text;
}
static bool clear_ime(SDL_Window *win) {
    assert(win==view.window);
    ++clears;
    return true;
}
static bool anchor(SDL_Window *win,const SDL_Rect *r,int cursor) {
    assert(win==view.window && !cursor);
    area=*r;
    return true;
}
#define SDL_ClearComposition clear_ime
#define SDL_SetTextInputArea anchor
#include "DesktopInput.h"

bool sc_controller_push_msg(struct sc_controller *c,const struct sc_control_msg *msg) {
    assert(c==&controller && msg->type==SC_CONTROL_MSG_TYPE_SET_CLIPBOARD);
    if(msg->set_clipboard.sequence==UINT64_C(0x4d43435000000017)){
        assert(!msg->set_clipboard.paste && !*msg->set_clipboard.text);
        free(msg->set_clipboard.text);
        ++copies;
        return true;
    }
    assert(msg->set_clipboard.sequence==UINT64_C(0x4d434b4244000001));
    assert(msg->set_clipboard.paste && expected && !strcmp(msg->set_clipboard.text,expected));
    ++commits;
    free(msg->set_clipboard.text);
    return true;
}
bool mc_paste_clipboard(void *ctx,bool (*submit)(void *,const char *)) {
    assert(ctx==&view);
    ++reads;
    return !fail_copy && submit(ctx,"A\n\nB");
}
static bool event(Uint32 type,const char *text) {
    SDL_Event e={0};
    e.type=type;
    if(type==SDL_EVENT_TEXT_EDITING)e.edit.text=text;
    else if(type==SDL_EVENT_TEXT_INPUT)e.text.text=text;
    return mc_desktop_input(&view,&e);
}
static bool key(Uint32 type,SDL_Keycode code,SDL_Scancode scan,SDL_Keymod mods,bool repeat) {
    SDL_Event e={0};
    e.type=type;
    e.key.key=code;
    e.key.scancode=scan;
    e.key.mod=mods;
    e.key.repeat=repeat;
    return mc_desktop_input(&view,&e);
}
#define PRESS(k,m) key(SDL_EVENT_KEY_DOWN,SDLK_##k,SDL_SCANCODE_##k,m,false)
#define AGAIN(k,m) key(SDL_EVENT_KEY_DOWN,SDLK_##k,SDL_SCANCODE_##k,m,true)
#define RELEASE(k) key(SDL_EVENT_KEY_UP,SDLK_##k,SDL_SCANCODE_##k,0,false)

int main(void) {
    view.window=(SDL_Window *)&view;
    view.window_shown=true;
    assert(!PRESS(C,SDL_KMOD_LCTRL) && !copies);
    assert(!PRESS(V,SDL_KMOD_LCTRL) && !event(SDL_EVENT_TEXT_INPUT,"test"));
    view.controller=&controller;
    view.paused=true;
    assert(!PRESS(V,SDL_KMOD_LCTRL));
    view.paused=false;
    view.disconnected=true;
    assert(!PRESS(V,SDL_KMOD_RCTRL));
    view.disconnected=false;
    view.window_shown=false;
    assert(!PRESS(V,SDL_KMOD_LCTRL));
    view.window_shown=true;
    assert(!PRESS(V,0) && !PRESS(C,0) && !PRESS(C,SDL_KMOD_CTRL|SDL_KMOD_SHIFT));
    assert(PRESS(C,SDL_KMOD_RCTRL) && AGAIN(C,SDL_KMOD_RCTRL) && RELEASE(C) && copies==1);
    assert(event(SDL_EVENT_TEXT_INPUT,"c") && event(SDL_EVENT_TEXT_INPUT,"C"));
    assert(!PRESS(C,0) && !event(SDL_EVENT_TEXT_INPUT,"c") && !RELEASE(C));
    assert(!PRESS(V,SDL_KMOD_CTRL|SDL_KMOD_ALT));
    assert(!PRESS(V,SDL_KMOD_CTRL|SDL_KMOD_SHIFT));
    assert(!reads && !commits);
    expected="A\n\nB";
    assert(PRESS(V,SDL_KMOD_LCTRL) && AGAIN(V,SDL_KMOD_LCTRL) && AGAIN(V,0) && RELEASE(V));
    assert(reads==1 && commits==1);
    assert(event(SDL_EVENT_TEXT_INPUT,"v") && event(SDL_EVENT_TEXT_INPUT,"V"));
    assert(!PRESS(V,0) && !event(SDL_EVENT_TEXT_INPUT,"v") && !RELEASE(V));
    // Failed reads cannot forward Ctrl+V and paste an old phone clipboard.
    fail_copy=true;
    assert(PRESS(V,SDL_KMOD_RCTRL) && RELEASE(V));
    fail_copy=false;
    assert(reads==2 && commits==1);
    SDL_Event click={0};
    click.type=SDL_EVENT_MOUSE_BUTTON_DOWN;
    click.button.button=SDL_BUTTON_LEFT;
    click.button.x=80;
    click.button.y=185;
    assert(!mc_desktop_input(&view,&click) && area.x==80 && area.y==185);
    assert(event(SDL_EVENT_TEXT_EDITING,"zhong wen") && preedit_visible);
    assert(PRESS(C,SDL_KMOD_CTRL) && RELEASE(C) && copies==1);
    assert(event(SDL_EVENT_TEXT_INPUT,"\b"));
    assert(PRESS(1,0) && RELEASE(1) && PRESS(RETURN,0) && RELEASE(RETURN));
    assert(PRESS(SPACE,0) && RELEASE(SPACE) && PRESS(BACKSPACE,0));
    assert(event(SDL_EVENT_TEXT_EDITING,"") && AGAIN(BACKSPACE,0) && RELEASE(BACKSPACE));
    assert(commits==1 && !clears && !preedit_visible);
    expected="\xe4\xb8\xad\xe6\x96\x87";
    assert(event(SDL_EVENT_TEXT_INPUT,expected) && commits==2);
    assert(!PRESS(BACKSPACE,0) && !AGAIN(BACKSPACE,0) && !RELEASE(BACKSPACE));
    assert(!event(SDL_EVENT_TEXT_INPUT,"x"));
    assert(event(SDL_EVENT_TEXT_EDITING,"ni"));
    expected="A\n\nB";
    assert(PRESS(V,SDL_KMOD_RCTRL) && RELEASE(V) && clears==1 && reads==3 && commits==3);
    assert(event(SDL_EVENT_TEXT_EDITING,"wo"));
    event(SDL_EVENT_WINDOW_FOCUS_LOST,NULL);
    assert(event(SDL_EVENT_TEXT_INPUT,"late") && PRESS(V,SDL_KMOD_CTRL));
    assert(PRESS(C,SDL_KMOD_LCTRL) && copies==1);
    assert(commits==3 && reads==3 && !preedit_visible);
    event(SDL_EVENT_WINDOW_FOCUS_GAINED,NULL);
    assert(!PRESS(BACKSPACE,0) && !RELEASE(BACKSPACE));
    assert(event(SDL_EVENT_TEXT_EDITING,"ni") && preedit_visible);
    assert(!mc_desktop_input(&view,&click));
    assert(!preedit_visible && clears==2 && commits==3 && !PRESS(BACKSPACE,0));
    static char over[131074];
    memset(over,'a',131073);
    assert(!mc_commit(&view,over) && !mc_commit(&view,""));
    over[131072]=0;
    expected=over;
    assert(mc_commit(&view,over) && commits==4);
    puts("PASS desktop input: Ctrl+V once, preedit, commit, deletion, focus, size and control gates");
    return 0;
}
