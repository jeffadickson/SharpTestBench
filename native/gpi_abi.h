#pragma once
/*
 * SharpTestBench Standalone Simulator GPI Interface Header (MIT License)
 *
 * Declares the 37 simulator adapter C entry points implemented directly by
 * SharpTestBench's own standalone IEEE 1800 VPI backend (native/stb_vpi.cpp)
 * and consumed by native/abi.cpp. Zero cocotb or Python dependencies.
 */

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef void *gpi_sim_hdl;
typedef void *gpi_cb_hdl;
typedef void *gpi_iterator_hdl;

typedef enum gpi_objtype_e {
    GPI_UNKNOWN = 0,
    GPI_MEMORY = 1,
    GPI_MODULE = 2,
    GPI_ARRAY = 6,
    GPI_ENUM = 7,
    GPI_STRUCTURE = 8,
    GPI_REAL = 9,
    GPI_INTEGER = 10,
    GPI_STRING = 11,
    GPI_FIXED_STRING = 12,
    GPI_GENARRAY = 13,
    GPI_PACKAGE = 14,
    GPI_PACKED = 15,
    GPI_LOGIC = 16,
    GPI_LOGIC_ARRAY = 17
} gpi_objtype;

typedef enum gpi_set_action_e {
    GPI_DEPOSIT = 0,
    GPI_FORCE = 1,
    GPI_RELEASE = 2,
    GPI_NO_DELAY = 3
} gpi_set_action;

typedef enum gpi_edge_e {
    GPI_VALUE_CHANGE = 0,
    GPI_RISING = 1,
    GPI_FALLING = 2
} gpi_edge;

typedef enum gpi_discovery_e {
    GPI_AUTO = 0,
    GPI_OBJECTS = 1
} gpi_discovery;

typedef enum gpi_range_dir_e {
    GPI_RANGE_DOWN = -1,
    GPI_RANGE_NO_DIR = 0,
    GPI_RANGE_UP = 1
} gpi_range_dir;

typedef uint32_t gpi_iterator_sel;

typedef int (*gpi_cb_func)(void *);

gpi_cb_hdl gpi_register_start_of_sim_time_callback(gpi_cb_func func, void *cb_data);
gpi_cb_hdl gpi_register_end_of_sim_time_callback(gpi_cb_func func, void *cb_data);
gpi_cb_hdl gpi_register_timed_callback(gpi_cb_func func, void *cb_data, uint64_t time);
gpi_cb_hdl gpi_register_value_change_callback(gpi_cb_func func, void *cb_data, gpi_sim_hdl handle, int edge);
gpi_cb_hdl gpi_register_readonly_callback(gpi_cb_func func, void *cb_data);
gpi_cb_hdl gpi_register_readwrite_callback(gpi_cb_func func, void *cb_data);
gpi_cb_hdl gpi_register_nexttime_callback(gpi_cb_func func, void *cb_data);
int gpi_remove_cb(gpi_cb_hdl cb_hdl);

gpi_sim_hdl gpi_get_root_handle(const char *name);
gpi_sim_hdl gpi_get_handle_by_name(gpi_sim_hdl parent, const char *name, gpi_discovery discovery_method);
gpi_sim_hdl gpi_get_handle_by_index(gpi_sim_hdl parent, int32_t index);

int gpi_get_num_elems(gpi_sim_hdl handle);
int gpi_get_range_left(gpi_sim_hdl handle);
int gpi_get_range_right(gpi_sim_hdl handle);
gpi_range_dir gpi_get_range_dir(gpi_sim_hdl handle);
gpi_objtype gpi_get_object_type(gpi_sim_hdl handle);
int gpi_is_signed(gpi_sim_hdl handle);
int gpi_is_constant(gpi_sim_hdl handle);

const char *gpi_get_signal_name_str(gpi_sim_hdl handle);
const char *gpi_get_signal_fullname_str(gpi_sim_hdl handle);
const char *gpi_get_signal_type_str(gpi_sim_hdl handle);
const char *gpi_get_definition_name(gpi_sim_hdl handle);
const char *gpi_get_definition_file(gpi_sim_hdl handle);

const char *gpi_get_signal_value_binstr(gpi_sim_hdl handle);
long gpi_get_signal_value_long(gpi_sim_hdl handle);
double gpi_get_signal_value_real(gpi_sim_hdl handle);
const char *gpi_get_signal_value_str(gpi_sim_hdl handle);

void gpi_set_signal_value_binstr(gpi_sim_hdl handle, const char *str, gpi_set_action action);
void gpi_set_signal_value_int(gpi_sim_hdl handle, int32_t value, gpi_set_action action);
void gpi_set_signal_value_real(gpi_sim_hdl handle, double value, gpi_set_action action);
void gpi_set_signal_value_str(gpi_sim_hdl handle, const char *str, gpi_set_action action);

gpi_iterator_hdl gpi_iterate(gpi_sim_hdl base, uint32_t type);
gpi_sim_hdl gpi_next(gpi_iterator_hdl iterator);

void gpi_get_sim_time(uint32_t *high, uint32_t *low);
void gpi_get_sim_precision(int32_t *precision);
const char *gpi_get_simulator_product(void);
void gpi_finish(void);

#ifdef __cplusplus
}
#endif
