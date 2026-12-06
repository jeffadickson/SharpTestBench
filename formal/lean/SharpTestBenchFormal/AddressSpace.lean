namespace SharpTestBenchFormal.AddressSpace

def u64Limit : Nat := 2 ^ 64

structure RegionSpec where
  baseAddr : Nat
  size : Nat
  hasOffset : Bool
  offset : Nat
  deriving DecidableEq, Repr

structure SliceStep where
  regionIdx : Nat
  targetAddr : Nat
  bufOffset : Nat
  length : Nat
  deriving DecidableEq, Repr

def nonOverlapping (rs : List RegionSpec) : Prop :=
  (∀ i (hi : i < rs.length), rs[i].size > 0 ∧ rs[i].baseAddr + rs[i].size ≤ u64Limit) ∧
  (∀ i j (hi : i < rs.length) (hj : j < rs.length), i < j →
    rs[i].baseAddr + rs[i].size ≤ rs[j].baseAddr)

def validAddressSpace (spaceSize : Nat) (rs : List RegionSpec) : Prop :=
  nonOverlapping rs ∧ ∀ i (hi : i < rs.length), rs[i].baseAddr + rs[i].size ≤ spaceSize

def canRegister (spaceSize : Nat) (rs : List RegionSpec) (baseAddr size : Nat) : Bool :=
  decide (size > 0 ∧ baseAddr + size ≤ spaceSize) &&
  rs.all (fun r => decide (baseAddr + size ≤ r.baseAddr ∨ r.baseAddr + r.size ≤ baseAddr))

def insertRegionSorted (rs : List RegionSpec) (r : RegionSpec) : List RegionSpec :=
  match rs with
  | [] => [r]
  | x :: xs => if r.baseAddr < x.baseAddr then r :: x :: xs else x :: insertRegionSorted xs r

theorem insertRegionSorted_mem (rs : List RegionSpec) (r y : RegionSpec) :
    y ∈ insertRegionSorted rs r ↔ y = r ∨ y ∈ rs := by
  induction rs with
  | nil => simp [insertRegionSorted]
  | cons x xs ih =>
    unfold insertRegionSorted
    split <;> simp [ih, or_left_comm]

theorem insertRegionSorted_nonOverlapping (rs : List RegionSpec) (r : RegionSpec)
    (hRs : nonOverlapping rs)
    (hRPos : r.size > 0 ∧ r.baseAddr + r.size ≤ u64Limit)
    (hDisj : ∀ x ∈ rs, r.baseAddr + r.size ≤ x.baseAddr ∨ x.baseAddr + x.size ≤ r.baseAddr) :
    nonOverlapping (insertRegionSorted rs r) := by
  induction rs with
  | nil =>
    refine ⟨?_, ?_⟩
    · intro i hi
      simp [insertRegionSorted] at hi
      subst hi; exact hRPos
    · intro i j hi hj hij
      simp [insertRegionSorted] at hi hj
      omega
  | cons x xs ih =>
    have hXPos : x.size > 0 ∧ x.baseAddr + x.size ≤ u64Limit := hRs.1 0 (by simp)
    have hXs : nonOverlapping xs := by
      refine ⟨fun i hi => hRs.1 (i + 1) (by simp; omega), fun i j hi hj hij => hRs.2 (i + 1) (j + 1) (by simp; omega) (by simp; omega) (by omega)⟩
    have hXBeforeXs : ∀ y ∈ xs, x.baseAddr + x.size ≤ y.baseAddr := by
      intro y hy
      obtain ⟨j, hj, rfl⟩ := List.mem_iff_getElem.mp hy
      exact hRs.2 0 (j + 1) (by simp) (by simp; omega) (by omega)
    have hDisjXs : ∀ y ∈ xs, r.baseAddr + r.size ≤ y.baseAddr ∨ y.baseAddr + y.size ≤ r.baseAddr :=
      fun y hy => hDisj y (by simp [hy])
    unfold insertRegionSorted
    split
    · rename_i hLt
      have hRx : r.baseAddr + r.size ≤ x.baseAddr := by
        cases hDisj x (by simp) with
        | inl h => exact h
        | inr h => omega
      refine ⟨?_, ?_⟩
      · intro i hi
        cases i with
        | zero => exact hRPos
        | succ k => exact hRs.1 k (by simp at hi; omega)
      · intro i j hi hj hij
        cases i with
        | zero =>
          cases j with
          | zero => omega
          | succ k =>
            cases k with
            | zero => exact hRx
            | succ m =>
              have hm : m < xs.length := by simp at hj; omega
              have hMem : xs[m]'hm ∈ xs := List.getElem_mem _
              have hXm := hXBeforeXs _ hMem
              exact Nat.le_trans hRx (Nat.le_trans (Nat.le_add_right _ _) hXm)
        | succ k =>
          cases j with
          | zero => omega
          | succ m => exact hRs.2 k m (by simp at hi; omega) (by simp at hj; omega) (by omega)
    · rename_i hNotLt
      have hXr : x.baseAddr + x.size ≤ r.baseAddr := by
        cases hDisj x (by simp) with
        | inl h => omega
        | inr h => exact h
      have hIns := ih hXs hDisjXs
      refine ⟨?_, ?_⟩
      · intro i hi
        cases i with
        | zero => exact hXPos
        | succ k => exact hIns.1 k (by simp at hi; omega)
      · intro i j hi hj hij
        cases i with
        | zero =>
          cases j with
          | zero => omega
          | succ m =>
            have hm : m < (insertRegionSorted xs r).length := by simp at hj; omega
            have hMem : (insertRegionSorted xs r)[m]'hm ∈ insertRegionSorted xs r := List.getElem_mem _
            rcases (insertRegionSorted_mem xs r _).mp hMem with hEq | hInXs
            · simp [hEq]; exact hXr
            · simp only [List.getElem_cons_zero, List.getElem_cons_succ]; exact hXBeforeXs _ hInXs
        | succ k =>
          cases j with
          | zero => omega
          | succ m => exact hIns.2 k m (by simp at hi; omega) (by simp at hj; omega) (by omega)

theorem insertRegion_valid (spaceSize : Nat) (rs : List RegionSpec) (r : RegionSpec)
    (hValid : validAddressSpace spaceSize rs)
    (hSpace : spaceSize ≤ u64Limit)
    (hCan : canRegister spaceSize rs r.baseAddr r.size = true) :
    validAddressSpace spaceSize (insertRegionSorted rs r) := by
  simp only [canRegister, Bool.and_eq_true, decide_eq_true_eq, List.all_eq_true] at hCan
  obtain ⟨⟨hPos, hIn⟩, hAll⟩ := hCan
  have hDisj : ∀ x ∈ rs, r.baseAddr + r.size ≤ x.baseAddr ∨ x.baseAddr + x.size ≤ r.baseAddr :=
    fun x hx => by simpa using hAll x hx
  have hNonOv := insertRegionSorted_nonOverlapping rs r hValid.1 ⟨hPos, Nat.le_trans hIn hSpace⟩ hDisj
  refine ⟨hNonOv, ?_⟩
  intro i hi
  have hMem : (insertRegionSorted rs r)[i] ∈ insertRegionSorted rs r := List.getElem_mem hi
  rcases (insertRegionSorted_mem rs r _).mp hMem with hEq | hInRs
  · rw [hEq]; exact hIn
  · obtain ⟨k, hk, hGet⟩ := List.mem_iff_getElem.mp hInRs
    rw [← hGet]; exact hValid.2 k hk

def windowTranslate (baseAddr _windowSize offset : Nat) : Nat :=
  baseAddr + offset

theorem windowTranslate_bounds (baseAddr windowSize offset : Nat)
    (hOff : offset ≤ windowSize)
    (hNoOv : baseAddr + windowSize < u64Limit) :
    baseAddr ≤ windowTranslate baseAddr windowSize offset ∧
    windowTranslate baseAddr windowSize offset ≤ baseAddr + windowSize ∧
    windowTranslate baseAddr windowSize offset < u64Limit := by
  unfold windowTranslate
  omega

def findRegionFrom (rs : List RegionSpec) (addr idx : Nat) : Option (Nat × RegionSpec) :=
  match rs with
  | [] => none
  | r :: rest =>
    if r.baseAddr ≤ addr ∧ addr - r.baseAddr < r.size then some (idx, r)
    else findRegionFrom rest addr (idx + 1)

theorem findRegionFrom_spec (rs : List RegionSpec) (addr idx k : Nat) (r : RegionSpec)
    (h : findRegionFrom rs addr idx = some (k, r)) :
    idx ≤ k ∧ k - idx < rs.length ∧ ∃ (hlt : k - idx < rs.length), rs[k - idx]'hlt = r ∧ r.baseAddr ≤ addr ∧ addr - r.baseAddr < r.size := by
  induction rs generalizing idx with
  | nil => simp [findRegionFrom] at h
  | cons x xs ih =>
    unfold findRegionFrom at h
    split at h
    · injection h with hp
      have hk : idx = k := congrArg Prod.fst hp
      have hr : x = r := congrArg Prod.snd hp
      subst hk; subst hr
      exact ⟨Nat.le_refl _, by simp, by simp, by simp, ‹_›⟩
    · obtain ⟨hk1, hk2, hlt, hk3, hk4, hk5⟩ := ih (idx + 1) h
      have hlt' : k - idx < (x :: xs).length := by simp; omega
      have hSub : k - idx = (k - (idx + 1)) + 1 := by omega
      refine ⟨by omega, hlt', hlt', ?_, hk4, hk5⟩
      simpa [hSub] using hk3

def planSlicesAux (rs : List RegionSpec) (addr bufOff remaining fuel : Nat) : Option (List SliceStep) :=
  if remaining == 0 then some []
  else
    match fuel with
    | 0 => none
    | fuel + 1 =>
      match findRegionFrom rs addr 0 with
      | none => none
      | some (idx, r) =>
        let localOff := addr - r.baseAddr
        let avail := r.size - localOff
        let chunk := min remaining avail
        let targetAddr := if r.hasOffset then (r.offset + localOff) % u64Limit else addr
        match planSlicesAux rs (addr + chunk) (bufOff + chunk) (remaining - chunk) fuel with
        | none => none
        | some rest => some ({ regionIdx := idx, targetAddr := targetAddr, bufOffset := bufOff, length := chunk } :: rest)

def planSlices (rs : List RegionSpec) (addr len : Nat) : Option (List SliceStep) :=
  planSlicesAux rs addr 0 len len

def slicesContiguous (addr len bufStart : Nat) (slices : List SliceStep) : Prop :=
  match slices with
  | [] => len = 0
  | s :: rest =>
    s.length > 0 ∧ s.length ≤ len ∧ s.bufOffset = bufStart ∧
    slicesContiguous (addr + s.length) (len - s.length) (bufStart + s.length) rest

theorem planSlicesAux_contiguous (rs : List RegionSpec) (addr bufOff remaining fuel : Nat) (slices : List SliceStep)
    (h : planSlicesAux rs addr bufOff remaining fuel = some slices) :
    slicesContiguous addr remaining bufOff slices ∧
    (slices.foldl (fun acc s => acc + s.length) 0) = remaining := by
  induction fuel generalizing addr bufOff remaining slices with
  | zero =>
    unfold planSlicesAux at h
    split at h
    · rename_i hRem
      simp at hRem; subst hRem
      injection h with hs; subst hs
      simp [slicesContiguous]
    · contradiction
  | succ f ih =>
    unfold planSlicesAux at h
    split at h
    · rename_i hRem
      simp at hRem; subst hRem
      injection h with hs; subst hs
      simp [slicesContiguous]
    · rename_i hRem
      simp at hRem
      cases hFind : findRegionFrom rs addr 0 with
      | none => simp [hFind] at h
      | some p =>
        rcases p with ⟨idx, r⟩
        simp only [hFind] at h
        obtain ⟨_, _, _, _, hr1, hr2⟩ := findRegionFrom_spec rs addr 0 idx r hFind
        have hAvailPos : r.size - (addr - r.baseAddr) > 0 := by omega
        have hChunkPos : min remaining (r.size - (addr - r.baseAddr)) > 0 := by omega
        have hChunkLe : min remaining (r.size - (addr - r.baseAddr)) ≤ remaining := Nat.min_le_left _ _
        cases hRec : planSlicesAux rs (addr + min remaining (r.size - (addr - r.baseAddr)))
            (bufOff + min remaining (r.size - (addr - r.baseAddr)))
            (remaining - min remaining (r.size - (addr - r.baseAddr))) f with
        | none => simp [hRec] at h
        | some rest =>
          simp only [hRec] at h
          injection h with hEq; subst hEq
          obtain ⟨hCont, hSum⟩ := ih _ _ _ _ hRec
          refine ⟨⟨hChunkPos, hChunkLe, rfl, hCont⟩, ?_⟩
          have hFoldAdd : ∀ (l : List SliceStep) (a : Nat),
              l.foldl (fun acc s => acc + s.length) a = a + l.foldl (fun acc s => acc + s.length) 0 := by
            intro l
            induction l with
            | nil => intro a; simp
            | cons x xs ihx =>
              intro a
              simp only [List.foldl_cons, Nat.zero_add]
              rw [ihx, ihx x.length]
              omega
          simp only [List.foldl_cons, Nat.zero_add]
          rw [hFoldAdd rest _, hSum]
          omega

theorem planSlices_partition_complete_ordered (rs : List RegionSpec) (addr len : Nat) (slices : List SliceStep)
    (h : planSlices rs addr len = some slices) :
    slicesContiguous addr len 0 slices ∧ (slices.foldl (fun acc s => acc + s.length) 0) = len :=
  planSlicesAux_contiguous rs addr 0 len len slices h

-- MemoryPool model
structure Block where
  start : Nat
  size : Nat
  deriving DecidableEq, Repr

def roundUpPow2Aux (v p fuel : Nat) : Nat :=
  match fuel with
  | 0 => p
  | fuel + 1 =>
    if p < v ∧ p ≤ (2 ^ 62) then roundUpPow2Aux v (p * 2) fuel else p

def roundUpPow2 (v : Nat) : Nat :=
  if v == 0 ∨ v > 2 ^ 63 then 0 else roundUpPow2Aux v 1 64

inductive isPow2 : Nat → Prop where
  | one : isPow2 1
  | double {n : Nat} : isPow2 n → isPow2 (n * 2)

theorem isPow2_double (p : Nat) (hp : isPow2 p) : isPow2 (p * 2) :=
  isPow2.double hp

theorem roundUpPow2Aux_spec (v p fuel : Nat) (hp : isPow2 p) (hLe : p ≤ 2 ^ 63) (hv : v ≤ 2 ^ 63) :
    isPow2 (roundUpPow2Aux v p fuel) ∧ roundUpPow2Aux v p fuel ≥ min v p ∧ roundUpPow2Aux v p fuel ≤ 2 ^ 63 := by
  induction fuel generalizing p with
  | zero =>
    simp [roundUpPow2Aux]
    exact ⟨hp, Nat.min_le_right _ _, hLe⟩
  | succ f ih =>
    unfold roundUpPow2Aux
    split
    · rename_i hCond
      have hp2 : isPow2 (p * 2) := isPow2_double p hp
      have hLe2 : p * 2 ≤ 2 ^ 63 := by omega
      have hRes := ih (p * 2) hp2 hLe2
      refine ⟨hRes.1, ?_, hRes.2.2⟩
      omega
    · refine ⟨hp, ?_, hLe⟩
      omega

theorem roundUpPow2_isPow2 (v : Nat) (hPos : v > 0) (hBound : v ≤ 2 ^ 63) :
    isPow2 (roundUpPow2 v) ∧ roundUpPow2 v > 0 ∧ roundUpPow2 v ≤ 2 ^ 63 := by
  unfold roundUpPow2
  have hCond : ¬(v == 0 ∨ v > 2 ^ 63) := by simp; omega
  simp only [hCond, ↓reduceIte]
  have hAux := roundUpPow2Aux_spec v 1 64 isPow2.one (by decide) hBound
  exact ⟨hAux.1, by omega, hAux.2.2⟩

def blocksDisjoint (a b : Block) : Prop :=
  a.start + a.size ≤ b.start ∨ b.start + b.size ≤ a.start

def validBlocks (poolSize : Nat) (bs : List Block) : Prop :=
  (∀ i (hi : i < bs.length), bs[i].size > 0 ∧ bs[i].start + bs[i].size ≤ poolSize) ∧
  (∀ i j (hi : i < bs.length) (hj : j < bs.length), i < j → bs[i].start + bs[i].size ≤ bs[j].start)

def alignedBlocks (bs : List Block) : Prop :=
  ∀ i (hi : i < bs.length), isPow2 bs[i].size ∧ bs[i].start % bs[i].size = 0

def validPool (poolSize : Nat) (freeBlocks allocBlocks : List Block) : Prop :=
  validBlocks poolSize freeBlocks ∧
  validBlocks poolSize allocBlocks ∧
  alignedBlocks allocBlocks ∧
  (∀ f ∈ freeBlocks, ∀ a ∈ allocBlocks, blocksDisjoint f a)

def insertBlockSorted (bs : List Block) (blk : Block) : List Block :=
  match bs with
  | [] => [blk]
  | x :: xs => if blk.start < x.start then blk :: x :: xs else x :: insertBlockSorted xs blk

def coalesceFree (bs : List Block) : List Block :=
  match bs with
  | [] => []
  | [x] => [x]
  | x :: y :: rest =>
    if x.start + x.size == y.start then
      coalesceFree ({ start := x.start, size := x.size + y.size } :: rest)
    else
      x :: coalesceFree (y :: rest)
termination_by bs.length

def poolAllocAux (freeBlocks : List Block) (allocSize : Nat) : Option (Nat × List Block) :=
  match freeBlocks with
  | [] => none
  | b :: rest =>
    let rem := b.start % allocSize
    let delta := if rem == 0 then 0 else allocSize - rem
    if b.size ≥ allocSize ∧ delta ≤ b.size - allocSize then
      let alignedStart := b.start + delta
      let prefixBlk := if alignedStart > b.start then [{ start := b.start, size := alignedStart - b.start }] else []
      let blockEnd := b.start + b.size
      let allocEnd := alignedStart + allocSize
      let suffixBlk := if allocEnd < blockEnd then [{ start := allocEnd, size := blockEnd - allocEnd }] else []
      some (alignedStart, prefixBlk ++ suffixBlk ++ rest)
    else
      match poolAllocAux rest allocSize with
      | none => none
      | some (s, r) => some (s, b :: r)

def poolAlloc (poolSize : Nat) (freeBlocks allocBlocks : List Block) (reqSize : Nat) :
    Option (Nat × Nat × List Block × List Block) :=
  let allocSize := roundUpPow2 reqSize
  if allocSize == 0 ∨ allocSize > poolSize then none
  else
    match poolAllocAux freeBlocks allocSize with
    | none => none
    | some (relStart, newFree) =>
      some (relStart, allocSize, newFree, insertBlockSorted allocBlocks { start := relStart, size := allocSize })

def poolFree (freeBlocks allocBlocks : List Block) (relStart blockSize : Nat) :
    Option (List Block × List Block) :=
  let target : Block := { start := relStart, size := blockSize }
  if target ∈ allocBlocks then
    let newAlloc := allocBlocks.erase target
    let newFree := coalesceFree (insertBlockSorted freeBlocks target)
    some (newFree, newAlloc)
  else
    none

theorem poolAllocAux_spec (freeBlocks : List Block) (allocSize relStart : Nat) (newFree : List Block)
    (hPos : allocSize > 0)
    (hAlloc : poolAllocAux freeBlocks allocSize = some (relStart, newFree)) :
    relStart % allocSize = 0 ∧
    (∃ f ∈ freeBlocks, f.start ≤ relStart ∧ relStart + allocSize ≤ f.start + f.size) ∧
    (∀ a : Block, (∀ f ∈ freeBlocks, blocksDisjoint f a) →
      blocksDisjoint { start := relStart, size := allocSize } a ∧
      (∀ f' ∈ newFree, blocksDisjoint f' a)) := by
  induction freeBlocks generalizing relStart newFree with
  | nil => simp [poolAllocAux] at hAlloc
  | cons b rest ih =>
    dsimp only [poolAllocAux] at hAlloc
    by_cases hFit : b.size ≥ allocSize ∧ (if (b.start % allocSize == 0) then 0 else allocSize - b.start % allocSize) ≤ b.size - allocSize
    · simp only [hFit] at hAlloc
      injection hAlloc with hp
      have hS := congrArg Prod.fst hp
      have hF := congrArg Prod.snd hp
      dsimp only at hS hF
      have hBounds : b.start ≤ relStart ∧ relStart + allocSize ≤ b.start + b.size := by
        obtain ⟨hFit1, hFit2⟩ := hFit
        generalize hd : (if (b.start % allocSize == 0) then 0 else allocSize - b.start % allocSize) = d at hS hFit2
        omega
      have hRem : relStart % allocSize = 0 := by
        rw [← hS]
        by_cases hm : b.start % allocSize = 0
        · simp [hm]
        · have hBef : (b.start % allocSize == 0) = false := beq_false_of_ne hm
          simp only [hBef, Bool.false_eq_true, ↓reduceIte]
          have hDiv := Nat.div_add_mod b.start allocSize
          rw [Nat.mul_comm] at hDiv
          have hLt := Nat.mod_lt b.start hPos
          have hMul : b.start + (allocSize - b.start % allocSize) = (b.start / allocSize + 1) * allocSize := by
            rw [Nat.add_mul, Nat.one_mul]; omega
          rw [hMul, Nat.mul_mod_left]
      refine ⟨hRem, ⟨b, by simp, hBounds⟩, ?_⟩
      intro a hDisj
      have hBa := hDisj b (by simp)
      refine ⟨?_, ?_⟩
      · dsimp only [blocksDisjoint] at hBa ⊢; omega
      · intro f' hf'
        rw [← hF] at hf'
        have hSub : ∀ (sub : Block), b.start ≤ sub.start → sub.start + sub.size ≤ b.start + b.size → blocksDisjoint sub a := by
          intro sub h1 h2; unfold blocksDisjoint at hBa ⊢; omega
        simp only [List.mem_append] at hf'
        rcases hf' with (hf' | hf') | hf'
        · split at hf' <;> simp at hf' <;>
            (rcases hf' with ⟨_, rfl⟩
             have hDelta : (if (b.start % allocSize == 0) = true then 0 else allocSize - b.start % allocSize) ≤ b.size - allocSize := hFit.2
             have hLe : allocSize - b.start % allocSize ≤ b.size := by split at hDelta <;> omega
             exact hSub _ (Nat.le_refl _) (by dsimp only; omega))
        · split at hf' <;> simp at hf' <;>
            (rcases hf' with ⟨hLt', rfl⟩
             exact hSub _ (by dsimp only; omega) (by dsimp only; omega))
        · exact hDisj f' (by simp [hf'])
    · simp only [hFit, ↓reduceIte] at hAlloc
      cases hRec : poolAllocAux rest allocSize with
      | none => simp [hRec] at hAlloc
      | some p =>
        rcases p with ⟨s, r⟩
        simp only [hRec] at hAlloc
        injection hAlloc with hp
        have hS := congrArg Prod.fst hp
        have hF := congrArg Prod.snd hp
        dsimp only at hS hF
        rw [← hS, ← hF]
        obtain ⟨hMod, ⟨f, hfMem, hf1, hf2⟩, hDisjRec⟩ := ih s r hRec
        refine ⟨hMod, ⟨f, by simp [hfMem], hf1, hf2⟩, ?_⟩
        intro a hDisj
        have hRest : ∀ x ∈ rest, blocksDisjoint x a := fun x hx => hDisj x (by simp [hx])
        obtain ⟨hBlkA, hNewA⟩ := hDisjRec a hRest
        refine ⟨hBlkA, ?_⟩
        intro f' hf'
        simp only [List.mem_cons] at hf'
        rcases hf' with rfl | hf'
        · exact hDisj f' (by simp)
        · exact hNewA f' hf'

theorem poolAlloc_aligned_bounds_disjoint
    (poolSize : Nat) (freeBlocks allocBlocks : List Block) (reqSize relStart allocSize : Nat)
    (newFree newAlloc : List Block)
    (hValid : validPool poolSize freeBlocks allocBlocks)
    (hReq : 1 ≤ reqSize ∧ reqSize ≤ 2 ^ 63)
    (hAlloc : poolAlloc poolSize freeBlocks allocBlocks reqSize = some (relStart, allocSize, newFree, newAlloc)) :
    isPow2 allocSize ∧
    allocSize ≥ 1 ∧
    relStart % allocSize = 0 ∧
    relStart + allocSize ≤ poolSize ∧
    (∀ a ∈ allocBlocks, blocksDisjoint { start := relStart, size := allocSize } a) := by
  dsimp only [poolAlloc] at hAlloc
  split at hAlloc
  · contradiction
  · rename_i hOk
    cases hAux : poolAllocAux freeBlocks (roundUpPow2 reqSize) with
    | none => simp [hAux] at hAlloc
    | some p =>
      rcases p with ⟨s, nf⟩
      simp only [hAux] at hAlloc
      injection hAlloc with hp
      have hS : s = relStart := congrArg Prod.fst hp
      have hAs : roundUpPow2 reqSize = allocSize := congrArg (fun x => x.2.1) hp
      subst hS; subst hAs
      obtain ⟨hPow, hPos, _⟩ := roundUpPow2_isPow2 reqSize hReq.1 hReq.2
      obtain ⟨hMod, ⟨f, hfMem, hf1, hf2⟩, hDisj⟩ := poolAllocAux_spec freeBlocks (roundUpPow2 reqSize) s nf hPos hAux
      obtain ⟨k, hk, hGet⟩ := List.mem_iff_getElem.mp hfMem
      have hfBound := (hValid.1.1 k hk).2
      rw [hGet] at hfBound
      refine ⟨hPow, hPos, hMod, Nat.le_trans hf2 hfBound, ?_⟩
      intro a ha
      exact (hDisj a (fun f' hf' => hValid.2.2.2 f' hf' a ha)).1

theorem poolFree_none_if_not_allocated (freeBlocks allocBlocks : List Block) (relStart blockSize : Nat)
    (hNotIn : { start := relStart, size := blockSize : Block } ∉ allocBlocks) :
    poolFree freeBlocks allocBlocks relStart blockSize = none := by
  simp [poolFree, hNotIn]

theorem poolFree_removes_block (freeBlocks allocBlocks : List Block) (relStart blockSize : Nat)
    (newFree newAlloc : List Block)
    (hNodup : allocBlocks.Nodup)
    (hFree : poolFree freeBlocks allocBlocks relStart blockSize = some (newFree, newAlloc)) :
    { start := relStart, size := blockSize : Block } ∉ newAlloc ∧
    newAlloc.length + 1 = allocBlocks.length := by
  dsimp only [poolFree] at hFree
  split at hFree
  · rename_i hIn
    injection hFree with hp
    have hAlloc : allocBlocks.erase { start := relStart, size := blockSize } = newAlloc := congrArg Prod.snd hp
    rw [← hAlloc]
    refine ⟨?_, ?_⟩
    · exact List.Nodup.not_mem_erase hNodup
    · have hLen := List.length_erase_of_mem hIn
      have hPos : allocBlocks.length ≥ 1 := List.length_pos_of_mem hIn
      omega
  · contradiction

end SharpTestBenchFormal.AddressSpace
