/** @file streams.inc
 * @brief Native-paced streaming DMA / burst bridge for valid/ready handshakes.
 *
 * Included by abi.cpp after checked GPI bindings and transport.inc.
 * Paces entire pinned beat buffers inside the simulator on rising clock edges
 * with zero managed crossings per beat, invoking the completion callback once.
 * All calls are simulator-thread-only; caller retains pinned beat buffers until
 * cs_v1_stream_stop succeeds.
 */
#include <cstdint>
#include <new>

namespace {
enum : uint8_t {
    CS_STREAM_FLAG_LAST = 1u << 0,
};

struct NativeStreamState {
    bool is_capture = false;
    gpi_sim_hdl clk = nullptr;
    gpi_sim_hdl valid = nullptr;
    gpi_sim_hdl ready = nullptr;
    gpi_sim_hdl data = nullptr;
    gpi_sim_hdl last = nullptr;
    uint32_t data_bits = 0;
    uint32_t max_cycles = 0;
    const cs_stream_beat *drive_beats = nullptr;
    cs_stream_beat *capture_beats = nullptr;
    uint32_t count = 0;
    uint32_t index = 0;
    uint32_t cycles = 0;
    uint32_t idle_left = 0;
    bool driving_valid = false;
    bool stopped = false;
    bool dispose = false;
    int32_t final_status = 0;
    unsigned depth = 0;
    cs_callback on_done = nullptr;
    void *user_data = nullptr;
    gpi_cb_hdl edge_cb = nullptr;
    gpi_cb_hdl rw_cb = nullptr;
};

void leave_stream(NativeStreamState *stream) {
    if (--stream->depth == 0 && stream->dispose && !stream->edge_cb && !stream->rw_cb)
        delete stream;
}

bool read_bit_high(gpi_sim_hdl signal, bool &is_high) {
    uint8_t planes[3]{};
    if (cs_v1_read_planes(signal, 1, planes, 3) != 0) return false;
    if (planes[1] != 0) return false; // X or Z on handshake control line
    is_high = (planes[0] & 1u) != 0;
    return true;
}

bool read_u32_known(gpi_sim_hdl signal, uint32_t bits, uint32_t &out) {
    const uint32_t n = (bits + 7) / 8;
    uint8_t planes[12]{};
    if (cs_v1_read_planes(signal, bits, planes, 3 * n) != 0) return false;
    uint32_t value = 0;
    for (uint32_t i = 0; i < n; ++i) {
        if (planes[n + i] != 0) return false;
        value |= static_cast<uint32_t>(planes[i]) << (i * 8);
    }
    out = value;
    return true;
}

void finish_stream(NativeStreamState *stream, int32_t status) {
    if (stream->stopped) return;
    stream->stopped = true;
    stream->final_status = status;
    if (stream->edge_cb) {
        if (p_gpi_remove_cb(stream->edge_cb) == 0) stream->edge_cb = nullptr;
    }
    if (stream->rw_cb) {
        if (p_gpi_remove_cb(stream->rw_cb) == 0) stream->rw_cb = nullptr;
    }
    if (stream->on_done) stream->on_done(stream->user_data);
}

int stream_drive_apply(void *opaque) {
    auto *stream = static_cast<NativeStreamState *>(opaque);
    ++stream->depth;
    stream->rw_cb = nullptr;
    if (!stream->stopped) {
        if (stream->index >= stream->count) {
            p_gpi_set_signal_value_int(stream->valid, 0, GPI_DEPOSIT);
            if (stream->last) p_gpi_set_signal_value_int(stream->last, 0, GPI_DEPOSIT);
            stream->driving_valid = false;
            finish_stream(stream, 0);
        } else if (stream->idle_left > 0) {
            --stream->idle_left;
            p_gpi_set_signal_value_int(stream->valid, 0, GPI_DEPOSIT);
            if (stream->last) p_gpi_set_signal_value_int(stream->last, 0, GPI_DEPOSIT);
            stream->driving_valid = false;
        } else {
            const auto &beat = stream->drive_beats[stream->index];
            p_gpi_set_signal_value_int(stream->data, static_cast<int32_t>(beat.data), GPI_DEPOSIT);
            p_gpi_set_signal_value_int(stream->valid, 1, GPI_DEPOSIT);
            if (stream->last)
                p_gpi_set_signal_value_int(stream->last, (beat.flags & CS_STREAM_FLAG_LAST) ? 1 : 0, GPI_DEPOSIT);
            stream->driving_valid = true;
        }
    }
    leave_stream(stream);
    return 0;
}

int stream_drive_edge(void *opaque) {
    auto *stream = static_cast<NativeStreamState *>(opaque);
    ++stream->depth;
    stream->edge_cb = nullptr;
    if (!stream->stopped) {
        ++stream->cycles;
        if (stream->driving_valid) {
            bool ready_high = true;
            if (stream->ready && !read_bit_high(stream->ready, ready_high)) {
                finish_stream(stream, 3);
                leave_stream(stream);
                return 0;
            }
            if (ready_high) {
                ++stream->index;
                stream->driving_valid = false;
                if (stream->index < stream->count)
                    stream->idle_left = stream->drive_beats[stream->index].pre_idle;
            }
        }
        if (stream->max_cycles > 0 && stream->cycles > stream->max_cycles && stream->index < stream->count) {
            finish_stream(stream, 9);
            leave_stream(stream);
            return 0;
        }
        stream->rw_cb = p_gpi_register_readwrite_callback(stream_drive_apply, stream);
        if (!stream->rw_cb) {
            finish_stream(stream, 8);
            leave_stream(stream);
            return 0;
        }
        if (!stream->stopped) {
            stream->edge_cb = p_gpi_register_value_change_callback(stream_drive_edge, stream, stream->clk, GPI_RISING);
            if (!stream->edge_cb) finish_stream(stream, 8);
        }
    }
    leave_stream(stream);
    return 0;
}

int stream_capture_edge(void *opaque) {
    auto *stream = static_cast<NativeStreamState *>(opaque);
    ++stream->depth;
    stream->edge_cb = nullptr;
    if (!stream->stopped) {
        ++stream->cycles;
        bool valid_high = false;
        bool ready_high = true;
        if (!read_bit_high(stream->valid, valid_high)) {
            finish_stream(stream, 3);
            leave_stream(stream);
            return 0;
        }
        if (stream->ready && !read_bit_high(stream->ready, ready_high)) {
            finish_stream(stream, 3);
            leave_stream(stream);
            return 0;
        }
        if (valid_high && ready_high && stream->index < stream->count) {
            uint32_t sample = 0;
            if (!read_u32_known(stream->data, stream->data_bits, sample)) {
                finish_stream(stream, 3);
                leave_stream(stream);
                return 0;
            }
            uint8_t flags = 0;
            if (stream->last) {
                bool last_high = false;
                if (!read_bit_high(stream->last, last_high)) {
                    finish_stream(stream, 3);
                    leave_stream(stream);
                    return 0;
                }
                if (last_high) flags |= CS_STREAM_FLAG_LAST;
            }
            auto &dst = stream->capture_beats[stream->index++];
            dst.data = sample;
            dst.mask = 0;
            dst.pre_idle = 0;
            dst.flags = flags;
            dst.reserved = 0;
            if (stream->index >= stream->count) {
                finish_stream(stream, 0);
                leave_stream(stream);
                return 0;
            }
        }
        if (stream->max_cycles > 0 && stream->cycles >= stream->max_cycles && stream->index < stream->count) {
            finish_stream(stream, 9);
            leave_stream(stream);
            return 0;
        }
        stream->edge_cb = p_gpi_register_value_change_callback(stream_capture_edge, stream, stream->clk, GPI_RISING);
        if (!stream->edge_cb) finish_stream(stream, 8);
    }
    leave_stream(stream);
    return 0;
}

int32_t validate_stream_config(const cs_stream_config *cfg, uint32_t count, cs_callback on_done, bool is_drive) {
    if (!cfg || !on_done || count == 0 || count > 1048576) return 1;
    if (!cfg->clk || !cfg->valid || !cfg->data) return 1;
    if (cfg->data_bits < 1 || cfg->data_bits > 32) return 2;
    if (p_gpi_get_num_elems(static_cast<gpi_sim_hdl>(cfg->clk)) != 1) return 2;
    if (p_gpi_get_num_elems(static_cast<gpi_sim_hdl>(cfg->valid)) != 1) return 2;
    if (cfg->ready && p_gpi_get_num_elems(static_cast<gpi_sim_hdl>(cfg->ready)) != 1) return 2;
    if (cfg->last && p_gpi_get_num_elems(static_cast<gpi_sim_hdl>(cfg->last)) != 1) return 2;
    if (p_gpi_get_num_elems(static_cast<gpi_sim_hdl>(cfg->data)) != static_cast<int32_t>(cfg->data_bits)) return 2;
    if (is_drive) {
        if (p_gpi_is_constant(static_cast<gpi_sim_hdl>(cfg->valid))) return 6;
        if (p_gpi_is_constant(static_cast<gpi_sim_hdl>(cfg->data))) return 6;
        if (cfg->last && p_gpi_is_constant(static_cast<gpi_sim_hdl>(cfg->last))) return 6;
    }
    return 0;
}
} // namespace

/** @brief Start a native-paced valid/ready beat driver over a caller-pinned array. */
void *cs_v1_stream_drive_start(const cs_stream_config *cfg, const cs_stream_beat *beats, uint32_t count,
                               cs_callback on_done, void *user_data, int32_t *status) {
    if (!status) return nullptr;
    *status = 1;
    if (!beats) return nullptr;
    const int32_t valid_status = validate_stream_config(cfg, count, on_done, true);
    if (valid_status != 0) { *status = valid_status; return nullptr; }
    auto *stream = new (std::nothrow) NativeStreamState{};
    if (!stream) { *status = 4; return nullptr; }
    stream->is_capture = false;
    stream->clk = static_cast<gpi_sim_hdl>(cfg->clk);
    stream->valid = static_cast<gpi_sim_hdl>(cfg->valid);
    stream->ready = static_cast<gpi_sim_hdl>(cfg->ready);
    stream->data = static_cast<gpi_sim_hdl>(cfg->data);
    stream->last = static_cast<gpi_sim_hdl>(cfg->last);
    stream->data_bits = cfg->data_bits;
    stream->max_cycles = cfg->max_cycles;
    stream->drive_beats = beats;
    stream->count = count;
    stream->idle_left = beats[0].pre_idle;
    stream->on_done = on_done;
    stream->user_data = user_data;
    stream->rw_cb = p_gpi_register_readwrite_callback(stream_drive_apply, stream);
    if (!stream->rw_cb) { delete stream; *status = 8; return nullptr; }
    stream->edge_cb = p_gpi_register_value_change_callback(stream_drive_edge, stream, stream->clk, GPI_RISING);
    if (!stream->edge_cb) {
        p_gpi_remove_cb(stream->rw_cb);
        delete stream;
        *status = 8;
        return nullptr;
    }
    *status = 0;
    return stream;
}

/** @brief Start a native-paced valid/ready beat capture into a caller-pinned array. */
void *cs_v1_stream_capture_start(const cs_stream_config *cfg, cs_stream_beat *beats, uint32_t count,
                                 cs_callback on_done, void *user_data, int32_t *status) {
    if (!status) return nullptr;
    *status = 1;
    if (!beats) return nullptr;
    const int32_t valid_status = validate_stream_config(cfg, count, on_done, false);
    if (valid_status != 0) { *status = valid_status; return nullptr; }
    auto *stream = new (std::nothrow) NativeStreamState{};
    if (!stream) { *status = 4; return nullptr; }
    stream->is_capture = true;
    stream->clk = static_cast<gpi_sim_hdl>(cfg->clk);
    stream->valid = static_cast<gpi_sim_hdl>(cfg->valid);
    stream->ready = static_cast<gpi_sim_hdl>(cfg->ready);
    stream->data = static_cast<gpi_sim_hdl>(cfg->data);
    stream->last = static_cast<gpi_sim_hdl>(cfg->last);
    stream->data_bits = cfg->data_bits;
    stream->max_cycles = cfg->max_cycles;
    stream->capture_beats = beats;
    stream->count = count;
    stream->on_done = on_done;
    stream->user_data = user_data;
    stream->edge_cb = p_gpi_register_value_change_callback(stream_capture_edge, stream, stream->clk, GPI_RISING);
    if (!stream->edge_cb) { delete stream; *status = 8; return nullptr; }
    *status = 0;
    return stream;
}

/** @brief Stop a native stream session, returning completed beat count and final status. */
int32_t cs_v1_stream_stop(void *handle, uint32_t *completed_beats, int32_t *final_status) {
    if (!handle) {
        if (completed_beats) *completed_beats = 0;
        if (final_status) *final_status = 0;
        return 0;
    }
    auto *stream = static_cast<NativeStreamState *>(handle);
    stream->stopped = true;
    int32_t remove_status = 0;
    if (stream->edge_cb) {
        if (p_gpi_remove_cb(stream->edge_cb) == 0) stream->edge_cb = nullptr;
        else remove_status = 8;
    }
    if (stream->rw_cb) {
        if (p_gpi_remove_cb(stream->rw_cb) == 0) stream->rw_cb = nullptr;
        else remove_status = 8;
    }
    if (completed_beats) *completed_beats = stream->index;
    if (final_status) *final_status = stream->final_status;
    if (remove_status != 0) return remove_status;
    stream->dispose = true;
    if (stream->depth == 0) delete stream;
    return 0;
}
