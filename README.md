# Vibra (nombre en clave)

Reproductor de música para Windows (x86/x64), proyecto académico inspirado en el comportamiento
de un reproductor Android. Nombre en clave `Vibra`: se rebrandea antes de publicar.

- `core/`      motor de audio en C++20 (DLL, API en C)
- `src/`       .NET: `Core.Interop` (P/Invoke) y apps

Build core (x64):
    cmake --preset x64 && cmake --build --preset x64
Smoke test del puente .NET -> C++:
    dotnet run --project src/Smoke
