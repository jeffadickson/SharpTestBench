// End-to-end C++20 verification of SharpTestBench's standalone zero-cocotb, zero-Python
// IEEE 1800 VPI adapter (libsharptestbench_vpi.so) + native host ABI (libsharptestbench_host.so).
//
// Compiled with -rdynamic so the mock IEEE 1800 VPI simulator functions below are
// resolved directly by libsharptestbench_vpi.so, exactly as Icarus vvp / Verilator / GHDL do.

#include "../../native/abi.h"
#include "../../native/vpi_user.h"

#include <cassert>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dlfcn.h>
#include <iostream>
#include <string>
#include <unordered_map>
#include <vector>

namespace {

struct MockSig {
    std::string name;
    std::string full_name;
    PLI_INT32 type = vpiReg;
    int width = 8;
    bool is_signed = false;
    std::string bin_val = "00000000";
    int32_t int_val = 0;
};

struct MockCb {
    PLI_INT32 reason = 0;
    PLI_INT32 (*cb_rtn)(p_cb_data) = nullptr;
    vpiHandle obj = nullptr;
    PLI_BYTE8 *user_data = nullptr;
    uint64_t fire_time = 0;
    bool active = true;
};

struct MockIter {
    std::vector<vpiHandle> items;
    size_t pos = 0;
};

MockSig g_top{"top", "top", vpiModule, 1, false, "0", 0};
MockSig g_clk{"clk", "top.clk", vpiReg, 1, false, "0", 0};
MockSig g_data{"data", "top.data", vpiReg, 8, false, "10100101", 0xA5};
MockSig g_signed{"acc", "top.acc", vpiReg, 16, true, "0000000000000000", 0};

uint64_t g_sim_time = 42;
std::vector<MockCb *> g_callbacks;
bool g_finished = false;

} // namespace

extern "C" {

vpiHandle vpi_iterate(PLI_INT32 type, vpiHandle refHandle) {
    auto *it = new MockIter{};
    if (!refHandle && type == vpiModule) {
        it->items.push_back(reinterpret_cast<vpiHandle>(&g_top));
    } else if (refHandle == reinterpret_cast<vpiHandle>(&g_top) && type == vpiReg) {
        it->items.push_back(reinterpret_cast<vpiHandle>(&g_clk));
        it->items.push_back(reinterpret_cast<vpiHandle>(&g_data));
        it->items.push_back(reinterpret_cast<vpiHandle>(&g_signed));
    }
    if (it->items.empty()) {
        delete it;
        return nullptr;
    }
    return reinterpret_cast<vpiHandle>(it);
}

vpiHandle vpi_scan(vpiHandle iterator) {
    auto *it = reinterpret_cast<MockIter *>(iterator);
    if (!it) return nullptr;
    if (it->pos >= it->items.size()) {
        delete it;
        return nullptr;
    }
    return it->items[it->pos++];
}

vpiHandle vpi_handle_by_name(PLI_BYTE8 *name, vpiHandle scope) {
    (void)scope;
    if (!name) return nullptr;
    if (std::strcmp(name, "top") == 0) return reinterpret_cast<vpiHandle>(&g_top);
    if (std::strcmp(name, "clk") == 0 || std::strcmp(name, "top.clk") == 0) return reinterpret_cast<vpiHandle>(&g_clk);
    if (std::strcmp(name, "data") == 0 || std::strcmp(name, "top.data") == 0) return reinterpret_cast<vpiHandle>(&g_data);
    if (std::strcmp(name, "acc") == 0 || std::strcmp(name, "top.acc") == 0) return reinterpret_cast<vpiHandle>(&g_signed);
    return nullptr;
}

vpiHandle vpi_handle_by_index(vpiHandle, PLI_INT32) { return nullptr; }
vpiHandle vpi_handle(PLI_INT32, vpiHandle) { return nullptr; }

PLI_INT32 vpi_get(PLI_INT32 property, vpiHandle object) {
    if (property == vpiTimePrecision) return -9; // 1ns
    auto *s = reinterpret_cast<MockSig *>(object);
    if (!s) return 0;
    if (property == vpiType) return s->type;
    if (property == vpiSize) return s->width;
    if (property == vpiSigned) return s->is_signed ? 1 : 0;
    return 0;
}

PLI_BYTE8 *vpi_get_str(PLI_INT32 property, vpiHandle object) {
    auto *s = reinterpret_cast<MockSig *>(object);
    if (!s) return const_cast<PLI_BYTE8 *>("");
    if (property == vpiName) return const_cast<PLI_BYTE8 *>(s->name.c_str());
    if (property == vpiFullName) return const_cast<PLI_BYTE8 *>(s->full_name.c_str());
    if (property == vpiDefName) return const_cast<PLI_BYTE8 *>("top_mod");
    if (property == vpiFile) return const_cast<PLI_BYTE8 *>("top.sv");
    return const_cast<PLI_BYTE8 *>("vpiReg");
}

void vpi_get_value(vpiHandle expr, p_vpi_value value_p) {
    auto *s = reinterpret_cast<MockSig *>(expr);
    if (!s || !value_p) return;
    if (value_p->format == vpiBinStrVal) value_p->value.str = const_cast<PLI_BYTE8 *>(s->bin_val.c_str());
    else if (value_p->format == vpiIntVal) value_p->value.integer = s->int_val;
    else if (value_p->format == vpiRealVal) value_p->value.real = static_cast<double>(s->int_val);
    else if (value_p->format == vpiStringVal) value_p->value.str = const_cast<PLI_BYTE8 *>(s->name.c_str());
}

vpiHandle vpi_put_value(vpiHandle object, p_vpi_value value_p, p_vpi_time, PLI_INT32) {
    auto *s = reinterpret_cast<MockSig *>(object);
    if (!s || !value_p) return nullptr;
    if (value_p->format == vpiBinStrVal && value_p->value.str) {
        s->bin_val = value_p->value.str;
    } else if (value_p->format == vpiIntVal) {
        s->int_val = value_p->value.integer;
        s->bin_val.assign(static_cast<size_t>(s->width), '0');
        for (int i = 0; i < s->width && i < 32; ++i)
            if ((s->int_val >> i) & 1) s->bin_val[static_cast<size_t>(s->width - 1 - i)] = '1';
    }
    return nullptr;
}

void vpi_get_time(vpiHandle, p_vpi_time time_p) {
    if (!time_p) return;
    time_p->high = static_cast<PLI_UINT32>(g_sim_time >> 32);
    time_p->low = static_cast<PLI_UINT32>(g_sim_time & 0xFFFFFFFFULL);
}

PLI_INT32 vpi_get_vlog_info(p_vpi_vlog_info info_p) {
    if (!info_p) return 0;
    info_p->product = const_cast<PLI_BYTE8 *>("SharpTestBench-MockVPI");
    info_p->version = const_cast<PLI_BYTE8 *>("1.0");
    return 1;
}

vpiHandle vpi_register_cb(p_cb_data cb_data_p) {
    auto *cb = new MockCb{};
    cb->reason = cb_data_p->reason;
    cb->cb_rtn = cb_data_p->cb_rtn;
    cb->obj = cb_data_p->obj;
    cb->user_data = cb_data_p->user_data;
    if (cb_data_p->time) {
        cb->fire_time = (static_cast<uint64_t>(cb_data_p->time->high) << 32) | cb_data_p->time->low;
    }
    g_callbacks.push_back(cb);
    return reinterpret_cast<vpiHandle>(cb);
}

PLI_INT32 vpi_remove_cb(vpiHandle cb_obj) {
    auto *cb = reinterpret_cast<MockCb *>(cb_obj);
    if (!cb) return 0;
    cb->active = false;
    return 1;
}

PLI_INT32 vpi_control(PLI_INT32 operation, ...) {
    if (operation == vpiFinish) g_finished = true;
    return 1;
}

PLI_INT32 vpi_free_object(vpiHandle) { return 1; }
PLI_INT32 vpi_chk_error(p_vpi_error_info) { return 0; }

} // extern "C"

static int g_cb_fired = 0;
static int test_cb(void *data) {
    g_cb_fired += *static_cast<int *>(data);
    return 0;
}

int main() {
    const char *vpi_lib = "build/libsharptestbench_vpi.so";
    const char *host_lib = "build/libsharptestbench_host.so";

    setenv("CS_GPI_LIBRARY", vpi_lib, 1);
    void *host = dlopen(host_lib, RTLD_NOW | RTLD_LOCAL);
    assert(host != nullptr);

    auto bind_gpi = reinterpret_cast<const char *(*)()>(dlsym(host, "cs_bind_gpi"));
    auto abi_features = reinterpret_cast<uint64_t (*)()>(dlsym(host, "cs_abi_features"));
    auto root_fn = reinterpret_cast<void *(*)(const char *)>(dlsym(host, "cs_v1_gpi_get_root_handle"));
    auto child_fn = reinterpret_cast<void *(*)(void *, const char *, int32_t)>(dlsym(host, "cs_v1_gpi_get_handle_by_name"));
    auto size_fn = reinterpret_cast<int32_t (*)(void *)>(dlsym(host, "cs_v1_gpi_get_num_elems"));
    auto signed_fn = reinterpret_cast<int32_t (*)(void *)>(dlsym(host, "cs_v1_gpi_is_signed"));
    auto read_bin = reinterpret_cast<const char *(*)(void *)>(dlsym(host, "cs_v1_gpi_get_signal_value_binstr"));
    auto write_bin = reinterpret_cast<void (*)(void *, const char *, int32_t)>(dlsym(host, "cs_v1_gpi_set_signal_value_binstr"));
    auto sim_time = reinterpret_cast<void (*)(uint32_t *, uint32_t *)>(dlsym(host, "cs_v1_gpi_get_sim_time"));
    auto sim_prec = reinterpret_cast<void (*)(int32_t *)>(dlsym(host, "cs_v1_gpi_get_sim_precision"));
    auto sim_prod = reinterpret_cast<const char *(*)()>(dlsym(host, "cs_v1_gpi_get_simulator_product"));
    auto reg_timer = reinterpret_cast<void *(*)(int32_t (*)(void *), void *, uint64_t)>(dlsym(host, "cs_v1_gpi_register_timed_callback"));
    auto finish_fn = reinterpret_cast<void (*)()>(dlsym(host, "cs_v1_gpi_finish"));

    assert(bind_gpi && abi_features && root_fn && child_fn && size_fn && signed_fn);
    assert(read_bin && write_bin && sim_time && sim_prec && sim_prod && reg_timer && finish_fn);

    // 1. Bind ALL 37 GPI symbols from our standalone libsharptestbench_vpi.so (ZERO cocotb!)
    const char *err = bind_gpi();
    if (err) {
        std::fprintf(stderr, "cs_bind_gpi FAILED: %s\n", err);
        return 1;
    }
    assert(abi_features() == 479ULL);

    // 2. Query root, child signals, widths, signedness, sim time, precision, product.
    void *root = root_fn("top");
    assert(root != nullptr);
    void *data = child_fn(root, "data", 0);
    void *acc = child_fn(root, "acc", 0);
    assert(data != nullptr && acc != nullptr);
    assert(size_fn(data) == 8);
    assert(signed_fn(data) == 0);
    assert(size_fn(acc) == 16);
    assert(signed_fn(acc) == 1);
    assert(std::string(read_bin(data)) == "10100101");
    uint32_t hi = 99, lo = 99;
    sim_time(&hi, &lo);
    assert(((static_cast<uint64_t>(hi) << 32) | lo) == 42ULL);
    int32_t prec = 0;
    sim_prec(&prec);
    assert(prec == -9);
    assert(std::string(sim_prod()) == "SharpTestBench-MockVPI");

    // 3. Write 4-state value through host ABI -> standalone VPI -> mock simulator.
    write_bin(data, "1100xx11", 0);
    assert(std::string(read_bin(data)) == "1100xx11");

    // 4. Register timer callback and fire it through mock VPI.
    int delta = 7;
    void *cb = reg_timer(test_cb, &delta, 100);
    assert(cb != nullptr);
    assert(!g_callbacks.empty());
    s_cb_data fired{};
    fired.reason = g_callbacks.back()->reason;
    fired.user_data = g_callbacks.back()->user_data;
    g_callbacks.back()->cb_rtn(&fired);
    assert(g_cb_fired == 7);

    // 5. Trigger simulator finish.
    finish_fn();
    assert(g_finished);

    std::cout << "STANDALONE_ZERO_COCOTB_VPI_AND_HOST_OK\n";
    return 0;
}
