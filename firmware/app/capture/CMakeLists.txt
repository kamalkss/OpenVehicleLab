cmake_minimum_required(VERSION 3.16)
project(ovl_firmware_capture_suite LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_subdirectory(${CMAKE_CURRENT_SOURCE_DIR}/../../protocol ${CMAKE_CURRENT_BINARY_DIR}/protocol_build)

add_library(ovl_firmware_capture STATIC
    src/capture_control_v2.cpp
    src/capture_trigger.cpp
    src/passive_can_session.cpp
    src/synthetic_capture_session.cpp
)

target_include_directories(ovl_firmware_capture PUBLIC
    ${CMAKE_CURRENT_SOURCE_DIR}/include
)

target_link_libraries(ovl_firmware_capture PUBLIC ovl_wire)

if (MSVC)
    target_compile_options(ovl_firmware_capture PRIVATE /W4 /WX)
else()
    target_compile_options(ovl_firmware_capture PRIVATE -Wall -Wextra -Wpedantic -Werror)
endif()

enable_testing()

add_executable(ovl_firmware_capture_tests tests/capture_tests.cpp)
target_link_libraries(ovl_firmware_capture_tests PRIVATE ovl_firmware_capture)

if (MSVC)
    target_compile_options(ovl_firmware_capture_tests PRIVATE /W4 /WX)
else()
    target_compile_options(ovl_firmware_capture_tests PRIVATE -Wall -Wextra -Wpedantic -Werror)
endif()

add_test(NAME ovl_firmware_capture_unit_tests COMMAND ovl_firmware_capture_tests)
