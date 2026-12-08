#include "decoder.h"

#include <algorithm>
#include <cstring>
#include <mutex>
#include <vector>
#include <soxr.h>
#ifdef _WIN32
#  ifndef NOMINMAX
#    define NOMINMAX
#  endif
#  include <windows.h>
#  include <wincrypt.h>
#  include <cstdio>
#endif

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavformat/avformat.h>
#include <libavutil/channel_layout.h>
#include <libavutil/opt.h>
#include <libswresample/swresample.h>
}

namespace powerbay {

static std::mutex g_http_mu;
static std::string g_http_headers;
void Decoder::set_http_headers(const std::string& h) { std::lock_guard lk(g_http_mu); g_http_headers = h; }

#ifdef _WIN32
// OpenSSL no trae certificados raíz en Windows: se vuelcan los del almacén del sistema (ROOT y CA) a un PEM propio, una vez por semana.
static std::string ca_bundle_path() {
    static std::once_flag once; static std::string path;
    std::call_once(once, [] {
        wchar_t base[MAX_PATH] = {};
        DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH);
        if (n == 0 || n >= MAX_PATH) return;
        std::wstring dir = std::wstring(base) + L"\\PowerBay"; CreateDirectoryW(dir.c_str(), nullptr);
        std::wstring file = dir + L"\\cacert.pem";
        WIN32_FILE_ATTRIBUTE_DATA fa{};
        if (GetFileAttributesExW(file.c_str(), GetFileExInfoStandard, &fa)) {
            FILETIME now; GetSystemTimeAsFileTime(&now);
            ULARGE_INTEGER a, b; a.LowPart = now.dwLowDateTime; a.HighPart = now.dwHighDateTime; b.LowPart = fa.ftLastWriteTime.dwLowDateTime; b.HighPart = fa.ftLastWriteTime.dwHighDateTime;
            const unsigned long long week = 7ull * 24 * 3600 * 10000000ull;
            if (a.QuadPart > b.QuadPart && a.QuadPart - b.QuadPart < week && fa.nFileSizeLow > 1000) { char u[MAX_PATH * 3]; if (WideCharToMultiByte(CP_UTF8, 0, file.c_str(), -1, u, sizeof u, nullptr, nullptr)) path = u; return; }
        }
        std::wstring tmp = file + L".tmp";
        FILE* f = nullptr;
        if (_wfopen_s(&f, tmp.c_str(), L"wb") != 0 || !f) return;
        int count = 0;
        for (const wchar_t* store : {L"ROOT", L"CA"}) {
            HCERTSTORE h = CertOpenSystemStoreW(0, store);
            if (!h) continue;
            for (PCCERT_CONTEXT c = CertEnumCertificatesInStore(h, nullptr); c; c = CertEnumCertificatesInStore(h, c)) {
                DWORD len = 0;
                if (!CryptBinaryToStringA(c->pbCertEncoded, c->cbCertEncoded, CRYPT_STRING_BASE64HEADER | CRYPT_STRING_NOCR, nullptr, &len)) continue;
                std::string pem(len, '\0');
                if (!CryptBinaryToStringA(c->pbCertEncoded, c->cbCertEncoded, CRYPT_STRING_BASE64HEADER | CRYPT_STRING_NOCR, pem.data(), &len)) continue;
                pem.resize(len); fwrite(pem.data(), 1, pem.size(), f); ++count;
            }
            CertCloseStore(h, 0);
        }
        fclose(f);
        if (count == 0 || !MoveFileExW(tmp.c_str(), file.c_str(), MOVEFILE_REPLACE_EXISTING)) { DeleteFileW(tmp.c_str()); return; }
        char u[MAX_PATH * 3]; if (WideCharToMultiByte(CP_UTF8, 0, file.c_str(), -1, u, sizeof u, nullptr, nullptr)) path = u;
    });
    return path;
}
#else
static std::string ca_bundle_path() { return {}; }
#endif

struct Decoder::Impl {
    AVFormatContext* fmt = nullptr;
    AVCodecContext* ctx = nullptr;
    SwrContext* swr = nullptr;
    soxr_t sx = nullptr;           // remuestreo a out_rate si difiere de la tasa del archivo
    int out_rate = kRate, in_rate = 0;
    std::vector<float> nat;        // salida de swr a la tasa del archivo
    AVPacket* pkt = nullptr;
    AVFrame* frame = nullptr;
    int stream = -1;
    AVRational tb{1, 1};

    std::vector<float> pend;     // frames ya convertidos y pendientes de entregar
    size_t pend_pos = 0;         // en floats
    bool draining = false, done = false;
    int64_t seek_target_us = -1; // >=0: descartar hasta este instante
    int64_t start_ms = 0, end_ms = -1;
    int64_t pos_frames = 0;      // frames entregados desde el inicio de la pista
    int64_t limit_frames = -1;   // tope de la pista (rango CUE); -1 = sin tope

    ~Impl() {
        swr_free(&swr);
        av_frame_free(&frame);
        av_packet_free(&pkt);
        avcodec_free_context(&ctx);
        avformat_close_input(&fmt);
    }

    bool init_swr() {
        swr_free(&swr);
        AVChannelLayout out{};
        av_channel_layout_default(&out, kChannels);
        if (ctx->ch_layout.order == AV_CHANNEL_ORDER_UNSPEC)
            av_channel_layout_default(&ctx->ch_layout, ctx->ch_layout.nb_channels);
        in_rate = ctx->sample_rate;
        if (swr_alloc_set_opts2(&swr, &out, AV_SAMPLE_FMT_FLT, in_rate, &ctx->ch_layout, ctx->sample_fmt,
                                in_rate, 0, nullptr) < 0)
            return false;
        if (swr_init(swr) < 0) return false;
        if (sx) { soxr_delete(sx); sx = nullptr; }
        if (out_rate != in_rate) {
            soxr_error_t e = nullptr;
            const soxr_io_spec_t io = soxr_io_spec(SOXR_FLOAT32_I, SOXR_FLOAT32_I);
            const soxr_quality_spec_t q = soxr_quality_spec(SOXR_VHQ, 0);
            const soxr_runtime_spec_t rt = soxr_runtime_spec(1);
            sx = soxr_create(in_rate, out_rate, kChannels, &e, &io, &q, &rt);
            if (e || !sx) return false;
        }
        return true;
    }

    // Pasa 'nat' (frames a la tasa del archivo) por soxr hacia 'pend'. Con flush=true vacía también la cola del filtro.
    void resample(bool flush) {
        const size_t ilen = nat.size() / kChannels;
        size_t ipos = 0, total = 0;
        pend.clear();
        if (!flush && ilen == 0) return;   // soxr_process(NULL) vaciaría el filtro: solo en el flush final
        for (;;) {
            const size_t space = std::max<size_t>(4096, static_cast<size_t>(static_cast<double>(ilen - ipos) * out_rate / in_rate) + 256);
            pend.resize((total + space) * kChannels);
            size_t idone = 0, odone = 0;
            soxr_process(sx, ipos < ilen ? nat.data() + ipos * kChannels : nullptr, ilen - ipos, &idone, pend.data() + total * kChannels, space, &odone);
            ipos += idone; total += odone;
            if (ipos < ilen) continue;                 // faltó espacio de salida: seguir
            if (!flush) break;
            if (odone == 0) break;                     // flush: vaciar hasta que no salga nada más
        }
        pend.resize(total * kChannels);
    }

    // Convierte (o vacía si f == nullptr) y aplica el descarte de seek.
    void convert(const AVFrame* f) {
        const int in_n = f ? f->nb_samples : 0;
        const int cap = swr_get_out_samples(swr, in_n) + 64;
        nat.assign(static_cast<size_t>(cap) * kChannels, 0.f);
        pend_pos = 0;
        uint8_t* o[1] = {reinterpret_cast<uint8_t*>(nat.data())};
        int n = swr_convert(swr, o, cap, f ? const_cast<const uint8_t**>(f->extended_data) : nullptr, in_n);
        if (n < 0) n = 0;
        nat.resize(static_cast<size_t>(n) * kChannels);
        if (sx) resample(f == nullptr);
        else pend.swap(nat);

        if (f && seek_target_us >= 0) {
            int64_t ts = f->best_effort_timestamp;
            if (ts != AV_NOPTS_VALUE) {
                const int64_t start_us = av_rescale_q(ts, tb, AVRational{1, 1000000});
                const int64_t drop = (seek_target_us - start_us) * out_rate / 1000000;
                if (drop > 0) pend_pos = std::min<size_t>(pend.size(), static_cast<size_t>(drop) * kChannels);
            }
            seek_target_us = -1;
        }
    }
};

Decoder::Decoder(std::unique_ptr<Impl> p) : p_(std::move(p)) {}
Decoder::~Decoder() = default;

std::unique_ptr<Decoder> Decoder::open(const char* utf8_path, std::string& err, int64_t start_ms, int64_t end_ms, int out_rate) {
    auto p = std::make_unique<Impl>();
    p->out_rate = out_rate > 0 ? out_rate : kRate;
    p->start_ms = std::max<int64_t>(0, start_ms);
    p->end_ms = end_ms;
    if (end_ms >= 0) p->limit_frames = std::max<int64_t>(0, end_ms - p->start_ms) * p->out_rate / 1000;
    auto fail = [&](const char* what, int rc) {
        char buf[128] = {};
        av_strerror(rc, buf, sizeof buf);
        err = std::string(what) + ": " + buf;
        return std::unique_ptr<Decoder>();
    };
    // URL remota (stream resuelto por yt-dlp u otro): reconexión, timeout de E/S y cabeceras del resolvedor. Con 'network' apagado FFmpeg falla con un error claro.
    AVDictionary* opts = nullptr;
    const bool remote = std::strncmp(utf8_path, "http://", 7) == 0 || std::strncmp(utf8_path, "https://", 8) == 0;
    if (remote) {
        std::string h; { std::lock_guard lk(g_http_mu); h = g_http_headers; }
        if (!h.empty()) av_dict_set(&opts, "headers", h.c_str(), 0);
        if (const std::string ca = ca_bundle_path(); !ca.empty()) av_dict_set(&opts, "ca_file", ca.c_str(), 0);
        av_dict_set(&opts, "reconnect", "1", 0);
        av_dict_set(&opts, "reconnect_streamed", "1", 0);
        av_dict_set(&opts, "reconnect_delay_max", "5", 0);
        av_dict_set(&opts, "rw_timeout", "10000000", 0);   // 10 s (us)
        av_dict_set(&opts, "probesize", "524288", 0);
        av_dict_set(&opts, "analyzeduration", "1500000", 0);
    }
    int rc = avformat_open_input(&p->fmt, utf8_path, nullptr, &opts);
    av_dict_free(&opts);
    if (rc < 0) return fail("open", rc);
    if ((rc = avformat_find_stream_info(p->fmt, nullptr)) < 0) return fail("stream_info", rc);

    const AVCodec* codec = nullptr;
    p->stream = av_find_best_stream(p->fmt, AVMEDIA_TYPE_AUDIO, -1, -1, &codec, 0);
    if (p->stream < 0 || !codec) return fail("no audio stream", p->stream < 0 ? p->stream : AVERROR_STREAM_NOT_FOUND);

    AVStream* st = p->fmt->streams[p->stream];
    p->tb = st->time_base;
    p->ctx = avcodec_alloc_context3(codec);
    if (!p->ctx) return fail("alloc codec", AVERROR(ENOMEM));
    if ((rc = avcodec_parameters_to_context(p->ctx, st->codecpar)) < 0) return fail("codec params", rc);
    if ((rc = avcodec_open2(p->ctx, codec, nullptr)) < 0) return fail("codec open", rc);
    if (!p->init_swr()) return fail("resampler", AVERROR(EINVAL));

    p->pkt = av_packet_alloc();
    p->frame = av_frame_alloc();
    if (!p->pkt || !p->frame) return fail("alloc", AVERROR(ENOMEM));
    std::unique_ptr<Decoder> d(new Decoder(std::move(p)));
    if (d->p_->start_ms > 0 && !d->seek_ms(0)) { err = "seek inicial"; return nullptr; }
    return d;
}

int Decoder::native_rate() const { return p_->in_rate; }
int Decoder::out_rate() const { return p_->out_rate; }

int64_t Decoder::duration_ms() const {
    const Impl& i = *p_;
    int64_t file_ms = 0;
    if (i.fmt->duration > 0) file_ms = i.fmt->duration / 1000;  // AV_TIME_BASE = 1e6
    else {
        const AVStream* st = i.fmt->streams[i.stream];
        if (st->duration > 0) file_ms = av_rescale_q(st->duration, st->time_base, AVRational{1, 1000});
    }
    const int64_t end = i.end_ms >= 0 ? i.end_ms : file_ms;
    return std::max<int64_t>(0, end - i.start_ms);
}

int64_t Decoder::remaining_frames() const {
    const int64_t d = duration_ms();
    if (d <= 0) return -1;
    return std::max<int64_t>(0, d * p_->out_rate / 1000 - p_->pos_frames);
}

bool Decoder::seek_ms(int64_t ms) {
    Impl& i = *p_;
    if (ms < 0) ms = 0;
    const int64_t us = (i.start_ms + ms) * 1000;
    if (avformat_seek_file(i.fmt, -1, INT64_MIN, us, us, 0) < 0) return false;
    avcodec_flush_buffers(i.ctx);
    i.init_swr();  // descarta el estado interno del resampler
    i.pend.clear();
    i.pend_pos = 0;
    i.draining = i.done = false;
    i.seek_target_us = us;
    i.pos_frames = ms * i.out_rate / 1000;
    return true;
}

int Decoder::read(float* out, int max_frames) {
    Impl& i = *p_;
    if (i.limit_frames >= 0) {
        const int64_t left = i.limit_frames - i.pos_frames;
        if (left <= 0) return 0;
        max_frames = static_cast<int>(std::min<int64_t>(max_frames, left));
    }
    for (;;) {
        if (i.pend_pos < i.pend.size()) {
            const int n = std::min<int>(max_frames, static_cast<int>((i.pend.size() - i.pend_pos) / kChannels));
            i.pos_frames += n;
            std::memcpy(out, i.pend.data() + i.pend_pos, static_cast<size_t>(n) * kChannels * sizeof(float));
            i.pend_pos += static_cast<size_t>(n) * kChannels;
            return n;
        }
        if (i.done) return 0;

        int rc = avcodec_receive_frame(i.ctx, i.frame);
        if (rc == 0) {
            i.convert(i.frame);
            av_frame_unref(i.frame);
        } else if (rc == AVERROR(EAGAIN)) {
            rc = av_read_frame(i.fmt, i.pkt);
            if (rc < 0) {  // fin de archivo (o error de lectura): vaciar el decoder
                if (!i.draining) {
                    avcodec_send_packet(i.ctx, nullptr);
                    i.draining = true;
                } else {
                    i.done = true;
                }
            } else {
                if (i.pkt->stream_index == i.stream) avcodec_send_packet(i.ctx, i.pkt);
                av_packet_unref(i.pkt);
            }
        } else if (rc == AVERROR_EOF) {
            i.convert(nullptr);  // vaciar el resampler
            i.done = true;
        } else {
            return -1;
        }
    }
}

}  // namespace powerbay
