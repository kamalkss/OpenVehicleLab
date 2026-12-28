idf_component_register(
    SRCS "app_main.cpp"
    INCLUDE_DIRS "."
    REQUIRES
        ovl_protocol
        ovl_capture
        esp_driver_usb_serial_jtag
        esp_timer
        esp_system
        freertos
)

target_compile_options(${COMPONENT_LIB} PRIVATE
    $<$<COMPILE_LANGUAGE:CXX>:-std=c++17>
    -Wall
    -Wextra
    -Werror
)
