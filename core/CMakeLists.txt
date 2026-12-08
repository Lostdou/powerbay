cmake_minimum_required(VERSION 3.25)
project(powerbaycore VERSION 0.0.3 LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# FFmpeg viene de vcpkg (toolchain en CMakePresets.json)
find_package(FFMPEG REQUIRED)
find_package(PkgConfig REQUIRED)
pkg_check_modules(SOXR REQUIRED IMPORTED_TARGET soxr)
find_package(projectM4 REQUIRED)
find_package(projectM4Playlist REQUIRED)
find_package(GLEW REQUIRED)

add_library(powerbaycore_obj OBJECT src/decoder.cpp src/dsp.cpp src/player.cpp src/miniaudio_impl.cpp src/viz.cpp)
target_include_directories(powerbaycore_obj PUBLIC include src)
target_include_directories(powerbaycore_obj SYSTEM PUBLIC ${FFMPEG_INCLUDE_DIRS})
target_link_directories(powerbaycore_obj PUBLIC ${FFMPEG_LIBRARY_DIRS})
target_link_libraries(powerbaycore_obj PUBLIC ${FFMPEG_LIBRARIES} PkgConfig::SOXR libprojectM::projectM libprojectM::playlist GLEW::GLEW opengl32 crypt32)
target_compile_definitions(powerbaycore_obj PUBLIC
  POWERBAY_BUILDING
  POWERBAY_VER_MAJOR=${PROJECT_VERSION_MAJOR}
  POWERBAY_VER_MINOR=${PROJECT_VERSION_MINOR}
  POWERBAY_VER_PATCH=${PROJECT_VERSION_PATCH})
if(MSVC)
  target_compile_options(powerbaycore_obj PRIVATE /W4 /permissive- /utf-8)
endif()

add_library(powerbaycore SHARED)
target_link_libraries(powerbaycore PRIVATE powerbaycore_obj)

enable_testing()
add_executable(core_tests tests/core_tests.cpp)
target_link_libraries(core_tests PRIVATE powerbaycore_obj)
add_test(NAME core_tests COMMAND core_tests)

if(WIN32)   # prueba manual (no es parte de ctest)
  add_executable(viz_smoke tests/viz_smoke.cpp)
  target_link_libraries(viz_smoke PRIVATE powerbaycore_obj user32)
endif()
