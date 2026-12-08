# Componentes de terceros

Todos enlazados dinámicamente (DLL junto al ejecutable); se pueden reemplazar por otra build compatible.

| Componente | Uso | Licencia |
|---|---|---|
| FFmpeg (libavcodec/format/util, swresample) | decodificación | LGPL-2.1+ (build de vcpkg sin GPL) |
| OpenSSL 3 (libssl/libcrypto) | HTTPS del core (streams en línea); certificados raíz del almacén de Windows | Apache-2.0 |
| yt-dlp (opcional, `tools\yt-dlp.exe`, no se versiona) | resolver la URL de audio de pistas en línea; se ejecuta como proceso aparte | Unlicense |
| soxr | remuestreo | LGPL-2.1+ |
| projectM 4.x (+ projectm-eval) | visualizador MilkDrop | LGPL-2.1 (projectM-eval: MIT-like) |
| GLEW | carga de funciones OpenGL | Modified BSD / MIT |
| miniaudio | salida WASAPI | MIT-0 / dominio público |
| Avalonia, CommunityToolkit.Mvvm | UI .NET | MIT |
| TagLibSharp | etiquetas | LGPL-2.1 |
| Microsoft.Data.Sqlite (SQLite) | biblioteca | MIT / dominio público |
| AutoEq (`data/autoeq/autoeq.db`) | catálogo de presets de ecualización | MIT (datos AutoEq; ver `data/autoeq/README.md`) |

Los presets de `data/presets/PowerBay - *.milk` son originales de este proyecto.
