#pragma once
// FFT radix-2 in-place (float). n potencia de 2. Solo para visualización: sin SIMD ni planes; la tabla de twiddles se calcula una vez.
#include <cmath>
#include <cstddef>
#include <vector>

namespace powerbay {

inline void fft(float* re, float* im, size_t n) {
    static const std::vector<float> tw = [] {   // cos/sin de 2*pi*k/4096, k < 2048 (n <= 4096)
        std::vector<float> t(4096);
        for (size_t k = 0; k < 2048; ++k) {
            const double a = -2.0 * 3.14159265358979323846 * static_cast<double>(k) / 4096.0;
            t[k * 2] = static_cast<float>(std::cos(a)); t[k * 2 + 1] = static_cast<float>(std::sin(a));
        }
        return t;
    }();
    for (size_t i = 1, j = 0; i < n; ++i) {   // permutación bit-reversal
        size_t bit = n >> 1;
        for (; j & bit; bit >>= 1) j ^= bit;
        j ^= bit;
        if (i < j) { std::swap(re[i], re[j]); std::swap(im[i], im[j]); }
    }
    for (size_t len = 2; len <= n; len <<= 1) {
        const size_t step = 4096 / len;
        for (size_t i = 0; i < n; i += len)
            for (size_t k = 0; k < len / 2; ++k) {
                const float wr = tw[k * step * 2], wi = tw[k * step * 2 + 1];
                const size_t a = i + k, b = i + k + len / 2;
                const float xr = re[b] * wr - im[b] * wi, xi = re[b] * wi + im[b] * wr;
                re[b] = re[a] - xr; im[b] = im[a] - xi;
                re[a] += xr; im[a] += xi;
            }
    }
}

}  // namespace powerbay
