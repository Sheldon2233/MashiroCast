# Build the Windows ADB player from the same pinned scrcpy sources as the server.
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
$zig='build/zig-x86_64-windows-0.14.1/zig.exe'
$ff='build/ffmpeg-9.1'
$source='build/scrcpy-src.zip'
$sdl='build/SDL-3.4.22.tar.gz'
if(!(Test-Path $zig) -or !(Test-Path build/ffmpeg-9.1.tar.xz)){& "$PSScriptRoot/device.ps1"}
if(!(Test-Path $source)){Invoke-WebRequest 'https://codeload.github.com/Genymobile/scrcpy/zip/refs/tags/v5.2' -OutFile $source}
if(!(Test-Path $sdl)){Invoke-WebRequest 'https://codeload.github.com/libsdl-org/SDL/tar.gz/refs/tags/release-3.4.22' -OutFile $sdl}
if((Get-FileHash $source).Hash -ne '49E88AE0E7BA5A1868014FAFD46261EB03296041426A7DEDF9938F67BC957F3B'){throw 'Unexpected scrcpy source'}
if((Get-FileHash $sdl).Hash -ne '57F2E10625FCC9190E3393D1C28DC9162E86C72414C50FFF679D3E3C3519C349'){throw 'Unexpected SDL source'}
if((Get-FileHash build/ffmpeg-9.1.tar.xz).Hash -ne '1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433'){throw 'Unexpected FFmpeg source'}
$env:ZIG_GLOBAL_CACHE_DIR="$PWD\build\zig-cache"
$env:ZIG_LOCAL_CACHE_DIR="$PWD\build\zig-local"
$work='build/adb-player'
$client="$work/scrcpy-5.2/app"
New-Item -ItemType Directory -Force $work|Out-Null
function Invoke-PlayerBuild {param($program) & $program @args; if($LASTEXITCODE){throw "$program exited $LASTEXITCODE"}}
Invoke-PlayerBuild tar.exe -xf $source -C $work scrcpy-5.2/app scrcpy-5.2/LICENSE
if(!(Test-Path "$work/SDL-release-3.4.22/include/SDL3/SDL.h")){
    Invoke-PlayerBuild tar.exe -xf $sdl -C $work SDL-release-3.4.22/include
}
if(!(Test-Path "$ff/libavformat/avformat.h")){
    Invoke-PlayerBuild tar.exe -xf build/ffmpeg-9.1.tar.xz -C build ffmpeg-9.1/libavformat ffmpeg-9.1/libswresample
}
# Build import libraries for the x64 DLLs bundled with scrcpy.
function New-PlayerImportLibrary([string]$name){
    $path="build/scrcpy-win64-v5.2/$name.dll"
    $lib="$work/$name.lib"
    if((Test-Path $lib) -and (Get-Item $lib).LastWriteTime -gt (Get-Item $path).LastWriteTime){return}
    $image=[IO.File]::ReadAllBytes((Resolve-Path $path))
    function Get-ImageWord([int]$at){[BitConverter]::ToUInt32($image,$at)}
    $pe=Get-ImageWord 60
    if((Get-ImageWord $pe) -ne 0x4550 -or [BitConverter]::ToUInt16($image,$pe+24) -ne 0x20b){throw 'Expected PE32+'}
    $sections=[BitConverter]::ToUInt16($image,$pe+6)
    $table=$pe+24+[BitConverter]::ToUInt16($image,$pe+20)
    function Resolve-ImageAddress([int]$rva){
        for($j=0;$j -lt $sections;$j++){
            $at=$table+40*$j
            $delta=$rva-(Get-ImageWord ($at+12))
            if($delta -ge 0 -and $delta -lt (Get-ImageWord ($at+16))){return (Get-ImageWord ($at+20))+$delta}
        }
        throw 'Invalid DLL export'
    }
    $exports=Resolve-ImageAddress (Get-ImageWord ($pe+136))
    $count=Get-ImageWord ($exports+24)
    $names=Resolve-ImageAddress (Get-ImageWord ($exports+32))
    $baseRva=Get-ImageWord $names
    $baseFile=Resolve-ImageAddress $baseRva
    $def=foreach($i in 0..($count-1)){
        $at=$baseFile+(Get-ImageWord ($names+4*$i))-$baseRva
        $end=[Array]::IndexOf($image,[byte]0,[int]$at)
        $symbol=[Text.Encoding]::ASCII.GetString($image,$at,$end-$at)
        if($symbol -match '^\w+$'){$symbol}
    }
    Set-Content "$work/$name.def" -Value (@("LIBRARY $name.dll",'EXPORTS')+$def) -Encoding ascii
    Invoke-PlayerBuild $zig dlltool -m i386:x86-64 -d "$work/$name.def" -l $lib
}
$libs=@()
foreach($name in 'avcodec-63','avutil-61','avformat-63','swresample-7','SDL3'){
    New-PlayerImportLibrary $name
    $libs+="$work/$name.lib"
}
Invoke-PlayerBuild $zig cc -target x86_64-windows-gnu -mcpu=x86_64_v3 -O2 -shared "-I$ff" windows/AudioDevice.c "$work/swresample-7.lib" "$work/avutil-61.lib" -lole32 -lavrt -ldwmapi -o "$work/AudioDevice.dll" "-Wl,--out-implib,$work/AudioDevice.lib"
$libs+="$work/AudioDevice.lib"
Copy-Item "$work/AudioDevice.dll" dist/MashiroCast/engine/AudioDevice.dll -Force
Set-Content "$client/config.h" -Encoding ascii -Value @"
#define HAVE_STRDUP 1
#define HAVE_ASPRINTF 1
#define HAVE_VASPRINTF 1
#define SCRCPY_VERSION "5.2"
#define PREFIX "."
#define PORTABLE 1
#define DEFAULT_LOCAL_PORT_RANGE_FIRST 27183
#define DEFAULT_LOCAL_PORT_RANGE_LAST 27199
#define HAVE_D3D11VA 1
"@
# Follow upstream Meson, excluding platform-specific and USB-OTG sources.
$meson=Get-Content "$client/meson.build" -Raw
$files=@([regex]::Matches($meson.Split(']')[0],"'(src/[^']+\.c)'")|ForEach-Object {"$client/"+$_.Groups[1].Value})
$files+="$client/src/util/command.c","$client/src/sys/win/file.c","$client/src/sys/win/process.c","$client/src/interop/interop_d3d11va.c"
# Match only known v5.2 sites, always starting from a fresh source extraction.
function Set-PlayerPatch([string]$file,[string]$before,[string]$after){
    $path="$client/src/$file.c"
    $text=(Get-Content -Raw $path).Replace([string][char]13,'')
    $before=$before.Replace([string][char]13,'')
    if(!$text.Contains($before)){throw "Unexpected source in $file"}
    Set-Content $path $text.Replace($before,$after) -NoNewline -Encoding utf8
}
Set-PlayerPatch 'interop/interop_d3d11va' '#include "interop_d3d11va.h"' '#include "interop_d3d11va.h"
#include "Presentation.h"'
Set-PlayerPatch 'interop/interop_d3d11va' '    ID3D11DeviceContext *device_ctx = NULL;' '    if (mc_limit_present_queue(device)) LOGI("MC_DXGI queue=1");
    ID3D11DeviceContext *device_ctx = NULL;'
# Low delay for video only. No frame-parallel decoder queue on AV1 / AVC / HEVC.
Set-PlayerPatch decoder '    ctx->flags |= AV_CODEC_FLAG_LOW_DELAY;' '    ctx->flags |= AV_CODEC_FLAG_LOW_DELAY;
    if (ctx->codec_type == AVMEDIA_TYPE_VIDEO) {
        ctx->thread_type = FF_THREAD_SLICE;
        ctx->thread_count = 4;
    }'
foreach($file in 'audio_regulator','audio_player','video_regulator','demuxer','server','screen'){
    $header='#include "'+$file+'.h"'
    Set-PlayerPatch $file $header ($header+[char]10+'// Modified by MashiroCast for synchronized playout.'+[char]10+'#include "Playout.h"')
}
Set-PlayerPatch demuxer '    session->video.width = sc_read32be(&header[4]);' '    mc_session_size(header);
    session->video.width = sc_read32be(&header[4]);'
Set-PlayerPatch screen '#include "screen.h"' '#include "screen.h"
#include "Rtx.h"
#include "util/log.h"

static int mc_graphics_state;
static bool mc_check_device(SDL_Renderer *renderer, bool initial) {
    void *gpu = SDL_GetPointerProperty(SDL_GetRendererProperties(renderer),
                                       SDL_PROP_RENDERER_D3D11_DEVICE_POINTER, NULL);
    int state = initial ? mc_rtx_open(gpu) : mc_rtx_next(gpu);
    unsigned calls = mc_rtx_calls();
    if (initial || state != mc_graphics_state || calls == 8 || calls == 30 || calls == 300) {
        LOGI("MC_RTX state=%d arch=%d code=%d calls=%u", state, mc_rtx_arch(), mc_rtx_error(), calls);
        mc_graphics_state = state;
    }
    return state >= 0;
}'
Set-PlayerPatch screen '    screen->renderer = SDL_CreateRenderer(screen->window, NULL);' '    screen->renderer = SDL_CreateRenderer(screen->window, NULL);
    if (screen->renderer && screen->video && !mc_check_device(screen->renderer,true)) {
        SDL_DestroyRenderer(screen->renderer);
        goto error_destroy_window;
    }'
Set-PlayerPatch screen '    sc_sdl_render_present(renderer);' '    if (texture && ok) mc_region_draw(screen);
    sc_sdl_render_present(renderer);
    if (screen->video && !mc_check_device(renderer,false)) {
        SDL_Event end_event = { .type = SDL_EVENT_QUIT };
        SDL_PushEvent(&end_event);
    }'
Set-PlayerPatch screen '    SDL_DestroyRenderer(screen->renderer);' '    mc_rtx_close();
    SDL_DestroyRenderer(screen->renderer);'
Set-PlayerPatch screen '#define DISPLAY_MARGINS 96' '#include "ScreenView.h"
#define DISPLAY_MARGINS 96'
Set-PlayerPatch screen 'get_oriented_size(struct sc_size size, enum sc_orientation orientation) {' 'get_oriented_size(struct sc_size size, enum sc_orientation orientation) {
    size = mc_content(size);'
Set-PlayerPatch screen 'sc_screen_update_content_rect(struct sc_screen *screen) {' 'sc_screen_update_content_rect(struct sc_screen *screen) {
    if (screen->video && !screen->is_icon_active && screen->render_fit == SC_RENDER_FIT_LETTERBOX) {
        mc_place(screen, 0, 1, 0, 0);
        return;
    }'
Set-PlayerPatch screen '        frame_rect.x = 0;
        frame_rect.y = 0;
        frame_rect.w = frame_size.width;
        frame_rect.h = frame_size.height;' '        struct sc_size visible = screen->content_size;
        if (sc_orientation_is_swap(screen->orientation))
            visible = (struct sc_size){visible.height, visible.width};
        frame_rect.x = ((int) frame_size.width - visible.width) / 2;
        frame_rect.y = ((int) frame_size.height - visible.height) / 2;
        frame_rect.w = visible.width;
        frame_rect.h = visible.height;'
Set-PlayerPatch screen '    int32_t w = screen->content_size.width;
    int32_t h = screen->content_size.height;' '    // PositionMapper takes coordinates on the complete encoded canvas.
    bool swap = sc_orientation_is_swap(orientation);
    int32_t w = swap ? screen->frame_size.height : screen->frame_size.width;
    int32_t h = swap ? screen->frame_size.width : screen->frame_size.height;'
Set-PlayerPatch screen '        // frame dimension changed' '        // frame dimension changed
        mc_view = (struct mc_view_state){0};
        if ((SDL_GetWindowFlags(screen->window) & SDL_WINDOW_BORDERLESS) && !screen->window_aspect_ratio_lock)
            can_resize = false;'
Set-PlayerPatch screen '    sc_screen_set_window_size(screen, target_size);' '    sc_screen_set_window_size(screen, target_size);
    if ((old_content_size.width > old_content_size.height) != (new_content_size.width > new_content_size.height)) {
        SDL_DisplayID d = SDL_GetDisplayForWindow(screen->window);
        int pos = SDL_WINDOWPOS_CENTERED_DISPLAY(d);
        SDL_SetWindowPosition(screen->window, pos, pos);
    }'
# Custom replies share the ordered controller return stream. Reassemble
# only the active request and never send raw image bytes to the UI loop.
Set-PlayerPatch receiver '#include "receiver.h"' '#include "receiver.h"
#include "Playout.h"
#include "util/binary.h"'
Set-PlayerPatch receiver '        struct sc_device_msg msg;' '        if (buf[head]==3) {
            if (len-head<10) return head;
            uint32_t n=sc_read32be(buf+head+6);
            if (n>131072) return -1;
            if (len-head-10<n) return head;
            mc_copy_receive(sc_read32be(buf+head+1),buf[head+5],buf+head+10,n);
            head+=10+n;
            if (head==len) return head;
            continue;
        }
        struct sc_device_msg msg;'
Set-PlayerPatch receiver '    receiver->cbs->on_ended(receiver, error, receiver->cbs_userdata);' '    mc_copy_reset_stream();
    receiver->cbs->on_ended(receiver, error, receiver->cbs_userdata);'
# Keep text and clipboard contents out of verbose control logs.
Set-PlayerPatch control_msg '            LOG_CMSG("text \"%s\"", msg->inject_text.text);' '            LOG_CMSG("text input");'
Set-PlayerPatch control_msg '            LOG_CMSG("clipboard %" PRIu64_ " %s \"%s\"",
                     msg->set_clipboard.sequence,
                     msg->set_clipboard.paste ? "paste" : "nopaste",
                     msg->set_clipboard.text);' '            LOG_CMSG("clipboard request");'
# Let SDL report the entire committed result. Windows continues drawing
# the native candidate list. Composition keys stay on the desktop.
Set-PlayerPatch scrcpy '    // Minimal SDL initialization' '    if (options->control && getenv("MC_FILE_PIPE"))
        SDL_SetHint(SDL_HINT_IME_IMPLEMENTED_UI, "composition");
    // Minimal SDL initialization'
Set-PlayerPatch screen '    screen->controller = params->controller;' '    screen->controller = params->controller;
    if (!screen->controller) {
        SDL_SetEventEnabled(SDL_EVENT_DROP_FILE, false);
        SDL_SetEventEnabled(SDL_EVENT_DROP_TEXT, false);
    }'
Set-PlayerPatch screen '    // The window has been created with a size in logical units' '    if (screen->controller) mc_drop_attach(screen->window);
    // The window has been created with a size in logical units'
Set-PlayerPatch screen 'sc_screen_destroy(struct sc_screen *screen) {' 'sc_screen_destroy(struct sc_screen *screen) {
    mc_drop_detach();'
Set-PlayerPatch screen 'sc_screen_handle_event(struct sc_screen *screen, const SDL_Event *event) {' 'sc_screen_handle_event(struct sc_screen *screen, const SDL_Event *event) {
    if (mc_region_input(screen, event)) {
        sc_screen_render(screen, false);
        return true;
    }
    if (mc_transfer_input(screen, event)) return true;
    if (mc_local_input(screen, event)) {
        sc_screen_render(screen, false);
        return true;
    }'
Set-PlayerPatch server '    assert(!video || video_socket != SC_SOCKET_NONE);' '    if (video && server->params.video_codec_options &&
        strstr(server->params.video_codec_options, "mc-clock=1") &&
        !mc_clock_open(&server->intr, video_socket)) goto fail;
    assert(!video || video_socket != SC_SOCKET_NONE);'
Set-PlayerPatch demuxer '    bool ok = sc_demuxer_recv_codec_id(demuxer, &raw_codec_id);' '    void *audio_task=NULL;
    if (getenv("MC_AUDIO_EXTRA") && !strcmp(demuxer->name, "audio")) {
        // The audio socket is independent of video and reserved for this session.
        net_set_tcp_nodelay(demuxer->socket, true);
        mc_audio_cue(demuxer->socket);
        SDL_SetCurrentThreadPriority(SDL_THREAD_PRIORITY_HIGH);
        audio_task=mc_pcm_worker();
    }
    bool ok = sc_demuxer_recv_codec_id(demuxer, &raw_codec_id);'
Set-PlayerPatch demuxer '    demuxer->cbs->on_ended(demuxer, status, demuxer->cbs_userdata);' '    if (audio_task) mc_pcm_done(audio_task);
    demuxer->cbs->on_ended(demuxer, status, demuxer->cbs_userdata);'
Set-PlayerPatch demuxer '#include "Playout.h"' '#include "Playout.h"
#include "AudioDevice.h"
#include <SDL3/SDL_thread.h>
#include <string.h>
#include <stdlib.h>'
Set-PlayerPatch demuxer '        if (sc_demuxer_is_session(header)) {' '        if (mc_pulse(demuxer->socket, header)) continue;
        if (sc_demuxer_is_session(header)) {'
Set-PlayerPatch screen 'sc_screen_apply_frame(struct sc_screen *screen, bool can_resize) {' 'sc_screen_apply_frame(struct sc_screen *screen, bool can_resize) {
    if (mc_expired(screen->frame->pts)) return true;'
Set-PlayerPatch scrcpy '#include "audio_player.h"' '#include "audio_player.h"
// Modified by MashiroCast: prepare Windows audio before starting capture.
#include "Playout.h"'
Set-PlayerPatch scrcpy 'if (!sc_server_start(&s->server)) {' 'if (options->audio_playback && !options->list && SDL_Init(SDL_INIT_AUDIO))
        mc_preopen();
    if (!sc_server_start(&s->server)) {'
Set-PlayerPatch scrcpy 'if (!SDL_Init(SDL_INIT_AUDIO)) {' 'if (!SDL_WasInit(SDL_INIT_AUDIO) && !SDL_Init(SDL_INIT_AUDIO)) {'
Set-PlayerPatch scrcpy '    sc_server_destroy(&s->server);' '    sc_server_destroy(&s->server);
    mc_finish_sound();'
Set-PlayerPatch audio_player 'static enum sc_sink_result
sc_audio_player_frame_sink_push' 'static const AVCodecContext *mc_live_codec;
static bool mc_fallback;
static bool sc_audio_player_frame_sink_open(struct sc_frame_sink *, const AVCodecContext *, const struct sc_stream_session *);

static enum sc_sink_result
sc_audio_player_frame_sink_push'
Set-PlayerPatch audio_player '    bool ok = sc_audio_regulator_push(&ap->audioreg, frame);' '    if (mc_live_codec) {
        if (mc_direct_push(frame)) return SC_SINK_OK;
        // Windows audio device removed mid-session. Resume on SDL.
        const AVCodecContext *ctx=mc_live_codec;
        mc_direct_stop();
        mc_fallback=true;
        if (!sc_audio_player_frame_sink_open(sink, ctx, NULL)) return SC_SINK_KO;
        mc_live_codec=NULL;
    }
    bool ok = sc_audio_regulator_push(&ap->audioreg, frame);'
Set-PlayerPatch audio_player '    (void) session;' '    (void) session;
    if (!mc_fallback && mc_direct_open(ctx)) {
        mc_live_codec=ctx;
        return true;
    }'
Set-PlayerPatch audio_player '    assert(ap->stream);' '    if (mc_live_codec) {
        mc_direct_stop();
        mc_live_codec=NULL;
        return;
    }
    assert(ap->stream);'
Set-PlayerPatch audio_player 'ok = SDL_ResumeAudioDevice(ap->device);' 'SDL_AudioSpec actual;
    int frames;
    if (SDL_GetAudioDeviceFormat(ap->device, &actual, &frames))
        mc_audio_device(frames, actual.freq);
    ok = SDL_ResumeAudioDevice(ap->device);'
Set-PlayerPatch audio_regulator 'atomic_store_explicit(&ar->played, true,' 'mc_audio_continuity(out, read, out_samples, ar->sample_size);
    atomic_store_explicit(&ar->played, true,'
Set-PlayerPatch audio_regulator 'ar->target_buffering = target_buffering;' 'ar->target_buffering = target_buffering;
    mc_audio_init(target_buffering);'
Set-PlayerPatch audio_regulator 'if (buffered_samples < ar->target_buffering)' 'if (buffered_samples < ar->target_buffering + out_samples)'
Set-PlayerPatch audio_regulator 'uint32_t read = sc_audiobuf_read' 'mc_audio_pull(ar, out_samples);
    uint32_t read = sc_audiobuf_read'
Set-PlayerPatch audio_regulator 'atomic_store_explicit(&ar->received, true,' 'mc_audio_mark(ar, ar->next_expected_pts - swr_get_delay(swr_ctx, 1000000));
    if (played) mc_audio_reserve(ar, underflow, skipped_samples, written);
    atomic_store_explicit(&ar->received, true,'
Set-PlayerPatch audio_regulator 'max_buffered_samples = ar->target_buffering * 11 / 10
                             + 60 * ar->sample_rate / 1000 /* 60 ms */;' 'max_buffered_samples = ar->sample_rate * 70 / 1000;'
Set-PlayerPatch audio_regulator 'max_buffered_samples = ar->target_buffering
                             + 10 * ar->sample_rate / 1000 /* 10 ms */;' 'max_buffered_samples = ar->sample_rate * 70 / 1000;'
Set-PlayerPatch audio_regulator 'int abs_max_diff = distance / 50;' 'int abs_max_diff = distance / 200; // cap normal correction at 0.5%'
Set-PlayerPatch video_regulator '    sc_delayed_packet_init_session(dpacket, session);' '    sc_delayed_packet_init_session(dpacket, session);
    // A new display session supersedes all old frames. Wake an old deadline.
    while (sc_vecdeque_size(&vr->queue) > 1) {
        struct sc_delayed_packet *old = sc_vecdeque_popref(&vr->queue);
        sc_delayed_packet_destroy(old);
    }
    sc_cond_signal(&vr->wait_cond);
    sc_cond_signal(&vr->backpressure_cond);'
Set-PlayerPatch video_regulator '            bool timed_out = false;' '            bool obsolete = false;
            bool timed_out = false;'
Set-PlayerPatch video_regulator '                sc_tick deadline = sc_clock_to_system_time' '                if (vr->queue.size && vr->queue.data[vr->queue.origin].type==SC_DELAYED_PACKET_TYPE_SESSION) {
                    obsolete=true;
                    break;
                }
                sc_tick deadline = sc_clock_to_system_time'
Set-PlayerPatch video_regulator '            if (stopped) {' '            if (obsolete && !stopped) {
                sc_delayed_packet_destroy(&dpacket);
                continue;
            }
            if (stopped) {'
Set-PlayerPatch video_regulator 'sc_tick max_deadline = sc_tick_now() + vr->delay;' 'sc_tick max_deadline = sc_tick_now() + SC_TICK_FROM_MS(92);'
Set-PlayerPatch video_regulator 'if (deadline > max_deadline)' 'sc_tick now = sc_tick_now();
                deadline = mc_video_due(pts, deadline, now);
                if (deadline > max_deadline)'
Set-PlayerPatch video_regulator 'timed_out =
                    !sc_cond_timedwait(&vr->wait_cond, &vr->mutex, deadline);' 'if (deadline <= now) break;
                if (deadline - now <= 2200) {
                    sc_mutex_unlock(&vr->mutex);
                    SDL_DelayPrecise((uint64_t)(deadline-now)*1000);
                    sc_mutex_lock(&vr->mutex);
                } else {
                    sc_cond_timedwait(&vr->wait_cond, &vr->mutex,
                                      MIN(deadline-1200, now + SC_TICK_FROM_MS(8)));
                }'
Set-PlayerPatch video_regulator 'if (vr->first_frame_asap && vr->clock.range == 1)' 'if (vr->first_frame_asap && vr->clock.range == 1 && !getenv("MC_AV_OFFSET_MS"))'
$files+='windows/DropTarget.c'
$files+='windows/Playout.c'
$files+='windows/Rtx.c'
$flags=@('-std=gnu11','-D_GNU_SOURCE','-DNDEBUG','-O2',"-I$ff","-I$work/SDL-release-3.4.22/include","-I$client","-I$client/src",'-Iwindows')
Invoke-PlayerBuild $zig build-exe -j5 -target x86_64-windows-gnu -mcpu=x86_64_v3 -O ReleaseFast -lc -lws2_32 -lshell32 -lole32 -luuid -lgdi32 -luser32 -ladvapi32 -ldxguid -ld3d11 -lopengl32 @libs '-femit-bin=build/adb-player/scrcpy.exe' -cflags @flags '--' @files
Invoke-PlayerBuild $zig cc -target x86_64-windows-gnu -mcpu=x86_64_v3 @flags -UNDEBUG tests/DesktopInput.c -o "$work/input-test.exe"
Invoke-PlayerBuild "$work/input-test.exe"
Invoke-PlayerBuild $zig cc -target x86_64-windows-gnu -mcpu=x86_64_v3 @flags -UNDEBUG tests/Clipboard.c "$work/SDL3.lib" -lshell32 -lole32 -luuid -lgdi32 -luser32 -o "$work/clipboard-test.exe"
Invoke-PlayerBuild $zig cc -target x86_64-windows-gnu -mcpu=x86_64_v3 -O2 -Iwindows tests/Continuity.c -o "$work/continuity-test.exe"
Invoke-PlayerBuild "$work/continuity-test.exe"
Invoke-PlayerBuild $zig cc -target x86_64-windows-gnu -mcpu=x86_64_v3 -O2 -Iwindows tests/Viewport.c -o "$work/viewport-test.exe"
Invoke-PlayerBuild "$work/viewport-test.exe"
Invoke-PlayerBuild $zig cc -target x86_64-windows-gnu -mcpu=x86_64_v3 -O2 -UNDEBUG "-I$ff" -Iwindows tests/Endpoint.c "$work/swresample-7.lib" "$work/avutil-61.lib" -lole32 -lavrt -ldwmapi -o "$work/check-endpoint.exe"
$savedPath=$env:PATH
try {
    $env:PATH="$PWD/dist/MashiroCast/engine;"+$savedPath
    Invoke-PlayerBuild "$work/clipboard-test.exe"
    Invoke-PlayerBuild "$work/check-endpoint.exe"
} finally {$env:PATH=$savedPath}
Copy-Item "$work/scrcpy.exe" dist/MashiroCast/engine/scrcpy.exe -Force
Invoke-PlayerBuild dist/MashiroCast/engine/scrcpy.exe --version
