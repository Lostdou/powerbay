# Catálogo AutoEq

- `autoeq.db` — 10 328 correcciones paramétricas de auriculares. Los datos son de AutoEq,
  <https://github.com/jaakkopasanen/AutoEq> (licencia MIT, © Jaakko Pasanen y colaboradores).
  Tabla `autoeq(id, name, source, preamp, bands)`; `bands` = `TIPO:Hz:Q:dB;…` con TIPO `PK` | `LS` | `HS`.
  El preamp es el de seguridad (−pico de la respuesta combinada).

El buscador de la pantalla Sonido consulta `autoeq.db` (`AutoEqCatalog`); "Importar .txt…" sigue aceptando un `ParametricEQ.txt` suelto.
