#pragma once
#include <atomic>
#include <condition_variable>
#include <memory>
#include <mutex>
#include <string>
#include <thread>

#include "decoder.h"
#include "ring.h"

struct ma_device;

// Estado del reproductor. Reglas de hilos:
//  - callback de audio: solo lee atómicos y el ring (sin locks, sin alloc).
//  - hilo de decode: único productor del ring; atiende seek_req.
//  - hilo de la app: open/play/pause/seek; usa "hold" + cb_count para parar al consumidor antes de tocar el ring.
struct vibra_player {
    vibra_player();
    ~vibra_player();
    int open(const char* utf8_path, std::string& err);
    int seek(int64_t ms);
    void stop_decode_thread();
    void decode_loop();
    void wait_callback_ack();

    std::unique_ptr<vibra::Decoder> dec;
    vibra::Ring ring;
    std::unique_ptr<ma_device> dev;
    std::thread th;
    std::atomic<bool> quit{false}, hold{true}, playing{false}, eof{false}, ended{false};
    std::atomic<int64_t> seek_req{-1}, base_ms{0}, consumed{0}, duration_ms{0};
    std::atomic<uint32_t> cb_count{0};
    std::atomic<float> volume{1.0f};
    std::string last_error;
};
