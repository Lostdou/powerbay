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

#define VIBRA_ABI_VERSION 3

enum { VIBRA_OK = 0, VIBRA_E_OPEN = -1, VIBRA_E_FORMAT = -2, VIBRA_E_DEVICE = -3, VIBRA_E_ARG = -4 };
enum { VIBRA_STATE_IDLE = 0, VIBRA_STATE_PLAYING = 1, VIBRA_STATE_PAUSED = 2, VIBRA_STATE_ENDED = 3 };

typedef struct vibra_player vibra_player; /* handle opaco */

VIBRA_API int vibra_abi_version(void);
VIBRA_API int vibra_version(void);       /* major*10000 + minor*100 + patch */
VIBRA_API int vibra_pointer_bits(void);  /* 32 o 64: bits del proceso */

VIBRA_API int  vibra_player_create(vibra_player** out);
VIBRA_API void vibra_player_destroy(vibra_player*);

/* vibra_open / vibra_set_next devuelven el "serial" (>0) de la pista, o un error (<0).
 * [start_ms, end_ms) delimita una pista CUE dentro del archivo; end_ms < 0 = hasta el final.
 * set_next encadena sin hueco (gapless) cuando termina la actual. */
VIBRA_API int  vibra_open(vibra_player*, const char* utf8_path, int64_t start_ms, int64_t end_ms);
VIBRA_API int  vibra_set_next(vibra_player*, const char* utf8_path, int64_t start_ms, int64_t end_ms);
VIBRA_API void vibra_clear_next(vibra_player*);
VIBRA_API int  vibra_play(vibra_player*);
VIBRA_API int  vibra_pause(vibra_player*);
VIBRA_API int  vibra_seek(vibra_player*, int64_t ms);      /* relativo a la pista que se oye */
VIBRA_API int  vibra_set_volume(vibra_player*, float gain); /* 0..2 */
/* Pista que se OYE ahora: serial, posición y duración (ms). Sondear ~10 veces/s. */
VIBRA_API int  vibra_position(const vibra_player*, int* serial, int64_t* pos_ms, int64_t* dur_ms);
VIBRA_API int  vibra_state(const vibra_player*);
VIBRA_API const char* vibra_last_error(const vibra_player*);

#ifdef __cplusplus
}
#endif
#endif
