# Integración con Spotify y Tidal (plan)

Estado: **diseño, sin código**. Fecha de la investigación: 2026-12-07. Lo de los portales sale de búsquedas web; las partes marcadas
*(verificar)* hay que confirmarlas en `developer.spotify.com` / `developer.tidal.com` con cuenta de desarrollador antes de construir.

## Lo que decide todo: el audio de streaming no pasa por nuestro motor

PowerBay procesa PCM propio (ring → EQ → tono → espacio → reverb → limitador → visualizador). Ni Spotify ni Tidal entregan PCM ni archivos
a terceros: el audio sale por su propio reproductor (SDK) con DRM. Consecuencias:

| Función de PowerBay | Archivos locales | Spotify / Tidal |
|---|---|---|
| EQ, tono, balance, reverb, tempo, limitador, ReplayGain | sí | **no** (no hay acceso al audio) |
| Visualizador projectM / espectro (usa `pcm_tap`) | sí | **no** (solo un visualizador "sin audio", p. ej. animación libre) |
| Cola, carátula, título, letra, temporizador, me gusta | sí | sí (metadatos y control) |
| Waveseek | sí | no |

Hay que decirlo en la UI ("Streaming: los efectos de sonido no aplican") y no intentar capturar la salida del sistema: viola los términos de ambos servicios.

## Spotify (developer.spotify.com)

- **Auth**: Authorization Code + PKCE (app de escritorio, sin secreto), redirect a `http://127.0.0.1:<puerto>/callback` con listener local o esquema propio.
- **Metadatos**: Web API (búsqueda, playlists, biblioteca, álbumes, cola). Sirve para poblar una sección "Spotify" de la biblioteca.
- **Reproducción**, dos caminos:
  1. **Control remoto (Spotify Connect, recomendado)**: PowerBay manda `play/pause/seek/next/volume` por la Web API al dispositivo activo del usuario (la app de Spotify). Cero audio propio; requiere **Premium** (los endpoints de control son solo Premium).
  2. **Web Playback SDK** dentro de un WebView2 oculto: PowerBay se vuelve un dispositivo Connect más. Requiere Premium (no Lite/Mini) y que el usuario interactúe para iniciar. La referencia del SDK dice que la plataforma no sirve para "integraciones de streaming comerciales" ni para alterar el contenido.
- **Límites de cuota (importan)**: el modo desarrollo quedó en **5 usuarios** y exige que el desarrollador tenga Premium (cambio de feb 2026). El modo extendido se reserva a organizaciones con negocio registrado y ~250 000 usuarios activos (criterio desde may 2025); los individuos no pueden aplicar. Conclusión: **solo uso personal / amigos**; no se puede distribuir a un público general.
- `audio-features`/`audio-analysis` y otros endpoints están deprecados o bloqueados para apps nuevas: no contar con ellos.

## Tidal (developer.tidal.com)

- **Auth**: OAuth 2.0 Authorization Code + PKCE para contexto de usuario; Client Credentials solo para catálogo sin usuario. Hay paquetes oficiales del SDK (`@tidal-music/auth` para web, SDK Android/iOS).
- **Datos**: API v2 (`openapi.tidal.com/v2`, estilo JSON:API): catálogo, búsqueda, playlists, favoritos.
- **Reproducción**: según fuentes secundarias, el audio solo se obtiene con los **Player SDK oficiales** (Web, iOS, Android); la Playback API entrega manifiestos firmados y exige el scope de playback. No hay SDK nativo de Windows conocido → camino viable: Web SDK en WebView2 *(verificar)*. Una discusión antigua decía que las apps web solo reproducían previews *(verificar si sigue siendo así)*.
- Términos: existen "términos de desarrollador" separados *(leerlos antes de empezar: uso comercial, atribución, límites de uso)*.

## Cómo encaja en la arquitectura

1. **Fuentes de pistas** (`ITrackSource`): hoy todo es `Track` con ruta de archivo. Agregar un origen (`Local`, `Spotify`, `Tidal`) y un `Uri` remoto (`spotify:track:…`). La biblioteca SQLite guarda las pistas remotas solo cuando el usuario las agrega a una playlist propia.
2. **Backends de reproducción** (`IPlaybackBackend`): `LocalBackend` = el core actual; `SpotifyConnectBackend` y `TidalWebBackend` implementan play/pause/seek/volumen/posición contra sus APIs. `MainViewModel` elige según el origen de la pista actual; la cola puede mezclar orígenes, pero **sin gapless ni crossfade entre backends**.
3. **Pantalla Sonido**: con una pista de streaming se deshabilitan EQ/Knobs/Reverb con un aviso; Volumen sigue funcionando (volumen del servicio).
4. **Credenciales**: los tokens de refresco van a Windows Credential Locker / DPAPI, nunca en `settings` en claro. El Client ID es público (PKCE); no hay secreto en el binario.
5. **Visualizador**: con streaming, solo un modo sin análisis de audio (o inactivo).

## Etapas (cada una usable sola)

| Etapa | Contenido | Criterio de listo |
|---|---|---|
| S0 | Registrar app en ambos portales, leer términos de desarrollador, confirmar dudas *(verificar)* | Client IDs de desarrollo y decisión explícita de alcance (personal) |
| S1 | OAuth PKCE + listener local + almacén de tokens, pantalla "Cuentas" | Iniciar/cerrar sesión; token se renueva solo |
| S2 | Spotify: biblioteca y búsqueda (solo lectura) | Ver playlists y buscar; datos cacheados |
| S3 | Spotify Connect como backend (play/pause/seek/cola/volumen) | Mini-reproductor controla la app de Spotify; posición sincronizada |
| S4 | Tidal: auth + catálogo + playlists | Igual que S2 |
| S5 | Tidal: reproducción vía Web SDK en WebView2 (si los términos y el acceso a full-track lo permiten) | Reproduce pista completa o se descarta con motivo |
| S6 | Cola mixta y favoritos entre orígenes | Cola con pistas locales y remotas |

## Recomendación

Hacer S0 primero (barato, desbloquea las dudas). Después **Spotify por Connect (S1–S3)**: es lo más estable, no toca audio y respeta los términos; el
tope de 5 usuarios lo hace apto para uso personal. Tidal (S4–S5) depende de que el portal dé full-track a apps de terceros; si solo da previews, se
limita a catálogo/playlists. Ninguno de los dos permitirá aplicar el DSP propio: ese es el límite estructural, no un pendiente.

## Addendum: cómo reproducen otros clientes (investigado 2026-12-08)

La afirmación "no hay PCM" vale solo para los caminos oficiales. Otros clientes obtienen PCM por vías no oficiales:

| Repo | Cómo suena | ¿PCM propio (DSP posible)? | Vía |
|---|---|---|---|
| spotifast (Rust, egui) | librespot + salida cpal/rodio; EQ propio de 10 bandas, balance, mono, MilkDrop. Desde 0.15 ofrece también **Spotify Soloist** | librespot: sí. Soloist: solo en Linux (PipeWire) y macOS 14.2+; en Windows solo visualizadores, **sin EQ audible** | librespot = no oficial; Soloist = oficial |
| spotifust (Rust, iced) | librespot embebido (sesión, descifrado AES-128, descarga de chunks) → PCM → rodio | sí | no oficial |
| lumitide (Rust, ratatui) | API privada de Tidal con client ID sacado de la app de escritorio, descifra FLAC (AES-128-CTR, clave maestra "conocida") → symphonia → cpal | sí | no oficial, rompe cuando Tidal cambia la API |
| ttydal (Python) | `tidalapi` (no oficial) → URL de stream a **mpv** | solo vía filtros de mpv | no oficial |
| tidalt (Go) | API de Tidal → FLAC por ALSA `hw:` directo (bit-perfect) | sí (en Linux) | no oficial |
| ratidal (Rust) | FLAC en fMP4 sobre DASH decodificado con rodio (solo leí el post del foro; no el repo) | sí | no oficial |

Lo oficial relevante: **Spotify Soloist** (agosto 2026) es un cliente headless oficial, existe para Windows x86_64 (no 32 bits), reproduce por WASAPI en la salida predeterminada,
caduca a los 90 días, exige una API key del dashboard y se controla por un WebSocket local (`--ws`). No expone audio.

Las vías no oficiales usan protocolos reverso-ingenierizados y esquivan el DRM; violan los términos de ambos servicios y pueden costar la cuenta. No se construyen sin decisión explícita de los titulares.

Fuentes: [Web Playback SDK](https://developer.spotify.com/documentation/web-playback-sdk), [cuotas de Spotify](https://developer.spotify.com/documentation/web-api/concepts/quota-modes),
[criterios de acceso extendido](https://developer.spotify.com/blog/2025-04-15-updating-the-criteria-for-web-api-extended-access),
[cambio de feb 2026 (TechCrunch)](https://techcrunch.com/2026/02/06/spotify-changes-developer-mode-api-to-require-premium-accounts-limits-test-users/),
[TIDAL SDK](https://github.com/tidal-music/tidal-sdk), [resumen de la API de TIDAL (secundaria)](https://github.com/api-evangelist/tidal).

## Decisión final: metadatos oficiales + yt-dlp + nuestro core (implementado)

Spotify/Tidal solo aportan **qué canción es** (artista, título, duración, ISRC); el audio se busca en YouTube con yt-dlp y entra por el mismo core que un archivo
local, así que EQ, tono, espacio, reverb, tempo y visualizador funcionan igual. Nada se descarga: yt-dlp devuelve una URL directa y FFmpeg la lee por HTTPS.

```
API oficial (Spotify/Tidal) -> RemoteTrack{artista,título,duración,ISRC}
   -> yt-dlp ytsearch -> StreamMatcher (duración, canal "- Topic", título, sin live/cover/remix) -> id de video
   -> yt-dlp -J -f bestaudio -> URL directa + cabeceras (caduca: se re-resuelve)
   -> powerbay_set_http_headers + powerbay_open(url) -> DSP -> salida
```

Piezas (todas con tests): `PowerBay.Streaming` (RemoteTrack, StreamMatcher, YtDlp, StreamResolver), `core` (apertura http/https con reconexión, ABI 10),
`PlaybackController` (pista remota pendiente sin bloquear la UI, prefetch de la siguiente para gapless, no cuenta reproducciones de pistas fuera de la biblioteca)
y `OnlineService` en la app (botón «En línea» de la búsqueda = YouTube directo, servicio `yt`, sin matching).

Límites conocidos: la coincidencia es heurística (puede caer una versión distinta; se guarda el video elegido por pista); el audio es el de YouTube (Opus/AAC ~128-160 kbps),
no el lossless de Tidal; yt-dlp se rompe cuando YouTube cambia y hay que actualizarlo; las pistas en línea no se guardan en la cola restaurada; la API de Spotify en modo
desarrollo (feb 2026) pide Premium, 5 usuarios, y `/playlists/{id}/items` solo para listas propias o colaborativas; Tidal v2 (openapi.tidal.com/v2, OAuth PKCE en login.tidal.com) sin verificar contra la doc oficial.

## Cuentas de Spotify y TIDAL en la app (Menú ▸ Cuentas)

Sin sesión se ven los campos de credenciales; con sesión solo «Cerrar sesión» (al cerrarla vuelven los campos). Las credenciales se **validan antes de ocultarse**.

| | Spotify | TIDAL |
|---|---|---|
| Campos | Client ID + Client Secret | Client ID (PKCE, sin secret) |
| Validación | `client_credentials` contra `accounts.spotify.com/api/token` (rechaza ID/secret malos) y luego Authorization Code con el secret en cabecera Basic | Authorization Code + PKCE (`login.tidal.com/authorize`, `auth.tidal.com/v1/oauth2/token`) |
| Redirect URI (registrar en el portal) | `http://127.0.0.1:53682/callback` | `http://127.0.0.1:53683/callback` |
| Scopes | `playlist-read-private playlist-read-collaborative user-library-read` | `user.read collection.read playlists.read search.read` |
| Datos | `/search` (máx. 10 por pedido en modo desarrollo), `/me/playlists`, `/me/tracks`, `/playlists/{id}/items` (solo listas propias o colaborativas) | JSON:API en `openapi.tidal.com/v2`: `/searchResults/{q}/relationships/tracks`, `/playlists?filter[owners.id]=me`, `/userCollectionTracks/me/relationships/items`, `/tracks?filter[id]=…&include=artists,albums` |

Secretos: client secret y refresh tokens se guardan en la tabla `settings` cifrados con DPAPI (usuario de Windows); el Client ID va en claro. El login usa un receptor de redirect propio en 127.0.0.1 (socket, sin permisos de URL).
Uso: con una cuenta conectada, «En línea» busca en ella (metadatos oficiales) y las listas aparecen en Menú ▸ Spotify / TIDAL; cada pista se resuelve con yt-dlp y suena con el DSP. Sin cuentas, «En línea» busca directo en YouTube.
Límites conocidos: las pistas de TIDAL no traen carátula todavía; Spotify en modo desarrollo exige Premium al dueño de la app y 5 usuarios.

### Decisión sobre TIDAL (2026-12-08): solo metadatos
La documentación oficial (developer.tidal.com, API/SDK Overview) dice que el módulo Player del SDK es el único modo permitido para que terceros reproduzcan contenido de TIDAL (y solo previews; el Player existe para Web/Android/iOS, no para nuestro core). `/trackManifests` exige un nivel de acceso superior para pistas completas. Por eso en PowerBay TIDAL (y Spotify) aportan **solo metadatos y listas**; el audio sigue saliendo de yt-dlp. No se integran descargadores ni clientes que usen identidades o endpoints internos de apps oficiales.
