// C++20 self-contained verification test for SharpTestBench Direct Verilator & Direct VeloSim backends.
#include "../../native/direct/verilator_direct.hpp"
#include "../../native/direct/velosim_direct.hpp"

#include <array>
#include <cassert>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <string>
#include <vector>

namespace {

// Mock Verilator V<Top> class mirroring CData/IData/eval/final/VerilatedSave layout.
struct MockVerilatorStreamDut {
    uint8_t clk = 0;
    uint8_t valid = 0;
    uint8_t ready = 1;
    uint8_t last = 0;
    uint32_t data = 0;
    uint32_t sum = 0;
    uint8_t prev_clk = 0;
    uint32_t cycles = 0;

    void eval() {
        if (!prev_clk && clk) {
            ++cycles;
            // Toggle backpressure every 3rd cycle to exercise stall handling.
            ready = (cycles % 3 == 0) ? 0 : 1;
            if (valid && ready) {
                sum += data;
            }
        }
        prev_clk = clk;
    }

    void final() {}
};

// Mock VeloSim vsrtl::Model mirroring native/rtl/external_model.h & checkpoint.h.
struct MockVeloSimBits {
    std::array<uint64_t, 4> limb{0, 0, 0, 0};
};

struct MockVeloSimWord {
    MockVeloSimBits v{};
    MockVeloSimBits x{};
    MockVeloSimBits z{};
    int32_t w = 1;
};

struct MockVeloSimSignal {
    const char* name = nullptr;
    int32_t width = 1;
    int32_t direction = 1;
    bool is_signed = false;
    bool two_state = false;
};

class MockVeloSimModel {
public:
    MockVeloSimModel() {
        sigs_ = {
            {"clk", 1, 1, false, false},
            {"en", 1, 1, false, false},
            {"q", 16, 2, false, false}
        };
        words_.resize(3);
        words_[0].w = 1;
        words_[1].w = 1;
        words_[2].w = 16;
        words_[2].x.limb[0] = 0xFFFFULL; // Starts X until first rising edge with en=1!
        forced_.assign(3, 0);
        forced_vals_.resize(3);
    }

    const std::vector<MockVeloSimSignal>& signals() const { return sigs_; }
    MockVeloSimWord get(size_t id) const { return forced_[id] != 0 ? forced_vals_[id] : words_.at(id); }
    void put(size_t id, const MockVeloSimWord& val) { words_.at(id) = val; }
    void force(size_t id, const MockVeloSimWord& val) { forced_.at(id) = 1; forced_vals_.at(id) = val; }
    void release(size_t id) { forced_.at(id) = 0; }
    uint64_t time() const noexcept { return now_; }
    void timeInc(uint64_t d) { now_ += d; }
    void dumpVcd() { ++vcd_dumps_; }
    void final() { finalized_ = true; }

    void eval() {
        const bool clk = (get(0).v.limb[0] & 1ULL) != 0ULL;
        const bool en = (get(1).v.limb[0] & 1ULL) != 0ULL;
        if (!prev_clk_ && clk && en) {
            if (words_[2].x.limb[0] != 0ULL) {
                words_[2].x.limb[0] = 0ULL;
                words_[2].v.limb[0] = 1ULL;
            } else {
                words_[2].v.limb[0] = (words_[2].v.limb[0] + 1ULL) & 0xFFFFULL;
            }
        }
        prev_clk_ = clk;
    }

    void saveCheckpoint(const std::string& path) const {
        std::ofstream os(path, std::ios::binary);
        const uint32_t magic = 0x50435356U;
        os.write(reinterpret_cast<const char*>(&magic), sizeof(magic));
        os.write(reinterpret_cast<const char*>(&now_), sizeof(now_));
        os.write(reinterpret_cast<const char*>(&prev_clk_), sizeof(prev_clk_));
        for (const auto& w : words_) {
            os.write(reinterpret_cast<const char*>(&w.v.limb[0]), sizeof(uint64_t));
            os.write(reinterpret_cast<const char*>(&w.x.limb[0]), sizeof(uint64_t));
            os.write(reinterpret_cast<const char*>(&w.z.limb[0]), sizeof(uint64_t));
            os.write(reinterpret_cast<const char*>(&w.w), sizeof(int32_t));
        }
    }

    void restoreCheckpoint(const std::string& path) {
        std::ifstream is(path, std::ios::binary);
        uint32_t magic = 0;
        is.read(reinterpret_cast<char*>(&magic), sizeof(magic));
        assert(magic == 0x50435356U);
        is.read(reinterpret_cast<char*>(&now_), sizeof(now_));
        is.read(reinterpret_cast<char*>(&prev_clk_), sizeof(prev_clk_));
        for (auto& w : words_) {
            is.read(reinterpret_cast<char*>(&w.v.limb[0]), sizeof(uint64_t));
            is.read(reinterpret_cast<char*>(&w.x.limb[0]), sizeof(uint64_t));
            is.read(reinterpret_cast<char*>(&w.z.limb[0]), sizeof(uint64_t));
            is.read(reinterpret_cast<char*>(&w.w), sizeof(int32_t));
        }
    }

    uint64_t vcd_dumps() const noexcept { return vcd_dumps_; }
    bool finalized() const noexcept { return finalized_; }

private:
    std::vector<MockVeloSimSignal> sigs_;
    std::vector<MockVeloSimWord> words_;
    std::vector<uint8_t> forced_;
    std::vector<MockVeloSimWord> forced_vals_;
    uint64_t now_ = 0;
    bool prev_clk_ = false;
    uint64_t vcd_dumps_ = 0;
    bool finalized_ = false;
};

void test_verilator_direct() {
    MockVerilatorStreamDut dut{};
    uint64_t sim_time = 0;
    uint64_t trace_calls = 0;
    const std::string ckpt = (std::filesystem::temp_directory_path() / "stb_verilator_direct.ckpt").string();

    stb::direct::VerilatorDirectBackend<MockVerilatorStreamDut> backend(
        "stream_acc", dut,
        [&]() { return sim_time; },
        [&](uint64_t d) { sim_time += d; },
        [&](uint64_t) { ++trace_calls; },
        [&](const std::string& p) {
            std::ofstream os(p, std::ios::binary);
            os.write(reinterpret_cast<const char*>(&dut), sizeof(dut));
            os.write(reinterpret_cast<const char*>(&sim_time), sizeof(sim_time));
        },
        [&](const std::string& p) {
            std::ifstream is(p, std::ios::binary);
            is.read(reinterpret_cast<char*>(&dut), sizeof(dut));
            is.read(reinterpret_cast<char*>(&sim_time), sizeof(sim_time));
        });

    const int32_t p_clk = backend.bind_u8("clk", &dut.clk, 1, stb::direct::PortDirection::Input);
    const int32_t p_valid = backend.bind_u8("valid", &dut.valid, 1, stb::direct::PortDirection::Input);
    const int32_t p_ready = backend.bind_u8("ready", &dut.ready, 1, stb::direct::PortDirection::Output);
    const int32_t p_last = backend.bind_u8("last", &dut.last, 1, stb::direct::PortDirection::Input);
    const int32_t p_data = backend.bind_u32("data", &dut.data, 32, stb::direct::PortDirection::Input);
    const int32_t p_sum = backend.bind_u32("sum", &dut.sum, 32, stb::direct::PortDirection::Output);

    assert(backend.supports_checkpoint());
    assert(backend.find_port("stream_acc.sum") == p_sum);

    stb::direct::DirectSession session(backend);
    int edges = 0;
    auto watch = session.watch_edge(p_clk, stb::direct::EdgeKind::Rising, [&](uint64_t, const stb::direct::Word4&) {
        ++edges;
    });

    std::vector<stb::direct::StreamBeat> beats = {
        {10, 0, 0, 0},
        {20, 0, 0, 1},
        {30, 0, 0, 0},
        {40, 0, 1, 0}
    };
    auto summary = session.drive_stream(p_clk, p_valid, p_ready, p_data, p_last, beats, 50);
    assert(!summary.timed_out);
    assert(summary.beats_transferred == 4);
    assert(session.read_u64(p_sum) == 100ULL);
    assert(edges >= 4);
    assert(trace_calls > 0);

    // Checkpoint save, advance further, then restore back to sum == 100.
    session.save_checkpoint(ckpt);
    std::vector<stb::direct::StreamBeat> more = {{55, 0, 1, 0}};
    auto summary2 = session.drive_stream(p_clk, p_valid, p_ready, p_data, p_last, more, 20);
    assert(!summary2.timed_out);
    assert(session.read_u64(p_sum) == 155ULL);

    session.restore_checkpoint(ckpt);
    assert(session.read_u64(p_sum) == 100ULL);
    session.unwatch(watch);
    backend.finish();
    std::remove(ckpt.c_str());
}

void test_velosim_direct() {
    MockVeloSimModel model;
    stb::direct::VeloSimDirectBackend<MockVeloSimModel> backend("vs_counter", model, /*dump_vcd=*/true);
    assert(backend.supports_checkpoint());
    assert(backend.backend_name() == "velosim-direct");

    stb::direct::DirectSession session(backend);
    const int32_t p_clk = session.require_port("TOP.vs_counter.clk");
    const int32_t p_en = session.require_port("en");
    const int32_t p_q = session.require_port("vs_counter.q");

    // Starts X (4-state preserved through VeloSimDirectBackend).
    assert(!session.read(p_q).is_known());
    assert(session.read(p_q).to_bits() == "xxxxxxxxxxxxxxxx");

    session.write_u64(p_en, 1ULL);
    for (int i = 0; i < 4; ++i) session.tick_clock(p_clk, 5);
    assert(session.read_u64(p_q) == 4ULL);
    assert(model.vcd_dumps() >= 8);

    // Force / release on VeloSim model.
    backend.force_word(p_q, stb::direct::Word4::from_u64(0xBEEFULL, 16));
    assert(session.read_u64(p_q) == 0xBEEFULL);
    backend.release_port(p_q);
    assert(session.read_u64(p_q) == 4ULL);

    // Save VeloSim VSCP checkpoint, step 6 more cycles to 10, then restore back to 4!
    const std::string ckpt = (std::filesystem::temp_directory_path() / "stb_velosim_direct.vscp").string();
    session.save_checkpoint(ckpt);
    for (int i = 0; i < 6; ++i) session.tick_clock(p_clk, 5);
    assert(session.read_u64(p_q) == 10ULL);
    session.restore_checkpoint(ckpt);
    assert(session.read_u64(p_q) == 4ULL);
    backend.finish();
    assert(model.finalized());
    std::remove(ckpt.c_str());
}

} // namespace

int main() {
    test_verilator_direct();
    test_velosim_direct();
    std::cout << "DIRECT_VERILATOR_AND_VELOSIM_CPP20_OK\n";
    return 0;
}
