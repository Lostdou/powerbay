#include "dsp.h"

#include <algorithm>
#include <cmath>
#include <complex>
#include <cstring>

namespace powerbay {

static constexpr double kPi = 3.14159265358979323846;

Coef design(int type, double fs, double f0, double q, double gain_db) {
    f0 = std::clamp(f0, 1.0, fs * 0.49);
    q = std::max(q, 0.05);
    const double A = std::pow(10.0, gain_db / 40.0);
    const double w0 = 2.0 * kPi * f0 / fs, cw = std::cos(w0), sw = std::sin(w0);
    const double alpha = sw / (2.0 * q);
    double b0, b1, b2, a0, a1, a2;
    if (type == kLowShelf) {
        const double s = 2.0 * std::sqrt(A) * alpha;
        b0 = A * ((A + 1) - (A - 1) * cw + s);
        b1 = 2 * A * ((A - 1) - (A + 1) * cw);
        b2 = A * ((A + 1) - (A - 1) * cw - s);
        a0 = (A + 1) + (A - 1) * cw + s;
        a1 = -2 * ((A - 1) + (A + 1) * cw);
        a2 = (A + 1) + (A - 1) * cw - s;
    } else if (type == kHighShelf) {
        const double s = 2.0 * std::sqrt(A) * alpha;
        b0 = A * ((A + 1) + (A - 1) * cw + s);
        b1 = -2 * A * ((A - 1) + (A + 1) * cw);
        b2 = A * ((A + 1) + (A - 1) * cw - s);
        a0 = (A + 1) - (A - 1) * cw + s;
        a1 = 2 * ((A - 1) - (A + 1) * cw);
        a2 = (A + 1) - (A - 1) * cw - s;
    } else {  // peaking
        b0 = 1 + alpha * A; b1 = -2 * cw; b2 = 1 - alpha * A;
        a0 = 1 + alpha / A; a1 = -2 * cw; a2 = 1 - alpha / A;
    }
    return Coef{b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0};
}

double response_db(const Coef& c, double fs, double f) {
    const double w = 2.0 * kPi * f / fs;
    const std::complex<double> z1 = std::polar(1.0, -w), z2 = std::polar(1.0, -2.0 * w);
    const auto num = c.b0 + c.b1 * z1 + c.b2 * z2;
    const auto den = 1.0 + c.a1 * z1 + c.a2 * z2;
    return 20.0 * std::log10(std::abs(num / den));
}

void eq_response(float preamp_db, const Band* bands, int n, double fs, const float* freqs, int count, float* out_db) {
    Coef cs[kMaxBands];
    n = std::clamp(n, 0, kMaxBands);
    for (int i = 0; i < n; ++i) cs[i] = design(bands[i].type, fs, bands[i].freq, bands[i].q, bands[i].gain_db);
    for (int k = 0; k < count; ++k) {
        double db = preamp_db;
        for (int i = 0; i < n; ++i) db += response_db(cs[i], fs, freqs[k]);
        out_db[k] = static_cast<float>(db);
    }
}

Dsp::Dsp(double fs) : fs_(fs), rev_(fs), dly_(static_cast<size_t>(kLookahead) * 2, 0.f), need_(kLookahead + 1, 1.0), m_(kLookahead + 1, 1.0) {
    rel_ = 1.0 - std::exp(-1.0 / (0.1 * fs));   // la ganancia sube con constante de 100 ms
    apply(cur_);
}

// ---- seqlock: la app escribe, el hilo de audio lee sin bloquear ----
void Dsp::set(const DspParams& p) {
    const uint32_t s = seq_.load(std::memory_order_relaxed);
    seq_.store(s + 1, std::memory_order_release);          // impar: escribiendo
    std::atomic_thread_fence(std::memory_order_release);
    shared_ = p;
    std::atomic_thread_fence(std::memory_order_release);
    seq_.store(s + 2, std::memory_order_release);
}

bool Dsp::read_params(DspParams& out) {
    for (int tries = 0; tries < 4; ++tries) {
        const uint32_t s1 = seq_.load(std::memory_order_acquire);
        if (s1 & 1) continue;
        std::atomic_thread_fence(std::memory_order_acquire);
        out = shared_;
        std::atomic_thread_fence(std::memory_order_acquire);
        if (seq_.load(std::memory_order_acquire) == s1) { applied_seq_ = s1; return true; }
    }
    return false;   // el escritor está en medio: se usa lo anterior y se reintenta en el siguiente bloque
}

void Dsp::apply(const DspParams& p) {
    cur_ = p;
    pre_lin_ = std::pow(10.0, p.preamp_db / 20.0);
    const int n = std::clamp(p.nbands, 0, kMaxBands);
    for (int i = 0; i < n; ++i) {
        const Coef c = design(p.bands[i].type, fs_, p.bands[i].freq, p.bands[i].q, p.bands[i].gain_db);
        if (i < neq_) eq_[i].c = c; else { eq_[i] = Biquad{}; eq_[i].c = c; }   // banda nueva: estado limpio
    }
    neq_ = n;
    tone_[0].c = design(kLowShelf, fs_, 100.0, 0.707, p.bass_db);
    tone_[1].c = design(kHighShelf, fs_, 10000.0, 0.707, p.treble_db);
    ceil_lin_ = std::pow(10.0, std::min<double>(p.ceiling_db, 0.0) / 20.0);
    rev_.set(p.rev);
}

void Dsp::run(Biquad& b, float* io, size_t frames) {   // forma directa II transpuesta, estado en double
    const Coef& c = b.c;
    for (int ch = 0; ch < 2; ++ch) {
        double z1 = b.z1[ch], z2 = b.z2[ch];
        for (size_t i = 0; i < frames; ++i) {
            const double x = io[i * 2 + ch];
            const double y = c.b0 * x + z1;
            z1 = c.b1 * x - c.a1 * y + z2;
            z2 = c.b2 * x - c.a2 * y;
            io[i * 2 + ch] = static_cast<float>(y);
        }
        b.z1[ch] = z1; b.z2[ch] = z2;
    }
}

// Limiter con lookahead: g(s) = media de m[t] sobre [s, s+D], con m[t] = min(need[t-D..t]).
// Por construcción g(s) <= need(s): ninguna muestra supera el techo. Luego se limita la velocidad de subida.
void Dsp::limit(float* io, size_t frames) {
    const int D = kLookahead;
    const int W = D + 1;
    for (size_t i = 0; i < frames; ++i) {
        const float l = io[i * 2], r = io[i * 2 + 1];
        const double pk = std::max(std::fabs(static_cast<double>(l)), std::fabs(static_cast<double>(r)));
        const double need = pk > ceil_lin_ ? ceil_lin_ / pk : 1.0;
        need_[pos_] = need;
        double mn = 1.0;
        for (int k = 0; k < W; ++k) mn = std::min(mn, need_[(pos_ - k + W) % W]);   // ventana [t-D, t]
        msum_ += mn - m_[pos_];
        m_[pos_] = mn;
        double g = std::min(1.0, msum_ / W);
        g = std::min(g, gprev_ + (1.0 - gprev_) * rel_ + 1e-9);
        gprev_ = g;
        const int dpos = dpos_;   // retardo de D frames
        const float ol = dly_[dpos * 2], orr = dly_[dpos * 2 + 1];
        dly_[dpos * 2] = l; dly_[dpos * 2 + 1] = r;
        io[i * 2] = static_cast<float>(ol * g);
        io[i * 2 + 1] = static_cast<float>(orr * g);
        pos_ = (pos_ + 1) % W;
        dpos_ = (dpos_ + 1) % D;
    }
}

// Mono / ensanchado (M/S) / balance. Las ganancias llegan al valor nuevo con una rampa lineal a lo largo del bloque.
void Dsp::space(float* io, size_t frames) {
    const DspParams& p = cur_;
    const float side = p.mono ? 0.f : 1.f + 2.f * p.expand;
    const float tl = p.balance > 0 ? 1.f - p.balance : 1.f, tr = p.balance < 0 ? 1.f + p.balance : 1.f;
    for (size_t i = 0; i < frames; ++i) {
        const float t = static_cast<float>(i + 1) / static_cast<float>(frames);
        const float s = side_ + (side - side_) * t, gl = gl_ + (tl - gl_) * t, gr = gr_ + (tr - gr_) * t;
        const float l = io[i * 2], r = io[i * 2 + 1];
        const float m = (l + r) * 0.5f, d = (l - r) * 0.5f * s;
        io[i * 2] = (m + d) * gl; io[i * 2 + 1] = (m - d) * gr;
    }
    side_ = side; gl_ = tl; gr_ = tr;
}

void Dsp::set_rate(double fs) {
    fs_ = fs;
    rel_ = 1.0 - std::exp(-1.0 / (0.1 * fs));
    for (auto& b : eq_) b = Biquad{};
    tone_[0] = tone_[1] = Biquad{};
    rev_.set_rate(fs); rev_was_on_ = false;
    limiter_was_on_ = false;
    neq_ = 0;
    apply(cur_);
}

bool Dsp::active() const {
    const DspParams& p = cur_;
    return (p.eq_on && (p.preamp_db != 0.f || neq_ > 0)) || (p.tone_on && (p.bass_db != 0.f || p.treble_db != 0.f)) || p.balance != 0.f || p.expand != 0.f || p.mono || p.rev_on || p.limiter_on;
}

void Dsp::process(float* io, size_t frames) {
    if (seq_.load(std::memory_order_acquire) != applied_seq_) {
        DspParams p;
        if (read_params(p)) {
            apply(p);
            if (!p.limiter_on) limiter_was_on_ = false;
        }
    }
    const DspParams& p = cur_;
    if (p.eq_on && (p.preamp_db != 0.f || neq_ > 0)) {
        if (pre_lin_ != 1.0) for (size_t i = 0; i < frames * 2; ++i) io[i] = static_cast<float>(io[i] * pre_lin_);
        for (int i = 0; i < neq_; ++i) run(eq_[i], io, frames);
    }
    if (p.tone_on) {
        if (p.bass_db != 0.f) run(tone_[0], io, frames);
        if (p.treble_db != 0.f) run(tone_[1], io, frames);
    }
    if (p.mono || p.expand != 0.f || p.balance != 0.f || side_ != 1.f || gl_ != 1.f || gr_ != 1.f) space(io, frames);
    if (p.rev_on) {
        if (!rev_was_on_) { rev_.reset(); rev_was_on_ = true; }
        rev_.process(io, frames);
    } else rev_was_on_ = false;
    if (p.limiter_on) {
        if (!limiter_was_on_) {   // al activarlo: estado limpio
            std::fill(dly_.begin(), dly_.end(), 0.f);
            std::fill(need_.begin(), need_.end(), 1.0);
            std::fill(m_.begin(), m_.end(), 1.0);
            msum_ = static_cast<double>(m_.size()); gprev_ = 1.0; pos_ = 0; dpos_ = 0;
            limiter_was_on_ = true;
        }
        limit(io, frames);
    }
}

}  // namespace powerbay
