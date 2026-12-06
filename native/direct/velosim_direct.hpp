#pragma once
/*
 * SharpTestBench Direct VeloSim C++20 Backend (Zero-GPI / Zero-Python)
 *
 * Adapts jeffadickson/VeloSim's native C++ vsrtl::Model interface directly
 * (native/rtl/external_model.h + native/rtl/checkpoint.h) to SharpTestBench's
 * direct simulation layer:
 *   - 4-state word transport (v / x / z limbs)
 *   - Zero-VPI eval() and timeInc()
 *   - Force / release hooks when exposed by the model
 *   - Native VSCP binary saveCheckpoint() / restoreCheckpoint()
 *   - Optional VCD / VCD.GZ dumping via dumpVcd()
 */

#include "direct_core.hpp"
#include <cstdint>
#include <string>
#include <unordered_map>
#include <vector>

namespace stb::direct {

template <class TVeloModel>
class VeloSimDirectBackend final : public IDirectSimulator {
public:
    VeloSimDirectBackend(std::string model_name, TVeloModel& model, bool dump_vcd = false)
        : model_name_(std::move(model_name)), model_(model), dump_vcd_(dump_vcd) {
        const auto& sigs = model_.signals();
        metas_.reserve(sigs.size());
        for (size_t i = 0; i < sigs.size(); ++i) {
            const auto& s = sigs[i];
            const int32_t id = static_cast<int32_t>(i);
            PortDirection dir = PortDirection::Internal;
            if (static_cast<int32_t>(s.direction) == 1) dir = PortDirection::Input;
            else if (static_cast<int32_t>(s.direction) == 2) dir = PortDirection::Output;
            else if (static_cast<int32_t>(s.direction) == 3) dir = PortDirection::InOut;
            std::string name = s.name ? std::string(s.name) : std::string();
            metas_.push_back(PortMetadata{id, name, s.width, dir, s.is_signed, s.two_state});
            by_name_[name] = id;
        }
    }

    std::string backend_name() const override { return "velosim-direct"; }
    std::string model_name() const override { return model_name_; }
    const std::vector<PortMetadata>& ports() const override { return metas_; }

    int32_t find_port(const std::string& name) const override {
        auto it = by_name_.find(name);
        if (it != by_name_.end()) return it->second;
        std::string trimmed = name;
        if (trimmed.rfind("TOP.", 0) == 0) trimmed.erase(0, 4);
        const std::string prefix = model_name_ + ".";
        if (trimmed.rfind(prefix, 0) == 0) trimmed.erase(0, prefix.size());
        auto it2 = by_name_.find(trimmed);
        return it2 != by_name_.end() ? it2->second : -1;
    }

    Word4 read_word(int32_t port_id) const override {
        const auto w = model_.get(static_cast<size_t>(port_id));
        Word4 out{};
        out.width = w.w;
        if constexpr (requires { w.v.limb[0]; }) {
            out.value = w.v.limb[0];
            out.xmask = w.x.limb[0];
            out.zmask = w.z.limb[0];
        } else {
            out.value = static_cast<uint64_t>(w.v);
            out.xmask = static_cast<uint64_t>(w.x);
            out.zmask = static_cast<uint64_t>(w.z);
        }
        return out;
    }

    void write_word(int32_t port_id, const Word4& value) override {
        using ModelWord = decltype(model_.get(size_t{0}));
        ModelWord dst{};
        dst.w = value.width;
        if constexpr (requires { dst.v.limb[0]; }) {
            dst.v.limb[0] = value.value;
            dst.x.limb[0] = value.xmask;
            dst.z.limb[0] = value.zmask;
        } else {
            dst.v = value.value;
            dst.x = value.xmask;
            dst.z = value.zmask;
        }
        model_.put(static_cast<size_t>(port_id), dst);
    }

    void force_word(int32_t port_id, const Word4& value) override {
        if constexpr (requires(TVeloModel& m, size_t id, decltype(m.get(size_t{0})) w) { m.force(id, w); }) {
            using ModelWord = decltype(model_.get(size_t{0}));
            ModelWord dst{};
            dst.w = value.width;
            if constexpr (requires { dst.v.limb[0]; }) {
                dst.v.limb[0] = value.value;
                dst.x.limb[0] = value.xmask;
                dst.z.limb[0] = value.zmask;
            } else {
                dst.v = value.value;
                dst.x = value.xmask;
                dst.z = value.zmask;
            }
            model_.force(static_cast<size_t>(port_id), dst);
        } else {
            write_word(port_id, value);
        }
    }

    void release_port(int32_t port_id) override {
        if constexpr (requires(TVeloModel& m, size_t id) { m.release(id); }) {
            model_.release(static_cast<size_t>(port_id));
        }
    }

    uint64_t time() const noexcept override { return model_.time(); }
    void advance_time(uint64_t delta) override { model_.timeInc(delta); }
    void eval() override { model_.eval(); }

    void dump_trace() override {
        if constexpr (requires(TVeloModel& m) { m.dumpVcd(); }) {
            if (dump_vcd_) model_.dumpVcd();
        }
    }

    void finish() override {
        if constexpr (requires(TVeloModel& m) { m.final(); }) {
            model_.final();
        }
    }

    bool supports_checkpoint() const noexcept override {
        return requires(const TVeloModel& cm, TVeloModel& m, const std::string& p) {
            cm.saveCheckpoint(p);
            m.restoreCheckpoint(p);
        };
    }

    void save_checkpoint(const std::string& path) const override {
        if constexpr (requires(const TVeloModel& cm, const std::string& p) { cm.saveCheckpoint(p); }) {
            model_.saveCheckpoint(path);
        } else {
            throw std::runtime_error("VeloSim model does not expose saveCheckpoint");
        }
    }

    void restore_checkpoint(const std::string& path) override {
        if constexpr (requires(TVeloModel& m, const std::string& p) { m.restoreCheckpoint(p); }) {
            model_.restoreCheckpoint(path);
        } else {
            throw std::runtime_error("VeloSim model does not expose restoreCheckpoint");
        }
    }

private:
    std::string model_name_;
    TVeloModel& model_;
    bool dump_vcd_ = false;
    std::vector<PortMetadata> metas_;
    std::unordered_map<std::string, int32_t> by_name_;
};

} // namespace stb::direct
