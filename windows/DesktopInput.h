// Compiled into scrcpy screen.c. Use the same ordered controller queue as
// navigation, Backspace and touch events. Do not route typing via file I/O.
#pragma once
#include "controller.h"
#include <stdlib.h>
#include <string.h>

struct mc_edit_state {
    bool composing;
    bool unfocused;
    // Windows can enqueue WM_CHAR behind the shortcut's key releases
    // (notably with forwarded keystrokes). Keep C and V independent.
    bool echoed_c,echoed_v;
    bool consumed[SDL_SCANCODE_COUNT];
};
static struct mc_edit_state mc_edit;

static bool mc_commit(void *context,const char *utf8) {
    struct sc_screen *s=context;
    if(mc_edit.unfocused || !s->controller || s->paused || s->disconnected || !s->window_shown ||
       !utf8 || !*utf8 || strlen(utf8)>131072)return false;
    struct sc_control_msg msg={0};
    msg.type=SC_CONTROL_MSG_TYPE_SET_CLIPBOARD;
    // Private request type on the paired scrcpy control connection. Android
    // validates the editor before it touches its clipboard. No sync or ACK.
    msg.set_clipboard.sequence=UINT64_C(0x4d434b4244000001);
    msg.set_clipboard.paste=true;
    msg.set_clipboard.text=strdup(utf8);
    if(!msg.set_clipboard.text)return false;
    if(!sc_controller_push_msg(s->controller,&msg)){
        free(msg.set_clipboard.text);
        return false;
    }
    return true;
}

static void mc_request_selection(struct sc_screen *s) {
    uint32_t id=mc_copy_begin();
    if(!id)return;
    // The request is ordered with preceding drags, taps and key presses.
    // No desktop clipboard contents are read or sent with this command.
    struct sc_control_msg msg={0};
    msg.type=SC_CONTROL_MSG_TYPE_SET_CLIPBOARD;
    msg.set_clipboard.sequence=UINT64_C(0x4d43435000000000)|id;
    msg.set_clipboard.text=strdup("");
    if(!msg.set_clipboard.text || !sc_controller_push_msg(s->controller,&msg)){
        free(msg.set_clipboard.text);
        mc_copy_cancel();
    }
}

static void mc_end_preedit(struct sc_screen *s,bool cancel) {
    if(!mc_edit.composing)return;
    mc_edit.composing=false;
    if(cancel)SDL_ClearComposition(s->window);
    mc_preedit(s->window,NULL,0);
}

static bool mc_desktop_input(struct sc_screen *s,const SDL_Event *ev) {
    if(!s->controller)return false;
    if(ev->type==SDL_EVENT_WINDOW_FOCUS_LOST || ev->type==SDL_EVENT_WINDOW_FOCUS_GAINED){
        mc_end_preedit(s,false);
        memset(&mc_edit,0,sizeof(mc_edit));
        mc_edit.unfocused=ev->type==SDL_EVENT_WINDOW_FOCUS_LOST;
        return false;
    }
    // During an app switch, an IME can finish asynchronously. Do not
    // submit a late result or a fresh key press to the previous editor.
    if(mc_edit.unfocused && (ev->type==SDL_EVENT_TEXT_INPUT ||
       ev->type==SDL_EVENT_TEXT_EDITING || ev->type==SDL_EVENT_KEY_DOWN))return true;
    if(!s->window_shown || s->paused || s->disconnected || !s->window)return false;
    if(ev->type==SDL_EVENT_MOUSE_BUTTON_DOWN && ev->button.button==SDL_BUTTON_LEFT) {
        // The next tap might select another editor. Do not carry pending
        // syllables across fields or send them to the new selection.
        mc_end_preedit(s,true);
        // SDL expects logical coordinates, even on high DPI monitors.
        SDL_Rect at={(int)ev->button.x,(int)ev->button.y,1,22};
        SDL_SetTextInputArea(s->window,&at,0);
        return false;
    }
    if(ev->type==SDL_EVENT_TEXT_EDITING) {
        // Preedit belongs exclusively to Windows. Never send the pinyin.
        mc_edit.composing=ev->edit.text && *ev->edit.text;
        if(mc_edit.composing)mc_edit.echoed_c=mc_edit.echoed_v=false;
        mc_preedit(s->window,ev->edit.text,ev->edit.start);
        return true;
    }
    if(ev->type==SDL_EVENT_TEXT_INPUT) {
        const unsigned char *text=(const unsigned char *)ev->text.text;
        if(!text || text[0]<32 || text[0]==127)return true;
        // Only filter the matching single character. A real letter key
        // down or a new composition disarms this before the next input.
        if(!text[1] && ((mc_edit.echoed_c && (text[0]=='c' || text[0]=='C')) ||
                       (mc_edit.echoed_v && (text[0]=='v' || text[0]=='V'))))return true;
        mc_end_preedit(s,false);
        // One printable ASCII character can use scrcpy's direct key map.
        // A whole IME commit or a non-ASCII code point must stay intact.
        if(text[0]<128 && !text[1])return false;
        mc_commit(s,(const char *)text);
        return true;
    }
    if(ev->type!=SDL_EVENT_KEY_DOWN && ev->type!=SDL_EVENT_KEY_UP)return false;
    const SDL_KeyboardEvent *key=&ev->key;
    unsigned scan=key->scancode;
    bool track=scan!=SDL_SCANCODE_UNKNOWN && scan<SDL_SCANCODE_COUNT;
    if(ev->type==SDL_EVENT_KEY_UP){
        if(track && mc_edit.consumed[scan]){
            mc_edit.consumed[scan]=false;
            return true;
        }
        return false;
    }
    if(track && key->repeat && mc_edit.consumed[scan])return true;
    if(track)mc_edit.consumed[scan]=false;
    bool ctrl=(key->mod&SDL_KMOD_CTRL) && !(key->mod&(SDL_KMOD_ALT|SDL_KMOD_SHIFT|SDL_KMOD_GUI));
    bool letter_c=key->key==SDLK_C || (key->key==SDLK_UNKNOWN && scan==SDL_SCANCODE_C);
    bool letter_v=key->key==SDLK_V || (key->key==SDLK_UNKNOWN && scan==SDL_SCANCODE_V);
    if(letter_c)mc_edit.echoed_c=ctrl;
    if(letter_v)mc_edit.echoed_v=ctrl;
    if(ctrl && letter_c){
        if(track)mc_edit.consumed[scan]=true;
        if(!key->repeat && !mc_edit.composing)mc_request_selection(s);
        return true;
    }
    if(ctrl && letter_v){
        if(track)mc_edit.consumed[scan]=true;
        if(!key->repeat){
            mc_end_preedit(s,true);
            mc_paste_clipboard(s,mc_commit);
        }
        return true;
    }
    // Candidate numbers, space/Enter and Backspace edit the local preedit
    // only. Consume their matching release, even after composition ends.
    if(mc_edit.composing) {
        if(track)mc_edit.consumed[scan]=true;
        return true;
    }
    // Outside composition the SDK forwards Backspace as Android DEL and
    // Delete as FORWARD_DEL, including the normal OS repeat cadence.
    return false;
}
