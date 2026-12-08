# PowerBay — Arquitectura (F2)

Clon de escritorio Windows (x64 principal, x86 secundario) de un reproductor de música.
Adaptación de `replica-architect` a escritorio: sin servidor, sin auth, sin pagos; "API" = frontera C++/.NET.

## 1. Stack

| Capa | Elección | Por qué |
|---|---|---|
| Core de audio | C++20, CMake+Ninja, MSVC; DLL `powerbaycore.dll` con API C | Tiempo real sin GC; igual que el original (core nativo) |
| Decode | FFmpeg (libavformat/libavcodec), enlace dinámico | LGPL; cubre mp3/flac/ogg/opus/m4a/wav/wv/ape |
| Salida | miniaudio sobre WASAPI shared; exclusive en F5 | Un solo header; maneja dispositivos y callbacks |
| Resampler | soxr (F5) | Calidad alta, LGPL |
| DSP | propio: biquads RBJ, limiter, fade, RG | El EQ es el producto; se valida por tests numéricos |
| Visualizador | projectM (F6) | Lee `.milk`; evita escribir un parser EEL |
| UI | .NET 10 + Avalonia | Decisión del usuario (.NET) |
| Tags | **TagLibSharp** en .NET (cambio vs plan inicial) | El escaneo es I/O, no tiempo real: menos superficie C++ |
| Biblioteca | SQLite (`Microsoft.Data.Sqlite`), FTS5 | Local, sin servidor; esquema en `db/schema.sql` |
| Windows | SMTC (WinRT) + teclas multimedia, bandeja | `net10.0-windows10.0.19041` |
| Tests | C++: ejecutable + Catch2 al llegar F4; .NET: xUnit | Ya existe `core_tests` |

Una sola base de datos, un proceso, una DLL. Sin plugins dinámicos ni microservicios.

## 2. Reparto de responsabilidades

| Core C++ | .NET |
|---|---|
| Abrir/decodificar, hilo de decode, ring buffer | UI, navegación, estados vacíos |
| Cadena DSP, crossfade, gapless, ReplayGain (aplicar) | Biblioteca SQLite, escaneo y tags (TagLibSharp), CUE |
| Salida WASAPI, dispositivos | Cola, playlists, repeat/shuffle (decide *qué* sigue) |
| Forma de onda de una pista, FFT/espectro, projectM | SMTC, atajos, bandeja, persistencia de ajustes |
| Respuesta en frecuencia del EQ (para dibujar la curva) | Presets EQ (JSON), importar AutoEq |

Regla: **.NET decide qué suena y cuándo; el core decide cómo suena.** El hilo de audio nunca llama a .NET:
publica eventos a una cola lock-free que un hilo "dispatcher" del core entrega por callback.

## 3. Frontera C (propuesta de `powerbay.h`, se añade por hitos)

```c
typedef struct powerbay_player powerbay_player;           /* handle opaco */
typedef enum { POWERBAY_OK=0, POWERBAY_E_OPEN=-1, POWERBAY_E_FORMAT=-2, POWERBAY_E_DEVICE=-3, POWERBAY_E_ARG=-4 } powerbay_status;

/* Ciclo de vida */
powerbay_status powerbay_player_create(const powerbay_config* cfg, powerbay_player** out);
void         powerbay_player_destroy(powerbay_player*);

/* Transporte. 'next' habilita gapless/crossfade: .NET precarga la siguiente pista. */
powerbay_status powerbay_open(powerbay_player*, const char* utf8_path, int64_t start_ms, int64_t end_ms /* CUE; -1 = fin */);
powerbay_status powerbay_set_next(powerbay_player*, const char* utf8_path, int64_t start_ms, int64_t end_ms);
powerbay_status powerbay_play(powerbay_player*);   powerbay_status powerbay_pause(powerbay_player*);
powerbay_status powerbay_stop(powerbay_player*);   powerbay_status powerbay_seek(powerbay_player*, int64_t ms);
int64_t      powerbay_position_ms(const powerbay_player*);

/* DSP (copias atómicas; seguro desde cualquier hilo) */
powerbay_status powerbay_set_eq(powerbay_player*, const powerbay_eq* eq);             /* preamp + N bandas {type,freq,q,gain} */
powerbay_status powerbay_set_tone(powerbay_player*, float bass_pct, float treble_pct);
powerbay_status powerbay_set_limiter(powerbay_player*, int enabled);
powerbay_status powerbay_set_replaygain(powerbay_player*, int mode /*0 off,1 track,2 album*/, float preamp_db, const powerbay_rg* tags);
powerbay_status powerbay_set_crossfade(powerbay_player*, int ms);
powerbay_status powerbay_eq_response(const powerbay_eq*, int sample_rate, const float* freqs, int n, float* out_db);

/* Salida */
int          powerbay_output_count(void);  powerbay_status powerbay_output_info(int i, powerbay_output_info_t* out);
powerbay_status powerbay_set_output(powerbay_player*, int index, int exclusive);

/* Eventos: track_started, track_ended, error, device_lost, position (cada ~100 ms) */
typedef void (*powerbay_event_cb)(const powerbay_event* ev, void* user);
void         powerbay_set_event_callback(powerbay_player*, powerbay_event_cb, void* user);

/* Utilidades fuera de tiempo real */
powerbay_status powerbay_waveform(const char* utf8_path, int buckets, float* out_peak);   /* para waveseek */
powerbay_status powerbay_spectrum(powerbay_player*, float* out_bins, int n);                /* FFT */
```

Reglas de la frontera: cadenas UTF-8; sin excepciones C++ cruzando (`try/catch` → `powerbay_status`); structs planas con
`size` al inicio para poder crecer; `POWERBAY_ABI_VERSION` sube si algo rompe. En .NET: `LibraryImport` + `SafeHandle`.

## 4. Tubería de audio (por qué en este orden)

```
[hilo decode A] ─┐                                     ┌─ ring buffer → callback WASAPI (hilo de audio)
                 ├─► slots A/B ─► fade/crossfade ─► RG ─► Preamp ─► EQ(biquads) ─► Tone ─► Limiter ─► (resampler) ─► out
[hilo decode B] ─┘
```

- **Slots A/B** (observado: dos contextos de crossfade). Gapless = B ya decodificado en el ring cuando A termina; crossfade = mezcla con curva.
- **Hilos:** decode (1 por slot), audio (callback del SO, sin locks ni alloc), dispatcher de eventos. Reconfigurar formato = parar, reconstruir cadena, seguir.
- **Parámetros DSP:** doble buffer + puntero atómico; el callback lee la versión vigente; sin mutex en el hilo de audio.
- **ReplayGain:** ganancia en milibel aplicada como preamp antes del EQ; limiter evita clipping con picos RG.
- **Curva de crossfade:** potencia constante (equal-power) por defecto, configurable.

## 5. EQ: formato propio

Preset = `{ preamp_db, kind: graphic|parametric, bands:[{type: peak|lowshelf|highshelf, freq, q, gain}] }` en JSON (`eq_presets.bands`).
Gráfico = 10 bandas fijas (31…16k) tipo `peak`, Q derivado del ancho de octava. AutoEq: catálogo buscable `data/autoeq/autoeq.db` (10 328 auriculares; datos de AutoEq, MIT) consultado por `AutoEqCatalog`;
también se puede importar un `ParametricEQ.txt` suelto (`AutoEq.Parse`). Los presets incluidos viven en código (`BuiltinPresets.cs`);
los del usuario se guardan por nombre en `eq_presets`.
Validación F4: respuesta en frecuencia de cada biquad vs fórmula RBJ (±0,1 dB) con `powerbay_eq_response`.

## 6. Biblioteca y escaneo (.NET)

1. `library_roots` → `FileSystemEnumerator` en un `Task` de baja prioridad.
2. Por archivo: si `(path, mtime, size)` no cambió → saltar. Si cambió: TagLibSharp → upsert artistas/álbumes/géneros/pista en una transacción por lote (≈500 archivos).
3. CUE: `.cue` junto a un `.flac/.wav` → N filas con `cue_start_ms`/`cue_end_ms`.
4. Portadas: embebida o `cover.jpg|folder.jpg` → caché en `%LOCALAPPDATA%\PowerBay\art\<sha256>.jpg`.
5. Rutas largas y Unicode: usar APIs con prefijo `\\?\` y UTF-8 en la frontera. Archivos borrados: marcar y purgar tras el escaneo.
6. Vistas = consultas SQL sobre `tracks` (Albums, Artists, Genres, Years, Composers, Most Played, Top Rated); FTS5 para búsqueda.

## 7. Estructura del repo y de la solución

```
core/            powerbaycore (C++)      include/powerbay.h  src/{decode,dsp,output,player}  tests/
db/schema.sql    esquema SQLite (migración 1)
src/PowerBay.Interop    P/Invoke + SafeHandle
src/PowerBay.Library    SQLite, escáner, repos (sin UI; testeable)
src/PowerBay.Playback   cola, repeat/shuffle, orquesta el core
src/PowerBay.App        Avalonia (MVVM), SMTC, bandeja
tests/               xUnit (.NET) + core_tests (C++)
```

## 8. Partes que muerden

- **Gapless/crossfade:** el cambio de slot ocurre en el hilo de audio; sin glitches si el ring B se llena antes. Test: concatenar PCM y comparar.
- **WASAPI exclusive:** formatos y buffers varían por dispositivo; reconectar al desenchufar (`device_lost`). Tamaño de buffer configurable.
- **Rendimiento de escaneo:** 10 000 pistas < 60 s → lotes en transacción, TagLibSharp en paralelo limitado (4), no leer portadas en la pasada rápida.
- **Hilos y .NET:** el callback de eventos llega en un hilo del core; marshalling al hilo UI (`Dispatcher.UIThread`).
- **x86 de 32 bits:** FFmpeg/vcpkg triplet `x86-windows`; el espacio de direcciones (2 GB) limita cachés.
- **Licencias:** FFmpeg, soxr y projectM son LGPL ⇒ enlace dinámico y atribuciones; no se distribuye código ni assets del original.
- **Seeks en VBR/CUE:** `avformat_seek_file` y precisión de ±10 ms; para MP3 sin tabla, preescaneo.
- **Reloj y deriva:** posición = frames escritos / tasa, no `DateTime`.

## 9. Orden de construcción (hitos)

| Hito | Contenido | Pantallas | Tablas |
|---|---|---|---|
| **M0 Rebanada vertical** | Consola .NET abre un FLAC y lo reproduce por la DLL (decode+WASAPI). Play/pausa/seek. | — | — |
| **M1 Biblioteca** | Escanear carpeta, All Songs / Albums / Artists / Folders | S02 | library_roots, folders, tracks, artists, albums, genres |
| **M2 Reproductor** | Pantalla S01/S06: portada, waveseek, cola, repeat/shuffle, gapless, SMTC | S01, S06 | queue_items, queue_state |
| **M3 Resto de must** | Búsqueda, Years/Composers/Genres, ajustes básicos | S02, S05 | settings, tracks_fts |
| **M4 DSP (F4)** | EQ 10 bandas + preamp, tone, limiter, RG, crossfade, presets/AutoEq | S03 | eq_presets |
| **M5 Hi-res (F5)** ✔ | WASAPI exclusive, soxr, dither | S05 audio | — |
| **M6 Visualizador (F6)** ✔ | projectM, espectro | S01 | — |
| **M7 Pulido (F7)** ✔ | Playlists, bookmarks, letras, temas, tray | S04 | playlists, bookmarks |

Criterios de aceptación (gapless sin hueco, scan 10 000 < 60 s, seek ±10 ms, EQ ±0,1 dB, null-test bit-perfect).

## 10. Decisiones abiertas

1. Avalonia vs WinUI 3 (se mantiene Avalonia salvo que quieras estética nativa Fluent).
2. TagLibSharp (.NET) vs TagLib C++: se eligió .NET; reconsiderar si el escaneo no llega a 60 s.
3. Curva de crossfade: pendiente de medir en el dispositivo.

## M5 — salida hi-res (hecho)

- Decoder remuestrea con soxr (VHQ) a la tasa del motor; misma tasa = bit-exacto. ABI 5.
- Compartido: dispositivo en f32 a la tasa del mezclador. Exclusivo: se prueban (tasa, formato) en s32/s24/s16/f32 y solo se acepta si el dispositivo los toma sin conversión interna de miniaudio; si no, cae a compartido con aviso.
- "Seguir tasa del archivo" (solo exclusivo o sin dispositivo): al abrir una pista a otra tasa se reabre el dispositivo; `set_next` devuelve `POWERBAY_E_RATE` si la siguiente exige otra tasa y el controlador la abre al terminar la actual (con un corte, inevitable).
- Conversión f32→s16/s24/s32 en el callback; dither TPDF solo si la señal fue procesada (EQ/tono/volumen/RG/remuestreo). Sin procesar, la salida es idéntica al archivo.
- `powerbay_set_output` reabre la pista actual en la misma posición (mismo serial).
- Verificado: pruebas del core (x64+x86), puente .NET, exclusivo ~1 s en silencio. Sin verificar de oído ni con DAC hi-res (el dispositivo de prueba solo aceptó 16 bit/48 kHz en exclusivo).

## M6 — visualizador (hecho)

- Tap PCM pre-volumen (anillo 8192) + espectro FFT 4096 Hann (seno a plena escala = 0 dBFS), ABI 6.
- projectM 4.1.8 en ventana hija nativa (WGL, hilo de render propio, `glewInit` obligatorio); presets propios en `data/presets`; tamaño leído del área cliente en cada cuadro.
- Alojado con `NativeControlHost`; alternable con el espectro dibujado a mano.

## M7 — pulido (hecho)

- Cola editable (siguiente, al final, mover, quitar, vaciar), listas de reproducción (SQLite), marcadores y letras LRC sincronizadas, editor de etiquetas (TagLibSharp), forma de onda en la barra de búsqueda (`powerbay_waveform`, ABI 8).
- Temas Oscuro/AMOLED/Claro + acentos: `ThemeService` reemplaza los pinceles `PowerBay*` de los recursos de la app; XAML los usa con `DynamicResource`, los controles dibujados a mano se repintan con `ThemeService.Changed`. Ajustes persistidos (`theme`, `accent`, `tray`, `closeToTray`).
- Bandeja: `TrayService` (mostrar, reproducir/pausa, anterior, siguiente, salir); opción de cerrar la ventana a la bandeja. Icono propio generado (`Assets/icon.png`).
- Sin verificar: menú de la bandeja con clics reales, editor de etiquetas en la UI, acciones del menú contextual de la cola, escucha por DAC hi-res.

## UI PowerBay (rediseño estilo reproductor móvil, escritorio)

- Nombre de producto: **PowerBay** (ensamblado `PowerBay.exe`; los espacios de nombres internos siguen siendo `PowerBay.*`). Datos en `%LOCALAPPDATA%\PowerBay` (migra la carpeta `PowerBay` si existe).
- Disposición de dos paneles: reproductor fijo a la izquierda (portada con fondo difuminado, chips de título/artista, forma de onda como barra de búsqueda con el transporte encima, calidad real del archivo, volumen) y contenido a la derecha con barra flotante de pestañas Biblioteca · Ecualizador · Buscar · Menú. Cola como panel opcional.
- Lenguaje visual propio inspirado en la referencia: negro/gris, píldoras con contorno, círculos de color por categoría, faders verdes con brillo y perillas. Iconos: glifos Segoe y trazados propios; ningún recurso gráfico ni de marca de la app original.
- Controles propios: `WaveformControl` (barras + seek por clic/arrastre/teclado), `EqFader`, `Knob`. Teclado: flechas en faders/perillas/barra, doble clic restablece. Miniaturas de portada por álbum con caché (`CoverCache`).
- Accesibilidad aplicada de las guías web: nombre accesible en botones de icono, foco visible por teclado en controles propios, placeholders con «…», números tabulares en tiempos.
- Sin hacer: temporizador de sueño, me gusta/no me gusta, "Más reproducidas/Mejor valoradas/Marcadores" como categorías, versión móvil.

## Movimiento y visualizaciones (PowerBay)

- Animaciones: transición de página 220 ms cubic-out, escala 0.94 al pulsar.
- Visualizador projectM: 3 presets propios en `data/presets` (ver `data/presets/README.md`). El core pasa cada carpeta de presets y su subcarpeta `textures` a `projectm_set_texture_search_paths`.
- UI: se mantiene Avalonia (MAUI en Windows es WinUI 3: no aporta a una UI dibujada a medida y pierde portabilidad).
