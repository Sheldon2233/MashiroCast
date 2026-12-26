// MashiroCast additions for scrcpy 5.2. Each process plays one device.
#pragma once
#include "util/tick.h"
#include <SDL3/SDL_timer.h>
#include "audio_regulator.h"
#include "util/net_intr.h"

struct SDL_Window;
void mc_drop_attach(struct SDL_Window *window);
void mc_drop_detach(void);
uint32_t mc_copy_begin(void);
void mc_copy_cancel(void);
struct SDL_Surface;
void mc_copy_pixels(uint32_t id,struct SDL_Surface *pixels);
void mc_copy_reset_stream(void);
void mc_copy_receive(uint32_t id,uint8_t kind,const uint8_t *data,uint32_t size);
void mc_preedit(struct SDL_Window *win, const char *text, int cursor);
bool mc_paste_clipboard(void *context, bool (*submit)(void *, const char *));
bool mc_file_event(const char *path);
void mc_session_size(const uint8_t *header);
uint32_t mc_source_size(void);
bool mc_clock_open(struct sc_intr *intr, sc_socket fd);
bool mc_pulse(sc_socket fd, const uint8_t *header);
bool mc_expired(sc_tick pts);

void mc_audio_cue(sc_socket fd);
void mc_preopen(void);
bool mc_direct_open(const AVCodecContext *ctx);
bool mc_direct_push(const AVFrame *frame);
void mc_direct_stop(void);
void mc_finish_sound(void);
void mc_audio_continuity(uint8_t *out, uint32_t read, uint32_t requested, size_t sample_size);
void mc_audio_device(int frames, int rate);
void mc_audio_init(uint32_t target);
void mc_audio_mark(struct sc_audio_regulator *ar, int64_t end);
void mc_audio_pull(struct sc_audio_regulator *ar, uint32_t requested);
void mc_audio_reserve(struct sc_audio_regulator *ar, uint32_t missing, uint32_t dropped, uint32_t written);
sc_tick mc_video_due(sc_tick pts, sc_tick fallback, sc_tick now);
