// Tests del core sin framework (ponytail: migrar a Catch2 en F4). Sin dispositivo de audio.
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include <chrono>
#include <filesystem>
#include <iostream>
#include <thread>

#include "decoder.h"
#include "player.h"
#include "ring.h"
#include "vibra.h"

#define CHECK(c) do { if (!(c)) { std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #c); return 1; } } while (0)

static int test_ring() {
    vibra::Ring r(8);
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
    auto d = vibra::Decoder::open(path, err);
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
    const double decoded_ms = frames * 1000.0 / vibra::kRate;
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
    const double rest_ms = rest * 1000.0 / vibra::kRate;
    std::printf("seek: T=%lld, resto=%.1f ms, esperado=%lld ms\n", (long long)T, rest_ms, (long long)(dur - T));
    CHECK(std::fabs(rest_ms - (dur - T)) < 15.0);
    return 0;
}

// Renderiza el motor sin dispositivo hasta que termina; devuelve el PCM y los serials vistos en cada bloque.
static bool render_all(vibra_player& p, std::vector<float>& pcm, std::vector<int>& serials) {
    p.playing.store(true);
    const auto t0 = std::chrono::steady_clock::now();
    std::vector<float> blk(512 * vibra::kChannels);
    while (!p.ended.load()) {
        if (std::chrono::steady_clock::now() - t0 > std::chrono::seconds(30)) return false;
        const uint64_t before = p.consumed_total.load();
        p.render(blk.data(), 512);
        const size_t n = static_cast<size_t>(p.consumed_total.load() - before);
        pcm.insert(pcm.end(), blk.begin(), blk.begin() + n * vibra::kChannels);
        int s; int64_t pos, dur;
        if (n && p.position(s, pos, dur) && (serials.empty() || serials.back() != s)) serials.push_back(s);
        if (!n) std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    return true;
}

// WAV float32 estéreo 48 kHz: sin resampleo, así la costura gapless debe ser bit-exacta.
static bool write_wav48(const std::string& path, const std::vector<float>& pcm) {
    FILE* f = std::fopen(path.c_str(), "wb");
    if (!f) return false;
    const uint32_t data = static_cast<uint32_t>(pcm.size() * 4), riff = 36 + data, fmtlen = 16, rate = 48000, byterate = rate * 8;
    const uint16_t tag = 3, ch = 2, align = 8, bits = 32;
    std::fwrite("RIFF", 1, 4, f); std::fwrite(&riff, 4, 1, f); std::fwrite("WAVEfmt ", 1, 8, f);
    std::fwrite(&fmtlen, 4, 1, f); std::fwrite(&tag, 2, 1, f); std::fwrite(&ch, 2, 1, f);
    std::fwrite(&rate, 4, 1, f); std::fwrite(&byterate, 4, 1, f); std::fwrite(&align, 2, 1, f); std::fwrite(&bits, 2, 1, f);
    std::fwrite("data", 1, 4, f); std::fwrite(&data, 4, 1, f); std::fwrite(pcm.data(), 4, pcm.size(), f);
    return std::fclose(f) == 0;
}

static std::vector<float> decode_all(const std::string& path, int64_t start_ms = 0, int64_t end_ms = -1) {
    std::string err;
    std::vector<float> out, tmp(4096 * 2);
    auto d = vibra::Decoder::open(path.c_str(), err, start_ms, end_ms);
    if (!d) return out;
    for (int n; (n = d->read(tmp.data(), 4096)) > 0;) out.insert(out.end(), tmp.begin(), tmp.begin() + n * 2);
    return out;
}

// Gapless: dos tramos consecutivos del mismo archivo deben sonar igual que un solo decode, sin huecos.
static int test_gapless(const char* src) {
    const std::string wav = (std::filesystem::temp_directory_path() / "vibra_gapless_test.wav").string();
    CHECK(write_wav48(wav, decode_all(src)));
    const std::vector<float> full = decode_all(wav);
    CHECK(full.size() > 48000 * 2 * 2);
    const int64_t dur = static_cast<int64_t>(full.size() / 2 * 1000 / vibra::kRate);
    const int64_t T = (dur / 2) / 10 * 10;

    std::string err;
    vibra_player p(false);
    const int s1 = p.open(wav.c_str(), 0, T, err);
    CHECK(s1 > 0);
    const int s2 = p.set_next(wav.c_str(), T, -1, err);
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


int main() {
    CHECK(vibra_abi_version() == VIBRA_ABI_VERSION);
    CHECK(vibra_version() > 0);
    CHECK(vibra_pointer_bits() == 32 || vibra_pointer_bits() == 64);
    if (test_ring()) return 1;
    if (const char* f = std::getenv("VIBRA_TEST_FILE")) {
        if (test_decode(f)) return 1;
        if (test_gapless(f)) return 1;
    } else {
        std::puts("SKIP decode (definir VIBRA_TEST_FILE)");
    }
    std::puts("core_tests OK");
    return 0;
}
