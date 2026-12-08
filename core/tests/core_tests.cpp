// Tests del core sin framework (ponytail: migrar a Catch2 en F4). Sin dispositivo de audio.
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include <atomic>
#include <chrono>
#include <filesystem>
#include <iostream>
#include <thread>

#include "decoder.h"
#include "dsp.h"
#include "player.h"
#include "ring.h"
#include "tempo.h"
#include "powerbay.h"

#define CHECK(c) do { if (!(c)) { std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #c); return 1; } } while (0)

static int test_ring() {
    powerbay::Ring r(8);
    float in[24], out[24];
    for (int i = 0; i < 24; ++i) in[i] = static_cast<float>(i);
    CHECK(r.write(in, 12) == 8);          // capacidad 8 frames
    CHECK(r.read(out, 5) == 5 && out[9] == 9.f);
    CHECK(r.write(in + 16, 4) == 4);      // envuelve
    CHECK(r.read(out, 7) == 7 && out[0] == 10.f && out[6] == 16.f);
    return 0;
}

static int test_decode(const char* path) {
    std::string err;
    auto d = powerbay::Decoder::open(path, err);
    CHECK(d != nullptr);
    const int64_t dur = d->duration_ms();
    CHECK(dur > 1000);

    std::vector<float> buf(4096 * 2);
    int64_t frames = 0;
    float peak = 0.f;
    for (;;) {
        int n = d->read(buf.data(), 4096);
        CHECK(n >= 0);
        if (n == 0) break;
        frames += n;
        for (int i = 0; i < n * 2; ++i) peak = std::fmax(peak, std::fabs(buf[i]));
    }
    const double decoded_ms = frames * 1000.0 / powerbay::kRate;
    std::printf("decode: dur=%lld ms, decoded=%.0f ms, peak=%.3f\n", (long long)dur, decoded_ms, peak);
    CHECK(std::fabs(decoded_ms - dur) < dur * 0.01 + 50);  // dentro de 1%
    CHECK(peak > 0.01f && peak <= 1.0001f);

    // seek exacto: tras seek a T, los frames restantes deben ser (dur - T) ± 15 ms
    const int64_t T = dur / 2;
    CHECK(d->seek_ms(T));
    int64_t rest = 0;
    for (;;) {
        int n = d->read(buf.data(), 4096);
        CHECK(n >= 0);
        if (n == 0) break;
        rest += n;
    }
    const double rest_ms = rest * 1000.0 / powerbay::kRate;
    std::printf("seek: T=%lld, resto=%.1f ms, esperado=%lld ms\n", (long long)T, rest_ms, (long long)(dur - T));
    CHECK(std::fabs(rest_ms - (dur - T)) < 15.0);
    return 0;
}

// Renderiza el motor sin dispositivo hasta que termina; devuelve el PCM y los serials vistos en cada bloque.
static bool render_all(powerbay_player& p, std::vector<float>& pcm, std::vector<int>& serials, std::vector<uint64_t>* at = nullptr) {
    p.playing.store(true);
    const auto t0 = std::chrono::steady_clock::now();
    std::vector<float> blk(512 * powerbay::kChannels);
    while (!p.ended.load()) {
        if (std::chrono::steady_clock::now() - t0 > std::chrono::seconds(30)) return false;
        const uint64_t before = p.consumed_total.load();
        p.render(blk.data(), 512);
        const size_t n = static_cast<size_t>(p.consumed_total.load() - before);
        pcm.insert(pcm.end(), blk.begin(), blk.begin() + n * powerbay::kChannels);
        int s; int64_t pos, dur;
        if (n && p.position(s, pos, dur) && (serials.empty() || serials.back() != s)) { serials.push_back(s); if (at) at->push_back(p.consumed_total.load()); }
        if (!n) std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    return true;
}

// WAV float32 estéreo 48 kHz: sin resampleo, así la costura gapless debe ser bit-exacta.
static bool write_wav48(const std::string& path, const std::vector<float>& pcm, uint32_t rate = 48000) {
    FILE* f = std::fopen(path.c_str(), "wb");
    if (!f) return false;
    const uint32_t data = static_cast<uint32_t>(pcm.size() * 4), riff = 36 + data, fmtlen = 16, byterate = rate * 8;
    const uint16_t tag = 3, ch = 2, align = 8, bits = 32;
    std::fwrite("RIFF", 1, 4, f); std::fwrite(&riff, 4, 1, f); std::fwrite("WAVEfmt ", 1, 8, f);
    std::fwrite(&fmtlen, 4, 1, f); std::fwrite(&tag, 2, 1, f); std::fwrite(&ch, 2, 1, f);
    std::fwrite(&rate, 4, 1, f); std::fwrite(&byterate, 4, 1, f); std::fwrite(&align, 2, 1, f); std::fwrite(&bits, 2, 1, f);
    std::fwrite("data", 1, 4, f); std::fwrite(&data, 4, 1, f); std::fwrite(pcm.data(), 4, pcm.size(), f);
    return std::fclose(f) == 0;
}

static std::vector<float> decode_all(const std::string& path, int64_t start_ms = 0, int64_t end_ms = -1, int out_rate = powerbay::kRate) {
    std::string err;
    std::vector<float> out, tmp(4096 * 2);
    auto d = powerbay::Decoder::open(path.c_str(), err, start_ms, end_ms, out_rate);
    if (!d) return out;
    for (int n; (n = d->read(tmp.data(), 4096)) > 0;) out.insert(out.end(), tmp.begin(), tmp.begin() + n * 2);
    return out;
}

// Gapless: dos tramos consecutivos del mismo archivo deben sonar igual que un solo decode, sin huecos.
static int test_gapless(const char* src) {
    const std::string wav = (std::filesystem::temp_directory_path() / "powerbay_gapless_test.wav").string();
    CHECK(write_wav48(wav, decode_all(src)));
    const std::vector<float> full = decode_all(wav);
    CHECK(full.size() > 48000 * 2 * 2);
    const int64_t dur = static_cast<int64_t>(full.size() / 2 * 1000 / powerbay::kRate);
    const int64_t T = (dur / 2) / 10 * 10;

    std::string err;
    powerbay_player p(false);
    const int s1 = p.open(wav.c_str(), 0, T, RgInfo{}, err);
    CHECK(s1 > 0);
    const int s2 = p.set_next(wav.c_str(), T, -1, RgInfo{}, err);
    CHECK(s2 > s1);
    std::vector<float> got; std::vector<int> serials;
    CHECK(render_all(p, got, serials));
    CHECK(serials.size() == 2 && serials[0] == s1 && serials[1] == s2);

    std::cout << "gapless: T=" << T << " frames full=" << full.size() / 2 << " got=" << got.size() / 2 << std::endl;
    CHECK(got.size() == full.size());   // ni huecos ni solapamiento
    size_t bad = 0;
    for (size_t i = 0; i < full.size(); ++i) bad += full[i] != got[i];
    std::cout << "gapless: muestras distintas = " << bad << std::endl;
    CHECK(bad == 0);

    // segundo tramo con serial/posición correctos: después de render, la posición cae en s2 (ya consumido todo)
    std::remove(wav.c_str());
    return 0;
}


// ---- DSP ----
static std::vector<float> sine(double f, size_t frames, double amp = 0.5) {
    std::vector<float> v(frames * 2);
    for (size_t i = 0; i < frames; ++i) v[i * 2] = v[i * 2 + 1] = static_cast<float>(amp * std::sin(2 * 3.14159265358979323846 * f * i / powerbay::kRate));
    return v;
}
static double rms_db(const std::vector<float>& v, size_t from, size_t to) {   // canal izquierdo
    double s = 0; for (size_t i = from; i < to; ++i) s += double(v[i * 2]) * v[i * 2];
    return 10 * std::log10(s / double(to - from) + 1e-30);
}

static int test_eq_response() {
    using namespace powerbay;
    const float f1k = 1000.f, f20 = 20.f, f20k = 20000.f, f100 = 100.f;
    float out;
    Band peak{kPeak, 1000.f, 1.f, 6.f};
    eq_response(0.f, &peak, 1, kRate, &f1k, 1, &out);
    CHECK(std::fabs(out - 6.0f) < 0.01f);                      // el centro de un peak vale exactamente su ganancia
    eq_response(0.f, &peak, 1, kRate, &f20, 1, &out);
    CHECK(std::fabs(out) < 0.05f);                             // lejos del centro no hace nada
    Band low{kLowShelf, 200.f, 0.707f, 8.f};
    eq_response(0.f, &low, 1, kRate, &f20, 1, &out);
    CHECK(std::fabs(out - 8.0f) < 0.05f);                      // shelf bajo: ganancia plena en graves
    eq_response(0.f, &low, 1, kRate, &f20k, 1, &out);
    CHECK(std::fabs(out) < 0.05f);
    Band high{kHighShelf, 4000.f, 0.707f, -5.f};
    eq_response(0.f, &high, 1, kRate, &f20k, 1, &out);
    CHECK(std::fabs(out + 5.0f) < 0.1f);
    eq_response(0.f, &high, 1, kRate, &f100, 1, &out);
    CHECK(std::fabs(out) < 0.05f);
    eq_response(-3.f, nullptr, 0, kRate, &f1k, 1, &out);       // sin bandas: solo el preamp
    CHECK(std::fabs(out + 3.0f) < 1e-4f);
    // aditividad: dos peaks lejanos suman
    Band two[2] = {{kPeak, 100.f, 2.f, 4.f}, {kPeak, 5000.f, 2.f, -3.f}};
    float a, b;
    const float fa = 100.f, fb = 5000.f;
    eq_response(0.f, two, 2, kRate, &fa, 1, &a); eq_response(0.f, two, 2, kRate, &fb, 1, &b);
    CHECK(std::fabs(a - 4.0f) < 0.05f && std::fabs(b + 3.0f) < 0.05f);
    std::puts("eq_response: ok (peak/shelves/preamp, centro = ganancia)");
    return 0;
}

static int test_eq_time_domain() {
    using namespace powerbay;
    // El filtro real (biquad en el hilo de audio) debe coincidir con la respuesta calculada: ±0.1 dB.
    DspParams p; p.eq_on = true; p.preamp_db = -2.f; p.nbands = 3;
    p.bands[0] = {kLowShelf, 120.f, 0.707f, 5.f};
    p.bands[1] = {kPeak, 1500.f, 1.4f, -6.f};
    p.bands[2] = {kHighShelf, 8000.f, 0.707f, 4.f};
    double worst = 0;
    for (double f : {60.0, 250.0, 1000.0, 1500.0, 3000.0, 9000.0, 15000.0}) {
        Dsp dsp(kRate); dsp.set(p);
        auto x = sine(f, kRate * 2);
        dsp.process(x.data(), x.size() / 2);
        const float ff = static_cast<float>(f); float expect;
        eq_response(p.preamp_db, p.bands, p.nbands, kRate, &ff, 1, &expect);
        const double got = rms_db(x, kRate, kRate * 2) - rms_db(sine(f, kRate * 2), kRate, kRate * 2);
        worst = std::fmax(worst, std::fabs(got - expect));
    }
    std::printf("eq tiempo vs respuesta: peor desvío %.4f dB\n", worst);
    CHECK(worst < 0.1);
    // bypass: eq_on=false deja la señal intacta bit a bit
    Dsp dsp(kRate); DspParams off = p; off.eq_on = false; dsp.set(off);
    auto x = sine(440, 4800), y = x; dsp.process(y.data(), y.size() / 2);
    CHECK(x == y);
    return 0;
}

static int test_limiter() {
    using namespace powerbay;
    DspParams p; p.limiter_on = true; p.ceiling_db = -1.f;
    const double ceil = std::pow(10.0, -1.0 / 20);
    Dsp dsp(kRate); dsp.set(p);
    // Señal fuerte (pico 2.0) con una ráfaga: nada puede superar el techo.
    auto x = sine(200, kRate, 0.2);
    for (size_t i = 20000; i < 30000; ++i) { x[i * 2] *= 10.f; x[i * 2 + 1] *= 10.f; }   // pico 2.0
    for (size_t off = 0; off < x.size() / 2; off += 480) dsp.process(x.data() + off * 2, std::min<size_t>(480, x.size() / 2 - off));
    float peak = 0; for (float s : x) peak = std::fmax(peak, std::fabs(s));
    std::printf("limiter: pico de salida %.5f (techo %.5f)\n", peak, ceil);
    CHECK(peak <= ceil + 1e-6);
    // Señal bajo el techo: pasa sin cambios (solo retardada Dsp::kLookahead frames).
    Dsp d2(kRate); d2.set(p);
    auto q = sine(300, 9600, 0.3), r = q;
    d2.process(r.data(), r.size() / 2);
    double maxd = 0;
    for (size_t i = Dsp::kLookahead; i < 9600; ++i) maxd = std::fmax(maxd, std::fabs(r[i * 2] - q[(i - Dsp::kLookahead) * 2]));
    CHECK(maxd < 1e-5);
    return 0;
}

static int test_dsp_param_race() {   // set() desde otro hilo mientras se procesa: sin crash y salida finita
    using namespace powerbay;
    Dsp dsp(kRate);
    std::atomic<bool> stop{false};
    std::thread w([&] { int i = 0; while (!stop) { DspParams p; p.eq_on = true; p.nbands = 1 + i % 8; for (int b = 0; b < p.nbands; ++b) p.bands[b] = {kPeak, 100.f * (b + 1), 1.f, float(i % 7) - 3.f}; p.limiter_on = i % 2; dsp.set(p); ++i; } });
    auto x = sine(440, 480);
    bool ok = true;
    for (int k = 0; k < 4000; ++k) {
        auto y = x; dsp.process(y.data(), 480);
        for (float s : y) if (!std::isfinite(s) || std::fabs(s) > 20.f) ok = false;
    }
    stop = true; w.join();
    CHECK(ok);
    return 0;
}

// ---- ReplayGain y crossfade (archivos WAV sintéticos de valor constante) ----
static std::string const_wav(const char* name, float v, double seconds) {
    const std::string path = (std::filesystem::temp_directory_path() / name).string();
    std::vector<float> pcm(static_cast<size_t>(seconds * powerbay::kRate) * 2, v);
    write_wav48(path, pcm);
    return path;
}

static int test_replaygain() {
    std::string err;
    const std::string f = const_wav("powerbay_rg_test.wav", 0.5f, 1.0);
    auto run = [&](int mode, float pre, float fb, bool clip, const powerbay_rg* rg, std::vector<float>& out) {
        powerbay_player p(false);
        out.clear();
        powerbay_set_replaygain(&p, mode, pre, fb, clip);
        RgInfo info; if (rg) { info.present = true; info.tg = rg->track_gain_db; info.tp = rg->track_peak; info.ag = rg->album_gain_db; info.ap = rg->album_peak; }
        if (p.open(f.c_str(), 0, -1, info, err) <= 0) return false;
        std::vector<int> s;
        return render_all(p, out, s);
    };
    const float nan = std::nanf("");
    std::vector<float> o;
    powerbay_rg r{-6.0206f, 0.5f, -12.0412f, 0.5f};
    CHECK(run(0, 0, 0, true, &r, o) && std::fabs(o[1000] - 0.5f) < 1e-6f);           // apagado: intacto
    CHECK(run(1, 0, 0, true, &r, o) && std::fabs(o[1000] - 0.25f) < 1e-4f);          // pista: -6 dB
    CHECK(run(2, 0, 0, true, &r, o) && std::fabs(o[1000] - 0.125f) < 1e-4f);         // álbum: -12 dB
    CHECK(run(1, 3.0103f, 0, true, &r, o) && std::fabs(o[1000] - 0.3535f) < 1e-3f);  // preamp +3 dB sobre la etiqueta
    powerbay_rg noalb{-6.0206f, 0.5f, nan, nan};
    CHECK(run(2, 0, 0, true, &noalb, o) && std::fabs(o[1000] - 0.25f) < 1e-4f);      // álbum sin dato cae a pista
    CHECK(run(1, 0, -6.0206f, true, nullptr, o) && std::fabs(o[1000] - 0.25f) < 1e-4f);  // sin etiquetas: ganancia por defecto
    powerbay_rg hot{12.f, 0.5f, nan, nan};
    CHECK(run(1, 0, 0, true, &hot, o) && std::fabs(o[1000] - 1.0f) < 1e-4f);         // prevent_clip: pico*ganancia <= 1
    CHECK(run(1, 0, 0, false, &hot, o) && o[1000] > 1.9f);                           // sin prevención: pasa de 1 (lo para el limiter)
    std::puts("replaygain: ok (pista/álbum/preamp/sin etiqueta/prevent_clip)");
    std::remove(f.c_str());
    return 0;
}

static int test_crossfade() {
    std::string err;
    const std::string a = const_wav("powerbay_xf_a.wav", 0.4f, 6.0), b = const_wav("powerbay_xf_b.wav", 0.2f, 6.0);
    powerbay_player p(false);
    powerbay_set_crossfade(&p, 2000);
    const int s1 = p.open(a.c_str(), 0, -1, RgInfo{}, err);
    const int s2 = p.set_next(b.c_str(), 0, -1, RgInfo{}, err);
    CHECK(s1 > 0 && s2 > s1);
    std::vector<float> got; std::vector<int> serials; std::vector<uint64_t> at;
    CHECK(render_all(p, got, serials, &at));
    const size_t frames = got.size() / 2;
    std::printf("crossfade: frames=%zu (esperado 480000), serials=%zu, cambio de serial en frame ~%llu\n", frames, serials.size(), (unsigned long long)(at.size() > 1 ? at[1] : 0));
    CHECK(frames == 480000);                                    // 6 s + 6 s - 2 s de solape
    CHECK(serials.size() == 2 && serials[0] == s1 && serials[1] == s2);
    CHECK(std::fabs(got[100 * 2] - 0.4f) < 1e-6f);              // antes del fade: A puro
    CHECK(std::fabs(got[(frames - 100) * 2] - 0.2f) < 1e-6f);   // después: B puro
    const float mid = got[240000 * 2];
    CHECK(std::fabs(mid - (0.4f * 0.70710678f + 0.2f * 0.70710678f)) < 1e-3f);   // potencia constante: A·cos+B·sin a mitad
    float maxjump = 0; size_t jat = 0; for (size_t i = 1; i < frames; ++i) { const float d = std::fabs(got[i * 2] - got[(i - 1) * 2]); if (d > maxjump) { maxjump = d; jat = i; } }
    std::printf("crossfade: salto máximo %.6f en frame %zu (%.6f -> %.6f)\n", maxjump, jat, got[(jat - 1) * 2], got[jat * 2]);
    CHECK(maxjump < 1e-3f);                                     // sin saltos ni clicks
    CHECK(at.size() == 2 && at[1] >= 240000 - 512 && at[1] <= 240000 + 1024);   // la pista "que suena" cambia a mitad del fade
    std::puts("crossfade: ok (longitud, curva, sin saltos, serial a mitad)");
    for (auto* f : {&a, &b}) std::remove(f->c_str());
    return 0;
}

// ---- Remuestreo (soxr) ----
static int test_space() {
    using namespace powerbay;
    auto run = [&](const DspParams& p, float l, float r) {
        Dsp d(kRate); d.set(p);
        std::vector<float> x(2 * 4800);
        for (int pass = 0; pass < 2; ++pass) {   // 2.ª pasada: la rampa ya terminó
            for (size_t i = 0; i < 4800; ++i) { x[i * 2] = l; x[i * 2 + 1] = r; }
            d.process(x.data(), 4800);
        }
        return std::pair<float, float>{x[4000 * 2], x[4000 * 2 + 1]};
    };
    DspParams p;
    auto o = run(p, 0.5f, 0.25f); CHECK(o.first == 0.5f && o.second == 0.25f);            // neutro: intacto
    p.balance = 0.5f; o = run(p, 1.f, 1.f); CHECK(std::fabs(o.first - 0.5f) < 1e-5f && o.second == 1.f);   // der: atenúa la izq
    p.balance = -1.f; o = run(p, 1.f, 1.f); CHECK(std::fabs(o.second) < 1e-5f && o.first == 1.f);
    p = DspParams{}; p.mono = true; o = run(p, 1.f, 0.f); CHECK(std::fabs(o.first - 0.5f) < 1e-5f && std::fabs(o.second - 0.5f) < 1e-5f);
    p = DspParams{}; p.expand = 1.f; o = run(p, 1.f, 0.f);                                  // lado x3: mid 0.5, side 0.5*3
    CHECK(std::fabs(o.first - 2.f) < 1e-5f && std::fabs(o.second + 1.f) < 1e-5f);
    p = DspParams{}; p.expand = 1.f; o = run(p, 0.7f, 0.7f); CHECK(std::fabs(o.first - 0.7f) < 1e-5f);   // mono puro: sin cambio
    std::puts("space: ok (balance/mono/expand)");
    return 0;
}

static int test_reverb() {
    using namespace powerbay;
    DspParams p; p.rev_on = true; p.rev.mix = 1.f; p.rev.size = 0.7f;
    Dsp d(kRate); d.set(p);
    std::vector<float> x(2 * kRate, 0.f); x[0] = x[1] = 1.f;                                 // impulso
    for (size_t off = 0; off < kRate; off += 480) d.process(x.data() + off * 2, 480);
    double early = 0, late = 0;
    for (size_t i = 100; i < 12000; ++i) early += std::fabs(x[i * 2]);
    for (size_t i = 36000; i < 48000; ++i) late += std::fabs(x[i * 2]);
    bool fin = true; for (float v : x) if (!std::isfinite(v) || std::fabs(v) > 4.f) fin = false;
    std::printf("reverb: cola temprana %.2f, tardía %.2f\n", early, late);
    CHECK(fin && early > 0.5 && late > 0.01 && late < early);                                // hay cola y decae
    DspParams q; q.rev_on = true; q.rev.mix = 0.f; Dsp d0(kRate); d0.set(q);
    auto a = sine(440, 4800), b = a; d0.process(b.data(), 4800); CHECK(a == b);              // mix 0: intacto
    return 0;
}

static int test_tempo() {
    using namespace powerbay;
    const double hz = 440;
    for (double r : {0.75, 1.25, 1.5}) {
        Tempo t(kRate); t.set_ratio(r);
        auto x = sine(hz, kRate * 4);                                                        // 4 s
        std::vector<float> y(2);
        size_t pushed = 0;
        for (; pushed + 480 <= static_cast<size_t>(kRate) * 4; pushed += 480) {
            t.push(x.data() + pushed * 2, 480);
            const size_t a = t.avail(); const size_t at = y.size(); y.resize(at + a * 2); t.pull(y.data() + at, a);
        }
        const double frames = static_cast<double>(y.size() / 2 - 1);
        std::printf("tempo %.2f: %.0f frames de salida (esperado ~%.0f)\n", r, frames, kRate * 4 / r);
        CHECK(std::fabs(frames - kRate * 4 / r) < kRate * 0.15);                              // duración ~ 1/ratio
        int zc = 0; for (size_t i = 4801; i + 1 < y.size() / 2; ++i) if ((y[i * 2] < 0) != (y[(i - 1) * 2] < 0)) ++zc;
        const double f = zc / 2.0 / ((y.size() / 2 - 4801) / static_cast<double>(kRate));
        CHECK(std::fabs(f - hz) < 8);                                                         // el tono no cambia
    }
    // en el reproductor: la posición (frames consumidos del ring) avanza ratio veces más rápido que lo que sale
    std::string err;
    const std::string f = const_wav("powerbay_tempo_test.wav", 0.3f, 3.0);
    powerbay_player p(false);
    CHECK(powerbay_set_tempo(&p, 1.5f) == POWERBAY_OK && powerbay_set_tempo(&p, 3.f) == POWERBAY_E_ARG);
    CHECK(p.open(f.c_str(), 0, -1, RgInfo{}, err) > 0);
    p.playing.store(true);
    std::vector<float> blk(512 * 2); size_t blocks = 0;
    for (auto t0 = std::chrono::steady_clock::now(); !p.ended.load() && std::chrono::steady_clock::now() - t0 < std::chrono::seconds(30); ++blocks) {
        const uint64_t before = p.consumed_total.load();
        p.render(blk.data(), 512);
        if (p.consumed_total.load() == before) std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    std::printf("tempo player: %zu bloques (~%zu frames de salida, esperado ~%d); entrada consumida %llu\n", blocks, blocks * 512, kRate * 2, (unsigned long long)p.consumed_total.load());
    CHECK(p.ended.load() && std::abs(static_cast<int>(blocks * 512) - kRate * 2) < kRate * 0.2);   // 3 s a 1,5x = 2 s
    CHECK(std::abs(static_cast<long long>(p.consumed_total.load()) - kRate * 3) < kRate * 0.2);    // y la posición recorre los 3 s de la pista
    std::remove(f.c_str());
    return 0;
}

static int test_resampler() {
    std::string err;
    const std::string wav = (std::filesystem::temp_directory_path() / "powerbay_rs_test.wav").string();
    constexpr int kIn = 44100;
    // 1) Alineación: un impulso en la muestra 10000 (44.1 kHz) debe caer en 10000*48000/44100 = 10884.35 (±1.5 frames).
    {
        std::vector<float> pcm(static_cast<size_t>(kIn) * 2, 0.f);
        pcm[10000 * 2] = pcm[10000 * 2 + 1] = 1.0f;
        CHECK(write_wav48(wav, pcm, kIn));
        const auto out = decode_all(wav);                        // salida a 48 kHz
        size_t pk = 0; float mx = 0;
        for (size_t i = 0; i < out.size() / 2; ++i) if (std::fabs(out[i * 2]) > mx) { mx = std::fabs(out[i * 2]); pk = i; }
        std::printf("resampler: impulso en frame %zu (esperado 10884.35), frames=%zu (esperado %d)\n", pk, out.size() / 2, 48000);
        CHECK(std::fabs(static_cast<double>(pk) - 10884.35) < 1.5);
        CHECK(std::abs(static_cast<long>(out.size() / 2) - 48000) <= 2);   // largo exacto: la cola del filtro se vacía al final
    }
    // 2) Calidad: seno de 1 kHz; el residuo tras ajustar amplitud/fase debe estar muy por debajo de -100 dB.
    {
        std::vector<float> pcm(static_cast<size_t>(kIn) * 2);
        for (int i = 0; i < kIn; ++i) pcm[i * 2] = pcm[i * 2 + 1] = static_cast<float>(0.5 * std::sin(2 * 3.14159265358979323846 * 1000.0 * i / kIn));
        CHECK(write_wav48(wav, pcm, kIn));
        const auto out = decode_all(wav);
        const size_t a = 4800, b = out.size() / 2 - 4800;        // sin los bordes (arranque/cola del filtro)
        double sc = 0, ss = 0, cc = 0, sy = 0, cy = 0;
        for (size_t i = a; i < b; ++i) {
            const double w = 2 * 3.14159265358979323846 * 1000.0 * i / 48000, s = std::sin(w), c = std::cos(w), y = out[i * 2];
            ss += s * s; cc += c * c; sc += s * c; sy += s * y; cy += c * y;
        }
        const double det = ss * cc - sc * sc, A = (sy * cc - cy * sc) / det, B = (cy * ss - sy * sc) / det;
        double e = 0, p = 0;
        for (size_t i = a; i < b; ++i) {
            const double w = 2 * 3.14159265358979323846 * 1000.0 * i / 48000, y = out[i * 2], r = y - (A * std::sin(w) + B * std::cos(w));
            e += r * r; p += y * y;
        }
        const double db = 10 * std::log10(e / p);
        std::printf("resampler: amplitud=%.5f, residuo=%.1f dB\n", std::hypot(A, B), db);
        CHECK(std::fabs(std::hypot(A, B) - 0.5) < 1e-3);
        CHECK(db < -100.0);
    }
    // 3) Misma tasa: sin remuestreo -> bit-exacto.
    {
        std::vector<float> pcm(static_cast<size_t>(kIn) * 2);
        for (size_t i = 0; i < pcm.size(); ++i) pcm[i] = static_cast<float>(std::sin(i * 0.001) * 0.7);
        CHECK(write_wav48(wav, pcm, kIn));
        const auto out = decode_all(wav, 0, -1, kIn);
        CHECK(out == pcm);
        std::puts("resampler: misma tasa = bit-exacto");
    }
    std::remove(wav.c_str());
    return 0;
}

// M5: conversión a entero (s16/s24/s32) exacta sin dither, dither TPDF acotado, y seguir la tasa del archivo sin remuestrear.
static int test_output() {
    // 1) Sin dither: x = k/2^(b-1) -> k exacto, con saturación en los extremos.
    {
        std::vector<float> in; std::vector<int> ks;
        for (int k = -32768; k <= 32767; k += 17) { ks.push_back(k); in.push_back(static_cast<float>(k) / 32768.f); }
        in.push_back(1.5f); ks.push_back(32767); in.push_back(-1.5f); ks.push_back(-32768);
        while (in.size() % 2) { in.push_back(0.f); ks.push_back(0); }
        std::vector<int16_t> o16(in.size());
        uint32_t rng = 1;
        powerbay_convert_out(in.data(), reinterpret_cast<unsigned char*>(o16.data()), static_cast<uint32_t>(in.size() / 2), 2 /*ma_format_s16*/, false, rng);
        for (size_t i = 0; i < in.size(); ++i) CHECK(o16[i] == ks[i]);
        std::vector<unsigned char> o24(in.size() * 3);
        powerbay_convert_out(in.data(), o24.data(), static_cast<uint32_t>(in.size() / 2), 3 /*s24*/, false, rng);
        for (size_t i = 0; i < in.size(); ++i) {
            const int v = (o24[i * 3] | (o24[i * 3 + 1] << 8) | (static_cast<int8_t>(o24[i * 3 + 2]) << 16));
            const int want = in[i] > 1.f ? 8388607 : in[i] < -1.f ? -8388608 : ks[i] * 256;
            CHECK(v == want);
        }
        std::puts("output: s16/s24 sin dither exactos");
    }
    // 2) Dither: error medio ~0, acotado a +-1 LSB, y distinto de cero (decorrela).
    {
        std::vector<float> in(2 * 100000, 0.25f + 0.3f / 32768.f);   // fracción de LSB constante
        std::vector<int16_t> o(in.size());
        uint32_t rng = 12345;
        powerbay_convert_out(in.data(), reinterpret_cast<unsigned char*>(o.data()), 100000, 2, true, rng);
        double mean = 0; int lo = 1 << 30, hi = -(1 << 30);
        const double target = in[0] * 32768.0;
        for (size_t i = 0; i < o.size(); ++i) { mean += o[i]; lo = std::min<int>(lo, o[i]); hi = std::max<int>(hi, o[i]); }
        mean /= static_cast<double>(o.size());
        std::printf("output: dither media=%.4f (objetivo %.4f) min=%d max=%d\n", mean, target, lo, hi);
        CHECK(std::fabs(mean - target) < 0.02);
        CHECK(hi - lo >= 2 && hi - lo <= 4);
    }
    // 3) Seguir tasa (sin dispositivo): 44.1 kHz -> el motor pasa a 44.1 kHz y entrega las muestras nativas sin tocar.
    {
        const std::string wav = (std::filesystem::temp_directory_path() / "powerbay_rate_test.wav").string();
        std::vector<float> pcm(44100 * 2);
        for (size_t i = 0; i < pcm.size(); ++i) pcm[i] = static_cast<float>(std::sin(i * 0.002) * 0.6);
        CHECK(write_wav48(wav, pcm, 44100));
        powerbay_player p(false);
        std::string err;
        CHECK(p.set_output(-1, false, true, true, err) == POWERBAY_OK);   // follow sin exclusivo: sin dispositivo aplica
        CHECK(p.rate.load() == 48000);
        CHECK(p.open(wav.c_str(), 0, -1, RgInfo{}, err) > 0);
        CHECK(p.rate.load() == 44100);
        CHECK(p.exact_path.load());
        std::vector<float> got; std::vector<int> serials;
        CHECK(render_all(p, got, serials));
        CHECK(got == pcm);
        std::puts("output: seguir tasa 44100 sin remuestreo, bit-exacto");
        // siguiente pista a otra tasa: no se puede encadenar
        CHECK(write_wav48(wav, std::vector<float>(48000 * 2, 0.f), 48000));
        CHECK(p.open(wav.c_str(), 0, -1, RgInfo{}, err) > 0);
        CHECK(p.rate.load() == 48000);
        std::remove(wav.c_str());
    }
    return 0;
}

// M6: tap de PCM y espectro. Seno de 1 kHz a 0.5 -> la banda de 1 kHz marca ~-6 dBFS y las lejanas quedan muy abajo.
static int test_spectrum() {
    const std::string wav = (std::filesystem::temp_directory_path() / "powerbay_spec_test.wav").string();
    std::vector<float> pcm(48000 * 2 * 2);
    for (size_t i = 0; i < pcm.size() / 2; ++i) pcm[i * 2] = pcm[i * 2 + 1] = static_cast<float>(0.5 * std::sin(2 * 3.14159265358979323846 * 1000.0 * i / 48000));
    CHECK(write_wav48(wav, pcm));
    powerbay_player p(false);
    std::string err;
    CHECK(p.open(wav.c_str(), 0, -1, RgInfo{}, err) > 0);
    float db[64];
    CHECK(powerbay_spectrum(&p, db, 3) == POWERBAY_E_ARG);
    {   // antes de reproducir: silencio
        CHECK(p.spectrum(db, 64) == 64);
        for (float v : db) CHECK(v <= -99.f);
    }
    p.playing.store(true);
    std::vector<float> blk(512 * 2);
    for (int i = 0; i < 40; ++i) { p.render(blk.data(), 512); std::this_thread::sleep_for(std::chrono::milliseconds(2)); }   // ~20k frames
    float tapbuf[8];
    CHECK(p.pcm_tap(tapbuf, 4) == 4);
    CHECK(std::fabs(tapbuf[6] - blk[511 * 2]) < 1e-9f);   // el último frame del tap es el último renderizado
    CHECK(p.spectrum(db, 64) == 64);
    const double lo = 20.0, hi = 20000.0;
    int bpeak = 0;
    for (int b = 1; b < 64; ++b) if (db[b] > db[bpeak]) bpeak = b;
    const double f0 = lo * std::pow(hi / lo, bpeak / 64.0), f1 = lo * std::pow(hi / lo, (bpeak + 1) / 64.0);
    std::printf("spectrum: pico banda %d (%.0f-%.0f Hz) = %.2f dBFS\n", bpeak, f0, f1, db[bpeak]);
    CHECK(f0 <= 1000.0 && f1 >= 1000.0);
    CHECK(std::fabs(db[bpeak] - (-6.02f)) < 1.6f);   // pérdida por scalloping de Hann <= 1.42 dB
    int far_ok = 0;
    for (int b = 0; b < 64; ++b) if (std::abs(b - bpeak) >= 6 && db[b] < -50.f) ++far_ok;
    CHECK(far_ok >= 50);   // el resto del espectro está muy abajo (fuga de Hann)
    std::remove(wav.c_str());
    std::puts("spectrum: ok");
    return 0;
}

// M6c: forma de onda = pico por tramo.
static int test_waveform() {
    const std::string wav = (std::filesystem::temp_directory_path() / "powerbay_wave_test.wav").string();
    std::vector<float> pcm(48000 * 2 * 2);
    for (size_t i = 0; i < pcm.size() / 2; ++i) {
        const float a = i < pcm.size() / 4 ? 0.2f : 0.8f;
        pcm[i * 2] = pcm[i * 2 + 1] = a * static_cast<float>(std::sin(i * 0.05));
    }
    CHECK(write_wav48(wav, pcm));
    float pk[10];
    CHECK(powerbay_waveform(wav.c_str(), 0, -1, 10, pk) == 10);
    for (int b = 0; b < 10; ++b) {
        const float want = b < 5 ? 0.2f : 0.8f;
        CHECK(std::fabs(pk[b] - want) < 0.02f);
    }
    CHECK(powerbay_waveform("no_existe.wav", 0, -1, 10, pk) == POWERBAY_E_OPEN);
    CHECK(powerbay_waveform(wav.c_str(), 0, -1, 0, pk) == POWERBAY_E_ARG);
    std::remove(wav.c_str());
    std::puts("waveform: ok");
    return 0;
}

int main() {
    CHECK(powerbay_abi_version() == POWERBAY_ABI_VERSION);
    CHECK(powerbay_version() > 0);
    CHECK(powerbay_pointer_bits() == 32 || powerbay_pointer_bits() == 64);
    if (test_ring()) return 1;
    if (test_output() || test_spectrum() || test_waveform()) return 1;
    if (test_resampler() || test_replaygain() || test_crossfade()) return 1;
    if (test_eq_response() || test_eq_time_domain() || test_limiter() || test_dsp_param_race() || test_space() || test_reverb() || test_tempo()) return 1;
    if (const char* f = std::getenv("POWERBAY_TEST_FILE")) {
        if (test_decode(f)) return 1;
        if (test_gapless(f)) return 1;
    } else {
        std::puts("SKIP decode (definir POWERBAY_TEST_FILE)");
    }
    std::puts("core_tests OK");
    return 0;
}
