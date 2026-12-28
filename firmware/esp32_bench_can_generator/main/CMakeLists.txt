if((IDF_VERSION_MAJOR GREATER 5) OR (IDF_VERSION_MAJOR EQUAL 5 AND IDF_VERSION_MINOR GREATER_EQUAL 3))
    set(OVL_BENCH_REQUIRES esp_driver_twai)
else()
    set(OVL_BENCH_REQUIRES driver)
endif()

idf_component_register(
    SRCS "app_main.cpp"
    INCLUDE_DIRS "."
    REQUIRES
        ${OVL_BENCH_REQUIRES}
        freertos
)

target_compile_options(${COMPONENT_LIB} PRIVATE
    $<$<COMPILE_LANGUAGE:CXX>:-std=gnu++17>
    -Wall
    -Wextra
    -Werror
)
