#pragma once
/*
 * SharpTestBench NativeAOT SystemVerilog DPI-C Header
 *
 * Matches IEEE 1800-2017 Annex I svLogicVecVal / svBitVecVal layouts so C#
 * NativeAOT shared libraries exporting [UnmanagedCallersOnly] symbols can be
 * linked directly into Verilator, VeloSim, VCS, Questa, or Xcelium via DPI-C.
 */
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef uint32_t stb_sv_bit_vec_val;

typedef struct stb_sv_logic_vec_val {
    uint32_t aval;
    uint32_t bval;
} stb_sv_logic_vec_val;

#ifdef __cplusplus
}
#endif
