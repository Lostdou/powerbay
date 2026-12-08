#pragma once
// Cambio de tempo sin cambiar el tono (WSOLA): solapa y suma bloques de ~40 ms eligiendo, dentro de una ventana de +-7,5 ms,
// el punto de entrada que mejor continua el bloque anterior (correlacion cruzada). Solo hilo de audio; sin alloc tras el calentamiento.
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <vector>

namespace powerbay {

class Tempo {
public:
    explicit Tempo(double fs) { set_rate(fs); }
    void set_rate(double fs) {
        ov_ = std::max(16, static_cast<int>(0.012 * fs));
        hop_ = std::max(ov_ + 16, static_cast<int>(0.028 * fs));
        win_ = std::max(8, static_cast<int>(0.015 * fs));
        in_.reserve(static_cast<size_t>(hop_ + ov_ + win_ + 8192) * 2);
        reset();
    }
    void set_ratio(double r) { r_ = std::clamp(r, 0.5, 2.0); }
    void reset() { in_.clear(); out_.clear(); out_r_ = 0; base_ = 0; nominal_ = 0; started_ = false; tail_.assign(static_cast<size_t>(ov_) * 2, 0.f); }

    void push(const float* x, size_t n) { in_.insert(in_.end(), x, x + n * 2); run(); }
    size_t avail() const { return (out_.size() - out_r_) / 2; }
    size_t pull(float* o, size_t n) {
        n = std::min(n, avail());
        std::copy_n(out_.begin() + static_cast<std::ptrdiff_t>(out_r_), n * 2, o);
        out_r_ += n * 2;
        if (out_r_ == out_.size()) { out_.clear(); out_r_ = 0; }
        return n;
    }

private:
    long long frames() const { return static_cast<long long>(in_.size() / 2); }
    const float* at(long long a) const { return &in_[static_cast<size_t>(a - base_) * 2]; }

    void run() {
        const long long H = hop_, O = ov_, W = win_;
        for (;;) {
            if (!started_) {
                if (frames() < H + O) return;
                out_.insert(out_.end(), in_.begin(), in_.begin() + static_cast<std::ptrdiff_t>(H * 2));
                std::copy(in_.begin() + static_cast<std::ptrdiff_t>(H * 2), in_.begin() + static_cast<std::ptrdiff_t>((H + O) * 2), tail_.begin());
                nominal_ = H * r_; started_ = true;
                continue;
            }
            const long long lo = std::max<long long>(base_, static_cast<long long>(nominal_) - W / 2);
            const long long hi = static_cast<long long>(nominal_) + W / 2;
            if (base_ + frames() < hi + H + O + 1) return;
            long long best = std::min(lo + (hi - lo) / 2, hi); double bs = -1e30;
            for (long long c = lo; c <= hi; ++c) {
                const float* p = at(c);
                double dot = 0, en = 1e-9;
                for (long long i = 0; i < O; ++i) {
                    const double m = p[i * 2] + p[i * 2 + 1];
                    dot += m * (tail_[static_cast<size_t>(i) * 2] + tail_[static_cast<size_t>(i) * 2 + 1]);
                    en += m * m;
                }
                const double s = dot / std::sqrt(en) - 1e-4 * std::abs(static_cast<double>(c) - nominal_);   // leve preferencia por el centro
                if (s > bs) { bs = s; best = c; }
            }
            const float* p = at(best);
            for (long long i = 0; i < O; ++i) {
                const float w = static_cast<float>(i) / static_cast<float>(O);
                out_.push_back(tail_[static_cast<size_t>(i) * 2] * (1 - w) + p[i * 2] * w);
                out_.push_back(tail_[static_cast<size_t>(i) * 2 + 1] * (1 - w) + p[i * 2 + 1] * w);
            }
            out_.insert(out_.end(), p + O * 2, p + H * 2);
            std::copy(p + H * 2, p + (H + O) * 2, tail_.begin());
            nominal_ += H * r_;
            const long long drop = static_cast<long long>(nominal_) - W / 2 - base_;
            if (drop > 4096) { in_.erase(in_.begin(), in_.begin() + static_cast<std::ptrdiff_t>(drop * 2)); base_ += drop; }
        }
    }

    int ov_ = 0, hop_ = 0, win_ = 0;
    double r_ = 1.0, nominal_ = 0;
    long long base_ = 0;
    bool started_ = false;
    std::vector<float> in_, out_, tail_;
    size_t out_r_ = 0;
};

}  // namespace powerbay
