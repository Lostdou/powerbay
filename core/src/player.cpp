#include "player.h"

#include <chrono>
#include <stdexcept>
#include <cstring>
#include <vector>

#include "../third_party/miniaudio.h"
#include "vibra.h"

using namespace std::chrono_literals;

static void data_cb(ma_device* d, void* out, const void*, ma_uint32 frames) {
    auto* p = static_cast<vibra_player*>(d->pUserData);
    p->cb_count.fetch_add(1, std::memory_order_acq_rel);
    float* o = static_cast<float*>(out);
    if (p->hold.load(std::memory_order_acquire) || !p->playing.load(std::memory_order_acquire)) {
        std::memset(o, 0, static_cast<size_t>(frames) * vibra::kChannels * sizeof(float));
        return;
    }
    const size_t n = p->ring.read(o, frames);
    if (n < frames) {
        std::memset(o + n * vibra::kChannels, 0, (frames - n) * vibra::kChannels * sizeof(float));
        if (n == 0 && p->eof.load(std::memory_order_acquire)) p->ended.store(true, std::memory_order_release);
    }
    p->consumed.fetch_add(static_cast<int64_t>(n), std::memory_order_relaxed);
    const float g = p->volume.load(std::memory_order_relaxed);
    if (g != 1.0f)
        for (size_t i = 0; i < n * vibra::kChannels; ++i) o[i] *= g;
}

vibra_player::vibra_player() : dev(new ma_device{}) {
    ma_device_config cfg = ma_device_config_init(ma_device_type_playback);
    cfg.playback.format = ma_format_f32;
    cfg.playback.channels = vibra::kChannels;
    cfg.sampleRate = vibra::kRate;
    cfg.performanceProfile = ma_performance_profile_conservative;
    cfg.dataCallback = data_cb;
    cfg.pUserData = this;
    if (ma_device_init(nullptr, &cfg, dev.get()) != MA_SUCCESS) {
        dev.reset();
        throw std::runtime_error("no se pudo abrir el dispositivo de salida");
    }
    if (ma_device_start(dev.get()) != MA_SUCCESS) {
        ma_device_uninit(dev.get());
        dev.reset();
        throw std::runtime_error("no se pudo iniciar el dispositivo de salida");
    }
}

vibra_player::~vibra_player() {
    stop_decode_thread();
    if (dev) ma_device_uninit(dev.get());
}

void vibra_player::stop_decode_thread() {
    quit.store(true);
    if (th.joinable()) th.join();
    quit.store(false);
}

// Espera a que el callback haya corrido de nuevo: tras esto, ya vio hold=true y no toca el ring.
void vibra_player::wait_callback_ack() {
    const uint32_t c0 = cb_count.load(std::memory_order_acquire);
    const auto t0 = std::chrono::steady_clock::now();
    while (cb_count.load(std::memory_order_acquire) == c0 && std::chrono::steady_clock::now() - t0 < 250ms)
        std::this_thread::sleep_for(1ms);
}

void vibra_player::decode_loop() {
    std::vector<float> tmp(4096 * vibra::kChannels);
    while (!quit.load()) {
        const int64_t s = seek_req.exchange(-1);
        if (s >= 0) {
            dec->seek_ms(s);
            ring.reset();
            consumed.store(0);
            base_ms.store(s);
            eof.store(false);
            ended.store(false);
            hold.store(false, std::memory_order_release);
        }
        if (eof.load() || ring.free_frames() < 4096) {
            std::this_thread::sleep_for(5ms);
            continue;
        }
        const int n = dec->read(tmp.data(), 4096);
        if (n <= 0) {
            eof.store(true, std::memory_order_release);
            continue;
        }
        ring.write(tmp.data(), static_cast<size_t>(n));
    }
}

int vibra_player::open(const char* utf8_path, std::string& err) {
    auto nd = vibra::Decoder::open(utf8_path, err);
    if (!nd) return VIBRA_E_OPEN;
    playing.store(false);
    hold.store(true, std::memory_order_release);
    wait_callback_ack();
    stop_decode_thread();
    dec = std::move(nd);
    duration_ms.store(dec->duration_ms());
    ring.reset();
    consumed.store(0);
    base_ms.store(0);
    eof.store(false);
    ended.store(false);
    seek_req.store(-1);
    hold.store(false, std::memory_order_release);
    th = std::thread([this] { decode_loop(); });
    return VIBRA_OK;
}

int vibra_player::seek(int64_t ms) {
    if (!dec) return VIBRA_E_ARG;
    const int64_t dur = duration_ms.load();
    if (ms < 0) ms = 0;
    if (dur > 0 && ms > dur) ms = dur;
    hold.store(true, std::memory_order_release);
    wait_callback_ack();
    seek_req.store(ms, std::memory_order_release);  // el hilo de decode hace el seek y suelta hold
    return VIBRA_OK;
}

// ---- API C ----
#define GUARD(expr) try { expr } catch (const std::exception& e) { p->last_error = e.what(); return VIBRA_E_DEVICE; } catch (...) { return VIBRA_E_DEVICE; }

extern "C" {

int vibra_abi_version(void) { return VIBRA_ABI_VERSION; }
int vibra_version(void) { return VIBRA_VER_MAJOR * 10000 + VIBRA_VER_MINOR * 100 + VIBRA_VER_PATCH; }
int vibra_pointer_bits(void) { return static_cast<int>(sizeof(void*) * 8); }

int vibra_player_create(vibra_player** out) {
    if (!out) return VIBRA_E_ARG;
    try {
        *out = new vibra_player();
        return VIBRA_OK;
    } catch (...) {
        *out = nullptr;
        return VIBRA_E_DEVICE;
    }
}
void vibra_player_destroy(vibra_player* p) { delete p; }

int vibra_open(vibra_player* p, const char* utf8_path) {
    if (!p || !utf8_path) return VIBRA_E_ARG;
    GUARD(return p->open(utf8_path, p->last_error);)
}
int vibra_play(vibra_player* p) {
    if (!p || !p->dec) return VIBRA_E_ARG;
    p->playing.store(true, std::memory_order_release);
    return VIBRA_OK;
}
int vibra_pause(vibra_player* p) {
    if (!p) return VIBRA_E_ARG;
    p->playing.store(false, std::memory_order_release);
    return VIBRA_OK;
}
int vibra_seek(vibra_player* p, int64_t ms) {
    if (!p) return VIBRA_E_ARG;
    return p->seek(ms);
}
int64_t vibra_position_ms(const vibra_player* p) {
    if (!p) return 0;
    return p->base_ms.load() + p->consumed.load() * 1000 / vibra::kRate;
}
int64_t vibra_duration_ms(const vibra_player* p) { return p ? p->duration_ms.load() : 0; }
int vibra_state(const vibra_player* p) {
    if (!p || !p->dec) return VIBRA_STATE_IDLE;
    if (p->ended.load()) return VIBRA_STATE_ENDED;
    return p->playing.load() ? VIBRA_STATE_PLAYING : VIBRA_STATE_PAUSED;
}
int vibra_set_volume(vibra_player* p, float v) {
    if (!p || v < 0.f || v > 2.f) return VIBRA_E_ARG;
    p->volume.store(v);
    return VIBRA_OK;
}
const char* vibra_last_error(const vibra_player* p) { return p ? p->last_error.c_str() : ""; }

}  // extern "C"
