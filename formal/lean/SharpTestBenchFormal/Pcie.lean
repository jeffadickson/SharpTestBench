import Std.Tactic.BVDecide

namespace SharpTestBenchFormal.Pcie

-- 1. 3DW & 4DW TLP Header Pack/Unpack (matching PcieTypes.cs)

def packDw0 (fmtType : BitVec 8) (tc : BitVec 3) (attr : BitVec 3)
    (td ep : Bool) (atField : BitVec 2) (lenField : BitVec 10) : BitVec 32 :=
  let attr2 : BitVec 32 := if (attr &&& 0x4) != 0 then (1 : BitVec 32) <<< 18 else 0
  let attr10 : BitVec 32 := ((attr.zeroExtend 32 &&& 0x3) <<< 12)
  (fmtType.zeroExtend 32 <<< 24) |||
  (tc.zeroExtend 32 <<< 20) |||
  attr2 |||
  (if td then (1 : BitVec 32) <<< 15 else 0) |||
  (if ep then (1 : BitVec 32) <<< 14 else 0) |||
  attr10 |||
  (atField.zeroExtend 32 <<< 10) |||
  lenField.zeroExtend 32

def unpackFmtType (dw0 : BitVec 32) : BitVec 8 := ((dw0 >>> 24) &&& 0xFF).truncate 8
def unpackTc (dw0 : BitVec 32) : BitVec 3 := ((dw0 >>> 20) &&& 0x7).truncate 3
def unpackAttr (dw0 : BitVec 32) : BitVec 3 :=
  ((((dw0 >>> 12) &&& 0x3) ||| (((dw0 >>> 18) &&& 0x1) <<< 2))).truncate 3
def unpackTd (dw0 : BitVec 32) : Bool := ((dw0 >>> 15) &&& 1) != 0
def unpackEp (dw0 : BitVec 32) : Bool := ((dw0 >>> 14) &&& 1) != 0
def unpackAt (dw0 : BitVec 32) : BitVec 2 := ((dw0 >>> 10) &&& 0x3).truncate 2
def unpackLen (dw0 : BitVec 32) : BitVec 10 := (dw0 &&& 0x3FF).truncate 10

theorem dw0_roundtrip (fmtType : BitVec 8) (tc : BitVec 3) (attr : BitVec 3)
    (td ep : Bool) (atField : BitVec 2) (lenField : BitVec 10) :
    let dw0 := packDw0 fmtType tc attr td ep atField lenField
    unpackFmtType dw0 = fmtType ∧
    unpackTc dw0 = tc ∧
    unpackAttr dw0 = attr ∧
    unpackTd dw0 = td ∧
    unpackEp dw0 = ep ∧
    unpackAt dw0 = atField ∧
    unpackLen dw0 = lenField := by
  cases td <;> cases ep <;>
    simp only [packDw0, unpackFmtType, unpackTc, unpackAttr, unpackTd, unpackEp, unpackAt, unpackLen] <;>
    refine ⟨by bv_decide, by bv_decide, by bv_decide, by bv_decide, by bv_decide, by bv_decide, by bv_decide⟩

-- 3DW Memory/IO header (DWs 1..2)
def packMem3Dw1 (reqId : BitVec 16) (tag : BitVec 8) (lastBe firstBe : BitVec 4) : BitVec 32 :=
  (reqId.zeroExtend 32 <<< 16) ||| (tag.zeroExtend 32 <<< 8) ||| (lastBe.zeroExtend 32 <<< 4) ||| firstBe.zeroExtend 32

def packMem3Dw2 (addr : BitVec 32) : BitVec 32 := addr &&& 0xFFFFFFFC

theorem mem3Dw_roundtrip (reqId : BitVec 16) (tag : BitVec 8) (lastBe firstBe : BitVec 4) (addr : BitVec 32)
    (hAlign : (addr &&& 0x3) = 0) :
    let dw1 := packMem3Dw1 reqId tag lastBe firstBe
    let dw2 := packMem3Dw2 addr
    ((dw1 >>> 16) &&& 0xFFFF).truncate 16 = reqId ∧
    ((dw1 >>> 8) &&& 0xFF).truncate 8 = tag ∧
    ((dw1 >>> 4) &&& 0xF).truncate 4 = lastBe ∧
    (dw1 &&& 0xF).truncate 4 = firstBe ∧
    (dw2 &&& 0xFFFFFFFC) = addr := by
  simp only [packMem3Dw1, packMem3Dw2]
  refine ⟨by bv_decide, by bv_decide, by bv_decide, by bv_decide, by bv_decide⟩

-- 4DW Memory64 header (DWs 2..3)
def packMem4Dw2 (addr : BitVec 64) : BitVec 32 := ((addr >>> 32) &&& 0xFFFFFFFF).truncate 32
def packMem4Dw3 (addr : BitVec 64) (atField : BitVec 2) : BitVec 32 :=
  ((addr &&& 0xFFFFFFFC).truncate 32) ||| atField.zeroExtend 32

theorem mem4Dw_roundtrip (addr : BitVec 64) (atField : BitVec 2) (hAlign : (addr &&& 0x3) = 0) :
    let dw2 := packMem4Dw2 addr
    let dw3 := packMem4Dw3 addr atField
    ((dw2.zeroExtend 64 <<< 32) ||| (dw3.zeroExtend 64 &&& 0xFFFFFFFC)) = addr := by
  simp only [packMem4Dw2, packMem4Dw3]
  bv_decide

-- Config 3DW header (DWs 1..2)
def packCfgDw2 (cplId : BitVec 16) (regNum : BitVec 10) : BitVec 32 :=
  (cplId.zeroExtend 32 <<< 16) ||| (regNum.zeroExtend 32 <<< 2)

theorem cfg_roundtrip (reqId cplId : BitVec 16) (tag : BitVec 8) (lastBe firstBe : BitVec 4) (regNum : BitVec 10) :
    let dw1 := packMem3Dw1 reqId tag lastBe firstBe
    let dw2 := packCfgDw2 cplId regNum
    ((dw1 >>> 16) &&& 0xFFFF).truncate 16 = reqId ∧
    ((dw1 >>> 8) &&& 0xFF).truncate 8 = tag ∧
    ((dw1 >>> 4) &&& 0xF).truncate 4 = lastBe ∧
    (dw1 &&& 0xF).truncate 4 = firstBe ∧
    ((dw2 >>> 16) &&& 0xFFFF).truncate 16 = cplId ∧
    ((dw2 >>> 2) &&& 0x3FF).truncate 10 = regNum := by
  simp only [packMem3Dw1, packCfgDw2]
  refine ⟨by bv_decide, by bv_decide, by bv_decide, by bv_decide, by bv_decide, by bv_decide⟩

-- Completion 3DW header (DWs 1..2)
def packCplDw1 (cplId : BitVec 16) (status : BitVec 3) (bc : BitVec 12) : BitVec 32 :=
  (cplId.zeroExtend 32 <<< 16) ||| (status.zeroExtend 32 <<< 13) ||| bc.zeroExtend 32
def packCplDw2 (reqId : BitVec 16) (tag : BitVec 8) (lowerAddr : BitVec 7) : BitVec 32 :=
  (reqId.zeroExtend 32 <<< 16) ||| (tag.zeroExtend 32 <<< 8) ||| lowerAddr.zeroExtend 32

theorem cpl_roundtrip (cplId reqId : BitVec 16) (status : BitVec 3) (bc : BitVec 12)
    (tag : BitVec 8) (lowerAddr : BitVec 7) :
    let dw1 := packCplDw1 cplId status bc
    let dw2 := packCplDw2 reqId tag lowerAddr
    ((dw1 >>> 16) &&& 0xFFFF).truncate 16 = cplId ∧
    ((dw1 >>> 13) &&& 0x7).truncate 3 = status ∧
    (dw1 &&& 0xFFF).truncate 12 = bc ∧
    ((dw2 >>> 16) &&& 0xFFFF).truncate 16 = reqId ∧
    ((dw2 >>> 8) &&& 0xFF).truncate 8 = tag ∧
    (dw2 &&& 0x7F).truncate 7 = lowerAddr := by
  simp only [packCplDw1, packCplDw2]
  refine ⟨by bv_decide, by bv_decide, by bv_decide, by bv_decide, by bv_decide, by bv_decide⟩

-- Message 4DW header (DWs 1..3)
def packMsgDw1 (reqId : BitVec 16) (tag msgCode : BitVec 8) : BitVec 32 :=
  (reqId.zeroExtend 32 <<< 16) ||| (tag.zeroExtend 32 <<< 8) ||| msgCode.zeroExtend 32
def packMsgDw2 (msgData : BitVec 64) : BitVec 32 := ((msgData >>> 32) &&& 0xFFFFFFFF).truncate 32
def packMsgDw3 (msgData : BitVec 64) : BitVec 32 := (msgData &&& 0xFFFFFFFF).truncate 32

theorem msg_roundtrip (reqId : BitVec 16) (tag msgCode : BitVec 8) (msgData : BitVec 64) :
    let dw1 := packMsgDw1 reqId tag msgCode
    let dw2 := packMsgDw2 msgData
    let dw3 := packMsgDw3 msgData
    ((dw1 >>> 16) &&& 0xFFFF).truncate 16 = reqId ∧
    ((dw1 >>> 8) &&& 0xFF).truncate 8 = tag ∧
    (dw1 &&& 0xFF).truncate 8 = msgCode ∧
    ((dw2.zeroExtend 64 <<< 32) ||| dw3.zeroExtend 64) = msgData := by
  simp only [packMsgDw1, packMsgDw2, packMsgDw3]
  refine ⟨by bv_decide, by bv_decide, by bv_decide, by bv_decide⟩

-- 2. ECRC IEEE 802.3 CRC-32 bitwise vs byte-table equivalence

def crc32BitStep (crc : BitVec 32) (bit : Bool) : BitVec 32 :=
  let lsb := ((crc &&& 1) != 0) != bit
  let shifted := crc >>> 1
  if lsb then shifted ^^^ 0xEDB88320 else shifted

def crc32ByteBitwise (crc : BitVec 32) (octet : BitVec 8) : BitVec 32 :=
  let c0 := crc32BitStep crc (((octet >>> 0) &&& 1) != 0)
  let c1 := crc32BitStep c0 (((octet >>> 1) &&& 1) != 0)
  let c2 := crc32BitStep c1 (((octet >>> 2) &&& 1) != 0)
  let c3 := crc32BitStep c2 (((octet >>> 3) &&& 1) != 0)
  let c4 := crc32BitStep c3 (((octet >>> 4) &&& 1) != 0)
  let c5 := crc32BitStep c4 (((octet >>> 5) &&& 1) != 0)
  let c6 := crc32BitStep c5 (((octet >>> 6) &&& 1) != 0)
  crc32BitStep c6 (((octet >>> 7) &&& 1) != 0)

def crc32TableEntry (idx : BitVec 8) : BitVec 32 :=
  crc32ByteBitwise 0 idx

def crc32ByteTable (crc : BitVec 32) (octet : BitVec 8) : BitVec 32 :=
  (crc >>> 8) ^^^ crc32TableEntry ((crc.truncate 8) ^^^ octet)

theorem ecrc_table_eq_bitwise (crc : BitVec 32) (octet : BitVec 8) :
    crc32ByteTable crc octet = crc32ByteBitwise crc octet := by
  unfold crc32ByteTable crc32TableEntry crc32ByteBitwise crc32BitStep
  bv_decide

theorem ecrc_dw0_masks_variant_bits (dw0 : BitVec 32) :
    ((dw0 ||| (1 <<< 23) ||| (1 <<< 14)) ||| (1 <<< 23) ||| (1 <<< 14)) =
      (dw0 ||| (1 <<< 23) ||| (1 <<< 14)) ∧
    (((dw0 ^^^ (1 <<< 23) ^^^ (1 <<< 14)) ||| (1 <<< 23) ||| (1 <<< 14))) =
      (dw0 ||| (1 <<< 23) ||| (1 <<< 14)) := by
  refine ⟨by bv_decide, by bv_decide⟩

-- 3. Payload Splitter (MPS & 4KB boundary)

structure PayloadChunk where
  addr : Nat
  offset : Nat
  length : Nat
  deriving DecidableEq, Repr

def splitPayloadAux (curAddr offset rem mps fuel : Nat) : List PayloadChunk :=
  if rem == 0 then []
  else
    match fuel with
    | 0 => []
    | fuel + 1 =>
      let bytesTo4Kb := 4096 - (curAddr % 4096)
      let chunk := min rem (min mps bytesTo4Kb)
      { addr := curAddr, offset := offset, length := chunk } ::
        splitPayloadAux (curAddr + chunk) (offset + chunk) (rem - chunk) mps fuel

def splitPayload (startAddr totalBytes mpsBytes : Nat) : List PayloadChunk :=
  splitPayloadAux startAddr 0 totalBytes mpsBytes totalBytes

theorem splitPayloadAux_props (curAddr offset rem mps fuel : Nat)
    (hmps : mps ≥ 1) (hFuel : fuel ≥ rem) :
    let chunks := splitPayloadAux curAddr offset rem mps fuel
    (chunks.foldl (fun acc c => acc + c.length) 0) = rem ∧
    (∀ c ∈ chunks, 1 ≤ c.length ∧ c.length ≤ mps ∧
      c.addr / 4096 = (c.addr + c.length - 1) / 4096) := by
  induction fuel generalizing curAddr offset rem with
  | zero =>
    have hZ : rem = 0 := by omega
    subst hZ
    simp [splitPayloadAux]
  | succ f ih =>
    unfold splitPayloadAux
    split
    · rename_i hRem
      simp at hRem; subst hRem
      simp
    · rename_i hNe
      simp at hNe
      have h4kbPos : 4096 - (curAddr % 4096) ≥ 1 := by
        have := Nat.mod_lt curAddr (by decide : 4096 > 0); omega
      have hChunkPos : min rem (min mps (4096 - curAddr % 4096)) ≥ 1 := by omega
      have hChunkLeMps : min rem (min mps (4096 - curAddr % 4096)) ≤ mps := by omega
      have hChunkLe4kb : min rem (min mps (4096 - curAddr % 4096)) ≤ 4096 - curAddr % 4096 := by omega
      have hSamePage : curAddr / 4096 = (curAddr + min rem (min mps (4096 - curAddr % 4096)) - 1) / 4096 := by
        have hDivMod := Nat.div_add_mod curAddr 4096
        rw [Nat.mul_comm] at hDivMod
        have hLt := Nat.mod_lt curAddr (by decide : 4096 > 0)
        have hLo : (curAddr / 4096) * 4096 ≤ curAddr + min rem (min mps (4096 - curAddr % 4096)) - 1 := by omega
        have hHi : curAddr + min rem (min mps (4096 - curAddr % 4096)) - 1 < (curAddr / 4096) * 4096 + 4096 := by omega
        have hDivLo : curAddr / 4096 ≤ (curAddr + min rem (min mps (4096 - curAddr % 4096)) - 1) / 4096 := by
          exact (Nat.le_div_iff_mul_le (by decide : 4096 > 0)).mpr hLo
        have hDivHi : (curAddr + min rem (min mps (4096 - curAddr % 4096)) - 1) / 4096 < curAddr / 4096 + 1 := by
          rw [Nat.div_lt_iff_lt_mul (by decide : 4096 > 0)]
          rw [Nat.add_mul, Nat.one_mul]; exact hHi
        omega
      obtain ⟨hSumRec, hAllRec⟩ := ih (curAddr + min rem (min mps (4096 - curAddr % 4096)))
        (offset + min rem (min mps (4096 - curAddr % 4096)))
        (rem - min rem (min mps (4096 - curAddr % 4096))) (by omega)
      have hFoldAdd : ∀ (l : List PayloadChunk) (a : Nat),
          l.foldl (fun acc c => acc + c.length) a = a + l.foldl (fun acc c => acc + c.length) 0 := by
        intro l
        induction l with
        | nil => intro a; simp
        | cons x xs ihx =>
          intro a
          simp only [List.foldl_cons, Nat.zero_add]
          rw [ihx, ihx x.length]
          omega
      refine ⟨?_, ?_⟩
      · simp only [List.foldl_cons, Nat.zero_add]
        rw [hFoldAdd _ _, hSumRec]
        omega
      · intro c hc
        simp only [List.mem_cons] at hc
        rcases hc with rfl | hc
        · exact ⟨hChunkPos, hChunkLeMps, hSamePage⟩
        · exact hAllRec c hc

theorem splitPayload_complete_mps_4kb (startAddr totalBytes mpsBytes : Nat) (hmps : mpsBytes ≥ 1) :
    let chunks := splitPayload startAddr totalBytes mpsBytes
    (chunks.foldl (fun acc c => acc + c.length) 0) = totalBytes ∧
    (∀ c ∈ chunks, 1 ≤ c.length ∧ c.length ≤ mpsBytes ∧
      c.addr / 4096 = (c.addr + c.length - 1) / 4096) :=
  splitPayloadAux_props startAddr 0 totalBytes mpsBytes totalBytes hmps (Nat.le_refl _)

-- 4. PCIe Switch Routing & Bridge Windows

structure BridgePort where
  portId : Nat
  secBus : Nat
  subBus : Nat
  hasPeer : Bool
  deriving DecidableEq, Repr

inductive CfgRouteResult where
  | ur
  | serveLocal (portIdx : Int)
  | forwardType0 (portId : Nat)
  | forwardType1 (portId : Nat)
  deriving DecidableEq, Repr

def routeCfgDownstream (ports : List BridgePort) (targetBus targetDev : Nat) : CfgRouteResult :=
  match ports with
  | [] => .ur
  | p :: rest =>
    if p.secBus != 0 ∧ targetBus ≥ p.secBus ∧ targetBus ≤ p.subBus ∧ p.hasPeer then
      if targetBus == p.secBus then
        if targetDev != 0 then .ur else .forwardType0 p.portId
      else
        .forwardType1 p.portId
    else
      routeCfgDownstream rest targetBus targetDev

theorem switch_unconfigured_secBus_zero_rejected (ports : List BridgePort) (targetDev : Nat) :
    (∀ p ∈ ports, p.secBus = 0) → routeCfgDownstream ports 0 targetDev = .ur := by
  intro hZero
  induction ports with
  | nil => rfl
  | cons p rest ih =>
    have hp := hZero p (by simp)
    unfold routeCfgDownstream
    simp [hp]
    exact ih (fun q hq => hZero q (by simp [hq]))

theorem switch_cfg_route_containment (ports : List BridgePort) (targetBus targetDev pid : Nat) :
    (routeCfgDownstream ports targetBus targetDev = .forwardType0 pid →
      ∃ p ∈ ports, p.portId = pid ∧ p.secBus ≠ 0 ∧ targetBus = p.secBus ∧ targetDev = 0) ∧
    (routeCfgDownstream ports targetBus targetDev = .forwardType1 pid →
      ∃ p ∈ ports, p.portId = pid ∧ p.secBus ≠ 0 ∧ p.secBus < targetBus ∧ targetBus ≤ p.subBus) := by
  induction ports with
  | nil => simp [routeCfgDownstream]
  | cons p rest ih =>
    unfold routeCfgDownstream
    by_cases hMatch : p.secBus ≠ 0 ∧ targetBus ≥ p.secBus ∧ targetBus ≤ p.subBus ∧ p.hasPeer = true
    · have hBneSec : (p.secBus != 0) = true := bne_iff_ne.mpr hMatch.1
      have hCondTrue : ((p.secBus != 0) = true ∧ targetBus ≥ p.secBus ∧ targetBus ≤ p.subBus ∧ p.hasPeer = true) :=
        ⟨hBneSec, hMatch.2⟩
      simp only [hCondTrue]
      by_cases hEq : targetBus = p.secBus
      · simp only [hEq, beq_self_eq_true, ↓reduceIte]
        by_cases hDev : targetDev = 0
        · simp only [hDev, bne_self_eq_false, Bool.false_eq_true, ↓reduceIte]
          constructor
          · intro hF0
            injection hF0 with hp
            exact ⟨p, by simp, hp, hMatch.1, rfl, trivial⟩
          · intro hF1; contradiction
        · have hBneDev : (targetDev != 0) = true := bne_iff_ne.mpr hDev
          simp [hBneDev]
      · have hBeq : (targetBus == p.secBus) = false := beq_false_of_ne hEq
        simp only [hBeq, Bool.false_eq_true, ↓reduceIte]
        constructor
        · intro hF0; contradiction
        · intro hF1
          injection hF1 with hp
          exact ⟨p, by simp, hp, hMatch.1, by omega, hMatch.2.2.1⟩
    · have hCondFalse : ¬((p.secBus != 0) = true ∧ targetBus ≥ p.secBus ∧ targetBus ≤ p.subBus ∧ p.hasPeer = true) := by
        intro hC
        exact hMatch ⟨bne_iff_ne.mp hC.1, hC.2⟩
      simp only [hCondFalse, ↓reduceIte]
      constructor
      · intro hF0
        obtain ⟨q, hqMem, hqProps⟩ := ih.1 hF0
        exact ⟨q, by simp [hqMem], hqProps⟩
      · intro hF1
        obtain ⟨q, hqMem, hqProps⟩ := ih.2 hF1
        exact ⟨q, by simp [hqMem], hqProps⟩

def decodeMemBase1Mb (reg16 : BitVec 16) : BitVec 32 := (reg16 &&& 0xFFF0).zeroExtend 32 <<< 16
def decodeMemLimit1Mb (reg16 : BitVec 16) : BitVec 32 := ((reg16 &&& 0xFFF0).zeroExtend 32 <<< 16) ||| 0xFFFFF
def decodeIoBase4Kb (reg8 : BitVec 8) (hi16 : BitVec 16) : BitVec 32 :=
  (((reg8 &&& 0xF0).zeroExtend 32) <<< 8) ||| (hi16.zeroExtend 32 <<< 16)
def decodeIoLimit4Kb (reg8 : BitVec 8) (hi16 : BitVec 16) : BitVec 32 :=
  (((reg8 &&& 0xF0).zeroExtend 32) <<< 8) ||| (hi16.zeroExtend 32 <<< 16) ||| 0xFFF

theorem bridge_window_alignment (reg16 hi16 : BitVec 16) (reg8 : BitVec 8) :
    (decodeMemBase1Mb reg16 &&& 0xFFFFF) = 0 ∧
    (decodeMemLimit1Mb reg16 &&& 0xFFFFF) = 0xFFFFF ∧
    (decodeIoBase4Kb reg8 hi16 &&& 0xFFF) = 0 ∧
    (decodeIoLimit4Kb reg8 hi16 &&& 0xFFF) = 0xFFF := by
  simp only [decodeMemBase1Mb, decodeMemLimit1Mb, decodeIoBase4Kb, decodeIoLimit4Kb]
  refine ⟨by bv_decide, by bv_decide, by bv_decide, by bv_decide⟩

end SharpTestBenchFormal.Pcie
