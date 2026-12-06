namespace SharpTestBenchFormal.XgmiiDic

structure DicResult where
  nextDic : Nat
  actualIfg : Nat
  startLane : Nat
  deriving DecidableEq, Repr

def stepDic (dic frameLen nominalIfg : Nat) : DicResult :=
  let r := frameLen % 4
  if dic + r < 4 then
    { nextDic := dic + r
      actualIfg := nominalIfg - r
      startLane := 4 }
  else
    { nextDic := dic + r - 4
      actualIfg := nominalIfg + 4 - r
      startLane := 0 }

theorem stepDic_bounds (dic frameLen nominalIfg : Nat)
    (hDic : dic ≤ 3) (hIfg : nominalIfg ≥ 12) :
    let res := stepDic dic frameLen nominalIfg
    res.nextDic ≤ 3 ∧
    res.actualIfg ≥ nominalIfg - 3 ∧
    res.actualIfg ≥ 9 ∧
    res.actualIfg + res.nextDic = nominalIfg + dic := by
  dsimp only [stepDic]
  have hr : frameLen % 4 < 4 := Nat.mod_lt frameLen (by decide)
  split <;> dsimp only <;> omega

def runDic (initDic nominalIfg : Nat) (frameLens : List Nat) : Nat × Nat :=
  frameLens.foldl
    (fun (acc : Nat × Nat) fl =>
      let res := stepDic acc.1 fl nominalIfg
      (res.nextDic, acc.2 + res.actualIfg))
    (initDic, 0)

theorem runDic_conservation (frameLens : List Nat) (initDic nominalIfg : Nat)
    (hDic : initDic ≤ 3) (hIfg : nominalIfg ≥ 12) :
    let (finalDic, totalIfg) := frameLens.foldl
      (fun (acc : Nat × Nat) fl =>
        let res := stepDic acc.1 fl nominalIfg
        (res.nextDic, acc.2 + res.actualIfg))
      (initDic, 0)
    finalDic ≤ 3 ∧
    totalIfg + finalDic = frameLens.length * nominalIfg + initDic ∧
    totalIfg + 3 ≥ frameLens.length * 12 := by
  have hGen : ∀ (fls : List Nat) (d0 s0 : Nat),
      d0 ≤ 3 →
      let (df, sf) := fls.foldl
        (fun (acc : Nat × Nat) fl =>
          let res := stepDic acc.1 fl nominalIfg
          (res.nextDic, acc.2 + res.actualIfg))
        (d0, s0)
      df ≤ 3 ∧ sf + df = s0 + fls.length * nominalIfg + d0 := by
    intro fls
    induction fls with
    | nil =>
      intro d0 s0 hd0
      simp; exact hd0
    | cons x xs ih =>
      intro d0 s0 hd0
      simp only [List.foldl_cons, List.length_cons]
      have hStep := stepDic_bounds d0 x nominalIfg hd0 hIfg
      obtain ⟨hDf, hSum⟩ := ih (stepDic d0 x nominalIfg).nextDic (s0 + (stepDic d0 x nominalIfg).actualIfg) hStep.1
      refine ⟨hDf, ?_⟩
      rw [hSum]
      have hCons := hStep.2.2.2
      rw [Nat.add_mul, Nat.one_mul]
      omega
  obtain ⟨hDf, hSum⟩ := hGen frameLens initDic 0 hDic
  have hMul : frameLens.length * 12 ≤ frameLens.length * nominalIfg := Nat.mul_le_mul_left _ hIfg
  refine ⟨hDf, ?_, ?_⟩
  · omega
  · omega

end SharpTestBenchFormal.XgmiiDic
