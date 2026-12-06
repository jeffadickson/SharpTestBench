namespace SharpTestBenchFormal.TileLinkC

-- Permission lattice: Nothing < Branch < Tip
inductive Perm where
  | nothing
  | branch
  | tip
  deriving DecidableEq, Repr, Inhabited

def permRank : Perm → Nat
  | .nothing => 0
  | .branch => 1
  | .tip => 2

theorem perm_lattice_order :
    permRank .nothing < permRank .branch ∧ permRank .branch < permRank .tip := by
  decide

-- Wire encoding in TileLinkCapPermissions: ToT=0, ToB=1, ToN=2
def permToCapCode : Perm → Nat
  | .tip => 0
  | .branch => 1
  | .nothing => 2

def capCodeToPerm : Nat → Perm
  | 0 => .tip
  | 1 => .branch
  | _ => .nothing

theorem capCode_roundtrip (p : Perm) : capCodeToPerm (permToCapCode p) = p := by
  cases p <;> rfl

-- TileLinkShrinkPermissions codes: TtoB=0, TtoN=1, BtoN=2, TtoT=3, BtoB=4, NtoN=5
def computeProbeShrink (cur capTo : Perm) : Nat :=
  match cur, capTo with
  | .tip, .branch => 0
  | .tip, .nothing => 1
  | .branch, .nothing => 2
  | .tip, .tip => 3
  | .branch, .branch => 4
  | _, _ => 5

def swmr (perms : List Perm) : Prop :=
  ∀ i j (hi : i < perms.length) (hj : j < perms.length),
    perms[i] = .tip → i ≠ j → perms[j] = .nothing

structure CoherenceState where
  perms : List Perm
  hasPending : Bool
  pendingAgent : Nat
  pendingPerm : Perm
  pendingSink : Nat
  deriving DecidableEq, Repr

def compatibleGrant (perms : List Perm) (agent : Nat) (perm : Perm) : Prop :=
  match perm with
  | .nothing => True
  | .branch => ∀ j (hj : j < perms.length), j ≠ agent → perms[j] ≠ .tip
  | .tip => ∀ j (hj : j < perms.length), j ≠ agent → perms[j] = .nothing

def validState (st : CoherenceState) : Prop :=
  st.perms.length ≥ 1 ∧
  swmr st.perms ∧
  (st.hasPending = true →
    st.pendingAgent < st.perms.length ∧
    compatibleGrant st.perms st.pendingAgent st.pendingPerm)

def applyProbe (st : CoherenceState) (agent : Nat) (capTo : Perm) : CoherenceState :=
  let nextPerm := if permRank capTo ≤ permRank (st.perms.getD agent .nothing) then capTo else st.perms.getD agent .nothing
  { st with perms := st.perms.set agent nextPerm }

def applyRelease (st : CoherenceState) (agent : Nat) (toPerm : Perm) : CoherenceState :=
  let cur := st.perms.getD agent .nothing
  let nextPerm := if permRank toPerm ≤ permRank cur then toPerm else cur
  { st with perms := st.perms.set agent nextPerm }

def applyAcquireGrant (st : CoherenceState) (agent : Nat) (targetPerm : Perm) (sink : Nat) : CoherenceState :=
  { st with hasPending := true, pendingAgent := agent, pendingPerm := targetPerm, pendingSink := sink }

def applyGrantAck (st : CoherenceState) : CoherenceState :=
  { st with perms := st.perms.set st.pendingAgent st.pendingPerm, hasPending := false }

private theorem set_length {α : Type} (l : List α) (i : Nat) (v : α) :
    (l.set i v).length = l.length := List.length_set

private theorem getElem_set_eq {α : Type} (l : List α) (i j : Nat) (v : α)
    (hj : j < (l.set i v).length) :
    (l.set i v)[j] = if i = j then v else l[j]'(by rw [List.length_set] at hj; exact hj) := by
  by_cases h : i = j
  · subst h
    have hi : i < l.length := by rw [List.length_set] at hj; exact hj
    simp [List.getElem_set_self]
  · simp [h, List.getElem_set_ne]

theorem downgrade_preserves_swmr (perms : List Perm) (agent : Nat) (newPerm : Perm)
    (hSwmr : swmr perms)
    (hDown : permRank newPerm ≤ permRank (perms.getD agent .nothing)) :
    swmr (perms.set agent newPerm) := by
  intro i j hi hj hTip hNe
  have hi0 : i < perms.length := by simpa [List.length_set] using hi
  have hj0 : j < perms.length := by simpa [List.length_set] using hj
  rw [getElem_set_eq perms agent i newPerm hi] at hTip
  rw [getElem_set_eq perms agent j newPerm hj]
  by_cases ha : agent = i
  · subst ha
    simp only [↓reduceIte] at hTip
    subst hTip
    have hAgent : perms[agent] = .tip := by
      have hGet : perms.getD agent .nothing = perms[agent] := by simp [List.getD, hi0]
      rw [hGet] at hDown
      cases hP : perms[agent] <;> simp [hP, permRank] at hDown ⊢
    have hNe' : agent ≠ j := hNe
    simp only [hNe', ↓reduceIte]
    exact hSwmr agent j hi0 hj0 hAgent hNe'
  · simp only [ha, ↓reduceIte] at hTip
    by_cases hja : agent = j
    · subst hja
      simp only [↓reduceIte]
      have hNoth : perms[agent] = .nothing := hSwmr i agent hi0 hj0 hTip (Ne.symm ha)
      have hGet : perms.getD agent .nothing = perms[agent] := by simp [List.getD, hj0]
      rw [hGet, hNoth] at hDown
      cases newPerm <;> simp [permRank] at hDown ⊢
    · simp only [hja, ↓reduceIte]
      exact hSwmr i j hi0 hj0 hTip hNe

theorem applyProbe_preserves_valid (st : CoherenceState) (agent : Nat) (capTo : Perm)
    (hValid : validState st)
    (hNoPend : st.hasPending = false) :
    validState (applyProbe st agent capTo) := by
  rcases hValid with ⟨hLen, hSwmr, _⟩
  refine ⟨by simp [applyProbe, List.length_set, hLen], ?_, ?_⟩
  · unfold applyProbe
    dsimp only
    apply downgrade_preserves_swmr st.perms agent _ hSwmr
    split
    · assumption
    · exact Nat.le_refl _
  · intro hP
    simp [applyProbe, hNoPend] at hP

theorem applyRelease_preserves_valid (st : CoherenceState) (agent : Nat) (toPerm : Perm)
    (hValid : validState st)
    (hNoPend : st.hasPending = false) :
    validState (applyRelease st agent toPerm) := by
  rcases hValid with ⟨hLen, hSwmr, _⟩
  refine ⟨by simp [applyRelease, List.length_set, hLen], ?_, ?_⟩
  · unfold applyRelease
    dsimp only
    apply downgrade_preserves_swmr st.perms agent _ hSwmr
    split
    · assumption
    · exact Nat.le_refl _
  · intro hP
    simp [applyRelease, hNoPend] at hP

theorem applyAcquireGrant_preserves_valid (st : CoherenceState) (agent : Nat) (targetPerm : Perm) (sink : Nat)
    (hValid : validState st)
    (hAgent : agent < st.perms.length)
    (hCompat : compatibleGrant st.perms agent targetPerm) :
    validState (applyAcquireGrant st agent targetPerm sink) := by
  rcases hValid with ⟨hLen, hSwmr, _⟩
  refine ⟨hLen, hSwmr, ?_⟩
  intro _
  exact ⟨hAgent, hCompat⟩

theorem applyGrantAck_preserves_valid (st : CoherenceState)
    (hValid : validState st)
    (hPend : st.hasPending = true) :
    validState (applyGrantAck st) ∧ (applyGrantAck st).hasPending = false := by
  rcases hValid with ⟨hLen, hSwmr, hPendInv⟩
  obtain ⟨hAgent, hCompat⟩ := hPendInv hPend
  refine ⟨⟨by simp [applyGrantAck, List.length_set, hLen], ?_, ?_⟩, rfl⟩
  · intro i j hi hj hTip hNe
    have hi0 : i < st.perms.length := by simpa [applyGrantAck, List.length_set] using hi
    have hj0 : j < st.perms.length := by simpa [applyGrantAck, List.length_set] using hj
    simp only [applyGrantAck] at hTip hi hj ⊢
    rw [getElem_set_eq st.perms st.pendingAgent i st.pendingPerm hi] at hTip
    rw [getElem_set_eq st.perms st.pendingAgent j st.pendingPerm hj]
    by_cases hai : st.pendingAgent = i
    · subst hai
      simp only [↓reduceIte] at hTip
      rw [hTip] at hCompat
      dsimp only [compatibleGrant] at hCompat
      have hNe' : st.pendingAgent ≠ j := hNe
      simp only [hNe', ↓reduceIte]
      exact hCompat j hj0 (Ne.symm hNe')
    · simp only [hai, ↓reduceIte] at hTip
      by_cases haj : st.pendingAgent = j
      · subst haj
        simp only [↓reduceIte]
        cases hp : st.pendingPerm
        · rfl
        · rw [hp] at hCompat; dsimp only [compatibleGrant] at hCompat
          exfalso; exact (hCompat i hi0 (Ne.symm hai)) hTip
        · rw [hp] at hCompat; dsimp only [compatibleGrant] at hCompat
          exfalso
          have := hCompat i hi0 (Ne.symm hai)
          rw [this] at hTip; contradiction
      · simp only [haj, ↓reduceIte]
        exact hSwmr i j hi0 hj0 hTip hNe
  · intro hP; simp [applyGrantAck] at hP

theorem no_stuck_grant_progress (st : CoherenceState)
    (hValid : validState st)
    (hPend : st.hasPending = true) :
    let next := applyGrantAck st
    next.hasPending = false ∧ validState next ∧ next.perms.getD st.pendingAgent .nothing = st.pendingPerm := by
  obtain ⟨hNextValid, hNextNotPend⟩ := applyGrantAck_preserves_valid st hValid hPend
  have hAgent := (hValid.2.2 hPend).1
  refine ⟨hNextNotPend, hNextValid, ?_⟩
  dsimp only [applyGrantAck, List.getD]
  simp [hAgent]

end SharpTestBenchFormal.TileLinkC
