module JtagTapCore {
  newtype i32 = x: int | -0x8000_0000 <= x < 0x8000_0000

  // IEEE 1149.1 JTAG 16-state TAP FSM transition function.
  // States 0..15 match SharpTestBench.Protocols.JtagTapState enum values.
  function Next(state: i32, tms: bool): i32
    requires 0 <= state < 16
    ensures 0 <= Next(state, tms) < 16
  {
    if state == 0 then (if tms then 0 else 1)        // TestLogicReset
    else if state == 1 then (if tms then 2 else 1)   // RunTestIdle
    else if state == 2 then (if tms then 9 else 3)   // SelectDrScan
    else if state == 3 then (if tms then 5 else 4)   // CaptureDr
    else if state == 4 then (if tms then 5 else 4)   // ShiftDr
    else if state == 5 then (if tms then 8 else 6)   // Exit1Dr
    else if state == 6 then (if tms then 7 else 6)   // PauseDr
    else if state == 7 then (if tms then 8 else 4)   // Exit2Dr
    else if state == 8 then (if tms then 2 else 1)   // UpdateDr
    else if state == 9 then (if tms then 0 else 10)  // SelectIrScan
    else if state == 10 then (if tms then 12 else 11)// CaptureIr
    else if state == 11 then (if tms then 12 else 11)// ShiftIr
    else if state == 12 then (if tms then 15 else 13)// Exit1Ir
    else if state == 13 then (if tms then 14 else 13)// PauseIr
    else if state == 14 then (if tms then 15 else 11)// Exit2Ir
    else (if tms then 2 else 1)                      // UpdateIr (15)
  }

  function RunTms(state: i32, bits: seq<bool>): i32
    requires 0 <= state < 16
    ensures 0 <= RunTms(state, bits) < 16
    decreases |bits|
  {
    if |bits| == 0 then state
    else RunTms(Next(state, bits[0]), bits[1..])
  }

  lemma RunTmsAppend(s: i32, a: seq<bool>, b: seq<bool>)
    requires 0 <= s < 16
    ensures RunTms(s, a + b) == RunTms(RunTms(s, a), b)
    decreases |a|
  {
    if |a| == 0 {
      assert a + b == b;
    } else {
      assert (a + b)[0] == a[0];
      assert (a + b)[1..] == a[1..] + b;
      RunTmsAppend(Next(s, a[0]), a[1..], b);
    }
  }

  lemma ResetWithinFiveOnes(s: i32)
    requires 0 <= s < 16
    ensures RunTms(s, [true, true, true, true, true]) == 0
  {
  }

  ghost function WitnessFromZero(to: i32): seq<bool>
    requires 0 <= to < 16
    ensures RunTms(0, WitnessFromZero(to)) == to
  {
    if to == 0 then []
    else if to == 1 then [false]
    else if to == 2 then [false, true]
    else if to == 3 then [false, true, false]
    else if to == 4 then [false, true, false, false]
    else if to == 5 then [false, true, false, true]
    else if to == 6 then [false, true, false, true, false]
    else if to == 7 then [false, true, false, true, false, true]
    else if to == 8 then [false, true, false, true, true]
    else if to == 9 then [false, true, true]
    else if to == 10 then [false, true, true, false]
    else if to == 11 then [false, true, true, false, false]
    else if to == 12 then [false, true, true, false, true]
    else if to == 13 then [false, true, true, false, true, false]
    else if to == 14 then [false, true, true, false, true, false, true]
    else [false, true, true, false, true, true]
  }

  lemma ClosedUnderNextMeansReachableVisited(visited: seq<bool>, s: i32, bits: seq<bool>)
    requires |visited| == 16
    requires 0 <= s < 16 && visited[s]
    requires forall u: int :: 0 <= u < 16 && visited[u] ==> visited[Next(u as i32, false)] && visited[Next(u as i32, true)]
    ensures visited[RunTms(s, bits)]
    decreases |bits|
  {
    if |bits| > 0 {
      ClosedUnderNextMeansReachableVisited(visited, Next(s, bits[0]), bits[1..]);
    }
  }

  ghost function CountFalse(v: seq<bool>, k: int): int
    requires 0 <= k <= |v|
    ensures 0 <= CountFalse(v, k) <= k
  {
    if k == 0 then 0
    else (if !v[k - 1] then 1 else 0) + CountFalse(v, k - 1)
  }

  lemma CountAllFalse(v: seq<bool>, k: int)
    requires 0 <= k <= |v|
    requires forall i: int :: 0 <= i < k ==> !v[i]
    ensures CountFalse(v, k) == k
    decreases k
  {
    if k > 0 {
      CountAllFalse(v, k - 1);
    }
  }

  lemma CountFalseUpdate(v: seq<bool>, idx: int, k: int)
    requires 0 <= idx < |v| && 0 <= k <= |v| && !v[idx]
    ensures idx < k ==> CountFalse(v[idx := true], k) == CountFalse(v, k) - 1 && CountFalse(v, k) >= 1
    ensures idx >= k ==> CountFalse(v[idx := true], k) == CountFalse(v, k)
    decreases k
  {
    if k > 0 {
      CountFalseUpdate(v, idx, k - 1);
    }
  }

  datatype BfsItem = BfsItem(state: i32, path: seq<bool>)

  method ShortestPath(from: i32, to: i32) returns (path: seq<bool>)
    requires 0 <= from < 16 && 0 <= to < 16
    ensures RunTms(from, path) == to
    ensures |path| <= 15
    ensures from == to ==> |path| == 0
  {
    if from == to {
      return [];
    }

    var visited: seq<bool> := seq(16, _ => false);
    CountAllFalse(visited, 16);
    CountFalseUpdate(visited, from as int, 16);
    visited := visited[from as int := true];

    var q: seq<BfsItem> := [BfsItem(from, [])];
    ghost var pos: seq<int> := seq(16, _ => -1);
    pos := pos[from as int := 0];
    var head: i32 := 0;

    while head as int < |q|
      invariant 0 <= head as int <= |q| <= 16
      invariant |visited| == 16 && |pos| == 16
      invariant |q| + CountFalse(visited, 16) == 16
      invariant visited[from]
      invariant forall i: int :: 0 <= i < |q| ==>
        0 <= q[i].state < 16 && visited[q[i].state] &&
        RunTms(from, q[i].path) == q[i].state && |q[i].path| <= i
      invariant forall s: int :: 0 <= s < 16 && visited[s] ==>
        0 <= pos[s] < |q| && q[pos[s]].state == s as i32
      invariant forall i: int :: 0 <= i < head as int ==>
        visited[Next(q[i].state, false)] && visited[Next(q[i].state, true)] && q[i].state != to
      decreases 16 - head as int
    {
      var cur := q[head];
      if cur.state == to {
        return cur.path;
      }
      head := head + 1;

      var nxt0 := Next(cur.state, false);
      if !visited[nxt0] {
        CountFalseUpdate(visited, nxt0 as int, 16);
        visited := visited[nxt0 as int := true];
        var p0 := cur.path + [false];
        RunTmsAppend(from, cur.path, [false]);
        pos := pos[nxt0 as int := |q|];
        q := q + [BfsItem(nxt0, p0)];
      }

      var nxt1 := Next(cur.state, true);
      if !visited[nxt1] {
        CountFalseUpdate(visited, nxt1 as int, 16);
        visited := visited[nxt1 as int := true];
        var p1 := cur.path + [true];
        RunTmsAppend(from, cur.path, [true]);
        pos := pos[nxt1 as int := |q|];
        q := q + [BfsItem(nxt1, p1)];
      }
    }

    // Unreachable branch: prove visited[to] is true so it can never be taken.
    forall u: int | 0 <= u < 16 && visited[u]
      ensures visited[Next(u as i32, false)] && visited[Next(u as i32, true)]
    {
      assert 0 <= pos[u] < head as int;
      assert q[pos[u]].state == u as i32;
    }
    var toFromFrom := [true, true, true, true, true] + WitnessFromZero(to);
    RunTmsAppend(from, [true, true, true, true, true], WitnessFromZero(to));
    ResetWithinFiveOnes(from);
    ClosedUnderNextMeansReachableVisited(visited, from, toFromFrom);
    assert visited[to];
    assert 0 <= pos[to as int] < head as int;
    assert q[pos[to as int]].state == to;
    assert false;
    return [];
  }
}
