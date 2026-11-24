/**
 * @file stb_vpi.cpp
 * @brief SharpTestBench Standalone Native IEEE 1800 VPI Simulator Adapter (C++20, Zero-Cocotb, Zero-Python)
 *
 * Implements all 37 SharpTestBench GPI adapter entry points directly on top of
 * standard IEEE 1800 VPI (vpi_user.h) and exports vlog_startup_routines so
 * Icarus Verilog, Verilator (--vpi), GHDL (--vpi), VCS, Questa, and Xcelium can
 * load libsharptestbench_vpi directly and bootstrap SharpTestBench's C# test
 * host with zero Python and zero cocotb dependencies.
 */

#include "gpi_abi.h"
#include "vpi_user.h"
#include "platform.h"

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <memory>
#include <string>
#include <vector>

#if defined(_WIN32)
#define STB_VPI_EXPORT __declspec(dllexport)
#else
#define STB_VPI_EXPORT __attribute__((visibility("default")))
#endif

namespace {

struct VpiCbBridge {
    gpi_cb_func fn = nullptr;
    void *data = nullptr;
    vpiHandle cb_handle = nullptr;
    vpiHandle sig_handle = nullptr;
    int edge = GPI_VALUE_CHANGE;
    bool persistent = false;
    bool removed = false;
};

struct VpiIterState {
    std::vector<vpiHandle> items;
    size_t pos = 0;
};

static int map_write_flags(gpi_set_action action) noexcept {
    switch (action) {
        case GPI_FORCE: return vpiForceFlag;
        case GPI_RELEASE: return vpiReleaseFlag;
        case GPI_NO_DELAY: return vpiNoDelay;
        case GPI_DEPOSIT:
        default:
            return vpiInertialDelay;
    }
}

static bool matches_edge(vpiHandle sig, int edge) {
    if (edge == GPI_VALUE_CHANGE) return true;
    s_vpi_value val{};
    val.format = vpiBinStrVal;
    vpi_get_value(sig, &val);
    if (!val.value.str || !val.value.str[0]) return false;
    const size_t len = std::strlen(val.value.str);
    const char lsb = val.value.str[len - 1];
    if (edge == GPI_RISING) return lsb == '1' || lsb == 'H' || lsb == 'h';
    if (edge == GPI_FALLING) return lsb == '0' || lsb == 'L' || lsb == 'l';
    return true;
}

static PLI_INT32 vpi_cb_trampoline(p_cb_data cb) {
    auto *bridge = reinterpret_cast<VpiCbBridge *>(cb->user_data);
    if (!bridge || bridge->removed) return 0;

    if (bridge->sig_handle && bridge->edge != GPI_VALUE_CHANGE) {
        if (!matches_edge(bridge->sig_handle, bridge->edge))
            return 0;
    }

    gpi_cb_func fn = bridge->fn;
    void *data = bridge->data;
    const bool keep = bridge->persistent;
    if (!keep) {
        bridge->cb_handle = nullptr;
        delete bridge;
    }
    if (fn) fn(data);
    return 0;
}

static gpi_cb_hdl register_simple_cb(PLI_INT32 reason, gpi_cb_func func, void *cb_data, uint64_t delay = 0, bool has_time = false) {
    auto *bridge = new (std::nothrow) VpiCbBridge{};
    if (!bridge) return nullptr;
    bridge->fn = func;
    bridge->data = cb_data;
    bridge->persistent = false;

    s_vpi_time t{};
    s_cb_data cb{};
    cb.reason = reason;
    cb.cb_rtn = vpi_cb_trampoline;
    cb.obj = nullptr;
    cb.user_data = reinterpret_cast<PLI_BYTE8 *>(bridge);
    if (has_time) {
        t.type = vpiSimTime;
        t.high = static_cast<PLI_UINT32>(delay >> 32);
        t.low = static_cast<PLI_UINT32>(delay & 0xFFFFFFFFULL);
        cb.time = &t;
    }
    bridge->cb_handle = vpi_register_cb(&cb);
    if (!bridge->cb_handle) {
        delete bridge;
        return nullptr;
    }
    return static_cast<gpi_cb_hdl>(bridge);
}

// IEEE 1800-2017 Annex N SystemVerilog VPI object type constants (sv_vpi_user.h).
constexpr PLI_INT32 kVpiRealNet      = 527;
constexpr PLI_INT32 kVpiLongIntVar   = 610;
constexpr PLI_INT32 kVpiShortIntVar  = 611;
constexpr PLI_INT32 kVpiIntVar       = 612;
constexpr PLI_INT32 kVpiShortRealVar = 613;
constexpr PLI_INT32 kVpiByteVar      = 614;
constexpr PLI_INT32 kVpiStringVar    = 616;
constexpr PLI_INT32 kVpiEnumVar      = 617;
constexpr PLI_INT32 kVpiStructVar    = 618;
constexpr PLI_INT32 kVpiBitVar       = 620;
constexpr PLI_INT32 kVpiEnumNet      = 680;
constexpr PLI_INT32 kVpiIntegerNet   = 681;
constexpr PLI_INT32 kVpiStructNet    = 683;

static gpi_objtype map_vpi_type(PLI_INT32 vpi_type) noexcept {
    switch (vpi_type) {
        case vpiModule: return GPI_MODULE;
        case vpiMemory: return GPI_MEMORY;
        case vpiRegArray:
        case vpiNetArray:
        case vpiMemoryWord:
            return GPI_ARRAY;
        case vpiRealVar:
        case kVpiShortRealVar:
        case kVpiRealNet:
            return GPI_REAL;
        case vpiIntegerVar:
        case kVpiIntVar:
        case kVpiShortIntVar:
        case kVpiLongIntVar:
        case kVpiByteVar:
        case kVpiIntegerNet:
            return GPI_INTEGER;
        case kVpiStringVar:
            return GPI_STRING;
        case vpiGenScopeArray:
            return GPI_GENARRAY;
        case kVpiStructNet:
        case kVpiStructVar:
            return GPI_STRUCTURE;
        case kVpiEnumVar:
        case kVpiEnumNet:
            return GPI_ENUM;
        case vpiReg: // Also equals vpiLogicVar in IEEE 1800
        case vpiNet: // Also equals vpiLogicNet in IEEE 1800
        case vpiRegBit:
        case vpiNetBit:
        case vpiPartSelect:
        case vpiParameter:
        case kVpiBitVar:
            return GPI_LOGIC;
        default:
            return GPI_UNKNOWN;
    }
}

static void collect_children(vpiHandle parent, PLI_INT32 kind, std::vector<vpiHandle> &out) {
    vpiHandle it = vpi_iterate(kind, parent);
    if (!it) return;
    while (vpiHandle h = vpi_scan(it)) {
        out.push_back(h);
    }
}

static void bootstrap_sharptestbench() {
    // Allow NativeAOT direct library or standard libsharptestbench_host to initialize.
    const char *host_path = std::getenv("CS_HOST_LIBRARY");
    if (!host_path || !*host_path) {
#if defined(_WIN32)
        host_path = "sharptestbench_host.dll";
#elif defined(__APPLE__)
        host_path = "libsharptestbench_host.dylib";
#else
        host_path = "libsharptestbench_host.so";
#endif
    }
    void *host = dlopen(host_path, RTLD_NOW | RTLD_GLOBAL);
    if (!host) {
        std::fprintf(stderr, "STB_VPI_ERROR: failed to load %s: %s\n", host_path, dlerror());
        return;
    }
    using InitFn = void (*)();
    auto init = reinterpret_cast<InitFn>(dlsym(host, "sharptestbench_initialize"));
    if (!init) {
        std::fprintf(stderr, "STB_VPI_ERROR: missing sharptestbench_initialize in %s\n", host_path);
        return;
    }
    init();
}

} // namespace

extern "C" {

STB_VPI_EXPORT gpi_cb_hdl gpi_register_start_of_sim_time_callback(gpi_cb_func func, void *cb_data) {
    return register_simple_cb(cbStartOfSimulation, func, cb_data);
}

STB_VPI_EXPORT gpi_cb_hdl gpi_register_end_of_sim_time_callback(gpi_cb_func func, void *cb_data) {
    return register_simple_cb(cbEndOfSimulation, func, cb_data);
}

STB_VPI_EXPORT gpi_cb_hdl gpi_register_timed_callback(gpi_cb_func func, void *cb_data, uint64_t time) {
    return register_simple_cb(cbAfterDelay, func, cb_data, time, true);
}

STB_VPI_EXPORT gpi_cb_hdl gpi_register_value_change_callback(gpi_cb_func func, void *cb_data, gpi_sim_hdl handle, int edge) {
    if (!handle) return nullptr;
    auto *bridge = new (std::nothrow) VpiCbBridge{};
    if (!bridge) return nullptr;
    bridge->fn = func;
    bridge->data = cb_data;
    bridge->sig_handle = static_cast<vpiHandle>(handle);
    bridge->edge = edge;
    bridge->persistent = true;

    s_vpi_time t{};
    t.type = vpiSuppressTime;
    s_vpi_value v{};
    v.format = vpiSuppressVal;
    s_cb_data cb{};
    cb.reason = cbValueChange;
    cb.cb_rtn = vpi_cb_trampoline;
    cb.obj = bridge->sig_handle;
    cb.time = &t;
    cb.value = &v;
    cb.user_data = reinterpret_cast<PLI_BYTE8 *>(bridge);

    bridge->cb_handle = vpi_register_cb(&cb);
    if (!bridge->cb_handle) {
        delete bridge;
        return nullptr;
    }
    return static_cast<gpi_cb_hdl>(bridge);
}

STB_VPI_EXPORT gpi_cb_hdl gpi_register_readonly_callback(gpi_cb_func func, void *cb_data) {
    return register_simple_cb(cbReadOnlySynch, func, cb_data, 0, true);
}

STB_VPI_EXPORT gpi_cb_hdl gpi_register_readwrite_callback(gpi_cb_func func, void *cb_data) {
    return register_simple_cb(cbReadWriteSynch, func, cb_data, 0, true);
}

STB_VPI_EXPORT gpi_cb_hdl gpi_register_nexttime_callback(gpi_cb_func func, void *cb_data) {
    return register_simple_cb(cbNextSimTime, func, cb_data, 0, true);
}

STB_VPI_EXPORT int gpi_remove_cb(gpi_cb_hdl cb_hdl) {
    auto *bridge = static_cast<VpiCbBridge *>(cb_hdl);
    if (!bridge) return 0;
    bridge->removed = true;
    int rc = 0;
    if (bridge->cb_handle) {
        rc = vpi_remove_cb(bridge->cb_handle) ? 0 : 1;
        bridge->cb_handle = nullptr;
    }
    delete bridge;
    return rc;
}

STB_VPI_EXPORT gpi_sim_hdl gpi_get_root_handle(const char *name) {
    if (name && *name) {
        vpiHandle h = vpi_handle_by_name(const_cast<PLI_BYTE8 *>(name), nullptr);
        if (h) return static_cast<gpi_sim_hdl>(h);
    }
    vpiHandle it = vpi_iterate(vpiModule, nullptr);
    if (!it) return nullptr;
    vpiHandle first = nullptr;
    while (vpiHandle m = vpi_scan(it)) {
        if (!first) first = m;
        if (name && *name) {
            const char *mname = vpi_get_str(vpiName, m);
            if (mname && std::strcmp(mname, name) == 0) {
                vpi_free_object(it);
                return static_cast<gpi_sim_hdl>(m);
            }
        }
    }
    return static_cast<gpi_sim_hdl>(first);
}

STB_VPI_EXPORT gpi_sim_hdl gpi_get_handle_by_name(gpi_sim_hdl parent, const char *name, gpi_discovery) {
    if (!name || !*name) return nullptr;
    vpiHandle h = vpi_handle_by_name(const_cast<PLI_BYTE8 *>(name), static_cast<vpiHandle>(parent));
    return static_cast<gpi_sim_hdl>(h);
}

STB_VPI_EXPORT gpi_sim_hdl gpi_get_handle_by_index(gpi_sim_hdl parent, int32_t index) {
    if (!parent) return nullptr;
    vpiHandle h = vpi_handle_by_index(static_cast<vpiHandle>(parent), static_cast<PLI_INT32>(index));
    return static_cast<gpi_sim_hdl>(h);
}

STB_VPI_EXPORT int gpi_get_num_elems(gpi_sim_hdl handle) {
    if (!handle) return 0;
    const PLI_INT32 sz = vpi_get(vpiSize, static_cast<vpiHandle>(handle));
    return sz > 0 ? static_cast<int>(sz) : 0;
}

STB_VPI_EXPORT int gpi_get_range_left(gpi_sim_hdl handle) {
    if (!handle) return 0;
    vpiHandle lr = vpi_handle(vpiLeftRange, static_cast<vpiHandle>(handle));
    if (!lr) {
        const int sz = gpi_get_num_elems(handle);
        return sz > 0 ? sz - 1 : 0;
    }
    s_vpi_value v{};
    v.format = vpiIntVal;
    vpi_get_value(lr, &v);
    return static_cast<int>(v.value.integer);
}

STB_VPI_EXPORT int gpi_get_range_right(gpi_sim_hdl handle) {
    if (!handle) return 0;
    vpiHandle rr = vpi_handle(vpiRightRange, static_cast<vpiHandle>(handle));
    if (!rr) return 0;
    s_vpi_value v{};
    v.format = vpiIntVal;
    vpi_get_value(rr, &v);
    return static_cast<int>(v.value.integer);
}

STB_VPI_EXPORT gpi_range_dir gpi_get_range_dir(gpi_sim_hdl handle) {
    if (!handle) return GPI_RANGE_NO_DIR;
    const int left = gpi_get_range_left(handle);
    const int right = gpi_get_range_right(handle);
    if (left > right) return GPI_RANGE_DOWN;
    if (left < right) return GPI_RANGE_UP;
    return GPI_RANGE_NO_DIR;
}

STB_VPI_EXPORT gpi_objtype gpi_get_object_type(gpi_sim_hdl handle) {
    if (!handle) return GPI_UNKNOWN;
    return map_vpi_type(vpi_get(vpiType, static_cast<vpiHandle>(handle)));
}

STB_VPI_EXPORT int gpi_is_signed(gpi_sim_hdl handle) {
    if (!handle) return -1;
    return vpi_get(vpiSigned, static_cast<vpiHandle>(handle)) ? 1 : 0;
}

STB_VPI_EXPORT int gpi_is_constant(gpi_sim_hdl handle) {
    if (!handle) return 0;
    const PLI_INT32 t = vpi_get(vpiType, static_cast<vpiHandle>(handle));
    return (t == vpiParameter || t == vpiConstant) ? 1 : 0;
}

STB_VPI_EXPORT const char *gpi_get_signal_name_str(gpi_sim_hdl handle) {
    static thread_local std::string buf;
    const char *s = handle ? vpi_get_str(vpiName, static_cast<vpiHandle>(handle)) : nullptr;
    buf = s ? s : "";
    return buf.c_str();
}

STB_VPI_EXPORT const char *gpi_get_signal_fullname_str(gpi_sim_hdl handle) {
    static thread_local std::string buf;
    const char *s = handle ? vpi_get_str(vpiFullName, static_cast<vpiHandle>(handle)) : nullptr;
    buf = s ? s : "";
    return buf.c_str();
}

STB_VPI_EXPORT const char *gpi_get_signal_type_str(gpi_sim_hdl handle) {
    static thread_local std::string buf;
    const char *s = handle ? vpi_get_str(vpiType, static_cast<vpiHandle>(handle)) : nullptr;
    buf = s ? s : "unknown";
    return buf.c_str();
}

STB_VPI_EXPORT const char *gpi_get_definition_name(gpi_sim_hdl handle) {
    static thread_local std::string buf;
    const char *s = handle ? vpi_get_str(vpiDefName, static_cast<vpiHandle>(handle)) : nullptr;
    buf = s ? s : "";
    return buf.c_str();
}

STB_VPI_EXPORT const char *gpi_get_definition_file(gpi_sim_hdl handle) {
    static thread_local std::string buf;
    const char *s = handle ? vpi_get_str(vpiFile, static_cast<vpiHandle>(handle)) : nullptr;
    buf = s ? s : "";
    return buf.c_str();
}

STB_VPI_EXPORT const char *gpi_get_signal_value_binstr(gpi_sim_hdl handle) {
    static thread_local std::string buf;
    if (!handle) { buf.clear(); return buf.c_str(); }
    s_vpi_value v{};
    v.format = vpiBinStrVal;
    vpi_get_value(static_cast<vpiHandle>(handle), &v);
    buf = v.value.str ? v.value.str : "";
    return buf.c_str();
}

STB_VPI_EXPORT long gpi_get_signal_value_long(gpi_sim_hdl handle) {
    if (!handle) return 0;
    s_vpi_value v{};
    v.format = vpiIntVal;
    vpi_get_value(static_cast<vpiHandle>(handle), &v);
    return static_cast<long>(v.value.integer);
}

STB_VPI_EXPORT double gpi_get_signal_value_real(gpi_sim_hdl handle) {
    if (!handle) return 0.0;
    s_vpi_value v{};
    v.format = vpiRealVal;
    vpi_get_value(static_cast<vpiHandle>(handle), &v);
    return v.value.real;
}

STB_VPI_EXPORT const char *gpi_get_signal_value_str(gpi_sim_hdl handle) {
    static thread_local std::string buf;
    if (!handle) { buf.clear(); return buf.c_str(); }
    s_vpi_value v{};
    v.format = vpiStringVal;
    vpi_get_value(static_cast<vpiHandle>(handle), &v);
    buf = v.value.str ? v.value.str : "";
    return buf.c_str();
}

STB_VPI_EXPORT void gpi_set_signal_value_binstr(gpi_sim_hdl handle, const char *str, gpi_set_action action) {
    if (!handle || !str) return;
    s_vpi_value v{};
    v.format = vpiBinStrVal;
    v.value.str = const_cast<PLI_BYTE8 *>(str);
    s_vpi_time t{};
    t.type = vpiSimTime;
    vpi_put_value(static_cast<vpiHandle>(handle), &v, &t, map_write_flags(action));
}

STB_VPI_EXPORT void gpi_set_signal_value_int(gpi_sim_hdl handle, int32_t value, gpi_set_action action) {
    if (!handle) return;
    s_vpi_value v{};
    v.format = vpiIntVal;
    v.value.integer = static_cast<PLI_INT32>(value);
    s_vpi_time t{};
    t.type = vpiSimTime;
    vpi_put_value(static_cast<vpiHandle>(handle), &v, &t, map_write_flags(action));
}

STB_VPI_EXPORT void gpi_set_signal_value_real(gpi_sim_hdl handle, double value, gpi_set_action action) {
    if (!handle) return;
    s_vpi_value v{};
    v.format = vpiRealVal;
    v.value.real = value;
    s_vpi_time t{};
    t.type = vpiSimTime;
    vpi_put_value(static_cast<vpiHandle>(handle), &v, &t, map_write_flags(action));
}

STB_VPI_EXPORT void gpi_set_signal_value_str(gpi_sim_hdl handle, const char *str, gpi_set_action action) {
    if (!handle || !str) return;
    s_vpi_value v{};
    v.format = vpiStringVal;
    v.value.str = const_cast<PLI_BYTE8 *>(str);
    s_vpi_time t{};
    t.type = vpiSimTime;
    vpi_put_value(static_cast<vpiHandle>(handle), &v, &t, map_write_flags(action));
}

STB_VPI_EXPORT gpi_iterator_hdl gpi_iterate(gpi_sim_hdl base, uint32_t) {
    auto *state = new (std::nothrow) VpiIterState{};
    if (!state) return nullptr;
    auto h = static_cast<vpiHandle>(base);
    if (h) {
        collect_children(h, vpiModule, state->items);
        collect_children(h, vpiNet, state->items);
        collect_children(h, vpiReg, state->items);
        collect_children(h, vpiRegArray, state->items);
        collect_children(h, vpiMemory, state->items);
        collect_children(h, vpiIntegerVar, state->items);
        collect_children(h, vpiRealVar, state->items);
        collect_children(h, vpiParameter, state->items);
        collect_children(h, vpiGenScope, state->items);
        collect_children(h, vpiGenScopeArray, state->items);
    }
    return static_cast<gpi_iterator_hdl>(state);
}

STB_VPI_EXPORT gpi_sim_hdl gpi_next(gpi_iterator_hdl iterator) {
    auto *state = static_cast<VpiIterState *>(iterator);
    if (!state) return nullptr;
    if (state->pos >= state->items.size()) {
        delete state;
        return nullptr;
    }
    return static_cast<gpi_sim_hdl>(state->items[state->pos++]);
}

STB_VPI_EXPORT void gpi_get_sim_time(uint32_t *high, uint32_t *low) {
    s_vpi_time t{};
    t.type = vpiSimTime;
    vpi_get_time(nullptr, &t);
    if (high) *high = static_cast<uint32_t>(t.high);
    if (low) *low = static_cast<uint32_t>(t.low);
}

STB_VPI_EXPORT void gpi_get_sim_precision(int32_t *precision) {
    if (precision) *precision = static_cast<int32_t>(vpi_get(vpiTimePrecision, nullptr));
}

STB_VPI_EXPORT const char *gpi_get_simulator_product(void) {
    static thread_local std::string prod;
    s_vpi_vlog_info info{};
    if (vpi_get_vlog_info(&info) && info.product) prod = info.product;
    else prod = "SharpTestBench-VPI";
    return prod.c_str();
}

STB_VPI_EXPORT void gpi_finish(void) {
    vpi_control(vpiFinish, 0);
}

// IEEE 1800 VPI startup routine table discovered automatically by Icarus/Verilator/GHDL/commercial simulators.
STB_VPI_EXPORT void (*vlog_startup_routines[])(void) = {
    bootstrap_sharptestbench,
    nullptr
};

} // extern "C"
