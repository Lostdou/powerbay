// Prueba manual del visualizador: ventana de nivel superior + powerbay_viz_create + unos segundos de render. Uso: viz_smoke <carpeta presets> [segundos]
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <cstdio>
#include <cstdlib>

#include "player.h"
#include "powerbay.h"

int main(int argc, char** argv) {
    WNDCLASSW wc{};
    wc.lpfnWndProc = DefWindowProcW; wc.hInstance = GetModuleHandleW(nullptr); wc.lpszClassName = L"VizSmokeParent";
    RegisterClassW(&wc);
    HWND parent = CreateWindowW(L"VizSmokeParent", L"viz", WS_OVERLAPPEDWINDOW | WS_VISIBLE, 100, 100, 800, 600, nullptr, nullptr, wc.hInstance, nullptr);
    powerbay_player p(false);
    powerbay_viz* v = nullptr;
    std::fprintf(stderr, "create...\n");
    const int rc = powerbay_viz_create(&p, parent, 780, 560, argc > 1 ? argv[1] : nullptr, &v);
    std::fprintf(stderr, "rc=%d err=%s presets=%d\n", rc, p.last_error.c_str(), v ? powerbay_viz_preset_count(v) : -1);
    if (rc != 0) return 1;
    const DWORD end = GetTickCount() + (argc > 2 ? std::atoi(argv[2]) : 3) * 1000;
    MSG m;
    while (GetTickCount() < end) {
        while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&m); DispatchMessageW(&m); }
        Sleep(10);
    }
    char name[256];
    powerbay_viz_preset_name(v, name, sizeof name);
    std::fprintf(stderr, "preset=%s\n", name);
    powerbay_viz_destroy(v);
    DestroyWindow(parent);
    std::fprintf(stderr, "ok\n");
    return 0;
}
