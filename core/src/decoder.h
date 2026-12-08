#pragma once
// Decoder FFmpeg -> float32 estéreo 48 kHz intercalado. Sin dependencias de audio/SO: testeable sin dispositivo.
#include <cstdint>
#include <memory>
#include <string>

namespace powerbay {

constexpr int kRate = 48000;   // ponytail: tasa fija en M0; F5 sigue la tasa del archivo (bit-perfect)
constexpr int kChannels = 2;

class Decoder {
public:
    // [start_ms, end_ms) delimita una pista dentro del archivo (CUE); end_ms < 0 = hasta el final.
    // out_rate: tasa de salida. Si difiere de la del archivo se remuestrea con soxr (calidad muy alta).
    static std::unique_ptr<Decoder> open(const char* utf8_path, std::string& err, int64_t start_ms = 0, int64_t end_ms = -1, int out_rate = kRate);
    // Cabeceras HTTP ("Nombre: valor" por línea, separadas por CRLF) para abrir URLs http(s). Global del proceso; thread-safe. Vacío = las de FFmpeg.
    static void set_http_headers(const std::string& headers);
    ~Decoder();
    Decoder(const Decoder&) = delete;
    Decoder& operator=(const Decoder&) = delete;

    int native_rate() const;           // tasa del archivo
    int out_rate() const;
    int64_t duration_ms() const;       // de la pista (respeta el rango)
    int64_t remaining_frames() const;  // frames que faltan hasta el fin de la pista; -1 si la duración es desconocida
    // Seek exacto: cae en el paquete previo y descarta muestras hasta `ms`.
    bool seek_ms(int64_t ms);          // relativo al inicio de la pista
    // Hasta max_frames frames. >0 frames escritos, 0 = fin de pista, <0 = error.
    int read(float* out, int max_frames);

private:
    struct Impl;
    explicit Decoder(std::unique_ptr<Impl> p);
    std::unique_ptr<Impl> p_;
};

}  // namespace powerbay
