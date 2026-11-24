/** @file abi.cpp
 * @brief Stable C ABI over the pinned simulator GPI implementation.
 *
 * All entry points run on the simulator thread after cs_bind_gpi succeeds.
 * Opaque object pointers are borrowed; this shim never dereferences GPI C++ objects.
 * Numeric ABI codes are frozen by the assertions below. The small forwarding
 * functions deliberately preserve GPI callback/setter behavior rather than adding
 * a second scheduler. Borrowed text must be copied before the next native call.
 */
#include "abi.h"
#include "gpi_abi.h"
#include "vpi_user.h"
#include <stdlib.h>
#include "platform.h"
#include <stdio.h>
#include <limits.h>

static_assert(__cplusplus >= 202002L, "Build the simulator bridge as C++20 or later");
static_assert(sizeof(int) == 4, "GPI int must be 32 bits");
static_assert(sizeof(long) <= 8, "GPI long must fit in int64_t");
static_assert(GPI_DEPOSIT == 0 && GPI_FORCE == 1 && GPI_RELEASE == 2 && GPI_NO_DELAY == 3, "Adapt GPI write actions");
static_assert(GPI_VALUE_CHANGE == 0 && GPI_RISING == 1 && GPI_FALLING == 2, "Adapt GPI edges");
static_assert(GPI_AUTO == 0 && GPI_OBJECTS == 1, "Adapt GPI discovery");
static_assert(GPI_RANGE_DOWN == -1 && GPI_RANGE_NO_DIR == 0 && GPI_RANGE_UP == 1, "Adapt GPI directions");
static_assert(GPI_UNKNOWN == 0 && GPI_MEMORY == 1 && GPI_MODULE == 2 && GPI_ARRAY == 6 &&
    GPI_ENUM == 7 && GPI_STRUCTURE == 8 && GPI_REAL == 9 && GPI_INTEGER == 10 && GPI_STRING == 11 &&
    GPI_FIXED_STRING == 12 && GPI_GENARRAY == 13 && GPI_PACKAGE == 14 && GPI_PACKED == 15 &&
    GPI_LOGIC == 16 && GPI_LOGIC_ARRAY == 17, "Adapt GPI object types");

// Exact standalone adapter function types avoid signature drift, including native long.
static decltype(&gpi_register_start_of_sim_time_callback) p_gpi_register_start_of_sim_time_callback;
static decltype(&gpi_register_timed_callback) p_gpi_register_timed_callback;
static decltype(&gpi_register_value_change_callback) p_gpi_register_value_change_callback;
static decltype(&gpi_register_readonly_callback) p_gpi_register_readonly_callback;
static decltype(&gpi_register_readwrite_callback) p_gpi_register_readwrite_callback;
static decltype(&gpi_register_nexttime_callback) p_gpi_register_nexttime_callback;
static decltype(&gpi_remove_cb) p_gpi_remove_cb;
static decltype(&gpi_get_root_handle) p_gpi_get_root_handle;
static decltype(&gpi_get_handle_by_name) p_gpi_get_handle_by_name;
static decltype(&gpi_get_handle_by_index) p_gpi_get_handle_by_index;
static decltype(&gpi_get_num_elems) p_gpi_get_num_elems;
static decltype(&gpi_get_range_left) p_gpi_get_range_left;
static decltype(&gpi_get_range_right) p_gpi_get_range_right;
static decltype(&gpi_get_object_type) p_gpi_get_object_type;
static decltype(&gpi_get_signal_name_str) p_gpi_get_signal_name_str;
static decltype(&gpi_get_signal_value_binstr) p_gpi_get_signal_value_binstr;
static decltype(&gpi_get_signal_value_real) p_gpi_get_signal_value_real;
static decltype(&gpi_get_signal_value_str) p_gpi_get_signal_value_str;
static decltype(&gpi_set_signal_value_binstr) p_gpi_set_signal_value_binstr;
static decltype(&gpi_set_signal_value_real) p_gpi_set_signal_value_real;
static decltype(&gpi_set_signal_value_str) p_gpi_set_signal_value_str;
static decltype(&gpi_iterate) p_gpi_iterate;
static decltype(&gpi_next) p_gpi_next;
static decltype(&gpi_get_sim_time) p_gpi_get_sim_time;
static decltype(&gpi_get_sim_precision) p_gpi_get_sim_precision;
static decltype(&gpi_finish) p_gpi_finish;
static decltype(&gpi_is_signed) p_gpi_is_signed;
static decltype(&gpi_get_simulator_product) p_gpi_get_simulator_product;
static decltype(&gpi_set_signal_value_int) p_gpi_set_signal_value_int;
static decltype(&gpi_get_range_dir) p_gpi_get_range_dir;
static decltype(&gpi_is_constant) p_gpi_is_constant;
static decltype(&gpi_get_signal_value_long) p_gpi_get_signal_value_long;
static decltype(&gpi_register_end_of_sim_time_callback) p_gpi_register_end_of_sim_time_callback;
static decltype(&gpi_get_signal_fullname_str) p_gpi_get_signal_fullname_str;
static decltype(&gpi_get_signal_type_str) p_gpi_get_signal_type_str;
static decltype(&gpi_get_definition_name) p_gpi_get_definition_name;
static decltype(&gpi_get_definition_file) p_gpi_get_definition_file;

/** @brief Return the fixed-width public ABI generation. */
uint32_t cs_abi_version(void) { return 1; }
/** @brief Bind every required simulator adapter export; return null or a borrowed diagnostic.
 * @details Retry is permitted after failure; callers must not use partial bindings.
 * The module is deliberately never unloaded because simulator callbacks and managed
 * delegates may outlive individual tests. Successful binding is simulator-thread-only
 * and idempotent; this static state is not a concurrent initialization primitive.
 */
const char *cs_bind_gpi(void) {
    static void *gpi;
    static int bound;
    static char error[512];
    if (bound) return NULL;
    void *loaded = NULL;
#ifdef _WIN32
    const wchar_t *wide_gpi = _wgetenv(L"CS_GPI_LIBRARY");
    const wchar_t *target_wide = (wide_gpi && *wide_gpi) ? wide_gpi : L"sharptestbench_vpi.dll";
    loaded = (void *)LoadLibraryW(target_wide);
    if (!loaded) {
        char utf8_path[256];
        int written = WideCharToMultiByte(CP_UTF8, 0, target_wide, -1, utf8_path, static_cast<int>(sizeof utf8_path), nullptr, nullptr);
        const char *display_path = written > 0 ? utf8_path : "sharptestbench_vpi.dll";
        snprintf(error, sizeof error, "%s: %s", display_path, dlerror());
        return error;
    }
#else
    const char *gpi_path = getenv("CS_GPI_LIBRARY");
    if (!gpi_path || !*gpi_path) {
#if defined(__APPLE__)
        gpi_path = "libsharptestbench_vpi.dylib";
#else
        gpi_path = "libsharptestbench_vpi.so";
#endif
    }
    loaded = dlopen(gpi_path, RTLD_NOW | RTLD_LOCAL);
    if (!loaded) { snprintf(error, sizeof error, "%s: %s", gpi_path, dlerror()); return error; }
#endif
    auto bind_symbol = [&]<typename T>(T &target, const char *name) -> const char * {
        target = reinterpret_cast<T>(dlsym(loaded, name));
        if (!target) {
            dlclose(loaded);
            snprintf(error, sizeof error, "missing GPI symbol: %s", name);
            return error;
        }
        return nullptr;
    };
    const char *missing = nullptr;
    if ((missing = bind_symbol(p_gpi_register_start_of_sim_time_callback, "gpi_register_start_of_sim_time_callback"))) return missing;
    if ((missing = bind_symbol(p_gpi_register_timed_callback, "gpi_register_timed_callback"))) return missing;
    if ((missing = bind_symbol(p_gpi_register_value_change_callback, "gpi_register_value_change_callback"))) return missing;
    if ((missing = bind_symbol(p_gpi_register_readonly_callback, "gpi_register_readonly_callback"))) return missing;
    if ((missing = bind_symbol(p_gpi_register_readwrite_callback, "gpi_register_readwrite_callback"))) return missing;
    if ((missing = bind_symbol(p_gpi_register_nexttime_callback, "gpi_register_nexttime_callback"))) return missing;
    if ((missing = bind_symbol(p_gpi_remove_cb, "gpi_remove_cb"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_root_handle, "gpi_get_root_handle"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_handle_by_name, "gpi_get_handle_by_name"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_handle_by_index, "gpi_get_handle_by_index"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_num_elems, "gpi_get_num_elems"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_range_left, "gpi_get_range_left"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_range_right, "gpi_get_range_right"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_object_type, "gpi_get_object_type"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_signal_name_str, "gpi_get_signal_name_str"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_signal_value_binstr, "gpi_get_signal_value_binstr"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_signal_value_real, "gpi_get_signal_value_real"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_signal_value_str, "gpi_get_signal_value_str"))) return missing;
    if ((missing = bind_symbol(p_gpi_set_signal_value_binstr, "gpi_set_signal_value_binstr"))) return missing;
    if ((missing = bind_symbol(p_gpi_set_signal_value_real, "gpi_set_signal_value_real"))) return missing;
    if ((missing = bind_symbol(p_gpi_set_signal_value_str, "gpi_set_signal_value_str"))) return missing;
    if ((missing = bind_symbol(p_gpi_iterate, "gpi_iterate"))) return missing;
    if ((missing = bind_symbol(p_gpi_next, "gpi_next"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_sim_time, "gpi_get_sim_time"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_sim_precision, "gpi_get_sim_precision"))) return missing;
    if ((missing = bind_symbol(p_gpi_finish, "gpi_finish"))) return missing;
    if ((missing = bind_symbol(p_gpi_is_signed, "gpi_is_signed"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_simulator_product, "gpi_get_simulator_product"))) return missing;
    if ((missing = bind_symbol(p_gpi_set_signal_value_int, "gpi_set_signal_value_int"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_range_dir, "gpi_get_range_dir"))) return missing;
    if ((missing = bind_symbol(p_gpi_is_constant, "gpi_is_constant"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_signal_value_long, "gpi_get_signal_value_long"))) return missing;
    if ((missing = bind_symbol(p_gpi_register_end_of_sim_time_callback, "gpi_register_end_of_sim_time_callback"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_signal_fullname_str, "gpi_get_signal_fullname_str"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_signal_type_str, "gpi_get_signal_type_str"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_definition_name, "gpi_get_definition_name"))) return missing;
    if ((missing = bind_symbol(p_gpi_get_definition_file, "gpi_get_definition_file"))) return missing;
    gpi = loaded;
    (void)gpi;
    bound = 1;
    return NULL;
}

/** @brief Register a callback for simulation startup; return an opaque callback handle or null on failure. Caller retains callback/data lifetime. */
void * cs_v1_gpi_register_start_of_sim_time_callback(cs_callback cb, void * data) { return p_gpi_register_start_of_sim_time_callback(cb, data); }
/** @brief Register a callback for delay simulator steps; return an opaque callback handle or null on failure. Caller retains callback/data lifetime. */
void * cs_v1_gpi_register_timed_callback(cs_callback cb, void * data, uint64_t delay) { return p_gpi_register_timed_callback(cb, data, delay); }
/** @brief Register a callback for the requested edge on signal; return an opaque callback handle or null on failure. Caller retains callback/data lifetime. */
void * cs_v1_gpi_register_value_change_callback(cs_callback cb, void * data, void * signal, int32_t edge) { return p_gpi_register_value_change_callback(cb, data, static_cast<gpi_sim_hdl>(signal), static_cast<gpi_edge>(edge)); }
/** @brief Register a callback for the read-only phase; return an opaque callback handle or null on failure. Caller retains callback/data lifetime. */
void * cs_v1_gpi_register_readonly_callback(cs_callback cb, void * data) { return p_gpi_register_readonly_callback(cb, data); }
/** @brief Register a callback for the read/write phase; return an opaque callback handle or null on failure. Caller retains callback/data lifetime. */
void * cs_v1_gpi_register_readwrite_callback(cs_callback cb, void * data) { return p_gpi_register_readwrite_callback(cb, data); }
/** @brief Register a callback for the next time step; return an opaque callback handle or null on failure. Caller retains callback/data lifetime. */
void * cs_v1_gpi_register_nexttime_callback(cs_callback cb, void * data) { return p_gpi_register_nexttime_callback(cb, data); }
/** @brief Remove a registered callback using upstream lifetime rules; forward GPI status without freeing caller data. */
int32_t cs_v1_gpi_remove_cb(void * cb) { return p_gpi_remove_cb(static_cast<gpi_cb_hdl>(cb)); }
/** @brief Find a root by name; return a borrowed handle or null. */
void * cs_v1_gpi_get_root_handle(const char * name) { return p_gpi_get_root_handle(name); }
/** @brief Find a named child with the frozen discovery mode; return a borrowed handle or null. */
void * cs_v1_gpi_get_handle_by_name(void * parent, const char * name, int32_t mode) { return p_gpi_get_handle_by_name(static_cast<gpi_sim_hdl>(parent), name, static_cast<gpi_discovery>(mode)); }
/** @brief Find an indexed child by its HDL index; return a borrowed handle or null. */
void * cs_v1_gpi_get_handle_by_index(void * parent, int32_t index) { return p_gpi_get_handle_by_index(static_cast<gpi_sim_hdl>(parent), index); }
/** @brief Return the backend element count of a live object. */
int32_t cs_v1_gpi_get_num_elems(void * signal) { return p_gpi_get_num_elems(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return the declared left bound of a live indexed object. */
int32_t cs_v1_gpi_get_range_left(void * signal) { return p_gpi_get_range_left(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return the declared inclusive right bound of a live indexed object. */
int32_t cs_v1_gpi_get_range_right(void * signal) { return p_gpi_get_range_right(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return the frozen GPI object-kind code for a live object. */
int32_t cs_v1_gpi_get_object_type(void * signal) { return p_gpi_get_object_type(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return the borrowed local object name; copy before another native call. */
const char * cs_v1_gpi_get_signal_name_str(void * signal) { return p_gpi_get_signal_name_str(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return borrowed displayed MSB-first logic text; preserves backend logic symbols. */
const char * cs_v1_gpi_get_signal_value_binstr(void * signal) { return p_gpi_get_signal_value_binstr(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Read a backend real value without fast-math or integer conversion. */
double cs_v1_gpi_get_signal_value_real(void * signal) { return p_gpi_get_signal_value_real(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return borrowed backend string bytes; managed code applies the object-specific encoding contract. */
const char * cs_v1_gpi_get_signal_value_str(void * signal) { return p_gpi_get_signal_value_str(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Submit NUL-terminated logic text using the frozen write-action code; GPI consumes the input during this call. */
void cs_v1_gpi_set_signal_value_binstr(void * signal, const char * value, int32_t action) { p_gpi_set_signal_value_binstr(static_cast<gpi_sim_hdl>(signal), value, static_cast<gpi_set_action>(action)); }
/** @brief Submit a real value using the frozen write-action code. */
void cs_v1_gpi_set_signal_value_real(void * signal, double value, int32_t action) { p_gpi_set_signal_value_real(static_cast<gpi_sim_hdl>(signal), value, static_cast<gpi_set_action>(action)); }
/** @brief Submit NUL-terminated string bytes using the frozen write-action code. */
void cs_v1_gpi_set_signal_value_str(void * signal, const char * value, int32_t action) { p_gpi_set_signal_value_str(static_cast<gpi_sim_hdl>(signal), value, static_cast<gpi_set_action>(action)); }
/** @brief Start backend child/connectivity iteration; null means unsupported. An iterator may be empty. */
void * cs_v1_gpi_iterate(void * parent, int32_t kind) { return p_gpi_iterate(static_cast<gpi_sim_hdl>(parent), static_cast<gpi_iterator_sel>(kind)); }
/** @brief Advance an iterator until null; exhaustion follows GPI ownership rules, not a managed free. */
void * cs_v1_gpi_next(void * iterator) { return p_gpi_next(static_cast<gpi_iterator_hdl>(iterator)); }
/** @brief Write high/low halves of the unsigned simulator-step time into nonnull outputs. */
void cs_v1_gpi_get_sim_time(uint32_t * hi, uint32_t * lo) { p_gpi_get_sim_time(hi, lo); }
/** @brief Write the base-10 seconds-per-step exponent into a nonnull output. */
void cs_v1_gpi_get_sim_precision(int32_t * precision) { p_gpi_get_sim_precision(precision); }
/** @brief Request simulator termination; must be called on the simulator thread. */
void cs_v1_gpi_finish(void) { p_gpi_finish(); }
/** @brief Return the backend signedness flag; no value conversion occurs. */
int32_t cs_v1_gpi_is_signed(void * signal) { return p_gpi_is_signed(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return the borrowed backend product name used by capability policy. */
const char * cs_v1_gpi_get_simulator_product(void) { return p_gpi_get_simulator_product(); }
/** @brief Submit a signed 32-bit value using the frozen write-action code. */
void cs_v1_gpi_set_signal_value_int(void * signal, int32_t value, int32_t action) { p_gpi_set_signal_value_int(static_cast<gpi_sim_hdl>(signal), value, static_cast<gpi_set_action>(action)); }
/** @brief Return frozen direction code: -1 descending, 0 none, 1 ascending. */
int32_t cs_v1_gpi_get_range_dir(void * signal) { return p_gpi_get_range_dir(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return the backend constant flag used by write guards. */
int32_t cs_v1_gpi_is_constant(void * signal) { return p_gpi_is_constant(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Widen the platform-native GPI long to signed int64_t, preserving negative values. */
int64_t cs_v1_gpi_get_signal_value_long(void * signal) { return p_gpi_get_signal_value_long(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Register a callback for simulation shutdown; return an opaque callback handle or null on failure. Caller retains callback/data lifetime. */
void * cs_v1_gpi_register_end_of_sim_time_callback(cs_callback cb, void * data) { return p_gpi_register_end_of_sim_time_callback(cb, data); }
/** @brief Return the borrowed simulator-qualified object name; separators are backend-specific. */
const char * cs_v1_gpi_get_signal_fullname_str(void * signal) { return p_gpi_get_signal_fullname_str(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return the borrowed backend type description, not a portable type identifier. */
const char * cs_v1_gpi_get_signal_type_str(void * signal) { return p_gpi_get_signal_type_str(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return a borrowed HDL definition name, or null when unavailable. */
const char * cs_v1_gpi_get_definition_name(void * signal) { return p_gpi_get_definition_name(static_cast<gpi_sim_hdl>(signal)); }
/** @brief Return a borrowed source filename, or null when unavailable. */
const char * cs_v1_gpi_get_definition_file(void * signal) { return p_gpi_get_definition_file(static_cast<gpi_sim_hdl>(signal)); }

/* Packed extension: three little-endian byte planes (value, unknown, high-Z).
   The pinned GPI still uses binary strings; no simulator-private handles used. */
#include <stdlib.h>
#include <string.h>
/** @brief Advertise ABI-v1 extensions: packed transport/metadata, batches, clocks, port directions (bit 6), stream bridge (bit 7), and checkpoints (bit 8). */
uint64_t cs_abi_features(void) { return 479; }

#include "transport.inc"

/** @brief Discover optional VPI packed-range metadata. No GPI C++ object layout assumptions.
 * Call only for a packed handle from a known VPI implementation.
 * Result: 0 success, 1 unavailable, 2 invalid arguments, 3 inconsistent width,
 * 4 insufficient capacity. On failure discard pairs; count is defined only after argument validation. */
int32_t cs_v1_vpi_packed_ranges(const char *name, uint32_t bits,
                              int32_t *pairs, uint32_t capacity, uint32_t *count) {
    if (!name || !pairs || !count || !bits || bits > 1048576 || !capacity || capacity > 64) return 2;
    *count = 0;
    auto by_name = reinterpret_cast<decltype(&vpi_handle_by_name)>(dlsym(RTLD_DEFAULT, "vpi_handle_by_name"));
    auto iterate = reinterpret_cast<decltype(&vpi_iterate)>(dlsym(RTLD_DEFAULT, "vpi_iterate"));
    auto scan = reinterpret_cast<decltype(&vpi_scan)>(dlsym(RTLD_DEFAULT, "vpi_scan"));
    auto handle = reinterpret_cast<decltype(&vpi_handle)>(dlsym(RTLD_DEFAULT, "vpi_handle"));
    auto value = reinterpret_cast<decltype(&vpi_get_value)>(dlsym(RTLD_DEFAULT, "vpi_get_value"));
    auto get = reinterpret_cast<decltype(&vpi_get)>(dlsym(RTLD_DEFAULT, "vpi_get"));
    auto release = reinterpret_cast<decltype(&vpi_free_object)>(dlsym(RTLD_DEFAULT, "vpi_free_object"));
    if (!by_name || !iterate || !scan || !handle || !value || !get || !release) return 1;
    vpiHandle object = by_name((PLI_BYTE8 *)name, NULL);
    if (!object) return 1;
    if (get(vpiSize, object) != (int32_t)bits) { release(object); return 3; }
    vpiHandle iterator = iterate(vpiRange, object);
    if (!iterator) { release(object); return 1; }
    uint64_t product = 1;
    int32_t status = 0;
    vpiHandle range;
    // Exhaust scan even after an error: VPI releases an exhausted iterator itself.
    while ((range = scan(iterator)) != NULL) {
        vpiHandle left = handle(vpiLeftRange, range), right = handle(vpiRightRange, range);
        if (!left || !right) status = 1;
        else {
            s_vpi_value l{}, r{};
            l.format = r.format = vpiIntVal;
            value(left, &l); value(right, &r);
            int64_t span = (int64_t)l.value.integer - r.value.integer;
            uint64_t length = (uint64_t)(span < 0 ? -span : span) + 1;
            if (length > bits || product > bits / length) status = 3;
            else product *= length;
            if (*count < capacity) {
                pairs[2 * *count] = l.value.integer;
                pairs[2 * *count + 1] = r.value.integer;
            } else status = 4;
        }
        // Release only VPI-owned metadata handles, never borrowed GPI handles.
        if (left) release(left);
        if (right) release(right);
        release(range);
        ++*count;
    }
    release(object);
    if (!*count) return 1;
    if (status) return status;
    return product == bits ? 0 : 3;
}
/** @brief Validate a caller-owned three-plane buffer and its simulator width.
 * @return 0 valid, 1 invalid arguments/length, 2 simulator width mismatch.
 * @details Width is capped before byte-count arithmetic; buffer capacity must be
 * exactly three ceil(bits/8) planes, and signal must be a live borrowed GPI handle.
 */
static int32_t plane_size(void *signal, uint32_t bits, const void *buffer, uint32_t length) {
    if (!signal || !buffer || bits == 0 || bits > 1048576) return 1;
    if (length != 3 * ((bits + 7) / 8)) return 1;
    if (p_gpi_get_num_elems(static_cast<gpi_sim_hdl>(signal)) != (int)bits) return 2;
    return 0;
}
/** @brief Encode GPI text as LSB-first value/unknown/high-Z byte planes.
 * @return 0 success, 1 invalid buffer, 2 width mismatch, 3 unsupported state,
 * 5 null/malformed GPI text. Discard the entire output on any failure.
 * @details A read may partly fill the caller's buffer before encountering a
 * nine-state value not representable in four-state planes; no simulator state changes.
 */
int32_t cs_v1_read_planes(void *signal, uint32_t bits, uint8_t *buffer, uint32_t length) {
    int32_t error = plane_size(signal, bits, buffer, length);
    if (error) return error;
    if (auto found = direct_vpi.handles.find(signal); found != direct_vpi.handles.end())
        return direct_read(found->second, bits, buffer);
    const char *text = p_gpi_get_signal_value_binstr(static_cast<gpi_sim_hdl>(signal));
    if (!text) return 5;
    // Decode in display order while checking length. Continue after unsupported
    // symbols so malformed-length status retains precedence over unsupported state.
    memset(buffer, 0, length);
    uint32_t n = (bits + 7) / 8;
    bool unsupported = false;
    for (uint32_t pos = 0; pos < bits; pos++) {
        const char symbol = text[pos];
        if (!symbol) return 5;
        uint32_t i = bits - 1 - pos;
        uint32_t offset = i / 8;
        uint8_t mask = (uint8_t)(1u << (i % 8));
        switch (symbol) {
            case '0': break;
            case '1': buffer[offset] |= mask; break;
            case 'x': case 'X': buffer[n + offset] |= mask; break;
            case 'z': case 'Z': buffer[n + offset] |= mask; buffer[2*n + offset] |= mask; break;
            default: unsupported = true; break;
        }
    }
    if (text[bits]) return 5;
    if (unsupported) return 3;
    return 0;
}
/** @brief Validate planes completely, then issue one GPI string write.
 * @return 0 submitted, 1 invalid planes/action, 2 width mismatch, 4 allocation
 * failure, 6 constant object. GPI setters cannot report backend errors.
 * @details Unknown/high-Z bits cannot carry known value bits. Padding must be zero.
 * The temporary string is owned by this call; heap fallback is freed after GPI consumes it synchronously.
 */
int32_t cs_v1_write_planes(void *signal, uint32_t bits, const uint8_t *buffer, uint32_t length, int32_t action) {
    int32_t error = plane_size(signal, bits, buffer, length);
    if (error) return error;
    if (action < 0 || action > 3) return 1;
    if (p_gpi_is_constant(static_cast<gpi_sim_hdl>(signal))) return 6;
    uint32_t n = (bits + 7) / 8;
    // Reject noncanonical planes before allocation or any simulator side effect.
    // A reduction permits SIMD validation without changing error precedence or
    // issuing a partial write. Only the supplied, exact-length planes are read.
    uint32_t invalid = 0;
    for (uint32_t i = 0; i < n; i++)
        invalid |= (buffer[i] & buffer[n+i]) | (buffer[2*n+i] & ~buffer[n+i]);
    if (invalid) return 1;
    if (bits % 8) {
        uint8_t unused = (uint8_t)(0xffu << (bits % 8));
        if ((buffer[n-1] | buffer[2*n-1] | buffer[3*n-1]) & unused) return 1;
    }
    if (auto found = direct_vpi.handles.find(signal); found != direct_vpi.handles.end())
        return direct_write(found->second, bits, buffer, action);
    // Per-call stack storage is reentrant: synchronous simulator callbacks cannot
    // overwrite another write's scratch buffer. Large vectors retain a bounded heap fallback.
    char local_text[4097];
    char *text = bits < sizeof(local_text) ? local_text : static_cast<char *>(malloc((size_t)bits + 1));
    if (!text) return 4;
    for (uint32_t i = 0; i < bits; i++) {
        uint32_t offset = i / 8;
        uint8_t mask = (uint8_t)(1u << (i % 8));
        text[bits-1-i] = buffer[2*n+offset] & mask ? 'Z' : buffer[n+offset] & mask ? 'X' : buffer[offset] & mask ? '1' : '0';
    }
    text[bits] = 0;
    p_gpi_set_signal_value_binstr(static_cast<gpi_sim_hdl>(signal), text, static_cast<gpi_set_action>(action));
    if (text != local_text) free(text);
    return 0;
}

#include "clocks.inc"
#include "streams.inc"
#include "checkpoints.inc"

/** @brief Read authoritative VPI direction metadata; never infer direction from names or drivers.
 * Only known VPI families are queried. Temporary VPI handles are released before
 * returning, including non-port objects. Unsupported backends/properties return
 * unknown, not a guessed input/output. No simulator-private layout is inspected.
 */
int32_t cs_v1_port_direction(const char *name) {
    if (!name || !*name) return 0;
    const char *product = p_gpi_get_simulator_product();
    if (!direct_product_is(product, "Icarus Verilog", 14) &&
        !direct_product_is(product, "Verilator", 9)) return 0;
    auto by_name = reinterpret_cast<decltype(&vpi_handle_by_name)>(dlsym(RTLD_DEFAULT, "vpi_handle_by_name"));
    auto get = reinterpret_cast<decltype(&vpi_get)>(dlsym(RTLD_DEFAULT, "vpi_get"));
    auto release = reinterpret_cast<decltype(&vpi_free_object)>(dlsym(RTLD_DEFAULT, "vpi_free_object"));
    if (!by_name || !get || !release) return 0;
    vpiHandle object = by_name(const_cast<PLI_BYTE8 *>(name), nullptr);
    if (!object) return 0;
    const int kind = get(vpiType, object);
    int direction = 0;
    if (direct_product_is(product, "Verilator", 9)) {
        if (kind == vpiNet || kind == vpiReg || kind == vpiIntegerVar || kind == vpiPort)
            direction = get(vpiDirection, object);
    } else if (kind == vpiNet || kind == vpiReg || kind == vpiIntegerVar) {
        // Icarus stores direction on vpiPort rather than its connected net/reg.
        // Compare declared port names only within the object's actual VPI scope.
        auto handle = reinterpret_cast<decltype(&vpi_handle)>(dlsym(RTLD_DEFAULT, "vpi_handle"));
        auto iterate = reinterpret_cast<decltype(&vpi_iterate)>(dlsym(RTLD_DEFAULT, "vpi_iterate"));
        auto scan = reinterpret_cast<decltype(&vpi_scan)>(dlsym(RTLD_DEFAULT, "vpi_scan"));
        auto get_str = reinterpret_cast<decltype(&vpi_get_str)>(dlsym(RTLD_DEFAULT, "vpi_get_str"));
        if (handle && iterate && scan && get_str) {
            vpiHandle scope = handle(vpiScope, object);
            const char *local = get_str(vpiName, object);
            // VPI strings are scratch storage: copy before the next simulator call.
            char *copy = local ? static_cast<char *>(malloc(strlen(local) + 1)) : nullptr;
            if (copy) strcpy(copy, local);
            if (scope && copy && get(vpiType, scope) == vpiModule) {
                vpiHandle ports = iterate(vpiPort, scope);
                vpiHandle port;
                while (ports && (port = scan(ports)) != nullptr) {
                    const char *port_name = get_str(vpiName, port);
                    if (port_name && strcmp(copy, port_name) == 0) direction = get(vpiDirection, port);
                    release(port);
                }
                // Exhaustion releases the iterator; do not free it a second time.
            }
            free(copy);
            if (scope) release(scope);
        }
    }
    release(object);
    return direction >= vpiInput && direction <= vpiInout ? direction : 0;
}
