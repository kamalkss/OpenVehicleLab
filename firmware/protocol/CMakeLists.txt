cmake_minimum_required(VERSION 3.16)
project(ovl_wire_protocol LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(ovl_wire STATIC
    src/crc32c.cpp
    src/cobs.cpp
    src/wire_codec.cpp
)

target_include_directories(ovl_wire PUBLIC
    ${CMAKE_CURRENT_SOURCE_DIR}/include
)

if (MSVC)
    target_compile_options(ovl_wire PRIVATE /W4 /WX)
else()
    target_compile_options(ovl_wire PRIVATE -Wall -Wextra -Wpedantic -Werror)
endif()

enable_testing()

add_executable(ovl_wire_tests tests/protocol_tests.cpp)
target_link_libraries(ovl_wire_tests PRIVATE ovl_wire)
if (MSVC)
    target_compile_options(ovl_wire_tests PRIVATE /W4 /WX)
else()
    target_compile_options(ovl_wire_tests PRIVATE -Wall -Wextra -Wpedantic -Werror)
endif()

add_test(NAME ovl_wire_unit_tests COMMAND ovl_wire_tests)

add_executable(ovl_wire_fixture_producer tests/wire_fixture_producer.cpp)
target_link_libraries(ovl_wire_fixture_producer PRIVATE ovl_wire)
if (MSVC)
    target_compile_options(ovl_wire_fixture_producer PRIVATE /W4 /WX)
else()
    target_compile_options(ovl_wire_fixture_producer PRIVATE -Wall -Wextra -Wpedantic -Werror)
endif()
