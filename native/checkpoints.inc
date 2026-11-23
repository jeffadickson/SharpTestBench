/** @file checkpoints.inc
 * @brief Provider-backed simulator state checkpoint and fork ABI.
 *
 * Included by abi.cpp. Simulators (such as Verilator models compiled with
 * --savable / VerilatedSerialize) register a save/restore/discard provider
 * without exposing private C++ class layouts to SharpTestBench.
 */
#include <cstdint>

namespace {
struct CheckpointProvider {
    cs_checkpoint_save_fn save = nullptr;
    cs_checkpoint_restore_fn restore = nullptr;
    cs_checkpoint_discard_fn discard = nullptr;
    void *context = nullptr;
};
CheckpointProvider checkpoint_provider{};
} // namespace

/** @brief Register or clear (all-null) the simulator state-checkpoint provider. */
int32_t cs_v1_checkpoint_register_provider(cs_checkpoint_save_fn save,
                                           cs_checkpoint_restore_fn restore,
                                           cs_checkpoint_discard_fn discard,
                                           void *context) {
    if (!save && !restore && !discard) {
        checkpoint_provider = {};
        return 0;
    }
    if (!save || !restore || !discard) return 1;
    checkpoint_provider = {save, restore, discard, context};
    return 0;
}

/** @brief Return 1 when a simulator state-checkpoint provider is currently active, else 0. */
int32_t cs_v1_checkpoint_supported(void) {
    return checkpoint_provider.save != nullptr ? 1 : 0;
}

/** @brief Capture an opaque snapshot ID via the active provider; 0 success, 1 unsupported/args, nonzero provider error. */
int32_t cs_v1_checkpoint_save(uint64_t *snapshot_id) {
    if (!snapshot_id) return 1;
    *snapshot_id = 0;
    if (!checkpoint_provider.save) return 1;
    return checkpoint_provider.save(checkpoint_provider.context, snapshot_id);
}

/** @brief Restore a previously captured snapshot ID via the active provider. */
int32_t cs_v1_checkpoint_restore(uint64_t snapshot_id) {
    if (!snapshot_id || !checkpoint_provider.restore) return 1;
    return checkpoint_provider.restore(checkpoint_provider.context, snapshot_id);
}

/** @brief Release a previously captured snapshot ID via the active provider. */
int32_t cs_v1_checkpoint_discard(uint64_t snapshot_id) {
    if (!snapshot_id || !checkpoint_provider.discard) return 1;
    return checkpoint_provider.discard(checkpoint_provider.context, snapshot_id);
}
