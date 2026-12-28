if((IDF_VERSION_MAJOR GREATER 5) OR (IDF_VERSION_MAJOR EQUAL 5 AND IDF_VERSION_MINOR GREATER_EQUAL 3))
    set(OVL_PLATFORM_REQUIRES esp_driver_usb_serial_jtag esp_driver_twai)
else()
    set(OVL_PLATFORM_REQUIRES driver)
endif()

idf_component_register(
    SRCS "app_main.cpp"
    INCLUDE_DIRS "."
    REQUIRES
        ovl_protocol
        ovl_capture
        ${OVL_PLATFORM_REQUIRES}
        esp_timer
        esp_system
        freertos
)

target_compile_options(${COMPONENT_LIB} PRIVATE
    $<$<COMPILE_LANGUAGE:CXX>:-std=gnu++17>
    -Wall
    -Wextra
    -Werror
)
