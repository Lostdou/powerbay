#ifndef POWERBAY_H
#define POWERBAY_H
/* API C estable del core. Sin excepciones ni tipos C++ cruzando el borde. Cadenas UTF-8. */
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#  ifdef POWERBAY_BUILDING
#    define POWERBAY_API __declspec(dllexport)
#  else
#    define POWERBAY_API __declspec(dllimport)
#  endif
#else
#  define POWERBAY_API __attribute__((visibility("default")))
#endif

#define POWERBAY_ABI_VERSION 10

enum { POWERBAY_OK = 0, POWERBAY_E_OPEN = -1, POWERBAY_E_FORMAT = -2, POWERBAY_E_DEVICE = -3, POWERBAY_E_ARG = -4, POWERBAY_E_RATE = -5 };
enum { POWERBAY_STATE_IDLE = 0, POWERBAY_STATE_PLAYING = 1, POWERBAY_STATE_PAUSED = 2, POWERBAY_STATE_ENDED = 3 };

typedef struct powerbay_player powerbay_player; /* handle opaco */

POWERBAY_API int powerbay_abi_version(void);
POWERBAY_API int powerbay_version(void);       /* major*10000 + minor*100 + patch */
POWERBAY_API int powerbay_pointer_bits(void);  /* 32 o 64: bits del proceso */

POWERBAY_API int  powerbay_player_create(powerbay_player** out);
POWERBAY_API void powerbay_player_destroy(powerbay_player*);

/* ReplayGain de la pista, tal como está en sus etiquetas. NAN = sin dato. rg = NULL = sin etiquetas. */
typedef struct { float track_gain_db, track_peak, album_gain_db, album_peak; } powerbay_rg;

/* powerbay_open / powerbay_set_next devuelven el "serial" (>0) de la pista, o un error (<0).
 * [start_ms, end_ms) delimita una pista CUE dentro del archivo; end_ms < 0 = hasta el final.
 * set_next encadena sin hueco (gapless) cuando termina la actual. */
POWERBAY_API int  powerbay_open(powerbay_player*, const char* utf8_path, int64_t start_ms, int64_t end_ms, const powerbay_rg* rg);
POWERBAY_API int  powerbay_set_next(powerbay_player*, const char* utf8_path, int64_t start_ms, int64_t end_ms, const powerbay_rg* rg);
POWERBAY_API void powerbay_clear_next(powerbay_player*);
/* Cabeceras HTTP ("Nombre: valor" por línea, separadas por CRLF; UTF-8) que se envían al abrir URLs http(s) (los streams que resuelve yt-dlp las piden). NULL o "" = por defecto.
 * powerbay_open / powerbay_set_next aceptan también una URL http(s) en lugar de una ruta (requiere FFmpeg con red y TLS). */
POWERBAY_API void powerbay_set_http_headers(const char* utf8_headers);
POWERBAY_API int  powerbay_play(powerbay_player*);
POWERBAY_API int  powerbay_pause(powerbay_player*);
POWERBAY_API int  powerbay_seek(powerbay_player*, int64_t ms);      /* relativo a la pista que se oye */
POWERBAY_API int  powerbay_set_volume(powerbay_player*, float gain); /* 0..2 */
/* Pista que se OYE ahora: serial, posición y duración (ms). Sondear ~10 veces/s. */
POWERBAY_API int  powerbay_position(const powerbay_player*, int* serial, int64_t* pos_ms, int64_t* dur_ms);
POWERBAY_API int  powerbay_state(const powerbay_player*);
/* ---- DSP (seguro desde cualquier hilo; se aplica en el siguiente bloque de audio) ---- */
#define POWERBAY_BAND_PEAK 0
#define POWERBAY_BAND_LOWSHELF 1
#define POWERBAY_BAND_HIGHSHELF 2
#define POWERBAY_MAX_BANDS 32
typedef struct { int32_t type; float freq; float q; float gain_db; } powerbay_band;

POWERBAY_API int powerbay_set_eq(powerbay_player*, int enabled, float preamp_db, const powerbay_band* bands, int n);
POWERBAY_API int powerbay_set_tone(powerbay_player*, int enabled, float bass_db, float treble_db);
POWERBAY_API int powerbay_set_limiter(powerbay_player*, int enabled, float ceiling_db);
/* balance -1 (izq) .. 1 (der); expand 0..1 ensancha el estéreo (M/S); mono mezcla ambos canales. */
POWERBAY_API int powerbay_set_space(powerbay_player*, float balance, float expand, int mono);
/* Reverb: todo 0..1 salvo pre_delay_ms (0..100). */
typedef struct { float damp, filter, fade, pre_delay_ms, pre_delay_mix, size, mix; } powerbay_reverb;
POWERBAY_API int powerbay_set_reverb(powerbay_player*, int enabled, const powerbay_reverb* r);
/* Tempo sin cambiar el tono: 0.5..2 (1 = apagado). La posición y la duración siguen en tiempo de la pista. */
POWERBAY_API int powerbay_set_tempo(powerbay_player*, float ratio);
/* Respuesta en frecuencia (dB) de preamp + bandas, para dibujar la curva. No necesita un reproductor. */
POWERBAY_API int powerbay_eq_response(float preamp_db, const powerbay_band* bands, int n, int sample_rate,
                                const float* freqs, int count, float* out_db);

/* mode: 0 apagado, 1 pista, 2 álbum (cae a pista si falta). preamp_db se suma a pistas con etiqueta; fallback_db
 * se usa en pistas sin etiqueta. prevent_clip limita la ganancia para que pico*ganancia <= 1. */
POWERBAY_API int powerbay_set_replaygain(powerbay_player*, int mode, float preamp_db, float fallback_db, int prevent_clip);
/* Crossfade entre pistas encadenadas con powerbay_set_next; 0 = gapless puro. Curva de potencia constante. */
POWERBAY_API int powerbay_set_crossfade(powerbay_player*, int ms);

/* ---- Salida ---- */
/* Dispositivos de reproducción. index -1 = el predeterminado de Windows. */
POWERBAY_API int powerbay_output_count(powerbay_player*);
POWERBAY_API int powerbay_output_name(powerbay_player*, int index, char* utf8_buf, int cap);
/* exclusive: WASAPI exclusivo (bit-perfect si no hay DSP). follow_rate: en exclusivo, abrir el dispositivo a la tasa del
 * archivo (sin remuestreo). dither: TPDF al convertir a 16/24 bit cuando la señal fue procesada. Reabre la pista actual. */
POWERBAY_API int powerbay_set_output(powerbay_player*, int index, int exclusive, int follow_rate, int dither);
POWERBAY_API int powerbay_output_state(const powerbay_player*, int* rate, int* bits, int* exclusive);

/* ---- Visualización ---- */
/* Últimos 'frames' (<= 4096) estéreo intercalados de lo que suena (tras DSP, antes del volumen). Devuelve los frames reales (el resto va a ceros). */
POWERBAY_API int powerbay_pcm_tap(powerbay_player*, float* stereo, int frames);
/* Espectro en 'bands' (4..256) bandas logarítmicas de 20 Hz a 20 kHz, en dBFS (-100..0). */
POWERBAY_API int powerbay_spectrum(powerbay_player*, float* db, int bands);

/* ---- Visualizador projectM (solo Windows) ---- */
typedef struct powerbay_viz powerbay_viz;
/* Crea una ventana hija de 'parent_hwnd' (llamar desde el hilo de UI) con contexto OpenGL y un hilo de render que alimenta projectM con lo que suena.
 * preset_dir: carpeta con presets .milk (se recorre recursivamente; puede ser NULL). */
POWERBAY_API int powerbay_viz_create(powerbay_player*, void* parent_hwnd, int w, int h, const char* preset_dir_utf8, powerbay_viz** out);
POWERBAY_API void powerbay_viz_destroy(powerbay_viz*);
POWERBAY_API void* powerbay_viz_hwnd(const powerbay_viz*);
POWERBAY_API int powerbay_viz_step(powerbay_viz*, int dir /* 1 siguiente, -1 anterior */, int hard_cut);
/* auto_change_s: segundos entre cambios de preset (0 = manual). */
POWERBAY_API int powerbay_viz_set_options(powerbay_viz*, int auto_change_s, int shuffle);
POWERBAY_API int powerbay_viz_preset_name(powerbay_viz*, char* utf8_buf, int cap);
POWERBAY_API int powerbay_viz_preset_count(const powerbay_viz*);

/* ---- Forma de onda (waveseek) ---- */
/* Decodifica el archivo (o el rango [start_ms,end_ms) de una pista CUE) y escribe en 'out' el pico absoluto (0..1) de cada uno de 'buckets'
 * tramos iguales. No necesita reproductor; bloquea hasta terminar (llamar desde un hilo de fondo). Devuelve buckets o un error negativo. */
POWERBAY_API int powerbay_waveform(const char* utf8_path, int64_t start_ms, int64_t end_ms, int buckets, float* out);

POWERBAY_API const char* powerbay_last_error(const powerbay_player*);

#ifdef __cplusplus
}
#endif
#endif
