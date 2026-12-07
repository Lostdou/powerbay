#include "player.h"

#include <algorithm>
#include <chrono>
#include <cmath>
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
    dsp.process(o, n);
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

static VibraSeg make_seg(uint64_t start, int serial, int64_t base_ms, const vibra::Decoder& d, const char* path, int64_t rs, int64_t re, const RgInfo& rg) {
    return VibraSeg{start, serial, base_ms, d.duration_ms(), path, rs, re, rg};
}

// Ganancia lineal de ReplayGain para una pista según el modo actual.
float vibra_player::gain_for(const RgInfo& rg) const {
    const int mode = rg_mode.load(std::memory_order_relaxed);
    if (mode == 0) return 1.0f;
    double db;
    bool use_album = false;
    if (!rg.present || (std::isnan(rg.tg) && std::isnan(rg.ag))) {
        db = rg_fallback.load(std::memory_order_relaxed);   // sin etiquetas
    } else {
        use_album = mode == 2 && !std::isnan(rg.ag);
        const float g = use_album ? rg.ag : (std::isnan(rg.tg) ? rg.ag : rg.tg);
        db = static_cast<double>(g) + rg_preamp.load(std::memory_order_relaxed);
    }
    double lin = std::pow(10.0, db / 20.0);
    if (rg_clip.load(std::memory_order_relaxed) && rg.present) {
        const float pk = use_album ? rg.ap : (std::isnan(rg.tp) ? rg.ap : rg.tp);
        if (!std::isnan(pk) && pk > 0.f && lin * pk > 1.0) lin = 1.0 / pk;
    }
    return static_cast<float>(lin);
}

// Quita segmentos que ya quedaron atrás (llamar con 'mu' tomado).
void vibra_player::trim_segs() {
    const uint64_t c = consumed_total.load(std::memory_order_acquire);
    while (segs.size() > 4 && segs[1].start <= c) segs.pop_front();
}

void vibra_player::decode_loop() {
    std::vector<float> tmp(4096 * vibra::kChannels), tmpb(4096 * vibra::kChannels);
    struct Fade { std::unique_ptr<vibra::Decoder> b; RgInfo rg; int64_t total = 0, done = 0; } fade;
    bool fading = false;
    constexpr double kHalfPi = 1.57079632679489661923;

    auto write_scaled = [&](float* buf, int n, float g) {
        if (g != 1.0f) for (int i = 0; i < n * vibra::kChannels; ++i) buf[i] *= g;
        ring.write(buf, static_cast<size_t>(n));
        written_total.fetch_add(static_cast<uint64_t>(n), std::memory_order_release);
    };

    // Decoder::read puede devolver menos de lo pedido; el mezclador necesita bloques completos (salvo fin de pista).
    auto read_full = [](vibra::Decoder& d, float* out, int n) {
        int got = 0;
        while (got < n) {
            const int r = d.read(out + got * vibra::kChannels, n - got);
            if (r <= 0) break;
            got += r;
        }
        return got;
    };

    while (!quit.load()) {
        {   // seek pedido por la app
            std::unique_lock lk(mu);
            if (seek_pending) {
                seek_pending = false;
                fading = false; fade.b.reset();
                const VibraSeg tgt = seek_target;
                if (dec_serial != tgt.serial) {   // el decoder ya avanzó a otra pista: reabrir la que se oye
                    std::string e;
                    if (auto nd = vibra::Decoder::open(tgt.path.c_str(), e, tgt.rstart, tgt.rend)) {
                        dec = std::move(nd);
                        dec_serial = tgt.serial;
                        cur_rg = tgt.rg;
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

        if (fading) {   // crossfade: mezcla la cola de A con el inicio de B
            const int n = static_cast<int>(std::min<int64_t>(4096, fade.total - fade.done));
            if (static_cast<int64_t>(ring.free_frames()) < n) { std::this_thread::sleep_for(5ms); continue; }
            const int na = read_full(*dec, tmp.data(), n);
            const int nb = read_full(*fade.b, tmpb.data(), n);
            std::fill(tmp.begin() + na * vibra::kChannels, tmp.begin() + n * vibra::kChannels, 0.f);
            std::fill(tmpb.begin() + nb * vibra::kChannels, tmpb.begin() + n * vibra::kChannels, 0.f);
            const float ga = gain_for(cur_rg), gb = gain_for(fade.rg);
            for (int i = 0; i < n; ++i) {
                const double t = (static_cast<double>(fade.done + i) + 0.5) / static_cast<double>(fade.total);
                const float wa = static_cast<float>(std::cos(t * kHalfPi)) * ga, wb = static_cast<float>(std::sin(t * kHalfPi)) * gb;
                for (int c = 0; c < vibra::kChannels; ++c) tmp[i * 2 + c] = tmp[i * 2 + c] * wa + tmpb[i * 2 + c] * wb;
            }
            write_scaled(tmp.data(), n, 1.0f);
            fade.done += n;
            if (fade.done >= fade.total) {
                std::lock_guard lk(mu);
                dec = std::move(fade.b);
                dec_serial = segs.back().serial;   // B se registró al empezar el fade
                cur_rg = fade.rg;
                fading = false;
            }
            continue;
        }

        if (eof.load()) {
            std::unique_lock lk(mu);
            if (next_dec) {   // llegó el "next" cuando ya estábamos en EOF
                dec = std::move(next_dec);
                dec_serial = next_serial;
                cur_rg = next_seg.rg;
                segs.push_back(make_seg(written_total.load(), next_serial, 0, *dec, next_seg.path.c_str(), next_seg.rstart, next_seg.rend, next_seg.rg));
                trim_segs();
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

        int want = 4096;
        const int64_t xf = xfade_frames.load(std::memory_order_relaxed);
        if (xf > 0) {   // ¿toca empezar el crossfade? Se arranca justo cuando faltan F frames para el final de A.
            std::unique_lock lk(mu);
            if (next_dec) {
                const int64_t rem = dec->remaining_frames();
                const int64_t F = std::min<int64_t>(xf, next_dec->duration_ms() * vibra::kRate / 1000 / 2);
                if (rem >= 0 && F >= 480) {
                    if (rem <= F) {
                        fade.b = std::move(next_dec);
                        fade.rg = next_seg.rg;
                        fade.total = std::max<int64_t>(rem, 1);
                        fade.done = 0;
                        VibraSeg s = make_seg(written_total.load() + static_cast<uint64_t>(fade.total / 2), next_serial,
                                              fade.total / 2 * 1000 / vibra::kRate, *fade.b, next_seg.path.c_str(), next_seg.rstart, next_seg.rend, next_seg.rg);
                        segs.push_back(s);
                        trim_segs();
                        fading = true;
                        continue;
                    }
                    want = static_cast<int>(std::min<int64_t>(want, rem - F));   // no pasarse del punto de inicio del fade
                }
            }
        }

        const int n = dec->read(tmp.data(), want);
        if (n > 0) {
            write_scaled(tmp.data(), n, gain_for(cur_rg));
            continue;
        }
        // fin de pista (o error): encadenar la siguiente sin hueco, si hay
        std::unique_lock lk(mu);
        if (next_dec) {
            dec = std::move(next_dec);
            dec_serial = next_serial;
            cur_rg = next_seg.rg;
            segs.push_back(make_seg(written_total.load(), next_serial, 0, *dec, next_seg.path.c_str(), next_seg.rstart, next_seg.rend, next_seg.rg));
            trim_segs();
        } else {
            eof.store(true, std::memory_order_release);
        }
    }
}

int vibra_player::open(const char* utf8_path, int64_t start_ms, int64_t end_ms, const RgInfo& rg, std::string& err) {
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
        cur_rg = rg;
        segs.clear();
        segs.push_back(make_seg(0, dec_serial, 0, *dec, utf8_path, start_ms, end_ms, rg));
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

int vibra_player::set_next(const char* utf8_path, int64_t start_ms, int64_t end_ms, const RgInfo& rg, std::string& err) {
    if (!opened.load()) return VIBRA_E_ARG;
    auto nd = vibra::Decoder::open(utf8_path, err, start_ms, end_ms);
    if (!nd) return VIBRA_E_OPEN;
    std::lock_guard lk(mu);
    next_dec = std::move(nd);
    next_serial = ++serial_counter;
    next_seg = VibraSeg{0, next_serial, 0, next_dec->duration_ms(), utf8_path, start_ms, end_ms, rg};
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

static_assert(sizeof(vibra_band) == sizeof(vibra::Band), "vibra_band debe espejar vibra::Band");
static_assert(VIBRA_MAX_BANDS == vibra::kMaxBands, "VIBRA_MAX_BANDS");

int vibra_set_eq(vibra_player* p, int enabled, float preamp_db, const vibra_band* bands, int n) {
    if (!p || n < 0 || n > VIBRA_MAX_BANDS || (n > 0 && !bands)) return VIBRA_E_ARG;
    std::lock_guard lk(p->pmu);
    p->params.eq_on = enabled != 0;
    p->params.preamp_db = preamp_db;
    p->params.nbands = n;
    if (n) std::memcpy(p->params.bands, bands, sizeof(vibra_band) * static_cast<size_t>(n));
    p->dsp.set(p->params);
    return VIBRA_OK;
}
int vibra_set_replaygain(vibra_player* p, int mode, float preamp_db, float fallback_db, int prevent_clip) {
    if (!p || mode < 0 || mode > 2) return VIBRA_E_ARG;
    p->rg_mode.store(mode); p->rg_preamp.store(preamp_db); p->rg_fallback.store(fallback_db); p->rg_clip.store(prevent_clip != 0);
    return VIBRA_OK;
}
int vibra_set_crossfade(vibra_player* p, int ms) {
    if (!p || ms < 0 || ms > 30000) return VIBRA_E_ARG;
    p->xfade_frames.store(static_cast<int64_t>(ms) * vibra::kRate / 1000);
    return VIBRA_OK;
}
int vibra_set_tone(vibra_player* p, int enabled, float bass_db, float treble_db) {
    if (!p) return VIBRA_E_ARG;
    std::lock_guard lk(p->pmu);
    p->params.tone_on = enabled != 0; p->params.bass_db = bass_db; p->params.treble_db = treble_db;
    p->dsp.set(p->params);
    return VIBRA_OK;
}
int vibra_set_limiter(vibra_player* p, int enabled, float ceiling_db) {
    if (!p) return VIBRA_E_ARG;
    std::lock_guard lk(p->pmu);
    p->params.limiter_on = enabled != 0; p->params.ceiling_db = ceiling_db;
    p->dsp.set(p->params);
    return VIBRA_OK;
}
int vibra_eq_response(float preamp_db, const vibra_band* bands, int n, int sample_rate, const float* freqs, int count, float* out_db) {
    if (n < 0 || n > VIBRA_MAX_BANDS || (n > 0 && !bands) || sample_rate < 8000 || count < 0 || (count > 0 && (!freqs || !out_db))) return VIBRA_E_ARG;
    vibra::eq_response(preamp_db, reinterpret_cast<const vibra::Band*>(bands), n, sample_rate, freqs, count, out_db);
    return VIBRA_OK;
}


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

static RgInfo to_rg(const vibra_rg* r) {
    RgInfo o;
    if (r) { o.present = true; o.tg = r->track_gain_db; o.tp = r->track_peak; o.ag = r->album_gain_db; o.ap = r->album_peak; }
    return o;
}

int vibra_open(vibra_player* p, const char* utf8_path, int64_t start_ms, int64_t end_ms, const vibra_rg* rg) {
    if (!p || !utf8_path) return VIBRA_E_ARG;
    try { return p->open(utf8_path, start_ms, end_ms, to_rg(rg), p->last_error); }
    catch (...) { return VIBRA_E_DEVICE; }
}
int vibra_set_next(vibra_player* p, const char* utf8_path, int64_t start_ms, int64_t end_ms, const vibra_rg* rg) {
    if (!p || !utf8_path) return VIBRA_E_ARG;
    try { return p->set_next(utf8_path, start_ms, end_ms, to_rg(rg), p->last_error); }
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
