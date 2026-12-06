import Std.Tactic.BVDecide

namespace SharpTestBenchFormal.HyperBusCa

structure CaFields where
  isRead : Bool
  registerSpace : Bool
  linearBurst : Bool
  halfWordAddress : BitVec 64
  deriving DecidableEq, Repr

def packCa (isRead registerSpace linearBurst : Bool) (halfWordAddress : BitVec 64) : BitVec 64 :=
  (if isRead then (1 : BitVec 64) <<< 47 else 0) |||
  (if registerSpace then (1 : BitVec 64) <<< 46 else 0) |||
  (if linearBurst then (1 : BitVec 64) <<< 45 else 0) |||
  (((halfWordAddress >>> 3) &&& 0x1FFFFFFF) <<< 16) |||
  (halfWordAddress &&& 0x7)

def unpackCa (ca : BitVec 64) : CaFields :=
  { isRead := ((ca >>> 47) &&& 1) != 0
    registerSpace := ((ca >>> 46) &&& 1) != 0
    linearBurst := ((ca >>> 45) &&& 1) != 0
    halfWordAddress := (((ca >>> 16) &&& 0x1FFFFFFF) <<< 3) ||| (ca &&& 0x7) }

theorem packCa_isRead (isRead regSpace linearBurst : Bool) (hwAddr : BitVec 64) :
    (unpackCa (packCa isRead regSpace linearBurst hwAddr)).isRead = isRead := by
  unfold unpackCa packCa
  cases isRead <;> simp <;> bv_decide

theorem packCa_regSpace (isRead regSpace linearBurst : Bool) (hwAddr : BitVec 64) :
    (unpackCa (packCa isRead regSpace linearBurst hwAddr)).registerSpace = regSpace := by
  unfold unpackCa packCa
  cases regSpace <;> simp <;> bv_decide

theorem packCa_linearBurst (isRead regSpace linearBurst : Bool) (hwAddr : BitVec 64) :
    (unpackCa (packCa isRead regSpace linearBurst hwAddr)).linearBurst = linearBurst := by
  unfold unpackCa packCa
  cases linearBurst <;> simp <;> bv_decide

theorem packCa_hwAddr (isRead regSpace linearBurst : Bool) (hwAddr : BitVec 64)
    (h : hwAddr < (1 <<< 32)) :
    (unpackCa (packCa isRead regSpace linearBurst hwAddr)).halfWordAddress = hwAddr := by
  unfold unpackCa packCa
  simp only []
  bv_decide

theorem unpack_pack_roundtrip (isRead regSpace linearBurst : Bool) (hwAddr : BitVec 64)
    (h : hwAddr < (1 <<< 32)) :
    unpackCa (packCa isRead regSpace linearBurst hwAddr) =
      { isRead := isRead, registerSpace := regSpace, linearBurst := linearBurst, halfWordAddress := hwAddr } := by
  have h1 := packCa_isRead isRead regSpace linearBurst hwAddr
  have h2 := packCa_regSpace isRead regSpace linearBurst hwAddr
  have h3 := packCa_linearBurst isRead regSpace linearBurst hwAddr
  have h4 := packCa_hwAddr isRead regSpace linearBurst hwAddr h
  cases hU : unpackCa (packCa isRead regSpace linearBurst hwAddr)
  simp [hU] at h1 h2 h3 h4
  simp [h1, h2, h3, h4]

theorem pack_reserved_bits_zero (isRead regSpace linearBurst : Bool) (hwAddr : BitVec 64) :
    let ca := packCa isRead regSpace linearBurst hwAddr
    (ca >>> 48) = 0 ∧ (ca &&& 0x000000000000FFF8) = 0 := by
  unfold packCa
  simp only []
  bv_decide

end SharpTestBenchFormal.HyperBusCa
