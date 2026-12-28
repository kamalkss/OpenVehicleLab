cmake_minimum_required(VERSION 3.16)
project(ovl_car_reader LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

if (MSVC)
    add_compile_options(/W4 /WX)
else()
    add_compile_options(-Wall -Wextra -Wpedantic -Werror)
endif()

add_library(ovl_car_reader STATIC
    src/car_reader.cpp
    ../pretend_car/src/pretend_car.cpp
)
target_include_directories(ovl_car_reader PUBLIC
    include
    ../pretend_car/include
    ../../protocol/include
)

enable_testing()

add_executable(ovl_car_reader_tests tests/car_reader_tests.cpp)
target_link_libraries(ovl_car_reader_tests PRIVATE ovl_car_reader)
add_test(NAME ovl_car_reader_unit_tests COMMAND ovl_car_reader_tests)

# The real reader logic joined to the pretend car over stdin/stdout, for the C# end-to-end tests. Not for a device.
find_package(Threads REQUIRED)
add_executable(ovl_car_reader_sim tests/car_reader_sim.cpp)
target_link_libraries(ovl_car_reader_sim PRIVATE ovl_car_reader Threads::Threads)
