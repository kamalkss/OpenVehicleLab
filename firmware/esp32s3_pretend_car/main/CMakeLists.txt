idf_component_register(
    SRCS "app_main.cpp" "../../app/pretend_car/src/pretend_car.cpp"
    INCLUDE_DIRS "." "../../app/car_reader/include" "../../app/pretend_car/include" "../../protocol/include"
    REQUIRES driver esp_timer esp_system freertos
)

target_compile_options(${COMPONENT_LIB} PRIVATE
    $<$<COMPILE_LANGUAGE:CXX>:-std=gnu++17>
    -Wall
    -Wextra
    -Werror
)
