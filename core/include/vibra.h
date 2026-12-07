#ifndef VIBRA_H
#define VIBRA_H
/* API C estable del core. Sin excepciones ni tipos C++ cruzando el borde. Cadenas UTF-8. */
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#  ifdef VIBRA_BUILDING
#    define VIBRA_API __declspec(dllexport)
#  else
#    define VIBRA_API __declspec(dllimport)
#  endif
#else
#  define VIBRA_API __attribute__((visibility("default")))
#endif

#define VIBRA_ABI_VERSION 8

enum { VIBRA_OK = 0, VIBRA_E_OPEN = -1, VIBRA_E_FORMAT = -2, VIBRA_E_DEVICE = -3, VIBRA_E_ARG = -4, VIBRA_E_RATE = -5 };
enum { VIBRA_STATE_IDLE = 0, VIBRA_STATE_PLAYING = 1, VIBRA_STATE_PAUSED = 2, VIBRA_STATE_ENDED = 3 };

typedef struct vibra_player vibra_player; /* handle opaco */

VIBRA_API int vibra_abi_version(void);
VIBRA_API int vibra_version(void);       /* major*10000 + minor*100 + patch */
VIBRA_API int vibra_pointer_bits(void);  /* 32 o 64: bits del proceso */

VIBRA_API int  vibra_player_create(vibra_player** out);
VIBRA_API void vibra_player_destroy(vibra_player*);

/* ReplayGain de la pista, tal como está en sus etiquetas. NAN = sin dato. rg = NULL = sin etiquetas. */
typedef struct { float track_gain_db, track_peak, album_gain_db, album_peak; } vibra_rg;

/* vibra_open / vibra_set_next devuelven el "serial" (>0) de la pista, o un error (<0).
 * [start_ms, end_ms) delimita una pista CUE dentro del archivo; end_ms < 0 = hasta el final.
 * set_next encadena sin hueco (gapless) cuando termina la actual. */
VIBRA_API int  vibra_open(vibra_player*, const char* utf8_path, int64_t start_ms, int64_t end_ms, const vibra_rg* rg);
VIBRA_API int  vibra_set_next(vibra_player*, const char* utf8_path, int64_t start_ms, int64_t end_ms, const vibra_rg* rg);
VIBRA_API void vibra_clear_next(vibra_player*);
VIBRA_API int  vibra_play(vibra_player*);
VIBRA_API int  vibra_pause(vibra_player*);
VIBRA_API int  vibra_seek(vibra_player*, int64_t ms);      /* relativo a la pista que se oye */
VIBRA_API int  vibra_set_volume(vibra_player*, float gain); /* 0..2 */
/* Pista que se OYE ahora: serial, posición y duración (ms). Sondear ~10 veces/s. */
VIBRA_API int  vibra_position(const vibra_player*, int* serial, int64_t* pos_ms, int64_t* dur_ms);
VIBRA_API int  vibra_state(const vibra_player*);
/* ---- DSP (seguro desde cualquier hilo; se aplica en el siguiente bloque de audio) ---- */
#define VIBRA_BAND_PEAK 0
#define VIBRA_BAND_LOWSHELF 1
#define VIBRA_BAND_HIGHSHELF 2
#define VIBRA_MAX_BANDS 32
typedef struct { int32_t type; float freq; float q; float gain_db; } vibra_band;

VIBRA_API int vibra_set_eq(vibra_player*, int enabled, float preamp_db, const vibra_band* bands, int n);
VIBRA_API int vibra_set_tone(vibra_player*, int enabled, float bass_db, float treble_db);
VIBRA_API int vibra_set_limiter(vibra_player*, int enabled, float ceiling_db);
/* Respuesta en frecuencia (dB) de preamp + bandas, para dibujar la curva. No necesita un reproductor. */
VIBRA_API int vibra_eq_response(float preamp_db, const vibra_band* bands, int n, int sample_rate,
                                const float* freqs, int count, float* out_db);

/* mode: 0 apagado, 1 pista, 2 álbum (cae a pista si falta). preamp_db se suma a pistas con etiqueta; fallback_db
 * se usa en pistas sin etiqueta. prevent_clip limita la ganancia para que pico*ganancia <= 1. */
VIBRA_API int vibra_set_replaygain(vibra_player*, int mode, float preamp_db, float fallback_db, int prevent_clip);
/* Crossfade entre pistas encadenadas con vibra_set_next; 0 = gapless puro. Curva de potencia constante. */
VIBRA_API int vibra_set_crossfade(vibra_player*, int ms);

/* ---- Salida ---- */
/* Dispositivos de reproducción. index -1 = el predeterminado de Windows. */
VIBRA_API int vibra_output_count(vibra_player*);
VIBRA_API int vibra_output_name(vibra_player*, int index, char* utf8_buf, int cap);
/* exclusive: WASAPI exclusivo (bit-perfect si no hay DSP). follow_rate: en exclusivo, abrir el dispositivo a la tasa del
 * archivo (sin remuestreo). dither: TPDF al convertir a 16/24 bit cuando la señal fue procesada. Reabre la pista actual. */
VIBRA_API int vibra_set_output(vibra_player*, int index, int exclusive, int follow_rate, int dither);
VIBRA_API int vibra_output_state(const vibra_player*, int* rate, int* bits, int* exclusive);

/* ---- Visualización ---- */
/* Últimos 'frames' (<= 4096) estéreo intercalados de lo que suena (tras DSP, antes del volumen). Devuelve los frames reales (el resto va a ceros). */
VIBRA_API int vibra_pcm_tap(vibra_player*, float* stereo, int frames);
/* Espectro en 'bands' (4..256) bandas logarítmicas de 20 Hz a 20 kHz, en dBFS (-100..0). */
VIBRA_API int vibra_spectrum(vibra_player*, float* db, int bands);

/* ---- Visualizador projectM (solo Windows) ---- */
typedef struct vibra_viz vibra_viz;
/* Crea una ventana hija de 'parent_hwnd' (llamar desde el hilo de UI) con contexto OpenGL y un hilo de render que alimenta projectM con lo que suena.
 * preset_dir: carpeta con presets .milk (se recorre recursivamente; puede ser NULL). */
VIBRA_API int vibra_viz_create(vibra_player*, void* parent_hwnd, int w, int h, const char* preset_dir_utf8, vibra_viz** out);
VIBRA_API void vibra_viz_destroy(vibra_viz*);
VIBRA_API void* vibra_viz_hwnd(const vibra_viz*);
VIBRA_API int vibra_viz_step(vibra_viz*, int dir /* 1 siguiente, -1 anterior */, int hard_cut);
/* auto_change_s: segundos entre cambios de preset (0 = manual). */
VIBRA_API int vibra_viz_set_options(vibra_viz*, int auto_change_s, int shuffle);
VIBRA_API int vibra_viz_preset_name(vibra_viz*, char* utf8_buf, int cap);
VIBRA_API int vibra_viz_preset_count(const vibra_viz*);

/* ---- Forma de onda (waveseek) ---- */
/* Decodifica el archivo (o el rango [start_ms,end_ms) de una pista CUE) y escribe en 'out' el pico absoluto (0..1) de cada uno de 'buckets'
 * tramos iguales. No necesita reproductor; bloquea hasta terminar (llamar desde un hilo de fondo). Devuelve buckets o un error negativo. */
VIBRA_API int vibra_waveform(const char* utf8_path, int64_t start_ms, int64_t end_ms, int buckets, float* out);

VIBRA_API const char* vibra_last_error(const vibra_player*);

#ifdef __cplusplus
}
#endif
#endif
