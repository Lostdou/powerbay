// Tests del core sin framework (ponytail: migrar a Catch2 en F4). Sin dispositivo de audio.
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include "decoder.h"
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

int main() {
    CHECK(vibra_abi_version() == VIBRA_ABI_VERSION);
    CHECK(vibra_version() > 0);
    CHECK(vibra_pointer_bits() == 32 || vibra_pointer_bits() == 64);
    if (test_ring()) return 1;
    if (const char* f = std::getenv("VIBRA_TEST_FILE")) {
        if (test_decode(f)) return 1;
    } else {
        std::puts("SKIP decode (definir VIBRA_TEST_FILE)");
    }
    std::puts("core_tests OK");
    return 0;
}
