#pragma once
// Cadena DSP del core: preamp -> EQ (biquads RBJ) -> tone -> mono/expand/balance -> reverb -> limiter. Procesa float estéreo entrelazado a kRate.
// Hilos: set() desde la app (escritor, seqlock); process() solo desde el hilo de audio (sin locks ni alloc).
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <vector>

#include "reverb.h"

namespace powerbay {

enum BandType : int { kPeak = 0, kLowShelf = 1, kHighShelf = 2 };
constexpr int kMaxBands = 32;

struct Band {
    int32_t type = kPeak;
    float freq = 1000.f;
    float q = 1.f;
    float gain_db = 0.f;
};

struct Coef { double b0 = 1, b1 = 0, b2 = 0, a1 = 0, a2 = 0; };  // a0 normalizado a 1

Coef design(int type, double fs, double f0, double q, double gain_db);
double response_db(const Coef& c, double fs, double f);
// Respuesta total (preamp + todas las bandas) en dB en 'freqs'. Para dibujar la curva en la UI y para los tests.
void eq_response(float preamp_db, const Band* bands, int n, double fs, const float* freqs, int count, float* out_db);

struct DspParams {
    bool eq_on = false;
    float preamp_db = 0.f;
    int32_t nbands = 0;
    Band bands[kMaxBands];
    bool tone_on = false;
    float bass_db = 0.f, treble_db = 0.f;
    // espacio: balance -1..1 (izq..der), expand 0..1 (ensancha el lado, M/S), mono = (L+R)/2
    float balance = 0.f, expand = 0.f;
    bool mono = false;
    bool rev_on = false;
    ReverbParams rev;
    bool limiter_on = false;
    float ceiling_db = -0.3f;
};

class Dsp {
public:
    explicit Dsp(double fs);
    void set(const DspParams& p);                  // hilo de app
    void process(float* io, size_t frames);        // hilo de audio
    void set_rate(double fs);                      // solo con el audio detenido (cambio de dispositivo)
    bool active() const;                           // ¿alguna etapa modifica la señal? (hilo de audio)
    static constexpr int kLookahead = 64;          // latencia del limiter (frames)

private:
    struct Biquad { Coef c; double z1[2] = {0, 0}, z2[2] = {0, 0}; };
    void apply(const DspParams& p);
    bool read_params(DspParams& out);
    void run(Biquad& b, float* io, size_t frames);
    void limit(float* io, size_t frames);
    void space(float* io, size_t frames);

    double fs_;
    std::atomic<uint32_t> seq_{0};
    DspParams shared_;                             // protegido por el seqlock
    uint32_t applied_seq_ = ~0u;
    DspParams cur_;
    Biquad eq_[kMaxBands];
    int neq_ = 0;
    Biquad tone_[2];
    double pre_lin_ = 1.0;
    Reverb rev_;
    float gl_ = 1.f, gr_ = 1.f, side_ = 1.f;   // ganancias de balance y lado del bloque anterior (rampa para no hacer clic)
    bool rev_was_on_ = false;
    bool limiter_was_on_ = false;
    double ceil_lin_ = 0.966;
    std::vector<float> dly_;        // retardo de audio (kLookahead frames * 2)
    std::vector<double> need_, m_;  // ganancia requerida y su mínimo deslizante
    int pos_ = 0, dpos_ = 0;
    double msum_ = 0, gprev_ = 1.0, rel_ = 0;
};

}  // namespace powerbay
