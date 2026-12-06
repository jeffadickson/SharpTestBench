module XgmiiDicCore {
  newtype i32 = x: int | -2147483648 <= x < 2147483648

  method StepDic(dic: i32, frameLen: i32, nominalIfg: i32)
    returns (nextDic: i32, actualIfg: i32, nextStartLane: i32)
    requires 0 <= dic <= 3
    requires frameLen >= 0
    requires 12 <= nominalIfg <= 1024
    ensures 0 <= nextDic <= 3
    ensures nextStartLane == 0 || nextStartLane == 4
    ensures actualIfg >= nominalIfg - 3
    ensures actualIfg >= 9
    ensures (actualIfg as int) + (nextDic as int) == (nominalIfg as int) + (dic as int)
  {
    var r: i32 := frameLen % 4;
    if dic + r < 4 {
      nextDic := dic + r;
      actualIfg := nominalIfg - r;
      nextStartLane := 4;
    } else {
      nextDic := dic + r - 4;
      actualIfg := nominalIfg + 4 - r;
      nextStartLane := 0;
    }
  }

  function StepDicSpec(dic: nat, frameLen: nat, nominalIfg: nat): (nat, nat)
    requires dic <= 3 && nominalIfg >= 12
  {
    var r := frameLen % 4;
    if dic + r < 4 then (dic + r, nominalIfg - r)
    else (dic + r - 4, nominalIfg + 4 - r)
  }

  function RunDicSpec(initDic: nat, nominalIfg: nat, frameLens: seq<nat>): (nat, nat)
    requires initDic <= 3 && nominalIfg >= 12
    decreases |frameLens|
    ensures RunDicSpec(initDic, nominalIfg, frameLens).0 <= 3
  {
    if |frameLens| == 0 then
      (initDic, 0)
    else
      var prev := RunDicSpec(initDic, nominalIfg, frameLens[..|frameLens| - 1]);
      var step := StepDicSpec(prev.0, frameLens[|frameLens| - 1], nominalIfg);
      (step.0, prev.1 + step.1)
  }

  lemma RunDicConservation(initDic: nat, nominalIfg: nat, frameLens: seq<nat>)
    requires initDic <= 3
    requires nominalIfg >= 12
    decreases |frameLens|
    ensures var res := RunDicSpec(initDic, nominalIfg, frameLens);
      res.0 <= 3 &&
      res.1 + res.0 == |frameLens| * nominalIfg + initDic &&
      res.1 + 3 >= |frameLens| * 12
  {
    if |frameLens| == 0 {
    } else {
      var prefix := frameLens[..|frameLens| - 1];
      RunDicConservation(initDic, nominalIfg, prefix);
      var prev := RunDicSpec(initDic, nominalIfg, prefix);
      var step := StepDicSpec(prev.0, frameLens[|frameLens| - 1], nominalIfg);
      assert |frameLens| * nominalIfg == (|prefix| + 1) * nominalIfg == |prefix| * nominalIfg + nominalIfg;
      assert (|frameLens| * 12) <= |frameLens| * nominalIfg;
    }
  }
}
