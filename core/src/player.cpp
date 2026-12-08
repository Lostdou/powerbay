#include "player.h"
#include "fft.h"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <stdexcept>
#include <vector>

#include "../third_party/miniaudio.h"
#include "powerbay.h"

using namespace std::chrono_literals;

static void data_cb(ma_device* d, void* out, const void*, ma_uint32 frames) {
    auto* p = static_cast<powerbay_player*>(d->pUserData);
    p->cb_count.fetch_add(1, std::memory_order_acq_rel);
    p->render_device(out, frames);
}

void powerbay_player::render(float* o, uint32_t frames) {
    if (hold.load(std::memory_order_acquire) || !playing.load(std::memory_order_acquire)) {
        std::memset(o, 0, static_cast<size_t>(frames) * powerbay::kChannels * sizeof(float));
        tempo_dirty = true;   // un seek/open/pausa invalida lo que el tempo tenia a medias
        return;
    }
    const float tr = tempo_ratio.load(std::memory_order_relaxed);
    size_t n;
    if (tr != 1.0f) {   // tempo: el consumo del ring (y con él la posición) sigue en tiempo de la pista
        if (tempo_dirty) { tempo.reset(); tempo_dirty = false; }
        tempo.set_ratio(tr);
        n = tempo.pull(o, frames);
        float chunk[1024 * 2];
        while (n < frames) {
            const size_t k = ring.read(chunk, 1024);
            if (k == 0) break;
            consumed_total.fetch_add(k, std::memory_order_release);
            tempo.push(chunk, k);
            n += tempo.pull(o + n * 2, frames - n);
        }
    } else {
        tempo_dirty = true;   // ponytail: al volver a 1x se descartan <=60 ms que el tempo tenia en vuelo
        n = ring.read(o, frames);
        consumed_total.fetch_add(n, std::memory_order_release);
    }
    if (n < frames) {
        std::memset(o + n * powerbay::kChannels, 0, (frames - n) * powerbay::kChannels * sizeof(float));
        if (n == 0 && eof.load(std::memory_order_acquire)) ended.store(true, std::memory_order_release);
    }
    dsp.process(o, n);
    uint64_t w = tap_w.load(std::memory_order_relaxed);
    for (size_t i = 0; i < n; ++i, ++w) {
        const size_t k = static_cast<size_t>(w & (kTap - 1)) * 2;
        tap[k] = o[i * 2]; tap[k + 1] = o[i * 2 + 1];
    }
    tap_w.store(w, std::memory_order_release);
    const float g = volume.load(std::memory_order_relaxed);
    if (g != 1.0f)
        for (size_t i = 0; i < n * powerbay::kChannels; ++i) o[i] *= g;
}

// Últimos 'frames' (<= kTap/2) que sonaron; lo que aún no existe se rellena con ceros al principio. Devuelve frames válidos.
int powerbay_player::pcm_tap(float* out, int frames) const {
    if (frames <= 0 || static_cast<size_t>(frames) > kTap / 2) return 0;
    const uint64_t w = tap_w.load(std::memory_order_acquire);
    const int have = static_cast<int>(std::min<uint64_t>(w, static_cast<uint64_t>(frames)));
    std::memset(out, 0, static_cast<size_t>(frames - have) * 2 * sizeof(float));
    for (int i = 0; i < have; ++i) {
        const size_t k = static_cast<size_t>((w - static_cast<uint64_t>(have) + static_cast<uint64_t>(i)) & (kTap - 1)) * 2;
        out[static_cast<size_t>(frames - have + i) * 2] = tap[k];
        out[static_cast<size_t>(frames - have + i) * 2 + 1] = tap[k + 1];
    }
    return have;
}

size_t powerbay_player::tap_read_new(uint64_t& cursor, float* out, size_t max) const {
    const uint64_t w = tap_w.load(std::memory_order_acquire);
    if (w < cursor) cursor = w;                                  // el motor se reinició
    if (w - cursor > kTap / 2) cursor = w > max ? w - max : 0;   // nos quedamos atrás: descartar lo viejo
    const size_t n = std::min<size_t>(static_cast<size_t>(w - cursor), max);
    for (size_t i = 0; i < n; ++i) {
        const size_t k = static_cast<size_t>((cursor + i) & (kTap - 1)) * 2;
        out[i * 2] = tap[k]; out[i * 2 + 1] = tap[k + 1];
    }
    cursor += n;
    return n;
}

// Espectro en 'bands' bandas logarítmicas 20 Hz..20 kHz (o Nyquist), dBFS: un seno de plena escala marca 0 dB en su banda.
int powerbay_player::spectrum(float* db, int bands) const {
    constexpr int N = 4096;
    if (bands < 4 || bands > 256) return POWERBAY_E_ARG;
    float re[N], im[N], buf[N * 2];
    pcm_tap(buf, N);
    for (int i = 0; i < N; ++i) {
        const float w = 0.5f - 0.5f * std::cos(2.0f * 3.14159265f * static_cast<float>(i) / (N - 1));   // Hann
        re[i] = 0.5f * (buf[i * 2] + buf[i * 2 + 1]) * w; im[i] = 0.f;
    }
    powerbay::fft(re, im, N);
    const double sr = rate.load(), hi = std::min(20000.0, sr / 2.0), lo = 20.0, binhz = sr / N;
    for (int b = 0; b < bands; ++b) {
        const double f0 = lo * std::pow(hi / lo, static_cast<double>(b) / bands), f1 = lo * std::pow(hi / lo, static_cast<double>(b + 1) / bands);
        int k0 = static_cast<int>(std::floor(f0 / binhz)), k1 = static_cast<int>(std::ceil(f1 / binhz));
        k0 = std::clamp(k0, 1, N / 2 - 1); k1 = std::clamp(std::max(k1, k0 + 1), 2, N / 2);
        float m = 0.f;
        for (int k = k0; k < k1; ++k) m = std::max(m, std::hypot(re[k], im[k]));
        db[b] = std::max(-100.0f, 20.0f * std::log10(std::max(m / (N / 4.0f), 1e-6f)));
    }
    return bands;
}

static float rnd01(uint32_t& s) {   // xorshift32 -> [0,1)
    s ^= s << 13; s ^= s >> 17; s ^= s << 5;
    return static_cast<float>(s >> 8) * (1.0f / 16777216.0f);
}

// float -> entero del dispositivo. Con dither TPDF de 1 LSB (decorrela el error de cuantización). Sin dither es exacto
// para material de <= 24 bit sin procesar (x = k/2^(b-1) -> k).
static void convert_out(const float* in, unsigned char* out, uint32_t frames, ma_format f, bool dither, uint32_t& rng) {
    const size_t n = static_cast<size_t>(frames) * powerbay::kChannels;
    if (f == ma_format_s16) {
        auto* o = reinterpret_cast<int16_t*>(out);
        for (size_t i = 0; i < n; ++i) {
            float x = in[i] * 32768.0f;
            if (dither) x += rnd01(rng) - rnd01(rng);
            o[i] = static_cast<int16_t>(std::clamp(std::lrintf(x), -32768L, 32767L));
        }
    } else if (f == ma_format_s24) {
        for (size_t i = 0; i < n; ++i) {
            float x = in[i] * 8388608.0f;
            if (dither) x += rnd01(rng) - rnd01(rng);
            const long v = std::clamp(std::lrintf(x), -8388608L, 8388607L);
            out[i * 3] = static_cast<unsigned char>(v & 0xFF);
            out[i * 3 + 1] = static_cast<unsigned char>((v >> 8) & 0xFF);
            out[i * 3 + 2] = static_cast<unsigned char>((v >> 16) & 0xFF);
        }
    } else {   // s32: el float solo tiene 24 bits de mantisa; sin dither
        auto* o = reinterpret_cast<int32_t*>(out);
        for (size_t i = 0; i < n; ++i) {
            const double x = static_cast<double>(in[i]) * 2147483648.0;
            o[i] = static_cast<int32_t>(std::clamp(std::llrint(x), -2147483648LL, 2147483647LL));
        }
    }
}

// Expuesto para pruebas (fmt = ma_format).
void powerbay_convert_out(const float* in, unsigned char* out, uint32_t frames, int fmt, bool dither, uint32_t& rng) {
    convert_out(in, out, frames, static_cast<ma_format>(fmt), dither, rng);
}

void powerbay_player::render_device(void* out, uint32_t frames) {
    const auto f = static_cast<ma_format>(out_fmt.load(std::memory_order_relaxed));
    if (f == ma_format_f32 || f == ma_format_unknown || scratch.empty()) { render(static_cast<float*>(out), frames); return; }
    const size_t bps = f == ma_format_s16 ? 2 : f == ma_format_s24 ? 3 : 4;
    const size_t cap = scratch.size() / powerbay::kChannels;
    auto* bytes = static_cast<unsigned char*>(out);
    for (uint32_t done = 0; done < frames;) {
        const uint32_t n = static_cast<uint32_t>(std::min<size_t>(frames - done, cap));
        render(scratch.data(), n);
        // Dither solo si la señal se modificó (DSP, volumen, remuestreo, ReplayGain); si no, salida exacta bit a bit.
        const bool modified = dsp.active() || tempo_ratio.load(std::memory_order_relaxed) != 1.0f || volume.load(std::memory_order_relaxed) != 1.0f || !exact_path.load(std::memory_order_relaxed);
        convert_out(scratch.data(), bytes + static_cast<size_t>(done) * powerbay::kChannels * bps, n, f, ocfg.dither && modified, rng_state);
        done += n;
    }
}

// ---- dispositivo ----
static int fmt_bits(ma_format f) { return f == ma_format_s16 ? 16 : f == ma_format_s24 ? 24 : f == ma_format_s32 ? 32 : f == ma_format_f32 ? 32 : 0; }

int powerbay_player::enumerate() {
    dev_names.clear(); dev_ids.clear();
    if (!ctx) return 0;
    ma_device_info* pb = nullptr; ma_uint32 pc = 0;
    if (ma_context_get_devices(ctx.get(), &pb, &pc, nullptr, nullptr) != MA_SUCCESS) return 0;
    for (ma_uint32 i = 0; i < pc; ++i) {
        dev_names.emplace_back(pb[i].name);
        dev_ids.emplace_back(reinterpret_cast<unsigned char*>(&pb[i].id), reinterpret_cast<unsigned char*>(&pb[i].id) + sizeof(ma_device_id));
    }
    return static_cast<int>(pc);
}

void powerbay_player::uninit_device() {
    if (!dev) return;
    ma_device_uninit(dev.get());
    dev.reset();
}

int powerbay_player::target_rate_for(int native) const {
    // Seguir la tasa del archivo solo tiene sentido en exclusivo (el mezclador de Windows ya remuestrea) o sin dispositivo.
    return (ocfg.follow && (ocfg.exclusive || !dev) && native > 0) ? native : rate.load();
}

bool powerbay_player::init_device(int want_rate, std::string& err) {
    uninit_device();
    const ma_device_id* id = nullptr;
    ma_device_id id_copy{};
    if (ocfg.index >= 0 && ocfg.index < static_cast<int>(dev_ids.size())) {
        std::memcpy(&id_copy, dev_ids[static_cast<size_t>(ocfg.index)].data(), sizeof id_copy);
        id = &id_copy;
    }
    ma_device_config cfg = ma_device_config_init(ma_device_type_playback);
    cfg.dataCallback = data_cb;
    cfg.pUserData = this;
    cfg.playback.pDeviceID = id;
    cfg.playback.channels = powerbay::kChannels;
    cfg.performanceProfile = ma_performance_profile_conservative;
    ma_result r = MA_ERROR;
    if (ocfg.exclusive) {
        // WASAPI exclusivo: se prueba (tasa, formato) hasta que el dispositivo los acepte tal cual (sin conversión interna de miniaudio).
        cfg.playback.shareMode = ma_share_mode_exclusive;
        const int rates[] = {want_rate, 48000, 44100, 96000};
        const ma_format fmts[] = {ma_format_s32, ma_format_s24, ma_format_s16, ma_format_f32};
        for (const int rt : rates) {
            if (rt <= 0) continue;
            for (const ma_format fm : fmts) {
                cfg.playback.format = fm; cfg.sampleRate = static_cast<ma_uint32>(rt);
                dev.reset(new ma_device{});
                r = ma_device_init(ctx.get(), &cfg, dev.get());
                if (r == MA_SUCCESS && (dev->playback.internalFormat != dev->playback.format || dev->playback.internalSampleRate != dev->sampleRate)) {
                    ma_device_uninit(dev.get()); r = MA_ERROR;   // miniaudio convertiría por dentro: no es bit-perfect
                }
                if (r == MA_SUCCESS) goto opened;
                dev.reset();
            }
            if (rt == want_rate && want_rate > 0) err = "el dispositivo no admite la tasa del archivo en exclusivo; se usa otra";
        }
        err = "no se pudo abrir el dispositivo en modo exclusivo; se usa el modo compartido";
        ocfg.exclusive = false;
    }
    cfg.playback.shareMode = ma_share_mode_shared; cfg.playback.format = ma_format_f32; cfg.sampleRate = 0;
    dev.reset(new ma_device{});
    r = ma_device_init(ctx.get(), &cfg, dev.get());
opened:
    if (r != MA_SUCCESS) { dev.reset(); err = "no se pudo abrir el dispositivo de salida"; return false; }
    const auto f = dev->playback.format;
    out_fmt.store(static_cast<int>(f));
    out_bits.store(fmt_bits(f));
    exclusive_on.store(dev->playback.shareMode == ma_share_mode_exclusive);
    rate.store(static_cast<int>(dev->sampleRate));
    scratch.assign(static_cast<size_t>(16384) * powerbay::kChannels, 0.f);
    dsp.set_rate(static_cast<double>(dev->sampleRate));
    tempo.set_rate(static_cast<double>(dev->sampleRate)); tempo_dirty = true;
    if (ma_device_start(dev.get()) != MA_SUCCESS) { uninit_device(); err = "no se pudo iniciar el dispositivo de salida"; return false; }
    return true;
}

powerbay_player::powerbay_player(bool with_device) {
    if (!with_device) return;
    ctx.reset(new ma_context{});
    const ma_backend backends[] = {ma_backend_wasapi};
    if (ma_context_init(backends, 1, nullptr, ctx.get()) != MA_SUCCESS) { ctx.reset(); throw std::runtime_error("no se pudo iniciar el sistema de audio"); }
    enumerate();
    std::string err;
    if (!init_device(0, err)) { ma_context_uninit(ctx.get()); ctx.reset(); throw std::runtime_error(err); }
}

powerbay_player::~powerbay_player() {
    stop_decode_thread();
    uninit_device();
    if (ctx) ma_context_uninit(ctx.get());
}

void powerbay_player::stop_decode_thread() {
    quit.store(true);
    if (th.joinable()) th.join();
    quit.store(false);
}

// Espera a que el callback corra de nuevo: tras esto, ya vio hold=true y no toca el ring. Sin dispositivo no hace falta.
void powerbay_player::wait_callback_ack() {
    if (!dev) return;
    const uint32_t c0 = cb_count.load(std::memory_order_acquire);
    const auto t0 = std::chrono::steady_clock::now();
    while (cb_count.load(std::memory_order_acquire) == c0 && std::chrono::steady_clock::now() - t0 < 250ms)
        std::this_thread::sleep_for(1ms);
}

static PowerBaySeg make_seg(uint64_t start, int serial, int64_t base_ms, const powerbay::Decoder& d, const char* path, int64_t rs, int64_t re, const RgInfo& rg) {
    return PowerBaySeg{start, serial, base_ms, d.duration_ms(), path, rs, re, rg};
}

// Ganancia lineal de ReplayGain para una pista según el modo actual.
float powerbay_player::gain_for(const RgInfo& rg) const {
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
void powerbay_player::trim_segs() {
    const uint64_t c = consumed_total.load(std::memory_order_acquire);
    while (segs.size() > 4 && segs[1].start <= c) segs.pop_front();
}

void powerbay_player::decode_loop() {
    std::vector<float> tmp(4096 * powerbay::kChannels), tmpb(4096 * powerbay::kChannels);
    struct Fade { std::unique_ptr<powerbay::Decoder> b; RgInfo rg; int64_t total = 0, done = 0; } fade;
    bool fading = false;
    constexpr double kHalfPi = 1.57079632679489661923;

    auto write_scaled = [&](float* buf, int n, float g) {
        if (g != 1.0f) for (int i = 0; i < n * powerbay::kChannels; ++i) buf[i] *= g;
        ring.write(buf, static_cast<size_t>(n));
        written_total.fetch_add(static_cast<uint64_t>(n), std::memory_order_release);
    };

    // Decoder::read puede devolver menos de lo pedido; el mezclador necesita bloques completos (salvo fin de pista).
    auto read_full = [](powerbay::Decoder& d, float* out, int n) {
        int got = 0;
        while (got < n) {
            const int r = d.read(out + got * powerbay::kChannels, n - got);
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
                const PowerBaySeg tgt = seek_target;
                if (dec_serial != tgt.serial) {   // el decoder ya avanzó a otra pista: reabrir la que se oye
                    std::string e;
                    if (auto nd = powerbay::Decoder::open(tgt.path.c_str(), e, tgt.rstart, tgt.rend, rate.load())) {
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
                PowerBaySeg s = tgt; s.start = 0; s.base_ms = seek_ms_req;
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
            std::fill(tmp.begin() + na * powerbay::kChannels, tmp.begin() + n * powerbay::kChannels, 0.f);
            std::fill(tmpb.begin() + nb * powerbay::kChannels, tmpb.begin() + n * powerbay::kChannels, 0.f);
            const float ga = gain_for(cur_rg), gb = gain_for(fade.rg);
            for (int i = 0; i < n; ++i) {
                const double t = (static_cast<double>(fade.done + i) + 0.5) / static_cast<double>(fade.total);
                const float wa = static_cast<float>(std::cos(t * kHalfPi)) * ga, wb = static_cast<float>(std::sin(t * kHalfPi)) * gb;
                for (int c = 0; c < powerbay::kChannels; ++c) tmp[i * 2 + c] = tmp[i * 2 + c] * wa + tmpb[i * 2 + c] * wb;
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
        const int64_t xf = xfade_ms.load(std::memory_order_relaxed) * rate.load() / 1000;
        if (xf > 0) {   // ¿toca empezar el crossfade? Se arranca justo cuando faltan F frames para el final de A.
            std::unique_lock lk(mu);
            if (next_dec) {
                const int64_t rem = dec->remaining_frames();
                const int64_t F = std::min<int64_t>(xf, next_dec->duration_ms() * rate.load() / 1000 / 2);
                if (rem >= 0 && F >= 480) {
                    if (rem <= F) {
                        fade.b = std::move(next_dec);
                        fade.rg = next_seg.rg;
                        fade.total = std::max<int64_t>(rem, 1);
                        fade.done = 0;
                        PowerBaySeg s = make_seg(written_total.load() + static_cast<uint64_t>(fade.total / 2), next_serial,
                                              fade.total / 2 * 1000 / rate.load(), *fade.b, next_seg.path.c_str(), next_seg.rstart, next_seg.rend, next_seg.rg);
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

// Con el hilo de decode parado y el consumidor en hold: instala 'nd' como decoder actual y arranca el hilo.
void powerbay_player::install(std::unique_ptr<powerbay::Decoder> nd, int serial, const std::string& path, int64_t rs, int64_t re, const RgInfo& rg, int64_t base_ms) {
    {
        std::lock_guard lk(mu);
        dec = std::move(nd);
        next_dec.reset();
        dec_serial = serial;
        cur_rg = rg;
        segs.clear();
        segs.push_back(make_seg(0, serial, base_ms, *dec, path.c_str(), rs, re, rg));
        seek_pending = false;
    }
    exact_path.store(dec->native_rate() == dec->out_rate() && rg_mode.load() == 0);
    ring.reset();
    written_total.store(0);
    consumed_total.store(0);
    eof.store(false);
    ended.store(false);
    opened.store(true);
    hold.store(false, std::memory_order_release);
    th = std::thread([this] { decode_loop(); });
}

int powerbay_player::open(const char* utf8_path, int64_t start_ms, int64_t end_ms, const RgInfo& rg, std::string& err) {
    auto nd = powerbay::Decoder::open(utf8_path, err, start_ms, end_ms, rate.load());
    if (!nd) return POWERBAY_E_OPEN;
    playing.store(false);
    hold.store(true, std::memory_order_release);
    wait_callback_ack();
    stop_decode_thread();
    if (const int target = target_rate_for(nd->native_rate()); target != rate.load()) {   // seguir la tasa del archivo
        if (dev) { std::string e2; if (!init_device(target, e2)) err = e2; else if (!e2.empty()) err = e2; }
        else { rate.store(target); dsp.set_rate(target); tempo.set_rate(target); tempo_dirty = true; }
        nd = powerbay::Decoder::open(utf8_path, err, start_ms, end_ms, rate.load());
        if (!nd) return POWERBAY_E_OPEN;
    }
    install(std::move(nd), ++serial_counter, utf8_path, start_ms, end_ms, rg, 0);
    return dec_serial;
}

int powerbay_player::set_next(const char* utf8_path, int64_t start_ms, int64_t end_ms, const RgInfo& rg, std::string& err) {
    if (!opened.load()) return POWERBAY_E_ARG;
    auto nd = powerbay::Decoder::open(utf8_path, err, start_ms, end_ms, rate.load());
    if (!nd) return POWERBAY_E_OPEN;
    if (target_rate_for(nd->native_rate()) != rate.load()) {   // otra tasa: hay que reconfigurar el dispositivo, no se puede encadenar sin hueco
        err = "la pista siguiente usa otra tasa de muestreo";
        return POWERBAY_E_RATE;
    }
    std::lock_guard lk(mu);
    next_dec = std::move(nd);
    next_serial = ++serial_counter;
    next_seg = PowerBaySeg{0, next_serial, 0, next_dec->duration_ms(), utf8_path, start_ms, end_ms, rg};
    return next_serial;
}

// Cambia dispositivo/modo/opciones y retoma la pista actual en la misma posición.
int powerbay_player::set_output(int index, bool exclusive, bool follow, bool dither, std::string& err) {
    ocfg.index = index; ocfg.exclusive = exclusive; ocfg.follow = follow; ocfg.dither = dither;
    if (!ctx) return POWERBAY_OK;   // sin dispositivo: solo se guarda
    const bool was_playing = playing.load();
    int serial = 0; int64_t pos = 0, dur = 0;
    const bool had = opened.load() && !ended.load() && position(serial, pos, dur);   // pista ya terminada: no se reabre
    PowerBaySeg cur{};
    if (had) {
        std::lock_guard lk(mu);
        const uint64_t c = consumed_total.load(std::memory_order_acquire);
        size_t i = 0;
        while (i + 1 < segs.size() && segs[i + 1].start <= c) ++i;
        cur = segs[i];
    }
    playing.store(false);
    hold.store(true, std::memory_order_release);
    wait_callback_ack();
    stop_decode_thread();
    int want = 0;
    if (had && follow && exclusive) { std::string e; if (auto probe = powerbay::Decoder::open(cur.path.c_str(), e, cur.rstart, cur.rend, rate.load())) want = probe->native_rate(); }
    std::string e;
    enumerate();
    if (!init_device(want, e)) { err = e; ocfg.exclusive = false; if (!init_device(0, e)) { err = e; return POWERBAY_E_DEVICE; } }
    if (!e.empty()) err = e;
    if (had) {
        std::string e2;
        auto nd = powerbay::Decoder::open(cur.path.c_str(), e2, cur.rstart, cur.rend, rate.load());
        if (!nd) { err = e2; return POWERBAY_E_OPEN; }
        nd->seek_ms(pos);
        install(std::move(nd), cur.serial, cur.path, cur.rstart, cur.rend, cur.rg, pos);
        playing.store(was_playing);
    }
    return POWERBAY_OK;
}

void powerbay_player::clear_next() {
    std::lock_guard lk(mu);
    next_dec.reset();
}

bool powerbay_player::position(int& serial, int64_t& pos_ms, int64_t& dur_ms) const {
    std::lock_guard lk(mu);
    if (segs.empty()) return false;
    const uint64_t c = consumed_total.load(std::memory_order_acquire);
    size_t i = 0;
    while (i + 1 < segs.size() && segs[i + 1].start <= c) ++i;
    auto& s = segs[i];
    serial = s.serial;
    pos_ms = s.base_ms + static_cast<int64_t>((c - s.start) * 1000 / static_cast<uint64_t>(rate.load()));
    dur_ms = s.dur_ms;
    return true;
}

int powerbay_player::seek(int64_t ms) {
    if (!opened.load()) return POWERBAY_E_ARG;
    int serial; int64_t pos, dur;
    if (!position(serial, pos, dur)) return POWERBAY_E_ARG;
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
    return POWERBAY_OK;
}

// ---- API C ----
extern "C" {

static_assert(sizeof(powerbay_band) == sizeof(powerbay::Band), "powerbay_band debe espejar powerbay::Band");
static_assert(POWERBAY_MAX_BANDS == powerbay::kMaxBands, "POWERBAY_MAX_BANDS");

int powerbay_set_eq(powerbay_player* p, int enabled, float preamp_db, const powerbay_band* bands, int n) {
    if (!p || n < 0 || n > POWERBAY_MAX_BANDS || (n > 0 && !bands)) return POWERBAY_E_ARG;
    std::lock_guard lk(p->pmu);
    p->params.eq_on = enabled != 0;
    p->params.preamp_db = preamp_db;
    p->params.nbands = n;
    if (n) std::memcpy(p->params.bands, bands, sizeof(powerbay_band) * static_cast<size_t>(n));
    p->dsp.set(p->params);
    return POWERBAY_OK;
}
int powerbay_set_replaygain(powerbay_player* p, int mode, float preamp_db, float fallback_db, int prevent_clip) {
    if (!p || mode < 0 || mode > 2) return POWERBAY_E_ARG;
    p->rg_mode.store(mode); p->rg_preamp.store(preamp_db); p->rg_fallback.store(fallback_db); p->rg_clip.store(prevent_clip != 0);
    return POWERBAY_OK;
}
int powerbay_output_count(powerbay_player* p) { return p ? p->enumerate() : 0; }
int powerbay_output_name(powerbay_player* p, int i, char* buf, int cap) {
    if (!p || !buf || cap <= 0 || i < 0 || i >= static_cast<int>(p->dev_names.size())) return POWERBAY_E_ARG;
    std::snprintf(buf, static_cast<size_t>(cap), "%s", p->dev_names[static_cast<size_t>(i)].c_str());
    return POWERBAY_OK;
}
int powerbay_set_output(powerbay_player* p, int index, int exclusive, int follow_rate, int dither) {
    if (!p) return POWERBAY_E_ARG;
    p->last_error.clear();
    try { return p->set_output(index, exclusive != 0, follow_rate != 0, dither != 0, p->last_error); }
    catch (...) { return POWERBAY_E_DEVICE; }
}
int powerbay_output_state(const powerbay_player* p, int* rate, int* bits, int* exclusive) {
    if (!p || !rate || !bits || !exclusive) return POWERBAY_E_ARG;
    *rate = p->rate.load(); *bits = p->out_bits.load(); *exclusive = p->exclusive_on.load() ? 1 : 0;
    return POWERBAY_OK;
}
int powerbay_waveform(const char* path, int64_t start_ms, int64_t end_ms, int buckets, float* out) {
    if (!path || !out || buckets < 1 || buckets > 100000) return POWERBAY_E_ARG;
    try {
        std::string err;
        auto d = powerbay::Decoder::open(path, err, start_ms, end_ms);
        if (!d) return POWERBAY_E_OPEN;
        if (d->native_rate() != powerbay::kRate) {   // evita remuestrear: solo importa la envolvente
            const int nr = d->native_rate();
            d = powerbay::Decoder::open(path, err, start_ms, end_ms, nr);
            if (!d) return POWERBAY_E_OPEN;
        }
        const int rate = d->out_rate();
        const int64_t total = std::max<int64_t>(1, d->duration_ms() * rate / 1000);
        const int64_t per = std::max<int64_t>(1, (total + buckets - 1) / buckets);
        std::fill(out, out + buckets, 0.f);
        std::vector<float> buf(4096 * powerbay::kChannels);
        int64_t at = 0;
        for (;;) {
            const int n = d->read(buf.data(), 4096);
            if (n <= 0) break;
            for (int i = 0; i < n; ++i, ++at) {
                const int64_t b = std::min<int64_t>(at / per, buckets - 1);
                const float m = std::max(std::fabs(buf[static_cast<size_t>(i) * 2]), std::fabs(buf[static_cast<size_t>(i) * 2 + 1]));
                if (m > out[b]) out[b] = m;
            }
        }
        return buckets;
    } catch (...) { return POWERBAY_E_OPEN; }
}
int powerbay_pcm_tap(powerbay_player* p, float* stereo, int frames) { return p && stereo ? p->pcm_tap(stereo, frames) : POWERBAY_E_ARG; }
int powerbay_spectrum(powerbay_player* p, float* db, int bands) { return p && db ? p->spectrum(db, bands) : POWERBAY_E_ARG; }
int powerbay_set_crossfade(powerbay_player* p, int ms) {
    if (!p || ms < 0 || ms > 30000) return POWERBAY_E_ARG;
    p->xfade_ms.store(ms);
    return POWERBAY_OK;
}
int powerbay_set_tone(powerbay_player* p, int enabled, float bass_db, float treble_db) {
    if (!p) return POWERBAY_E_ARG;
    std::lock_guard lk(p->pmu);
    p->params.tone_on = enabled != 0; p->params.bass_db = bass_db; p->params.treble_db = treble_db;
    p->dsp.set(p->params);
    return POWERBAY_OK;
}
int powerbay_set_limiter(powerbay_player* p, int enabled, float ceiling_db) {
    if (!p) return POWERBAY_E_ARG;
    std::lock_guard lk(p->pmu);
    p->params.limiter_on = enabled != 0; p->params.ceiling_db = ceiling_db;
    p->dsp.set(p->params);
    return POWERBAY_OK;
}
int powerbay_set_space(powerbay_player* p, float balance, float expand, int mono) {
    if (!p || !(balance >= -1.f && balance <= 1.f) || !(expand >= 0.f && expand <= 1.f)) return POWERBAY_E_ARG;
    std::lock_guard lk(p->pmu);
    p->params.balance = balance; p->params.expand = expand; p->params.mono = mono != 0;
    p->dsp.set(p->params);
    return POWERBAY_OK;
}
int powerbay_set_reverb(powerbay_player* p, int enabled, const powerbay_reverb* r) {
    if (!p || (enabled && !r)) return POWERBAY_E_ARG;
    std::lock_guard lk(p->pmu);
    p->params.rev_on = enabled != 0;
    if (r) {
        auto c = [](float v) { return v >= 0.f && v <= 1.f ? v : (v > 1.f ? 1.f : 0.f); };
        auto& q = p->params.rev;
        q.damp = c(r->damp); q.filter = c(r->filter); q.fade = c(r->fade); q.pre_mix = c(r->pre_delay_mix); q.size = c(r->size); q.mix = c(r->mix);
        q.pre_ms = r->pre_delay_ms >= 0.f && r->pre_delay_ms <= 100.f ? r->pre_delay_ms : (r->pre_delay_ms > 100.f ? 100.f : 0.f);
    }
    p->dsp.set(p->params);
    return POWERBAY_OK;
}
void powerbay_set_http_headers(const char* h) { powerbay::Decoder::set_http_headers(h ? h : ""); }
int powerbay_set_tempo(powerbay_player* p, float ratio) {
    if (!p || !(ratio >= 0.5f && ratio <= 2.0f)) return POWERBAY_E_ARG;
    p->tempo_ratio.store(ratio);
    return POWERBAY_OK;
}
int powerbay_eq_response(float preamp_db, const powerbay_band* bands, int n, int sample_rate, const float* freqs, int count, float* out_db) {
    if (n < 0 || n > POWERBAY_MAX_BANDS || (n > 0 && !bands) || sample_rate < 8000 || count < 0 || (count > 0 && (!freqs || !out_db))) return POWERBAY_E_ARG;
    powerbay::eq_response(preamp_db, reinterpret_cast<const powerbay::Band*>(bands), n, sample_rate, freqs, count, out_db);
    return POWERBAY_OK;
}


int powerbay_abi_version(void) { return POWERBAY_ABI_VERSION; }
int powerbay_version(void) { return POWERBAY_VER_MAJOR * 10000 + POWERBAY_VER_MINOR * 100 + POWERBAY_VER_PATCH; }
int powerbay_pointer_bits(void) { return static_cast<int>(sizeof(void*) * 8); }

int powerbay_player_create(powerbay_player** out) {
    if (!out) return POWERBAY_E_ARG;
    try {
        *out = new powerbay_player(true);
        return POWERBAY_OK;
    } catch (...) {
        *out = nullptr;
        return POWERBAY_E_DEVICE;
    }
}
void powerbay_player_destroy(powerbay_player* p) { delete p; }

static RgInfo to_rg(const powerbay_rg* r) {
    RgInfo o;
    if (r) { o.present = true; o.tg = r->track_gain_db; o.tp = r->track_peak; o.ag = r->album_gain_db; o.ap = r->album_peak; }
    return o;
}

int powerbay_open(powerbay_player* p, const char* utf8_path, int64_t start_ms, int64_t end_ms, const powerbay_rg* rg) {
    if (!p || !utf8_path) return POWERBAY_E_ARG;
    try { return p->open(utf8_path, start_ms, end_ms, to_rg(rg), p->last_error); }
    catch (...) { return POWERBAY_E_DEVICE; }
}
int powerbay_set_next(powerbay_player* p, const char* utf8_path, int64_t start_ms, int64_t end_ms, const powerbay_rg* rg) {
    if (!p || !utf8_path) return POWERBAY_E_ARG;
    try { return p->set_next(utf8_path, start_ms, end_ms, to_rg(rg), p->last_error); }
    catch (...) { return POWERBAY_E_DEVICE; }
}
void powerbay_clear_next(powerbay_player* p) { if (p) p->clear_next(); }
int powerbay_play(powerbay_player* p) {
    if (!p || !p->opened.load()) return POWERBAY_E_ARG;
    p->playing.store(true, std::memory_order_release);
    return POWERBAY_OK;
}
int powerbay_pause(powerbay_player* p) {
    if (!p) return POWERBAY_E_ARG;
    p->playing.store(false, std::memory_order_release);
    return POWERBAY_OK;
}
int powerbay_seek(powerbay_player* p, int64_t ms) { return p ? p->seek(ms) : POWERBAY_E_ARG; }
int powerbay_position(const powerbay_player* p, int* serial, int64_t* pos_ms, int64_t* dur_ms) {
    if (!p || !serial || !pos_ms || !dur_ms) return POWERBAY_E_ARG;
    return p->position(*serial, *pos_ms, *dur_ms) ? POWERBAY_OK : POWERBAY_E_ARG;
}
int powerbay_state(const powerbay_player* p) {
    if (!p || !p->opened.load()) return POWERBAY_STATE_IDLE;
    if (p->ended.load()) return POWERBAY_STATE_ENDED;
    return p->playing.load() ? POWERBAY_STATE_PLAYING : POWERBAY_STATE_PAUSED;
}
int powerbay_set_volume(powerbay_player* p, float v) {
    if (!p || v < 0.f || v > 2.f) return POWERBAY_E_ARG;
    p->volume.store(v);
    return POWERBAY_OK;
}
const char* powerbay_last_error(const powerbay_player* p) { return p ? p->last_error.c_str() : ""; }

}  // extern "C"
