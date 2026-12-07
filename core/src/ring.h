#pragma once
// Ring SPSC de frames float estéreo. Un productor (hilo de decode), un consumidor (callback de audio).
// Sin locks ni alloc en read(). reset() solo es seguro con el consumidor en "hold".
#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <vector>

namespace powerbay {

class Ring {
public:
    explicit Ring(size_t frames_pow2 = 1 << 16) : cap_(frames_pow2), buf_(frames_pow2 * 2) {}
    size_t free_frames() const { return cap_ - static_cast<size_t>(w_.load(std::memory_order_relaxed) - r_.load(std::memory_order_acquire)); }
    size_t avail_frames() const { return static_cast<size_t>(w_.load(std::memory_order_acquire) - r_.load(std::memory_order_relaxed)); }

    size_t write(const float* in, size_t frames) {
        frames = std::min(frames, free_frames());
        const uint64_t w = w_.load(std::memory_order_relaxed);
        for (size_t i = 0; i < frames; ++i) {
            const size_t k = static_cast<size_t>((w + i) & (cap_ - 1)) * 2;
            buf_[k] = in[i * 2];
            buf_[k + 1] = in[i * 2 + 1];
        }
        w_.store(w + frames, std::memory_order_release);
        return frames;
    }
    size_t read(float* out, size_t frames) {
        frames = std::min(frames, avail_frames());
        const uint64_t r = r_.load(std::memory_order_relaxed);
        for (size_t i = 0; i < frames; ++i) {
            const size_t k = static_cast<size_t>((r + i) & (cap_ - 1)) * 2;
            out[i * 2] = buf_[k];
            out[i * 2 + 1] = buf_[k + 1];
        }
        r_.store(r + frames, std::memory_order_release);
        return frames;
    }
    void reset() { r_.store(0); w_.store(0); }

private:
    size_t cap_;
    std::vector<float> buf_;
    std::atomic<uint64_t> r_{0}, w_{0};
};

}  // namespace powerbay
