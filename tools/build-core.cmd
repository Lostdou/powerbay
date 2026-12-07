@echo off
rem Uso: tools\build-core.cmd x64|x86   (configura MSVC, compila core y corre ctest en x64)
setlocal
set ARCH=%1
if "%ARCH%"=="" set ARCH=x64
set VS=D:\Microsoft\VisualStudio\18\Community
set PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%
call "%VS%\VC\Auxiliary\Build\vcvarsall.bat" %ARCH% >nul || exit /b 1
set PATH=%VS%\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin;%VS%\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja;%PATH%
cd /d "%~dp0..\core" || exit /b 1
cmake --preset %ARCH% || exit /b 1
cmake --build --preset %ARCH% || exit /b 1
if "%ARCH%"=="x64" ctest --test-dir ..\build\x64 --output-on-failure || exit /b 1
