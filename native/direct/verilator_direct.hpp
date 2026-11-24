#pragma once
/*
 * SharpTestBench Direct Verilator C++20 Backend (Zero-VPI / Zero-GPI / Zero-Python)
 *
 * Binds directly to Verilator-generated V<Top> top-level port pointers
 * (CData/uint8_t, SData/uint16_t, IData/uint32_t, QData/uint64_t),
 * invoking V<Top>::eval() directly and wiring VerilatedSave / VerilatedRestore
 * (or custom serializer hooks) into SharpTestBench checkpoints and optional FST tracing.
 */

#include "direct_core.hpp"
#include <cstdint>
#include <functional>
#include <string>
#include <unordered_map>
#include <vector>

namespace stb::direct {

enum class VerilatorStorageKind : int32_t {
    U8 = 1,  // CData (1..8 bits)
    U16 = 2, // SData (9..16 bits)
    U32 = 3, // IData (17..32 bits)
    U64 = 4  // QData (33..64 bits)
};

struct VerilatorPortBinding {
    PortMetadata meta;
    void* ptr = nullptr;
    VerilatorStorageKind storage = VerilatorStorageKind::U8;
};

template <class TModel>
class VerilatorDirectBackend final : public IDirectSimulator {
public:
    using TimeIncFn = std::function<void(uint64_t)>;
    using TimeGetFn = std::function<uint64_t()>;
    using TraceDumpFn = std::function<void(uint64_t)>;
    using SaveFn = std::function<void(const std::string&)>;
    using RestoreFn = std::function<void(const std::string&)>;

    VerilatorDirectBackend(
        std::string model_name,
        TModel& model,
        TimeGetFn get_time = {},
        TimeIncFn inc_time = {},
        TraceDumpFn dump_trace = {},
        SaveFn save_fn = {},
        RestoreFn restore_fn = {})
        : model_name_(std::move(model_name)),
          model_(model),
          get_time_(std::move(get_time)),
          inc_time_(std::move(inc_time)),
          dump_trace_(std::move(dump_trace)),
          save_fn_(std::move(save_fn)),
          restore_fn_(std::move(restore_fn)) {}

    int32_t bind_u8(const std::string& name, uint8_t* ptr, int32_t width, PortDirection dir, bool is_signed = false) {
        return add_binding(name, ptr, width, dir, is_signed, VerilatorStorageKind::U8);
    }
    int32_t bind_u16(const std::string& name, uint16_t* ptr, int32_t width, PortDirection dir, bool is_signed = false) {
        return add_binding(name, ptr, width, dir, is_signed, VerilatorStorageKind::U16);
    }
    int32_t bind_u32(const std::string& name, uint32_t* ptr, int32_t width, PortDirection dir, bool is_signed = false) {
        return add_binding(name, ptr, width, dir, is_signed, VerilatorStorageKind::U32);
    }
    int32_t bind_u64(const std::string& name, uint64_t* ptr, int32_t width, PortDirection dir, bool is_signed = false) {
        return add_binding(name, ptr, width, dir, is_signed, VerilatorStorageKind::U64);
    }

    std::string backend_name() const override { return "verilator-direct"; }
    std::string model_name() const override { return model_name_; }
    const std::vector<PortMetadata>& ports() const override { return metas_; }

    int32_t find_port(const std::string& name) const override {
        auto it = by_name_.find(name);
        if (it != by_name_.end()) return it->second;
        const std::string prefix = model_name_ + ".";
        if (name.rfind(prefix, 0) == 0) {
            auto it2 = by_name_.find(name.substr(prefix.size()));
            if (it2 != by_name_.end()) return it2->second;
        }
        return -1;
    }

    Word4 read_word(int32_t port_id) const override {
        const auto& b = bindings_.at(static_cast<size_t>(port_id));
        uint64_t raw = 0;
        switch (b.storage) {
            case VerilatorStorageKind::U8:  raw = *static_cast<const uint8_t*>(b.ptr); break;
            case VerilatorStorageKind::U16: raw = *static_cast<const uint16_t*>(b.ptr); break;
            case VerilatorStorageKind::U32: raw = *static_cast<const uint32_t*>(b.ptr); break;
            case VerilatorStorageKind::U64: raw = *static_cast<const uint64_t*>(b.ptr); break;
        }
        return Word4::from_u64(raw, b.meta.width);
    }

    void write_word(int32_t port_id, const Word4& value) override {
        const auto& b = bindings_.at(static_cast<size_t>(port_id));
        const uint64_t masked = value.value & Word4::mask_for(b.meta.width);
        switch (b.storage) {
            case VerilatorStorageKind::U8:  *static_cast<uint8_t*>(b.ptr) = static_cast<uint8_t>(masked); break;
            case VerilatorStorageKind::U16: *static_cast<uint16_t*>(b.ptr) = static_cast<uint16_t>(masked); break;
            case VerilatorStorageKind::U32: *static_cast<uint32_t*>(b.ptr) = static_cast<uint32_t>(masked); break;
            case VerilatorStorageKind::U64: *static_cast<uint64_t*>(b.ptr) = masked; break;
        }
    }

    uint64_t time() const noexcept override {
        return get_time_ ? get_time_() : local_time_;
    }

    void advance_time(uint64_t delta) override {
        if (inc_time_) inc_time_(delta);
        else local_time_ += delta;
    }

    void eval() override {
        model_.eval();
    }

    void dump_trace() override {
        if (dump_trace_) dump_trace_(time());
    }

    void finish() override {
        if constexpr (requires(TModel& m) { m.final(); }) {
            model_.final();
        }
    }

    bool supports_checkpoint() const noexcept override {
        return static_cast<bool>(save_fn_) && static_cast<bool>(restore_fn_);
    }

    void save_checkpoint(const std::string& path) const override {
        if (!save_fn_) throw std::runtime_error("Verilator checkpoint save hook not configured");
        save_fn_(path);
    }

    void restore_checkpoint(const std::string& path) override {
        if (!restore_fn_) throw std::runtime_error("Verilator checkpoint restore hook not configured");
        restore_fn_(path);
        model_.eval();
    }

private:
    int32_t add_binding(
        const std::string& name,
        void* ptr,
        int32_t width,
        PortDirection dir,
        bool is_signed,
        VerilatorStorageKind kind) {
        if (!ptr) throw std::invalid_argument("Verilator port pointer cannot be null: " + name);
        if (width < 1 || width > 64) throw std::out_of_range("Direct scalar Verilator port width must be 1..64");
        const int32_t id = static_cast<int32_t>(bindings_.size());
        PortMetadata meta{id, name, width, dir, is_signed, true};
        bindings_.push_back(VerilatorPortBinding{meta, ptr, kind});
        metas_.push_back(meta);
        by_name_[name] = id;
        return id;
    }

    std::string model_name_;
    TModel& model_;
    TimeGetFn get_time_;
    TimeIncFn inc_time_;
    TraceDumpFn dump_trace_;
    SaveFn save_fn_;
    RestoreFn restore_fn_;
    uint64_t local_time_ = 0;
    std::vector<VerilatorPortBinding> bindings_;
    std::vector<PortMetadata> metas_;
    std::unordered_map<std::string, int32_t> by_name_;
};

} // namespace stb::direct
