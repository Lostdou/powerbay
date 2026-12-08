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
#include "tempo.h"

struct ma_device;
struct ma_context;

// ReplayGain de una pista tal como viene en sus etiquetas (NaN = sin dato).
struct RgInfo {
    bool present = false;
    float tg = 0, tp = 0, ag = 0, ap = 0;
};

// Segmento del ring: un tramo contiguo de una pista. Permite gapless: el hilo de decode encadena pistas en el ring sin
// huecos y la posición se calcula con los frames consumidos por el callback.
struct PowerBaySeg {
    uint64_t start;       // frame (desde el reset del ring) donde empieza este tramo
    int serial;           // identidad de la pista (la entrega powerbay_open / powerbay_set_next)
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
struct powerbay_player {
    explicit powerbay_player(bool with_device);
    ~powerbay_player();

    int open(const char* utf8_path, int64_t start_ms, int64_t end_ms, const RgInfo& rg, std::string& err);
    int set_next(const char* utf8_path, int64_t start_ms, int64_t end_ms, const RgInfo& rg, std::string& err);

    // ---- salida ----
    struct OutCfg { int index = -1; bool exclusive = false, follow = false, dither = true; };
    int enumerate();                                                 // refresca dev_names; devuelve cuántos
    int set_output(int index, bool exclusive, bool follow, bool dither, std::string& err);
    bool init_device(int want_rate, std::string& err);               // (re)crea el dispositivo según ocfg
    void uninit_device();
    int target_rate_for(int native) const;
    void install(std::unique_ptr<powerbay::Decoder> nd, int serial, const std::string& path, int64_t rs, int64_t re, const RgInfo& rg, int64_t base_ms);
    void render_device(void* out, uint32_t frames);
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

    powerbay::Dsp dsp{static_cast<double>(powerbay::kRate)};
    OutCfg ocfg;
    std::unique_ptr<ma_context> ctx;
    std::vector<std::string> dev_names;
    std::vector<std::vector<unsigned char>> dev_ids;   // ma_device_id serializados (opaco aquí)
    std::vector<float> scratch;
    std::atomic<int> rate{powerbay::kRate};               // tasa del motor = tasa del dispositivo
    std::atomic<int> out_fmt{0};                       // ma_format que pide el dispositivo (0 = f32 por defecto, ver player.cpp)
    std::atomic<int> out_bits{32};
    std::atomic<bool> exclusive_on{false}, exact_path{false};
    uint32_t rng_state = 2463534242u;
    std::mutex pmu;                 // solo entre hilos de la app: compone DspParams
    powerbay::DspParams params;
    std::unique_ptr<powerbay::Decoder> dec, next_dec;
    int dec_serial = 0, next_serial = 0, serial_counter = 0;
    RgInfo cur_rg;   // solo el hilo de decode (o la app con el hilo parado)
    std::atomic<int> rg_mode{0};
    std::atomic<float> rg_preamp{0.f}, rg_fallback{0.f};
    std::atomic<bool> rg_clip{true};
    std::atomic<int64_t> xfade_ms{0};
    PowerBaySeg next_seg{};
    powerbay::Ring ring;
    std::unique_ptr<ma_device> dev;
    std::thread th;
    mutable std::mutex mu;
    std::deque<PowerBaySeg> segs;
    bool seek_pending = false;
    int64_t seek_ms_req = 0;
    PowerBaySeg seek_target{};

    std::atomic<bool> quit{false}, hold{true}, playing{false}, eof{false}, ended{false}, opened{false};
    std::atomic<uint64_t> written_total{0}, consumed_total{0};
    std::atomic<uint32_t> cb_count{0};
    std::atomic<float> volume{1.0f};
    std::atomic<float> tempo_ratio{1.0f};
    powerbay::Tempo tempo{static_cast<double>(powerbay::kRate)};   // solo el hilo de audio
    bool tempo_dirty = true;                                        // idem: vaciar al volver de hold o al cambiar de tasa
    // Tap de lo que suena (post DSP, antes del volumen: la visualización no depende del control de volumen) para visualización: el callback escribe, la UI copia lo más reciente (un desgarro es inocuo).
    static constexpr size_t kTap = 8192;
    std::vector<float> tap = std::vector<float>(kTap * 2, 0.f);
    std::atomic<uint64_t> tap_w{0};
    int pcm_tap(float* out, int frames) const;
    // Frames nuevos desde 'cursor' (se actualiza). Si se perdieron más de kTap/2, salta a los últimos 'max'. Para el visualizador.
    size_t tap_read_new(uint64_t& cursor, float* out, size_t max) const;
    int spectrum(float* db, int bands) const;
    std::string last_error;
};

void powerbay_convert_out(const float* in, unsigned char* out, uint32_t frames, int fmt, bool dither, uint32_t& rng);
