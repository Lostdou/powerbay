// Visualizador projectM: ventana hija nativa (creada en el hilo de UI) + hilo de render con contexto WGL propio.
// El tamaño se lee del área cliente en cada cuadro, así que Avalonia solo mueve/redimensiona la ventana.
#ifdef _WIN32
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <GL/glew.h>   // antes que gl.h
#include <windows.h>

#include <atomic>
#include <chrono>
#include <cstdio>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include <projectM-4/playlist.h>
#include <projectM-4/projectM.h>

#include "player.h"
#include "powerbay.h"

struct powerbay_viz {
    powerbay_player* player = nullptr;
    HWND hwnd = nullptr;
    HDC dc = nullptr;
    std::string dir;
    std::thread th;
    std::atomic<bool> quit{false}, ready{false}, failed{false};
    std::atomic<int> step_req{0}, hard_req{0}, auto_s{20}, shuffle{1}, count{0};
    std::atomic<bool> opts_dirty{true};
    std::mutex mu;
    std::string name, error;
    projectm_playlist_handle pl = nullptr;
};

namespace {

LRESULT CALLBACK viz_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_ERASEBKGND) return 1;
    return DefWindowProcW(h, m, w, l);
}

bool register_class() {
    static const bool ok = [] {
        WNDCLASSEXW wc{};
        wc.cbSize = sizeof wc;
        wc.style = CS_OWNDC;   // un solo DC para siempre: el contexto GL queda atado a él
        wc.lpfnWndProc = viz_proc;
        wc.hInstance = GetModuleHandleW(nullptr);
        wc.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512));
        wc.lpszClassName = L"PowerBayVizWindow";
        return RegisterClassExW(&wc) != 0 || GetLastError() == ERROR_CLASS_ALREADY_EXISTS;
    }();
    return ok;
}

std::string base_name(const char* path) {
    std::string s = path ? path : "";
    const size_t k = s.find_last_of("/\\");
    if (k != std::string::npos) s.erase(0, k + 1);
    if (s.size() > 5 && s.compare(s.size() - 5, 5, ".milk") == 0) s.erase(s.size() - 5);
    return s;
}

void set_name(powerbay_viz* v, unsigned int index) {
    if (char* it = projectm_playlist_item(v->pl, index)) {
        std::lock_guard lk(v->mu);
        v->name = base_name(it);
        projectm_playlist_free_string(it);
    }
}

// projectM pide cambio de preset al cumplirse la duración y el playlist lo atiende solo; aquí solo se actualiza el nombre mostrado.
void on_switched(bool, unsigned int index, void* user) { set_name(static_cast<powerbay_viz*>(user), index); }

void render_thread(powerbay_viz* v) {
    HGLRC rc = wglCreateContext(v->dc);
    if (!rc || !wglMakeCurrent(v->dc, rc)) {
        std::lock_guard lk(v->mu);
        v->error = "no se pudo crear el contexto OpenGL";
        v->failed = true; v->ready = true;
        if (rc) wglDeleteContext(rc);
        return;
    }
    glewExperimental = GL_TRUE;   // projectM no carga las funciones GL: lo hace quien lo aloja
    const bool glew_ok = glewInit() == GLEW_OK;
    projectm_handle pm = glew_ok ? projectm_create() : nullptr;
    if (!pm) {
        std::lock_guard lk(v->mu);
        v->error = "projectM no pudo inicializarse (se requiere OpenGL 3.3)";
        v->failed = true; v->ready = true;
        wglMakeCurrent(nullptr, nullptr); wglDeleteContext(rc);
        return;
    }
    projectm_playlist_handle pl = projectm_playlist_create(pm);
    v->pl = pl;
    projectm_set_fps(pm, 60);
    projectm_set_soft_cut_duration(pm, 2.5);
    std::vector<std::string> tex;   // texturas: cada carpeta de presets y su subcarpeta "textures"
    for (size_t s = 0; s < v->dir.size();) {   // varias carpetas separadas por ';'
        size_t e = v->dir.find(';', s);
        if (e == std::string::npos) e = v->dir.size();
        if (e > s) {
            const std::string d = v->dir.substr(s, e - s);
            projectm_playlist_add_path(pl, d.c_str(), true, false);
            tex.push_back(d); tex.push_back(d + "\\textures");
        }
        s = e + 1;
    }
    if (!tex.empty()) {
        std::vector<const char*> tp;
        for (auto& t : tex) tp.push_back(t.c_str());
        projectm_set_texture_search_paths(pm, tp.data(), tp.size());
    }
    v->count = static_cast<int>(projectm_playlist_size(pl));
    projectm_playlist_set_preset_switched_event_callback(pl, on_switched, v);
    v->ready = true;

    if (v->count > 0) { projectm_playlist_set_shuffle(pl, v->shuffle != 0); projectm_playlist_play_next(pl, true); }

    std::vector<float> buf(4096 * 2);
    uint64_t cursor = 0;
    int last_w = 0, last_h = 0;
    auto next = std::chrono::steady_clock::now();
    while (!v->quit.load(std::memory_order_acquire)) {
        RECT r{};
        GetClientRect(v->hwnd, &r);
        const int w = std::max<int>(1, r.right - r.left), h = std::max<int>(1, r.bottom - r.top);
        if (w != last_w || h != last_h) { projectm_set_window_size(pm, static_cast<size_t>(w), static_cast<size_t>(h)); last_w = w; last_h = h; }
        if (v->opts_dirty.exchange(false)) {
            projectm_playlist_set_shuffle(pl, v->shuffle != 0);
            projectm_set_preset_duration(pm, v->auto_s > 0 ? v->auto_s.load() : 1e9);
        }
        if (const int dir = v->step_req.exchange(0); dir != 0 && v->count > 0) {
            const bool hard = v->hard_req.exchange(0) != 0;
            if (dir > 0) projectm_playlist_play_next(pl, hard); else projectm_playlist_play_previous(pl, hard);
        }
        const size_t n = v->player->tap_read_new(cursor, buf.data(), 4096);
        if (n) projectm_pcm_add_float(pm, buf.data(), static_cast<unsigned int>(n), PROJECTM_STEREO);
        glViewport(0, 0, w, h);
        projectm_opengl_render_frame(pm);
        SwapBuffers(v->dc);
        next += std::chrono::microseconds(16667);
        const auto now = std::chrono::steady_clock::now();
        if (next < now) next = now;                    // nos atrasamos: no acumular deuda
        else std::this_thread::sleep_until(next);
    }
    projectm_playlist_destroy(pl);
    v->pl = nullptr;
    projectm_destroy(pm);
    wglMakeCurrent(nullptr, nullptr);
    wglDeleteContext(rc);
}

}  // namespace

extern "C" {

int powerbay_viz_create(powerbay_player* p, void* parent, int w, int h, const char* preset_dir, powerbay_viz** out) {
    if (!p || !parent || !out) return POWERBAY_E_ARG;
    *out = nullptr;
    p->last_error.clear();
    if (!register_class()) { p->last_error = "no se pudo registrar la ventana del visualizador"; return POWERBAY_E_DEVICE; }
    auto v = std::make_unique<powerbay_viz>();
    v->player = p;
    if (preset_dir) v->dir = preset_dir;
    v->hwnd = CreateWindowExW(0, L"PowerBayVizWindow", L"", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN, 0, 0, w > 0 ? w : 16, h > 0 ? h : 16,
                              static_cast<HWND>(parent), nullptr, GetModuleHandleW(nullptr), nullptr);
    if (!v->hwnd) { p->last_error = "no se pudo crear la ventana del visualizador"; return POWERBAY_E_DEVICE; }
    v->dc = GetDC(v->hwnd);
    PIXELFORMATDESCRIPTOR pfd{};
    pfd.nSize = sizeof pfd; pfd.nVersion = 1;
    pfd.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER;
    pfd.iPixelType = PFD_TYPE_RGBA; pfd.cColorBits = 32; pfd.cDepthBits = 24; pfd.cStencilBits = 8; pfd.iLayerType = PFD_MAIN_PLANE;
    const int fmt = ChoosePixelFormat(v->dc, &pfd);
    if (!fmt || !SetPixelFormat(v->dc, fmt, &pfd)) {
        p->last_error = "formato de pixel OpenGL no disponible";
        DestroyWindow(v->hwnd);
        return POWERBAY_E_DEVICE;
    }
    powerbay_viz* raw = v.get();
    raw->th = std::thread(render_thread, raw);
    while (!raw->ready.load()) std::this_thread::sleep_for(std::chrono::milliseconds(2));   // la inicialización GL es corta
    if (raw->failed.load()) {
        raw->th.join();
        { std::lock_guard lk(raw->mu); p->last_error = raw->error; }
        DestroyWindow(raw->hwnd);
        return POWERBAY_E_DEVICE;
    }
    *out = v.release();
    return POWERBAY_OK;
}

void powerbay_viz_destroy(powerbay_viz* v) {
    if (!v) return;
    v->quit.store(true, std::memory_order_release);
    if (v->th.joinable()) v->th.join();
    if (v->hwnd) DestroyWindow(v->hwnd);   // también libera el DC (CS_OWNDC)
    delete v;
}

void* powerbay_viz_hwnd(const powerbay_viz* v) { return v ? v->hwnd : nullptr; }

int powerbay_viz_step(powerbay_viz* v, int dir, int hard_cut) {
    if (!v || dir == 0) return POWERBAY_E_ARG;
    v->hard_req = hard_cut != 0;
    v->step_req = dir > 0 ? 1 : -1;
    return POWERBAY_OK;
}

int powerbay_viz_set_options(powerbay_viz* v, int auto_change_s, int shuffle) {
    if (!v || auto_change_s < 0) return POWERBAY_E_ARG;
    v->auto_s = auto_change_s; v->shuffle = shuffle != 0; v->opts_dirty = true;
    return POWERBAY_OK;
}

int powerbay_viz_preset_name(powerbay_viz* v, char* buf, int cap) {
    if (!v || !buf || cap <= 0) return POWERBAY_E_ARG;
    std::lock_guard lk(v->mu);
    std::snprintf(buf, static_cast<size_t>(cap), "%s", v->name.c_str());
    return POWERBAY_OK;
}

int powerbay_viz_preset_count(const powerbay_viz* v) { return v ? v->count.load() : 0; }

}  // extern "C"

#endif
