namespace SharpTestBenchFormal.JtagTap

def nextState (s : Fin 16) (tms : Bool) : Fin 16 :=
  match s.val with
  | 0 => if tms then ⟨0, by decide⟩ else ⟨1, by decide⟩
  | 1 => if tms then ⟨2, by decide⟩ else ⟨1, by decide⟩
  | 2 => if tms then ⟨9, by decide⟩ else ⟨3, by decide⟩
  | 3 => if tms then ⟨5, by decide⟩ else ⟨4, by decide⟩
  | 4 => if tms then ⟨5, by decide⟩ else ⟨4, by decide⟩
  | 5 => if tms then ⟨8, by decide⟩ else ⟨6, by decide⟩
  | 6 => if tms then ⟨7, by decide⟩ else ⟨6, by decide⟩
  | 7 => if tms then ⟨8, by decide⟩ else ⟨4, by decide⟩
  | 8 => if tms then ⟨2, by decide⟩ else ⟨1, by decide⟩
  | 9 => if tms then ⟨0, by decide⟩ else ⟨10, by decide⟩
  | 10 => if tms then ⟨12, by decide⟩ else ⟨11, by decide⟩
  | 11 => if tms then ⟨12, by decide⟩ else ⟨11, by decide⟩
  | 12 => if tms then ⟨15, by decide⟩ else ⟨13, by decide⟩
  | 13 => if tms then ⟨14, by decide⟩ else ⟨13, by decide⟩
  | 14 => if tms then ⟨15, by decide⟩ else ⟨11, by decide⟩
  | _ => if tms then ⟨2, by decide⟩ else ⟨1, by decide⟩

def runTms (s : Fin 16) (bits : List Bool) : Fin 16 :=
  bits.foldl nextState s

theorem runTms_append (s : Fin 16) (a b : List Bool) :
    runTms s (a ++ b) = runTms (runTms s a) b := by
  simp [runTms, List.foldl_append]

private def allStates : List (Fin 16) :=
  (List.finRange 16)

private theorem mem_allStates (s : Fin 16) : s ∈ allStates :=
  List.mem_finRange s

private theorem forAll16 {P : Fin 16 → Bool}
    (h : allStates.all P = true) (s : Fin 16) : P s = true :=
  List.all_eq_true.mp h s (mem_allStates s)

private theorem forAll16x16 {P : Fin 16 → Fin 16 → Bool}
    (h : allStates.all (fun a => allStates.all (P a)) = true) (a b : Fin 16) : P a b = true :=
  forAll16 (forAll16 h a) b

theorem reset_within_five_ones (s : Fin 16) :
    runTms s [true, true, true, true, true] = ⟨0, by decide⟩ := by
  have h : allStates.all (fun x => runTms x [true, true, true, true, true] == ⟨0, by decide⟩) = true := by
    decide
  exact eq_of_beq (forAll16 h s)

def bfsStep (target : Fin 16)
    (fuel : Nat) (visited : Array Bool) (queue : List (Fin 16 × List Bool)) : List Bool :=
  match fuel with
  | 0 => []
  | fuel + 1 =>
    match queue with
    | [] => []
    | (cur, path) :: rest =>
      if cur == target then path
      else
        let n0 := nextState cur false
        let n1 := nextState cur true
        let (vis1, q1) :=
          if visited[n0.val]! then (visited, rest)
          else (visited.set! n0.val true, rest ++ [(n0, path ++ [false])])
        let (vis2, q2) :=
          if vis1[n1.val]! then (vis1, q1)
          else (vis1.set! n1.val true, q1 ++ [(n1, path ++ [true])])
        bfsStep target fuel vis2 q2

def shortestPath (fromState toState : Fin 16) : List Bool :=
  if fromState == toState then []
  else
    let vis := (Array.replicate 16 false).set! fromState.val true
    bfsStep toState 32 vis [(fromState, [])]

theorem shortestPath_reaches_target (fromState toState : Fin 16) :
    runTms fromState (shortestPath fromState toState) = toState := by
  have h : allStates.all (fun a => allStates.all (fun b =>
      runTms a (shortestPath a b) == b)) = true := by
    decide
  exact eq_of_beq (forAll16x16 h fromState toState)

theorem shortestPath_len_le_15 (fromState toState : Fin 16) :
    (shortestPath fromState toState).length ≤ 15 := by
  have h : allStates.all (fun a => allStates.all (fun b =>
      decide ((shortestPath a b).length ≤ 15))) = true := by
    decide
  exact of_decide_eq_true (forAll16x16 h fromState toState)

def stepReach (ss : List (Fin 16)) : List (Fin 16) :=
  (ss.map (fun u => nextState u false) ++ ss.map (fun u => nextState u true)).eraseDups

def exactReachFrom (ss : List (Fin 16)) : Nat → List (Fin 16)
  | 0 => ss
  | k + 1 => exactReachFrom (stepReach ss) k

theorem mem_stepReach {u : Fin 16} {ss : List (Fin 16)} (hu : u ∈ ss) (b : Bool) :
    nextState u b ∈ stepReach ss := by
  unfold stepReach
  rw [List.mem_eraseDups]
  cases b
  · exact List.mem_append_left _ (List.mem_map.mpr ⟨u, hu, rfl⟩)
  · exact List.mem_append_right _ (List.mem_map.mpr ⟨u, hu, rfl⟩)

theorem runTms_in_exactReachFrom (bits : List Bool) (s : Fin 16) (ss : List (Fin 16)) (hs : s ∈ ss) :
    runTms s bits ∈ exactReachFrom ss bits.length := by
  induction bits generalizing s ss with
  | nil => simpa [runTms, exactReachFrom] using hs
  | cons b bs ih =>
    simpa [runTms, List.foldl_cons, exactReachFrom] using
      ih (nextState s b) (stepReach ss) (mem_stepReach hs b)

theorem shortestPath_minimal (fromState toState : Fin 16) (bits : List Bool)
    (hReach : runTms fromState bits = toState) :
    (shortestPath fromState toState).length ≤ bits.length := by
  by_cases hLt : bits.length < (shortestPath fromState toState).length
  · exfalso
    have hMem : toState ∈ exactReachFrom [fromState] bits.length := by
      rw [← hReach]
      exact runTms_in_exactReachFrom bits fromState [fromState] (by simp)
    have hCheck : allStates.all (fun a => allStates.all (fun b =>
        (List.range (shortestPath a b).length).all (fun k => !decide (b ∈ exactReachFrom [a] k)))) = true := by
      decide
    have hAB := forAll16x16 hCheck fromState toState
    have hK := List.all_eq_true.mp hAB bits.length (List.mem_range.mpr hLt)
    simp [hMem] at hK
  · omega

end SharpTestBenchFormal.JtagTap
