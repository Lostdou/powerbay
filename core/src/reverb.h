#pragma once
// Reverb de Schroeder/Freeverb (8 combs con amortiguacion + 4 allpass por canal) con pre-delay y filtro de salida.
// Parametros 0..1 salvo pre_ms. Solo hilo de audio; set_rate() realoca (con el audio detenido).
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <vector>

namespace powerbay {

struct ReverbParams {
    float damp = 0.5f, filter = 0.f, fade = 0.f, pre_ms = 0.f, pre_mix = 0.5f, size = 0.5f, mix = 0.25f;
};

class Reverb {
public:
    explicit Reverb(double fs) { set_rate(fs); }
    void set_rate(double fs) {
        static const int kComb[8] = {1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617}, kAp[4] = {556, 441, 341, 225};
        fs_ = fs;
        const double k = fs / 44100.0;
        for (int ch = 0; ch < 2; ++ch) {
            for (int i = 0; i < 8; ++i) comb_[ch][i].assign(static_cast<size_t>((kComb[i] + ch * 23) * k) + 1, 0.f);
            for (int i = 0; i < 4; ++i) ap_[ch][i].assign(static_cast<size_t>((kAp[i] + ch * 23) * k) + 1, 0.f);
            pre_[ch].assign(static_cast<size_t>(0.1 * fs) + 2, 0.f);
        }
        reset();
    }
    void reset() {
        for (int ch = 0; ch < 2; ++ch) {
            for (auto& v : comb_[ch]) std::fill(v.begin(), v.end(), 0.f);
            for (auto& v : ap_[ch]) std::fill(v.begin(), v.end(), 0.f);
            std::fill(pre_[ch].begin(), pre_[ch].end(), 0.f);
            for (int i = 0; i < 8; ++i) { ci_[ch][i] = 0; cs_[ch][i] = 0; }
            for (int i = 0; i < 4; ++i) ai_[ch][i] = 0;
            pi_[ch] = 0; lp_[ch] = 0;
        }
    }
    void set(const ReverbParams& p) {
        p_ = p;
        fb_ = (0.70f + 0.28f * p.size) * (1.f - 0.3f * p.fade);   // size = tamaño de sala (cola); fade acorta la cola
        damp_ = 0.4f * p.damp;
        pre_n_ = std::clamp(static_cast<size_t>(p.pre_ms * 0.001 * fs_), size_t{0}, pre_[0].size() - 1);
        const double fc = 20000.0 * std::pow(1.0 - 0.97 * p.filter, 2.0);   // filtro pasa-bajos del humedo: 20 kHz .. ~600 Hz
        lpk_ = static_cast<float>(1.0 - std::exp(-2.0 * 3.14159265358979 * std::max(fc, 200.0) / fs_));
        wet_ = p.mix * 3.f;   // la entrada ya va atenuada (0,015) como en Freeverb
    }
    void process(float* io, size_t frames) {
        for (size_t n = 0; n < frames; ++n) {
            float wet[2];
            for (int ch = 0; ch < 2; ++ch) {
                const float dry = io[n * 2 + ch];
                auto& pr = pre_[ch];
                pr[pi_[ch]] = dry;
                const float del = pr[(pi_[ch] + pr.size() - pre_n_) % pr.size()];
                pi_[ch] = (pi_[ch] + 1) % pr.size();
                const float in = (dry * (1.f - p_.pre_mix) + del * p_.pre_mix) * 0.015f;
                float acc = 0;
                for (int i = 0; i < 8; ++i) {
                    auto& b = comb_[ch][i];
                    const float y = b[ci_[ch][i]];
                    cs_[ch][i] = y * (1.f - damp_) + cs_[ch][i] * damp_;
                    b[ci_[ch][i]] = in + cs_[ch][i] * fb_;
                    if (++ci_[ch][i] >= b.size()) ci_[ch][i] = 0;
                    acc += y;
                }
                for (int i = 0; i < 4; ++i) {
                    auto& b = ap_[ch][i];
                    const float bo = b[ai_[ch][i]];
                    b[ai_[ch][i]] = acc + bo * 0.5f;
                    acc = bo - acc;
                    if (++ai_[ch][i] >= b.size()) ai_[ch][i] = 0;
                }
                lp_[ch] += lpk_ * (acc - lp_[ch]);
                wet[ch] = lp_[ch];
            }
            io[n * 2] += wet[0] * wet_; io[n * 2 + 1] += wet[1] * wet_;
        }
    }

private:
    double fs_ = 48000;
    ReverbParams p_;
    float fb_ = 0.84f, damp_ = 0.2f, lpk_ = 1.f, wet_ = 0.15f;
    size_t pre_n_ = 0;
    std::vector<float> comb_[2][8], ap_[2][4], pre_[2];
    size_t ci_[2][8] = {}, ai_[2][4] = {}, pi_[2] = {};
    float cs_[2][8] = {}, lp_[2] = {};
};

}  // namespace powerbay
