import Std.Tactic.BVDecide

namespace SharpTestBenchFormal.Can

-- 1. CAN 2.0/FD Bit-Stuffing and De-stuffing (5 consecutive identical bits -> insert opposite bit)

def bitStuffAux (bits : List Bool) (hasLast : Bool) (last : Bool) (run : Nat) : List Bool :=
  match bits with
  | [] => []
  | b :: rest =>
    if hasLast ∧ b == last then
      let run' := run + 1
      if run' == 5 then
        b :: (!b) :: bitStuffAux rest true (!b) 1
      else
        b :: bitStuffAux rest true b run'
    else
      b :: bitStuffAux rest true b 1

def bitStuff (bits : List Bool) : List Bool :=
  bitStuffAux bits false false 0

def bitDestuffAux (stuffed : List Bool) (hasLast : Bool) (last : Bool) (run : Nat) : Option (List Bool) :=
  match stuffed with
  | [] => some []
  | b :: rest =>
    let run' := if hasLast ∧ b == last then run + 1 else 1
    if run' == 5 then
      match rest with
      | [] => none
      | s :: tail =>
        if s == !b then
          match bitDestuffAux tail true s 1 with
          | none => none
          | some out => some (b :: out)
        else
          none
    else
      match bitDestuffAux rest true b run' with
      | none => none
      | some out => some (b :: out)

def bitDestuff (stuffed : List Bool) : Option (List Bool) :=
  bitDestuffAux stuffed false false 0

theorem bitDestuffAux_bitStuffAux (bits : List Bool) (hasLast : Bool) (last : Bool) (run : Nat)
    (hRun : hasLast = true → 1 ≤ run ∧ run ≤ 4) :
    bitDestuffAux (bitStuffAux bits hasLast last run) hasLast last run = some bits := by
  induction bits generalizing hasLast last run with
  | nil => simp [bitStuffAux, bitDestuffAux]
  | cons b rest ih =>
    by_cases hEq : hasLast = true ∧ b = last
    · obtain ⟨rfl, rfl⟩ := hEq
      have hBounds := hRun rfl
      have hCondStuff : (true ∧ b == b) = true := by simp
      by_cases hFive : run + 1 = 5
      · have hStuff : bitStuffAux (b :: rest) true b run =
            b :: (!b) :: bitStuffAux rest true (!b) 1 := by
          simp [bitStuffAux, hFive]
        rw [hStuff]
        unfold bitDestuffAux
        simp only [beq_self_eq_true, and_self, ↓reduceIte, hFive]
        have ihRest := ih true (!b) 1 (fun _ => by omega)
        simp [ihRest]
      · have hNe5 : (run + 1 == 5) = false := beq_false_of_ne hFive
        have hStuff : bitStuffAux (b :: rest) true b run =
            b :: bitStuffAux rest true b (run + 1) := by
          simp [bitStuffAux, hNe5]
        rw [hStuff]
        unfold bitDestuffAux
        simp only [beq_self_eq_true, and_self, ↓reduceIte, hNe5, Bool.false_eq_true]
        have ihRest := ih true b (run + 1) (fun _ => by omega)
        simp [ihRest]
    · have hPropFalse : ¬(hasLast = true ∧ b = last) := by simpa using hEq
      have hStuff : bitStuffAux (b :: rest) hasLast last run =
          b :: bitStuffAux rest true b 1 := by
        cases hasLast <;> cases b <;> cases last <;> simp_all [bitStuffAux]
      rw [hStuff]
      unfold bitDestuffAux
      have hPropFalse2 : ¬(hasLast = true ∧ (b == last) = true) := by simpa using hEq
      simp only [hPropFalse2, ↓reduceIte]
      have hOneNeFive : (1 == 5) = false := by decide
      simp only [hOneNeFive, Bool.false_eq_true, ↓reduceIte]
      have ihRest := ih true b 1 (fun _ => by omega)
      simp [ihRest]

theorem bitDestuff_bitStuff_roundtrip (bits : List Bool) :
    bitDestuff (bitStuff bits) = some bits :=
  bitDestuffAux_bitStuffAux bits false false 0 (fun h => by contradiction)

-- Explicit boundary theorem: a sequence ending in 5 identical bits inserts a trailing stuff bit
-- which bitDestuff consumes without losing or fabricating bits.
theorem trailing_five_identical_boundary (prefixBits : List Bool) (b : Bool) :
    bitDestuff (bitStuff (prefixBits ++ [b, b, b, b, b])) = some (prefixBits ++ [b, b, b, b, b]) :=
  bitDestuff_bitStuff_roundtrip (prefixBits ++ [b, b, b, b, b])

-- 2. No 6 consecutive identical bits invariant in bitStuff output

def maxRunAtMost5 (bits : List Bool) (hasLast : Bool) (last : Bool) (run : Nat) : Prop :=
  match bits with
  | [] => True
  | b :: rest =>
    let run' := if hasLast ∧ b == last then run + 1 else 1
    run' ≤ 5 ∧ maxRunAtMost5 rest true b run'

theorem bitStuffAux_no_six_identical (bits : List Bool) (hasLast : Bool) (last : Bool) (run : Nat)
    (hRun : hasLast = true → 1 ≤ run ∧ run ≤ 4) :
    maxRunAtMost5 (bitStuffAux bits hasLast last run) hasLast last run := by
  induction bits generalizing hasLast last run with
  | nil => simp [bitStuffAux, maxRunAtMost5]
  | cons b rest ih =>
    by_cases hEq : hasLast = true ∧ b = last
    · obtain ⟨rfl, rfl⟩ := hEq
      have hBounds := hRun rfl
      by_cases hFive : run + 1 = 5
      · have hStuff : bitStuffAux (b :: rest) true b run =
            b :: (!b) :: bitStuffAux rest true (!b) 1 := by
          simp [bitStuffAux, hFive]
        rw [hStuff]
        simp only [maxRunAtMost5, beq_self_eq_true, and_self, ↓reduceIte, hFive]
        refine ⟨by omega, ?_⟩
        have ihRest := ih true (!b) 1 (fun _ => by omega)
        cases b <;> exact ⟨by decide, ihRest⟩
      · have hNe5 : (run + 1 == 5) = false := beq_false_of_ne hFive
        have hStuff : bitStuffAux (b :: rest) true b run =
            b :: bitStuffAux rest true b (run + 1) := by
          simp [bitStuffAux, hNe5]
        rw [hStuff]
        simp only [maxRunAtMost5, beq_self_eq_true, and_self, ↓reduceIte]
        exact ⟨by omega, ih true b (run + 1) (fun _ => by omega)⟩
    · have hPropFalse : ¬(hasLast = true ∧ b = last) := by simpa using hEq
      have hStuff : bitStuffAux (b :: rest) hasLast last run =
          b :: bitStuffAux rest true b 1 := by
        cases hasLast <;> cases b <;> cases last <;> simp_all [bitStuffAux]
      rw [hStuff]
      have hPropFalse2 : ¬(hasLast = true ∧ (b == last) = true) := by simpa using hEq
      simp only [maxRunAtMost5, hPropFalse2, ↓reduceIte]
      exact ⟨by omega, ih true b 1 (fun _ => by omega)⟩

theorem bitStuff_no_six_identical (bits : List Bool) :
    maxRunAtMost5 (bitStuff bits) false false 0 :=
  bitStuffAux_no_six_identical bits false false 0 (fun h => by contradiction)

-- 3. CAN CRC-15, CAN-FD CRC-17, CAN-FD CRC-21 (matching DebugAndMemory.cs)

def crc15Step (crc : BitVec 15) (bit : Bool) : BitVec 15 :=
  let crcNext := bit != (((crc &&& 0x4000) != 0))
  let shifted := crc <<< 1
  if crcNext then shifted ^^^ 0x4599 else shifted

def crc15StepU32 (crc : BitVec 32) (bit : Bool) : BitVec 32 :=
  let crcNext := bit != ((crc &&& 0x4000) != 0)
  let shifted := (crc <<< 1) &&& 0x7FFF
  if crcNext then shifted ^^^ 0x4599 else shifted

theorem crc15_step_equiv (crc : BitVec 15) (bit : Bool) :
    (crc15Step crc bit).zeroExtend 32 = crc15StepU32 (crc.zeroExtend 32) bit := by
  cases bit <;> simp only [crc15Step, crc15StepU32] <;> bv_decide

def crc17Step (crc : BitVec 17) (bit : Bool) : BitVec 17 :=
  let nxt := bit != ((crc &&& 0x10000) != 0)
  let shifted := crc <<< 1
  if nxt then shifted ^^^ 0x1685B else shifted

def crc17StepU32 (crc : BitVec 32) (bit : Bool) : BitVec 32 :=
  let nxt := bit != ((crc &&& 0x10000) != 0)
  let shifted := (crc <<< 1) &&& 0x1FFFF
  if nxt then shifted ^^^ 0x1685B else shifted

theorem crc17_step_equiv (crc : BitVec 17) (bit : Bool) :
    (crc17Step crc bit).zeroExtend 32 = crc17StepU32 (crc.zeroExtend 32) bit := by
  cases bit <;> simp only [crc17Step, crc17StepU32] <;> bv_decide

def crc21Step (crc : BitVec 21) (bit : Bool) : BitVec 21 :=
  let nxt := bit != ((crc &&& 0x100000) != 0)
  let shifted := crc <<< 1
  if nxt then shifted ^^^ 0x102899 else shifted

def crc21StepU32 (crc : BitVec 32) (bit : Bool) : BitVec 32 :=
  let nxt := bit != ((crc &&& 0x100000) != 0)
  let shifted := (crc <<< 1) &&& 0x1FFFFF
  if nxt then shifted ^^^ 0x102899 else shifted

theorem crc21_step_equiv (crc : BitVec 21) (bit : Bool) :
    (crc21Step crc bit).zeroExtend 32 = crc21StepU32 (crc.zeroExtend 32) bit := by
  cases bit <;> simp only [crc21Step, crc21StepU32] <;> bv_decide

def computeCrc15 (bits : List Bool) : BitVec 15 :=
  bits.foldl crc15Step 0

def computeFdCrc (bits : List Bool) (useCrc21 : Bool) : BitVec 32 :=
  if useCrc21 then
    (bits.foldl crc21Step ((1 : BitVec 21) <<< 20)).zeroExtend 32
  else
    (bits.foldl crc17Step ((1 : BitVec 17) <<< 16)).zeroExtend 32

end SharpTestBenchFormal.Can
