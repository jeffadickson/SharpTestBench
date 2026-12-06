module TileLinkCCore {
  newtype i32 = x: int | -2147483648 <= x < 2147483648

  datatype Perm = Nothing | Branch | Tip

  function PermRank(p: Perm): int {
    match p
    case Nothing => 0
    case Branch => 1
    case Tip => 2
  }

  predicate PermLe(a: Perm, b: Perm) {
    PermRank(a) <= PermRank(b)
  }

  function PermMin(a: Perm, b: Perm): Perm {
    if PermRank(a) <= PermRank(b) then a else b
  }

  lemma PermLatticeLaws(a: Perm, b: Perm, c: Perm)
    ensures PermLe(a, a)
    ensures PermLe(a, b) && PermLe(b, a) ==> a == b
    ensures PermLe(a, b) && PermLe(b, c) ==> PermLe(a, c)
    ensures PermLe(Nothing, a) && PermLe(a, Tip)
    ensures PermLe(PermMin(a, b), a) && PermLe(PermMin(a, b), b)
  {
  }

  // TileLinkExtended.cs wire encodings:
  // TileLinkGrowPermissions:   NtoB = 0, NtoT = 1, BtoT = 2
  // TileLinkCapPermissions:    ToT = 0, ToB = 1, ToN = 2
  // TileLinkShrinkPermissions: TtoB = 0, TtoN = 1, BtoN = 2, TtoT = 3, BtoB = 4, NtoN = 5
  function CapCodeToPerm(capCode: i32): Perm {
    if capCode == 0 then Tip
    else if capCode == 1 then Branch
    else Nothing
  }

  function PermToCapCode(p: Perm): i32 {
    match p
    case Tip => 0
    case Branch => 1
    case Nothing => 2
  }

  method GrowTargetCap(growCode: i32) returns (capCode: i32)
    ensures growCode == 0 ==> capCode == 1
    ensures growCode != 0 ==> capCode == 0
    ensures 0 <= capCode <= 1
  {
    if growCode == 0 {
      return 1;
    } else {
      return 0;
    }
  }

  method ComputeProbeShrink(curCap: i32, targetCap: i32) returns (shrinkCode: i32)
    ensures curCap == 0 && targetCap == 1 ==> shrinkCode == 0
    ensures curCap == 0 && targetCap == 2 ==> shrinkCode == 1
    ensures curCap == 1 && targetCap == 2 ==> shrinkCode == 2
    ensures curCap == 0 && targetCap == 0 ==> shrinkCode == 3
    ensures curCap == 1 && targetCap == 1 ==> shrinkCode == 4
    ensures PermLe(CapCodeToPerm(targetCap), CapCodeToPerm(curCap)) || targetCap == 2 || shrinkCode == 5
    ensures 0 <= shrinkCode <= 5
  {
    if curCap == 0 && targetCap == 1 {
      return 0; // TtoB
    } else if curCap == 0 && targetCap == 2 {
      return 1; // TtoN
    } else if curCap == 1 && targetCap == 2 {
      return 2; // BtoN
    } else if curCap == 0 && targetCap == 0 {
      return 3; // TtoT
    } else if curCap == 1 && targetCap == 1 {
      return 4; // BtoB
    } else {
      return 5; // NtoN
    }
  }

  method PermAfterPrune(pruneCode: i32) returns (capCode: i32)
    ensures pruneCode == 0 ==> capCode == 1
    ensures pruneCode != 0 ==> capCode == 2
    ensures 1 <= capCode <= 2
  {
    if pruneCode == 0 {
      return 1; // ToB
    } else {
      return 2; // ToN
    }
  }

  // Multi-agent TileLink-C directory/client coherence safety & progress model.
  // pendingGrant == -1 when idle; 0 <= pendingGrant < |clients| while waiting for GrantAck.
  datatype CoherenceState = CoherenceState(clients: seq<Perm>, pendingGrant: int)

  predicate ValidState(s: CoherenceState) {
    -1 <= s.pendingGrant < |s.clients|
  }

  // SWMR (Single-Writer Multiple-Reader):
  // If client i holds Tip, every other client j != i holds Nothing.
  predicate SwmrInvariant(s: CoherenceState) {
    ValidState(s) &&
    forall i, j :: 0 <= i < |s.clients| && 0 <= j < |s.clients| && i != j ==>
      (s.clients[i] == Tip ==> s.clients[j] == Nothing)
  }

  function StepProbe(s: CoherenceState, idx: nat, cap: Perm): CoherenceState
    requires idx < |s.clients|
    requires cap != Tip
  {
    s.(clients := s.clients[idx := PermMin(s.clients[idx], cap)])
  }

  lemma ProbePreservesSwmr(s: CoherenceState, idx: nat, cap: Perm)
    requires SwmrInvariant(s)
    requires idx < |s.clients|
    requires cap != Tip
    ensures SwmrInvariant(StepProbe(s, idx, cap))
  {
  }

  function StepRelease(s: CoherenceState, idx: nat, target: Perm): CoherenceState
    requires idx < |s.clients|
    requires PermLe(target, s.clients[idx])
  {
    s.(clients := s.clients[idx := target])
  }

  lemma ReleasePreservesSwmr(s: CoherenceState, idx: nat, target: Perm)
    requires SwmrInvariant(s)
    requires idx < |s.clients|
    requires PermLe(target, s.clients[idx])
    ensures SwmrInvariant(StepRelease(s, idx, target))
  {
  }

  function StepGrant(s: CoherenceState, idx: nat, grantPerm: Perm): CoherenceState
    requires idx < |s.clients|
    requires grantPerm == Branch || grantPerm == Tip
    requires grantPerm == Branch ==> forall j :: 0 <= j < |s.clients| && j != idx ==> s.clients[j] != Tip
    requires grantPerm == Tip ==> forall j :: 0 <= j < |s.clients| && j != idx ==> s.clients[j] == Nothing
  {
    CoherenceState(s.clients[idx := grantPerm], idx)
  }

  lemma GrantPreservesSwmr(s: CoherenceState, idx: nat, grantPerm: Perm)
    requires SwmrInvariant(s)
    requires idx < |s.clients|
    requires grantPerm == Branch || grantPerm == Tip
    requires grantPerm == Branch ==> forall j :: 0 <= j < |s.clients| && j != idx ==> s.clients[j] != Tip
    requires grantPerm == Tip ==> forall j :: 0 <= j < |s.clients| && j != idx ==> s.clients[j] == Nothing
    ensures SwmrInvariant(StepGrant(s, idx, grantPerm))
  {
  }

  function StepGrantAck(s: CoherenceState): CoherenceState
    requires ValidState(s)
    requires s.pendingGrant >= 0
  {
    s.(pendingGrant := -1)
  }

  lemma GrantAckProgressAndSafety(s: CoherenceState)
    requires SwmrInvariant(s)
    requires s.pendingGrant >= 0
    ensures var s' := StepGrantAck(s);
      SwmrInvariant(s') && s'.pendingGrant == -1
  {
  }

  function ClearConflictsForAcquire(clients: seq<Perm>, requester: nat, needTip: bool): seq<Perm>
    requires requester < |clients|
  {
    seq(|clients|, i requires 0 <= i < |clients| =>
      if i == requester then clients[i]
      else if needTip then Nothing
      else if clients[i] == Tip then Branch
      else clients[i])
  }

  lemma AcquireSequenceSafetyAndNoStuckGrant(s: CoherenceState, requester: nat, needTip: bool)
    requires SwmrInvariant(s)
    requires s.pendingGrant == -1
    requires requester < |s.clients|
    ensures
      var probed := CoherenceState(ClearConflictsForAcquire(s.clients, requester, needTip), -1);
      var granted := StepGrant(probed, requester, if needTip then Tip else Branch);
      var acked := StepGrantAck(granted);
      SwmrInvariant(probed) &&
      SwmrInvariant(granted) &&
      granted.pendingGrant == requester &&
      SwmrInvariant(acked) &&
      acked.pendingGrant == -1 &&
      acked.clients[requester] == (if needTip then Tip else Branch)
  {
  }
}
