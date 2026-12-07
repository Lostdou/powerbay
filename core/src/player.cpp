#include "player.h"

#include <chrono>
#include <cstdio>
#include <cstring>
#include <stdexcept>
#include <vector>

#include "../third_party/miniaudio.h"
#include "vibra.h"

using namespace std::chrono_literals;

static void data_cb(ma_device* d, void* out, const void*, ma_uint32 frames) {
    auto* p = static_cast<vibra_player*>(d->pUserData);
    p->cb_count.fetch_add(1, std::memory_order_acq_rel);
    p->render(static_cast<float*>(out), frames);
}

void vibra_player::render(float* o, uint32_t frames) {
    if (hold.load(std::memory_order_acquire) || !playing.load(std::memory_order_acquire)) {
        std::memset(o, 0, static_cast<size_t>(frames) * vibra::kChannels * sizeof(float));
        return;
    }
    const size_t n = ring.read(o, frames);
    if (n < frames) {
        std::memset(o + n * vibra::kChannels, 0, (frames - n) * vibra::kChannels * sizeof(float));
        if (n == 0 && eof.load(std::memory_order_acquire)) ended.store(true, std::memory_order_release);
    }
    consumed_total.fetch_add(n, std::memory_order_release);
    const float g = volume.load(std::memory_order_relaxed);
    if (g != 1.0f)
        for (size_t i = 0; i < n * vibra::kChannels; ++i) o[i] *= g;
}

vibra_player::vibra_player(bool with_device) {
    if (!with_device) return;
    dev.reset(new ma_device{});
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

// Espera a que el callback corra de nuevo: tras esto, ya vio hold=true y no toca el ring. Sin dispositivo no hace falta.
void vibra_player::wait_callback_ack() {
    if (!dev) return;
    const uint32_t c0 = cb_count.load(std::memory_order_acquire);
    const auto t0 = std::chrono::steady_clock::now();
    while (cb_count.load(std::memory_order_acquire) == c0 && std::chrono::steady_clock::now() - t0 < 250ms)
        std::this_thread::sleep_for(1ms);
}

static VibraSeg make_seg(uint64_t start, int serial, int64_t base_ms, const vibra::Decoder& d, const char* path, int64_t rs, int64_t re) {
    return VibraSeg{start, serial, base_ms, d.duration_ms(), path, rs, re};
}

void vibra_player::decode_loop() {
    std::vector<float> tmp(4096 * vibra::kChannels);
    while (!quit.load()) {
        {   // seek pedido por la app
            std::unique_lock lk(mu);
            if (seek_pending) {
                seek_pending = false;
                const VibraSeg tgt = seek_target;
                if (dec_serial != tgt.serial) {   // el decoder ya avanzó a otra pista: reabrir la que se oye
                    std::string e;
                    if (auto nd = vibra::Decoder::open(tgt.path.c_str(), e, tgt.rstart, tgt.rend)) {
                        dec = std::move(nd);
                        dec_serial = tgt.serial;
                        next_dec.reset();   // ponytail: se pierde el next precargado; la app lo vuelve a pedir o cae en Ended
                    }
                }
                dec->seek_ms(seek_ms_req);
                ring.reset();
                written_total.store(0);
                consumed_total.store(0);
                segs.clear();
                VibraSeg s = tgt; s.start = 0; s.base_ms = seek_ms_req;
                segs.push_back(s);
                eof.store(false);
                ended.store(false);
                hold.store(false, std::memory_order_release);
            }
        }
        if (eof.load()) {
            std::unique_lock lk(mu);
            if (next_dec) {   // llegó el "next" cuando ya estábamos en EOF
                dec = std::move(next_dec);
                dec_serial = next_serial;
                segs.push_back(make_seg(written_total.load(), next_serial, 0, *dec, next_seg.path.c_str(), next_seg.rstart, next_seg.rend));
                eof.store(false);
                continue;
            }
            lk.unlock();
            std::this_thread::sleep_for(5ms);
            continue;
        }
        if (ring.free_frames() < 4096) {
            std::this_thread::sleep_for(5ms);
            continue;
        }
        const int n = dec->read(tmp.data(), 4096);
        if (n > 0) {
            ring.write(tmp.data(), static_cast<size_t>(n));
            written_total.fetch_add(static_cast<uint64_t>(n), std::memory_order_release);
            continue;
        }
        // fin de pista (o error): encadenar la siguiente sin hueco, si hay
        std::unique_lock lk(mu);
        if (next_dec) {
            dec = std::move(next_dec);
            dec_serial = next_serial;
            segs.push_back(make_seg(written_total.load(), next_serial, 0, *dec, next_seg.path.c_str(), next_seg.rstart, next_seg.rend));
        } else {
            eof.store(true, std::memory_order_release);
        }
    }
}

int vibra_player::open(const char* utf8_path, int64_t start_ms, int64_t end_ms, std::string& err) {
    auto nd = vibra::Decoder::open(utf8_path, err, start_ms, end_ms);
    if (!nd) return VIBRA_E_OPEN;
    playing.store(false);
    hold.store(true, std::memory_order_release);
    wait_callback_ack();
    stop_decode_thread();
    {
        std::lock_guard lk(mu);
        dec = std::move(nd);
        next_dec.reset();
        dec_serial = ++serial_counter;
        segs.clear();
        segs.push_back(make_seg(0, dec_serial, 0, *dec, utf8_path, start_ms, end_ms));
        seek_pending = false;
    }
    ring.reset();
    written_total.store(0);
    consumed_total.store(0);
    eof.store(false);
    ended.store(false);
    opened.store(true);
    hold.store(false, std::memory_order_release);
    th = std::thread([this] { decode_loop(); });
    return dec_serial;
}

int vibra_player::set_next(const char* utf8_path, int64_t start_ms, int64_t end_ms, std::string& err) {
    if (!opened.load()) return VIBRA_E_ARG;
    auto nd = vibra::Decoder::open(utf8_path, err, start_ms, end_ms);
    if (!nd) return VIBRA_E_OPEN;
    std::lock_guard lk(mu);
    next_dec = std::move(nd);
    next_serial = ++serial_counter;
    next_seg = VibraSeg{0, next_serial, 0, next_dec->duration_ms(), utf8_path, start_ms, end_ms};
    return next_serial;
}

void vibra_player::clear_next() {
    std::lock_guard lk(mu);
    next_dec.reset();
}

bool vibra_player::position(int& serial, int64_t& pos_ms, int64_t& dur_ms) const {
    std::lock_guard lk(mu);
    if (segs.empty()) return false;
    const uint64_t c = consumed_total.load(std::memory_order_acquire);
    size_t i = 0;
    while (i + 1 < segs.size() && segs[i + 1].start <= c) ++i;
    auto& s = segs[i];
    serial = s.serial;
    pos_ms = s.base_ms + static_cast<int64_t>((c - s.start) * 1000 / vibra::kRate);
    dur_ms = s.dur_ms;
    return true;
}

int vibra_player::seek(int64_t ms) {
    if (!opened.load()) return VIBRA_E_ARG;
    int serial; int64_t pos, dur;
    if (!position(serial, pos, dur)) return VIBRA_E_ARG;
    if (ms < 0) ms = 0;
    if (dur > 0 && ms > dur) ms = dur;
    hold.store(true, std::memory_order_release);
    wait_callback_ack();
    std::lock_guard lk(mu);
    // pista que se está oyendo (la última 'seg' con start <= consumido)
    const uint64_t c = consumed_total.load(std::memory_order_acquire);
    size_t i = 0;
    while (i + 1 < segs.size() && segs[i + 1].start <= c) ++i;
    seek_target = segs[i];
    seek_ms_req = ms;
    seek_pending = true;   // el hilo de decode hace el seek y suelta hold
    return VIBRA_OK;
}

// ---- API C ----
extern "C" {

int vibra_abi_version(void) { return VIBRA_ABI_VERSION; }
int vibra_version(void) { return VIBRA_VER_MAJOR * 10000 + VIBRA_VER_MINOR * 100 + VIBRA_VER_PATCH; }
int vibra_pointer_bits(void) { return static_cast<int>(sizeof(void*) * 8); }

int vibra_player_create(vibra_player** out) {
    if (!out) return VIBRA_E_ARG;
    try {
        *out = new vibra_player(true);
        return VIBRA_OK;
    } catch (...) {
        *out = nullptr;
        return VIBRA_E_DEVICE;
    }
}
void vibra_player_destroy(vibra_player* p) { delete p; }

int vibra_open(vibra_player* p, const char* utf8_path, int64_t start_ms, int64_t end_ms) {
    if (!p || !utf8_path) return VIBRA_E_ARG;
    try { return p->open(utf8_path, start_ms, end_ms, p->last_error); }
    catch (...) { return VIBRA_E_DEVICE; }
}
int vibra_set_next(vibra_player* p, const char* utf8_path, int64_t start_ms, int64_t end_ms) {
    if (!p || !utf8_path) return VIBRA_E_ARG;
    try { return p->set_next(utf8_path, start_ms, end_ms, p->last_error); }
    catch (...) { return VIBRA_E_DEVICE; }
}
void vibra_clear_next(vibra_player* p) { if (p) p->clear_next(); }
int vibra_play(vibra_player* p) {
    if (!p || !p->opened.load()) return VIBRA_E_ARG;
    p->playing.store(true, std::memory_order_release);
    return VIBRA_OK;
}
int vibra_pause(vibra_player* p) {
    if (!p) return VIBRA_E_ARG;
    p->playing.store(false, std::memory_order_release);
    return VIBRA_OK;
}
int vibra_seek(vibra_player* p, int64_t ms) { return p ? p->seek(ms) : VIBRA_E_ARG; }
int vibra_position(const vibra_player* p, int* serial, int64_t* pos_ms, int64_t* dur_ms) {
    if (!p || !serial || !pos_ms || !dur_ms) return VIBRA_E_ARG;
    return p->position(*serial, *pos_ms, *dur_ms) ? VIBRA_OK : VIBRA_E_ARG;
}
int vibra_state(const vibra_player* p) {
    if (!p || !p->opened.load()) return VIBRA_STATE_IDLE;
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
