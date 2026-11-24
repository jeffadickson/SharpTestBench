#pragma once
/*
 * SharpTestBench Direct Simulation Core (C++20, Zero-GPI / Zero-Python)
 *
 * Provides a self-contained native event scheduler, 4-state port abstraction,
 * native clock-paced stream transfer engine, and binary state checkpoint bridge
 * shared by both the Direct Verilator C++ backend (verilator_direct.hpp) and
 * the Direct VeloSim C++ backend (velosim_direct.hpp).
 */

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <functional>
#include <queue>
#include <stdexcept>
#include <string>
#include <unordered_map>
#include <utility>
#include <vector>

namespace stb::direct {

enum class PortDirection : int32_t {
    Input = 1,
    Output = 2,
    InOut = 3,
    Internal = 5
};

struct PortMetadata {
    int32_t id = -1;
    std::string name;
    int32_t width = 1;
    PortDirection direction = PortDirection::Internal;
    bool is_signed = false;
    bool two_state = false;
};

struct Word4 {
    uint64_t value = 0; // 1-bits (for 0/1) or 0 when x/z
    uint64_t xmask = 0; // 1 where bit is X
    uint64_t zmask = 0; // 1 where bit is Z
    int32_t width = 1;

    static inline uint64_t mask_for(int32_t w) noexcept {
        if (w <= 0) return 0ULL;
        if (w >= 64) return ~0ULL;
        return (1ULL << w) - 1ULL;
    }

    static inline Word4 from_u64(uint64_t v, int32_t w) noexcept {
        const uint64_t m = mask_for(w);
        return Word4{v & m, 0ULL, 0ULL, w};
    }

    inline bool is_known() const noexcept {
        const uint64_t m = mask_for(width);
        return ((xmask | zmask) & m) == 0ULL;
    }

    inline bool operator==(const Word4& o) const noexcept {
        const uint64_t m = mask_for(width);
        return width == o.width &&
               ((value & m) == (o.value & m)) &&
               ((xmask & m) == (o.xmask & m)) &&
               ((zmask & m) == (o.zmask & m));
    }

    inline bool operator!=(const Word4& o) const noexcept { return !(*this == o); }

    std::string to_bits() const {
        std::string out(static_cast<size_t>(width), '0');
        for (int32_t i = 0; i < width && i < 64; ++i) {
            const uint64_t bit = 1ULL << i;
            const size_t idx = static_cast<size_t>(width - 1 - i);
            if (xmask & bit) out[idx] = 'x';
            else if (zmask & bit) out[idx] = 'z';
            else if (value & bit) out[idx] = '1';
            else out[idx] = '0';
        }
        return out;
    }

    static Word4 parse_bits(const std::string& bits) {
        if (bits.empty() || bits.size() > 64)
            throw std::invalid_argument("Word4::parse_bits requires 1..64 bits");
        Word4 w{};
        w.width = static_cast<int32_t>(bits.size());
        for (size_t i = 0; i < bits.size(); ++i) {
            const uint64_t bit = 1ULL << (bits.size() - 1 - i);
            switch (bits[i]) {
                case '0': break;
                case '1': w.value |= bit; break;
                case 'x': case 'X': case 'u': case 'U': case 'w': case 'W': case '-':
                    w.xmask |= bit; break;
                case 'z': case 'Z':
                    w.zmask |= bit; break;
                case 'l': case 'L': break;
                case 'h': case 'H': w.value |= bit; break;
                default:
                    throw std::invalid_argument("Unsupported logic literal character");
            }
        }
        return w;
    }
};

class IDirectSimulator {
public:
    virtual ~IDirectSimulator() = default;
    virtual std::string backend_name() const = 0;
    virtual std::string model_name() const = 0;
    virtual const std::vector<PortMetadata>& ports() const = 0;
    virtual int32_t find_port(const std::string& name) const = 0;
    virtual Word4 read_word(int32_t port_id) const = 0;
    virtual void write_word(int32_t port_id, const Word4& value) = 0;
    virtual void force_word(int32_t port_id, const Word4& value) { write_word(port_id, value); }
    virtual void release_port(int32_t) {}
    virtual uint64_t time() const noexcept = 0;
    virtual void advance_time(uint64_t delta) = 0;
    virtual void eval() = 0;
    virtual void dump_trace() {}
    virtual void finish() {}
    virtual bool supports_checkpoint() const noexcept { return false; }
    virtual void save_checkpoint(const std::string& path) const {
        (void)path;
        throw std::runtime_error("Checkpoint save not supported by backend");
    }
    virtual void restore_checkpoint(const std::string& path) {
        (void)path;
        throw std::runtime_error("Checkpoint restore not supported by backend");
    }
};

enum class EdgeKind : int32_t {
    Rising = 1,
    Falling = 2,
    AnyChange = 3
};

struct StreamBeat {
    uint64_t data = 0;
    uint32_t keep = 0;
    uint32_t flags = 0; // bit 0 = tlast
    uint32_t pre_idle = 0;
};

struct StreamSummary {
    uint32_t beats_transferred = 0;
    uint64_t cycles_elapsed = 0;
    bool timed_out = false;
};

class DirectSession {
public:
    explicit DirectSession(IDirectSimulator& sim) : sim_(sim) {
        snapshot_.resize(sim_.ports().size());
        refresh_snapshot();
    }

    IDirectSimulator& simulator() noexcept { return sim_; }
    const IDirectSimulator& simulator() const noexcept { return sim_; }

    int32_t require_port(const std::string& name) const {
        const int32_t id = sim_.find_port(name);
        if (id < 0) throw std::out_of_range("Unknown direct port: " + name);
        return id;
    }

    Word4 read(int32_t port_id) const { return sim_.read_word(port_id); }
    uint64_t read_u64(int32_t port_id) const {
        const Word4 w = sim_.read_word(port_id);
        if (!w.is_known()) throw std::runtime_error("Port contains X/Z bits");
        return w.value;
    }

    void write_immediate(int32_t port_id, const Word4& value) {
        sim_.write_word(port_id, value);
    }

    void write_u64(int32_t port_id, uint64_t value) {
        const auto& meta = sim_.ports().at(static_cast<size_t>(port_id));
        sim_.write_word(port_id, Word4::from_u64(value, meta.width));
    }

    void deposit_deferred(int32_t port_id, const Word4& value) {
        deferred_.push_back({port_id, value});
    }

    void flush_deferred() {
        for (const auto& item : deferred_) {
            sim_.write_word(item.first, item.second);
        }
        deferred_.clear();
    }

    void eval_and_trace() {
        flush_deferred();
        sim_.eval();
        sim_.dump_trace();
        dispatch_edge_watchers();
    }

    void step_time(uint64_t delta) {
        sim_.advance_time(delta);
        eval_and_trace();
    }

    void tick_clock(int32_t clk_port, uint64_t half_period = 5) {
        write_u64(clk_port, 1ULL);
        step_time(half_period);
        write_u64(clk_port, 0ULL);
        step_time(half_period);
    }

    void toggle_clock_rising(int32_t clk_port, uint64_t half_period = 5) {
        if (read_u64(clk_port) != 0ULL) {
            write_u64(clk_port, 0ULL);
            step_time(half_period);
        }
        write_u64(clk_port, 1ULL);
        step_time(half_period);
    }

    uint64_t watch_edge(int32_t port_id, EdgeKind kind, std::function<void(uint64_t, const Word4&)> cb) {
        const uint64_t token = ++next_watch_id_;
        watchers_.push_back(Watcher{token, port_id, kind, std::move(cb)});
        return token;
    }

    void unwatch(uint64_t token) {
        watchers_.erase(
            std::remove_if(watchers_.begin(), watchers_.end(),
                           [token](const Watcher& w) { return w.id == token; }),
            watchers_.end());
    }

    // Native zero-overhead clock-paced stream drive (mirrors native/streams.inc).
    StreamSummary drive_stream(
        int32_t clk_port,
        int32_t valid_port,
        int32_t ready_port,
        int32_t data_port,
        int32_t last_port,
        const std::vector<StreamBeat>& beats,
        uint64_t max_cycles,
        uint64_t half_period = 5) {
        StreamSummary summary{};
        size_t idx = 0;
        uint32_t idle_left = beats.empty() ? 0U : beats[0].pre_idle;
        while (idx < beats.size() && summary.cycles_elapsed < max_cycles) {
            if (idle_left > 0U) {
                write_u64(valid_port, 0ULL);
                if (last_port >= 0) write_u64(last_port, 0ULL);
                tick_clock(clk_port, half_period);
                ++summary.cycles_elapsed;
                --idle_left;
                continue;
            }
            const auto& beat = beats[idx];
            write_u64(valid_port, 1ULL);
            write_u64(data_port, beat.data);
            if (last_port >= 0) write_u64(last_port, (beat.flags & 1U) ? 1ULL : 0ULL);

            // Rising edge samples valid & ready synchronously.
            write_u64(clk_port, 1ULL);
            step_time(half_period);
            const bool ready = (ready_port < 0) || (read_u64(ready_port) != 0ULL);
            write_u64(clk_port, 0ULL);
            step_time(half_period);
            ++summary.cycles_elapsed;

            if (ready) {
                ++summary.beats_transferred;
                ++idx;
                idle_left = (idx < beats.size()) ? beats[idx].pre_idle : 0U;
            }
        }
        write_u64(valid_port, 0ULL);
        if (last_port >= 0) write_u64(last_port, 0ULL);
        eval_and_trace();
        summary.timed_out = idx < beats.size();
        return summary;
    }

    // Native zero-overhead clock-paced stream capture.
    StreamSummary capture_stream(
        int32_t clk_port,
        int32_t valid_port,
        int32_t ready_port,
        int32_t data_port,
        int32_t last_port,
        uint32_t max_beats,
        uint64_t max_cycles,
        std::vector<StreamBeat>& captured,
        bool stop_on_last = false,
        uint64_t half_period = 5) {
        StreamSummary summary{};
        if (ready_port >= 0) write_u64(ready_port, 1ULL);
        while (summary.beats_transferred < max_beats && summary.cycles_elapsed < max_cycles) {
            write_u64(clk_port, 1ULL);
            step_time(half_period);
            const bool valid = read_u64(valid_port) != 0ULL;
            const bool ready = (ready_port < 0) || (read_u64(ready_port) != 0ULL);
            const uint64_t data = valid && ready ? read_u64(data_port) : 0ULL;
            const bool last = valid && ready && last_port >= 0 && (read_u64(last_port) != 0ULL);
            write_u64(clk_port, 0ULL);
            step_time(half_period);
            ++summary.cycles_elapsed;

            if (valid && ready) {
                captured.push_back(StreamBeat{data, 0U, last ? 1U : 0U, 0U});
                ++summary.beats_transferred;
                if (stop_on_last && last) break;
            }
        }
        summary.timed_out = (summary.beats_transferred < max_beats) && !stop_on_last;
        return summary;
    }

    void save_checkpoint(const std::string& path) const {
        sim_.save_checkpoint(path);
    }

    void restore_checkpoint(const std::string& path) {
        sim_.restore_checkpoint(path);
        refresh_snapshot();
    }

private:
    struct Watcher {
        uint64_t id;
        int32_t port_id;
        EdgeKind kind;
        std::function<void(uint64_t, const Word4&)> callback;
    };

    void refresh_snapshot() {
        const size_t n = sim_.ports().size();
        snapshot_.resize(n);
        for (size_t i = 0; i < n; ++i) {
            snapshot_[i] = sim_.read_word(static_cast<int32_t>(i));
        }
    }

    void dispatch_edge_watchers() {
        const size_t n = sim_.ports().size();
        if (snapshot_.size() != n) snapshot_.resize(n);
        for (size_t i = 0; i < n; ++i) {
            const Word4 now = sim_.read_word(static_cast<int32_t>(i));
            const Word4 prev = snapshot_[i];
            if (now == prev) continue;
            snapshot_[i] = now;
            const bool was_one = prev.is_known() && (prev.value & 1ULL) != 0ULL;
            const bool is_one = now.is_known() && (now.value & 1ULL) != 0ULL;
            const bool rising = !was_one && is_one;
            const bool falling = was_one && !is_one;
            for (const auto& w : watchers_) {
                if (w.port_id != static_cast<int32_t>(i)) continue;
                if (w.kind == EdgeKind::AnyChange ||
                    (w.kind == EdgeKind::Rising && rising) ||
                    (w.kind == EdgeKind::Falling && falling)) {
                    w.callback(sim_.time(), now);
                }
            }
        }
    }

    IDirectSimulator& sim_;
    std::vector<Word4> snapshot_;
    std::vector<std::pair<int32_t, Word4>> deferred_;
    std::vector<Watcher> watchers_;
    uint64_t next_watch_id_ = 0;
};

} // namespace stb::direct
