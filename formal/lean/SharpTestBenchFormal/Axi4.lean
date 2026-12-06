import Std.Tactic.BVDecide

namespace SharpTestBenchFormal.Axi4

inductive BurstType where
  | fixed
  | incr
  | wrap
  deriving DecidableEq, Repr

def computeBeatAddress (startAddress : Nat) (beatIndex beatCount sizeLog2 : Nat) (burst : BurstType) : Nat :=
  let beatBytes := 2 ^ sizeLog2
  match burst with
  | .fixed => startAddress
  | .incr =>
    let alignedStart := (startAddress / beatBytes) * beatBytes
    if beatIndex == 0 then startAddress else alignedStart + beatIndex * beatBytes
  | .wrap =>
    let alignedStart := (startAddress / beatBytes) * beatBytes
    let wrapBytes := beatCount * beatBytes
    let wrapBoundary := (startAddress / wrapBytes) * wrapBytes
    let offset := (alignedStart - wrapBoundary) + beatIndex * beatBytes
    wrapBoundary + (offset % wrapBytes)

theorem fixed_beat_addr (startAddress beatIndex beatCount sizeLog2 : Nat) :
    computeBeatAddress startAddress beatIndex beatCount sizeLog2 .fixed = startAddress := rfl

theorem incr_beat_addr_gt_zero (startAddress beatIndex beatCount sizeLog2 : Nat) (hIdx : beatIndex > 0) :
    computeBeatAddress startAddress beatIndex beatCount sizeLog2 .incr =
      (startAddress / (2 ^ sizeLog2)) * (2 ^ sizeLog2) + beatIndex * (2 ^ sizeLog2) := by
  unfold computeBeatAddress
  have hNe : (beatIndex == 0) = false := beq_false_of_ne (by omega)
  simp [hNe]

theorem wrap_beat_containment (startAddress beatIndex beatCount sizeLog2 : Nat)
    (hBeatCount : beatCount > 0) :
    let beatBytes := 2 ^ sizeLog2
    let wrapBytes := beatCount * beatBytes
    let wrapBase := (startAddress / wrapBytes) * wrapBytes
    let addr := computeBeatAddress startAddress beatIndex beatCount sizeLog2 .wrap
    wrapBase ≤ addr ∧ addr < wrapBase + wrapBytes := by
  dsimp only [computeBeatAddress]
  have hBeatBytesPos : 2 ^ sizeLog2 > 0 := Nat.two_pow_pos sizeLog2
  have hWrapPos : beatCount * 2 ^ sizeLog2 > 0 := Nat.mul_pos hBeatCount hBeatBytesPos
  have hModLt := Nat.mod_lt ((startAddress / 2 ^ sizeLog2) * 2 ^ sizeLog2 - (startAddress / (beatCount * 2 ^ sizeLog2)) * (beatCount * 2 ^ sizeLog2) + beatIndex * 2 ^ sizeLog2) hWrapPos
  omega

def crosses4KbBoundary (startAddress beatCount sizeLog2 : Nat) : Bool :=
  let beatBytes := 2 ^ sizeLog2
  let alignedStart := (startAddress / beatBytes) * beatBytes
  let endAddr := alignedStart + beatCount * beatBytes - 1
  (startAddress / 4096) != (endAddr / 4096)

theorem fourKb_no_cross_iff (startAddress beatCount sizeLog2 : Nat)
    (_hBeatCount : beatCount ≥ 1)
    (_hAlign : startAddress ≥ (startAddress / (2 ^ sizeLog2)) * (2 ^ sizeLog2)) :
    crosses4KbBoundary startAddress beatCount sizeLog2 = false ↔
      let beatBytes := 2 ^ sizeLog2
      let alignedStart := (startAddress / beatBytes) * beatBytes
      let endAddr := alignedStart + beatCount * beatBytes - 1
      startAddress / 4096 = endAddr / 4096 := by
  unfold crosses4KbBoundary
  simp

theorem fourKb_safe_implies_all_beats_same_page (startAddress beatIndex beatCount sizeLog2 : Nat)
    (_hBeatCount : beatCount ≥ 1)
    (hIdx : beatIndex < beatCount)
    (hSize : 2 ^ sizeLog2 ≤ 4096)
    (hNoCross : crosses4KbBoundary startAddress beatCount sizeLog2 = false) :
    computeBeatAddress startAddress beatIndex beatCount sizeLog2 .incr / 4096 = startAddress / 4096 := by
  have hBeatBytesPos : 2 ^ sizeLog2 > 0 := Nat.two_pow_pos sizeLog2
  have hDivStart : (startAddress / 2 ^ sizeLog2) * 2 ^ sizeLog2 ≤ startAddress := by
    rw [Nat.mul_comm]; exact Nat.mul_div_le startAddress (2 ^ sizeLog2)
  have hEndPage : startAddress / 4096 = ((startAddress / 2 ^ sizeLog2) * 2 ^ sizeLog2 + beatCount * 2 ^ sizeLog2 - 1) / 4096 := by
    simpa [crosses4KbBoundary] using hNoCross
  by_cases hZero : beatIndex = 0
  · subst hZero; simp [computeBeatAddress]
  · rw [incr_beat_addr_gt_zero _ _ _ _ (by omega)]
    have hGeStart : startAddress ≤ (startAddress / 2 ^ sizeLog2) * 2 ^ sizeLog2 + beatIndex * 2 ^ sizeLog2 := by
      have hModLt := Nat.mod_lt startAddress hBeatBytesPos
      have hDivMod := Nat.div_add_mod startAddress (2 ^ sizeLog2)
      rw [Nat.mul_comm] at hDivMod
      have hBeatGe : 1 * 2 ^ sizeLog2 ≤ beatIndex * 2 ^ sizeLog2 := Nat.mul_le_mul_right _ (by omega)
      omega
    have hLeEnd : (startAddress / 2 ^ sizeLog2) * 2 ^ sizeLog2 + beatIndex * 2 ^ sizeLog2 ≤
        (startAddress / 2 ^ sizeLog2) * 2 ^ sizeLog2 + beatCount * 2 ^ sizeLog2 - 1 := by
      have hMul : (beatIndex + 1) * 2 ^ sizeLog2 ≤ beatCount * 2 ^ sizeLog2 := Nat.mul_le_mul_right _ (by omega)
      have hAdd : beatIndex * 2 ^ sizeLog2 + 2 ^ sizeLog2 = (beatIndex + 1) * 2 ^ sizeLog2 := by
        rw [Nat.add_mul, Nat.one_mul]
      omega
    have hDivMono1 := Nat.div_le_div_right (c := 4096) hGeStart
    have hDivMono2 := Nat.div_le_div_right (c := 4096) hLeEnd
    omega

def narrowLaneRange (beatAddr sizeLog2 busBytes : Nat) : Nat × Nat :=
  let beatBytes := 2 ^ sizeLog2
  let beatAligned := (beatAddr / beatBytes) * beatBytes
  let busBase := (beatAddr / busBytes) * busBytes
  (beatAddr - busBase, (beatAligned + beatBytes) - busBase)

theorem narrowLaneRange_bounds (beatAddr sizeLog2 busBytes : Nat)
    (hBusPow2 : ∃ k, busBytes = 2 ^ k)
    (hSizeLe : 2 ^ sizeLog2 ≤ busBytes) :
    let (s, e) := narrowLaneRange beatAddr sizeLog2 busBytes
    0 ≤ s ∧ s < e ∧ e ≤ busBytes := by
  obtain ⟨k, rfl⟩ := hBusPow2
  have hBeatPos : 2 ^ sizeLog2 > 0 := Nat.two_pow_pos sizeLog2
  have hBusPos : 2 ^ k > 0 := Nat.two_pow_pos k
  have hLogLe : sizeLog2 ≤ k := by
    by_cases hLe : sizeLog2 ≤ k
    · exact hLe
    · exfalso
      have hk1 : k + 1 ≤ sizeLog2 := by omega
      have hPow1 : 2 ^ (k + 1) ≤ 2 ^ sizeLog2 := Nat.pow_le_pow_right (by decide) hk1
      have hPow2 : 2 ^ (k + 1) = 2 ^ k * 2 := Nat.pow_succ 2 k
      omega
  have hDivides : 2 ^ sizeLog2 ∣ 2 ^ k := Nat.pow_dvd_pow 2 hLogLe
  obtain ⟨m, hm⟩ := hDivides
  have hmPos : m ≥ 1 := by
    cases m with
    | zero => simp at hm
    | succ _ => omega
  have hBusBaseLe : (beatAddr / 2 ^ k) * 2 ^ k ≤ (beatAddr / 2 ^ sizeLog2) * 2 ^ sizeLog2 := by
    have hBusDiv := Nat.mul_div_le beatAddr (2 ^ k)
    rw [Nat.mul_comm] at hBusDiv
    have hBeatDiv : (beatAddr / 2 ^ sizeLog2) * 2 ^ sizeLog2 ≤ beatAddr := by
      rw [Nat.mul_comm]; exact Nat.mul_div_le beatAddr (2 ^ sizeLog2)
    have hMulDvd : (beatAddr / 2 ^ k) * 2 ^ k = ((beatAddr / 2 ^ k) * m) * 2 ^ sizeLog2 := by
      rw [hm]; ac_rfl
    have hQLe : (beatAddr / 2 ^ k) * m ≤ beatAddr / 2 ^ sizeLog2 := by
      have h1 : ((beatAddr / 2 ^ k) * m) * 2 ^ sizeLog2 ≤ beatAddr := by
        rw [← hMulDvd]; exact hBusDiv
      exact (Nat.le_div_iff_mul_le hBeatPos).mpr h1
    rw [hMulDvd]
    exact Nat.mul_le_mul_right _ hQLe
  have hBeatAlignedLe : (beatAddr / 2 ^ sizeLog2) * 2 ^ sizeLog2 ≤ beatAddr := by
    rw [Nat.mul_comm]; exact Nat.mul_div_le beatAddr (2 ^ sizeLog2)
  have hBeatLtNext : beatAddr < (beatAddr / 2 ^ sizeLog2) * 2 ^ sizeLog2 + 2 ^ sizeLog2 := by
    have hD := Nat.div_add_mod beatAddr (2 ^ sizeLog2)
    have hM := Nat.mod_lt beatAddr hBeatPos
    rw [Nat.mul_comm] at hD
    omega
  have hEndLeNextBus : (beatAddr / 2 ^ sizeLog2) * 2 ^ sizeLog2 + 2 ^ sizeLog2 ≤ (beatAddr / 2 ^ k) * 2 ^ k + 2 ^ k := by
    have hBeatLtBus : (beatAddr / 2 ^ sizeLog2) * 2 ^ sizeLog2 < (beatAddr / 2 ^ k) * 2 ^ k + 2 ^ k := by
      have hD := Nat.div_add_mod beatAddr (2 ^ k)
      have hM := Nat.mod_lt beatAddr hBusPos
      rw [Nat.mul_comm] at hD
      omega
    have hEqR : ((beatAddr / 2 ^ k) * m + m) * 2 ^ sizeLog2 = (beatAddr / 2 ^ k) * 2 ^ k + 2 ^ k := by
      rw [Nat.add_mul, hm]; ac_rfl
    have hQLt : beatAddr / 2 ^ sizeLog2 < (beatAddr / 2 ^ k) * m + m := by
      by_cases hGe : (beatAddr / 2 ^ k) * m + m ≤ beatAddr / 2 ^ sizeLog2
      · exfalso
        have hMul := Nat.mul_le_mul_right (2 ^ sizeLog2) hGe
        rw [hEqR] at hMul
        omega
      · omega
    have h1 : ((beatAddr / 2 ^ sizeLog2) + 1) * 2 ^ sizeLog2 ≤ ((beatAddr / 2 ^ k) * m + m) * 2 ^ sizeLog2 :=
      Nat.mul_le_mul_right (2 ^ sizeLog2) (by omega)
    have hEqL : ((beatAddr / 2 ^ sizeLog2) + 1) * 2 ^ sizeLog2 = (beatAddr / 2 ^ sizeLog2) * 2 ^ sizeLog2 + 2 ^ sizeLog2 := by
      rw [Nat.add_mul, Nat.one_mul]
    omega
  dsimp only [narrowLaneRange]
  omega

end SharpTestBenchFormal.Axi4
