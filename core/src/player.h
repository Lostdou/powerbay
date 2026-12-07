#pragma once
#include <atomic>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <thread>

#include "decoder.h"
#include "dsp.h"
#include "ring.h"

struct ma_device;

// ReplayGain de una pista tal como viene en sus etiquetas (NaN = sin dato).
struct RgInfo {
    bool present = false;
    float tg = 0, tp = 0, ag = 0, ap = 0;
};

// Segmento del ring: un tramo contiguo de una pista. Permite gapless: el hilo de decode encadena pistas en el ring sin
// huecos y la posición se calcula con los frames consumidos por el callback.
struct VibraSeg {
    uint64_t start;       // frame (desde el reset del ring) donde empieza este tramo
    int serial;           // identidad de la pista (la entrega vibra_open / vibra_set_next)
    int64_t base_ms;      // posición dentro de la pista en 'start'
    int64_t dur_ms;
    std::string path;     // para reabrir si hay un seek sobre una pista ya "pasada" por el decoder
    int64_t rstart, rend;
    RgInfo rg;
};

// Reglas de hilos:
//  - callback/render: solo atómicos y ring (sin locks, sin alloc).
//  - hilo de decode: único productor del ring; único que toca 'dec' mientras corre; atiende seeks.
//  - hilo de la app: open/set_next/seek/position; usa hold + cb_count para frenar al consumidor antes de resetear el ring.
//  - 'mu' protege segs/next_*/pending_seek entre hilo de decode y de la app (nunca el de audio).
struct vibra_player {
    explicit vibra_player(bool with_device);
    ~vibra_player();

    int open(const char* utf8_path, int64_t start_ms, int64_t end_ms, const RgInfo& rg, std::string& err);
    int set_next(const char* utf8_path, int64_t start_ms, int64_t end_ms, const RgInfo& rg, std::string& err);
    float gain_for(const RgInfo& rg) const;
    void trim_segs();
    void clear_next();
    int seek(int64_t ms);
    bool position(int& serial, int64_t& pos_ms, int64_t& dur_ms) const;
    // Lo que hace el callback de audio; público para probar el motor sin dispositivo.
    void render(float* out, uint32_t frames);

    void stop_decode_thread();
    void decode_loop();
    void wait_callback_ack();

    vibra::Dsp dsp{static_cast<double>(vibra::kRate)};
    std::mutex pmu;                 // solo entre hilos de la app: compone DspParams
    vibra::DspParams params;
    std::unique_ptr<vibra::Decoder> dec, next_dec;
    int dec_serial = 0, next_serial = 0, serial_counter = 0;
    RgInfo cur_rg;   // solo el hilo de decode (o la app con el hilo parado)
    std::atomic<int> rg_mode{0};
    std::atomic<float> rg_preamp{0.f}, rg_fallback{0.f};
    std::atomic<bool> rg_clip{true};
    std::atomic<int64_t> xfade_frames{0};
    VibraSeg next_seg{};
    vibra::Ring ring;
    std::unique_ptr<ma_device> dev;
    std::thread th;
    mutable std::mutex mu;
    std::deque<VibraSeg> segs;
    bool seek_pending = false;
    int64_t seek_ms_req = 0;
    VibraSeg seek_target{};

    std::atomic<bool> quit{false}, hold{true}, playing{false}, eof{false}, ended{false}, opened{false};
    std::atomic<uint64_t> written_total{0}, consumed_total{0};
    std::atomic<uint32_t> cb_count{0};
    std::atomic<float> volume{1.0f};
    std::string last_error;
};
