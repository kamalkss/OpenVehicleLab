idf_component_register(
    SRCS
        "${CMAKE_CURRENT_LIST_DIR}/../../../protocol/src/crc32c.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/../../../protocol/src/cobs.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/../../../protocol/src/wire_codec.cpp"
    INCLUDE_DIRS
        "${CMAKE_CURRENT_LIST_DIR}/../../../protocol/include"
)

target_compile_options(${COMPONENT_LIB} PRIVATE
    $<$<COMPILE_LANGUAGE:CXX>:-std=c++17>
    -Wall
    -Wextra
    -Werror
)
