idf_component_register(
    SRCS
        "${CMAKE_CURRENT_LIST_DIR}/../../../app/capture/src/capture_control_v2.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/../../../app/capture/src/capture_trigger.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/../../../app/capture/src/passive_can_session.cpp"
        "${CMAKE_CURRENT_LIST_DIR}/../../../app/capture/src/synthetic_capture_session.cpp"
    INCLUDE_DIRS
        "${CMAKE_CURRENT_LIST_DIR}/../../../app/capture/include"
    REQUIRES
        ovl_protocol
)

target_compile_options(${COMPONENT_LIB} PRIVATE
    $<$<COMPILE_LANGUAGE:CXX>:-std=c++17>
    -Wall
    -Wextra
    -Werror
)
