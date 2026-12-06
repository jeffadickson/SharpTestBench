import Std.Tactic.BVDecide

namespace SharpTestBenchFormal.Usb

-- 1. USB CRC-5 and CRC-16

def crc5Step (crc : BitVec 5) (bit : Bool) : BitVec 5 :=
  let inv := bit != ((crc &&& 0x10) != 0)
  let shifted := crc <<< 1
  if inv then shifted ^^^ 0x05 else shifted

def rev5 (x : BitVec 5) : BitVec 5 :=
  (((x >>> 4) &&& 1) <<< 0) |||
  (((x >>> 3) &&& 1) <<< 1) |||
  (((x >>> 2) &&& 1) <<< 2) |||
  (((x >>> 1) &&& 1) <<< 3) |||
  (((x >>> 0) &&& 1) <<< 4)

private def list11 : List Nat := [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10]
private def list16 : List Nat := [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15]
private def list8 : List Nat := [0, 1, 2, 3, 4, 5, 6, 7]

private theorem range11_eq : List.range 11 = list11 := rfl
private theorem range16_eq : List.range 16 = list16 := rfl
private theorem range8_eq : List.range 8 = list8 := rfl

def computeCrc5 (token11 : BitVec 11) : BitVec 5 :=
  let c := (List.range 11).foldl (fun acc i => crc5Step acc (((token11 >>> i) &&& 1) != 0)) 0x1F
  (rev5 c) ^^^ 0x1F

def crc5ResidualCheck (token11 : BitVec 11) : BitVec 5 :=
  let crc5 := computeCrc5 token11
  let word16 : BitVec 16 := token11.zeroExtend 16 ||| (crc5.zeroExtend 16 <<< 11)
  (List.range 16).foldl (fun acc i => crc5Step acc (((word16 >>> i) &&& 1) != 0)) 0x1F

theorem crc5_residual_constant (token11 : BitVec 11) :
    crc5ResidualCheck token11 = 0x0C := by
  unfold crc5ResidualCheck computeCrc5 rev5 crc5Step
  rw [range11_eq, range16_eq]
  simp only [list11, list16, List.foldl_cons, List.foldl_nil]
  bv_decide

def crc16Step (crc : BitVec 16) (bit : Bool) : BitVec 16 :=
  let xorFlag := bit != ((crc &&& 0x8000) != 0)
  let shifted := crc <<< 1
  if xorFlag then shifted ^^^ 0x8005 else shifted

def crc16ByteStep (crc : BitVec 16) (b : BitVec 8) : BitVec 16 :=
  (List.range 8).foldl (fun acc bit => crc16Step acc (((b >>> bit) &&& 1) != 0)) crc

def rev16 (x : BitVec 16) : BitVec 16 :=
  (List.range 16).foldl (fun acc i =>
    if ((x >>> (15 - i)) &&& 1) != 0 then acc ||| ((1 : BitVec 16) <<< i) else acc) 0

def rev16Direct (x : BitVec 16) : BitVec 16 :=
  (((x >>> 15) &&& 1) <<< 0) ||| (((x >>> 14) &&& 1) <<< 1) |||
  (((x >>> 13) &&& 1) <<< 2) ||| (((x >>> 12) &&& 1) <<< 3) |||
  (((x >>> 11) &&& 1) <<< 4) ||| (((x >>> 10) &&& 1) <<< 5) |||
  (((x >>> 9)  &&& 1) <<< 6) ||| (((x >>> 8)  &&& 1) <<< 7) |||
  (((x >>> 7)  &&& 1) <<< 8) ||| (((x >>> 6)  &&& 1) <<< 9) |||
  (((x >>> 5)  &&& 1) <<< 10) ||| (((x >>> 4)  &&& 1) <<< 11) |||
  (((x >>> 3)  &&& 1) <<< 12) ||| (((x >>> 2)  &&& 1) <<< 13) |||
  (((x >>> 1)  &&& 1) <<< 14) ||| (((x >>> 0)  &&& 1) <<< 15)

theorem rev16_involutive (x : BitVec 16) :
    rev16Direct (rev16Direct x) = x := by
  unfold rev16Direct
  bv_decide

theorem rev16_eq_direct (x : BitVec 16) :
    rev16 x = rev16Direct x := by
  unfold rev16 rev16Direct
  rw [range16_eq]
  simp only [list16, List.foldl_cons, List.foldl_nil]
  bv_decide

def computeCrc16 (data : List (BitVec 8)) : BitVec 16 :=
  let c := data.foldl crc16ByteStep 0xFFFF
  (rev16Direct c) ^^^ 0xFFFF

-- 2. USB 6-ones Bit-Stuffing and NRZI Encode/Decode Round-Trip

def usbBitStuffAux (bits : List Bool) (ones : Nat) : List Bool :=
  match bits with
  | [] => []
  | b :: rest =>
    if b then
      let ones' := ones + 1
      if ones' == 6 then
        true :: false :: usbBitStuffAux rest 0
      else
        true :: usbBitStuffAux rest ones'
    else
      false :: usbBitStuffAux rest 0

def usbBitStuff (bits : List Bool) : List Bool :=
  usbBitStuffAux bits 0

def usbBitUnstuffAux (stuffed : List Bool) (ones : Nat) : Option (List Bool) :=
  match stuffed with
  | [] => some []
  | b :: rest =>
    if b then
      let ones' := ones + 1
      if ones' == 6 then
        match rest with
        | [] => none
        | s :: tail =>
          if !s then
            match usbBitUnstuffAux tail 0 with
            | none => none
            | some out => some (true :: out)
          else
            none
      else
        match usbBitUnstuffAux rest ones' with
        | none => none
        | some out => some (true :: out)
    else
      match usbBitUnstuffAux rest 0 with
      | none => none
      | some out => some (false :: out)

def usbBitUnstuff (stuffed : List Bool) : Option (List Bool) :=
  usbBitUnstuffAux stuffed 0

theorem usbBitUnstuffAux_usbBitStuffAux (bits : List Bool) (ones : Nat) (hOnes : ones ≤ 5) :
    usbBitUnstuffAux (usbBitStuffAux bits ones) ones = some bits := by
  induction bits generalizing ones with
  | nil => simp [usbBitStuffAux, usbBitUnstuffAux]
  | cons b rest ih =>
    cases b
    · unfold usbBitStuffAux usbBitUnstuffAux
      simp only [Bool.false_eq_true, ↓reduceIte]
      rw [ih 0 (by omega)]
    · by_cases hSix : ones + 1 = 6
      · have hSixB : (ones + 1 == 6) = true := by simp [hSix]
        have hSt : usbBitStuffAux (true :: rest) ones = true :: false :: usbBitStuffAux rest 0 := by
          simp [usbBitStuffAux, hSixB]
        rw [hSt]
        unfold usbBitUnstuffAux
        simp only [↓reduceIte, hSixB, Bool.not_false]
        rw [ih 0 (by omega)]
      · have hNe6 : (ones + 1 == 6) = false := beq_false_of_ne hSix
        have hSt : usbBitStuffAux (true :: rest) ones = true :: usbBitStuffAux rest (ones + 1) := by
          simp [usbBitStuffAux, hNe6]
        rw [hSt]
        unfold usbBitUnstuffAux
        simp only [↓reduceIte, hNe6, Bool.false_eq_true]
        rw [ih (ones + 1) (by omega)]

theorem usb_unstuff_stuff_roundtrip (bits : List Bool) :
    usbBitUnstuff (usbBitStuff bits) = some bits :=
  usbBitUnstuffAux_usbBitStuffAux bits 0 (by omega)

def nrziEncodeAux (bits : List Bool) (state : Bool) : List Bool :=
  match bits with
  | [] => []
  | b :: rest =>
    let state' := if !b then !state else state
    state' :: nrziEncodeAux rest state'

def nrziDecodeAux (levels : List Bool) (prev : Bool) : List Bool :=
  match levels with
  | [] => []
  | lvl :: rest =>
    let bit := (lvl == prev)
    bit :: nrziDecodeAux rest lvl

theorem nrzi_decode_encode_bits (bits : List Bool) (state : Bool) :
    nrziDecodeAux (nrziEncodeAux bits state) state = bits := by
  induction bits generalizing state with
  | nil => rfl
  | cons b rest ih =>
    cases b
    · simp [nrziEncodeAux, nrziDecodeAux, ih (!state)]
    · simp [nrziEncodeAux, nrziDecodeAux, ih state]

def byteToBitsLsb (b : BitVec 8) : List Bool :=
  (List.range 8).map (fun i => ((b >>> i) &&& 1) != 0)

def bitsToByteLsb (bits : List Bool) : BitVec 8 :=
  (List.range 8).foldl (fun acc i =>
    if bits.getD i false then acc ||| ((1 : BitVec 8) <<< i) else acc) 0

theorem bitsToByte_byteToBits (b : BitVec 8) :
    bitsToByteLsb (byteToBitsLsb b) = b := by
  unfold bitsToByteLsb byteToBitsLsb
  rw [range8_eq]
  simp only [list8, List.map_cons, List.map_nil, List.foldl_cons, List.foldl_nil, List.getD, List.getElem?_cons_zero, List.getElem?_cons_succ, Option.getD_some]
  bv_decide

def bytesToBitsLsb (bytes : List (BitVec 8)) : List Bool :=
  bytes.flatMap byteToBitsLsb

def splitChunks8 : List Bool → Option (List (BitVec 8))
  | [] => some []
  | b0 :: b1 :: b2 :: b3 :: b4 :: b5 :: b6 :: b7 :: rest =>
    match splitChunks8 rest with
    | none => none
    | some bs => some (bitsToByteLsb [b0, b1, b2, b3, b4, b5, b6, b7] :: bs)
  | _ => none

theorem splitChunks8_byteToBits_append (b : BitVec 8) (tail : List Bool) :
    splitChunks8 (byteToBitsLsb b ++ tail) = (splitChunks8 tail).map (b :: ·) := by
  have hLen : byteToBitsLsb b =
      [ ((b >>> 0) &&& 1) != 0, ((b >>> 1) &&& 1) != 0,
        ((b >>> 2) &&& 1) != 0, ((b >>> 3) &&& 1) != 0,
        ((b >>> 4) &&& 1) != 0, ((b >>> 5) &&& 1) != 0,
        ((b >>> 6) &&& 1) != 0, ((b >>> 7) &&& 1) != 0 ] := by
    unfold byteToBitsLsb; rw [range8_eq]; simp [list8]
  rw [hLen]
  simp only [List.cons_append, List.nil_append, splitChunks8]
  have hDec : bitsToByteLsb
      [ ((b >>> 0) &&& 1) != 0, ((b >>> 1) &&& 1) != 0,
        ((b >>> 2) &&& 1) != 0, ((b >>> 3) &&& 1) != 0,
        ((b >>> 4) &&& 1) != 0, ((b >>> 5) &&& 1) != 0,
        ((b >>> 6) &&& 1) != 0, ((b >>> 7) &&& 1) != 0 ] = b := by
    rw [← hLen]
    exact bitsToByte_byteToBits b
  rw [hDec]
  cases splitChunks8 tail <;> rfl

theorem splitChunks8_bytesToBitsLsb (bytes : List (BitVec 8)) :
    splitChunks8 (bytesToBitsLsb bytes) = some bytes := by
  induction bytes with
  | nil => rfl
  | cons b bs ih =>
    simp only [bytesToBitsLsb, List.flatMap_cons]
    rw [splitChunks8_byteToBits_append]
    change (splitChunks8 (bytesToBitsLsb bs)).map (b :: ·) = some (b :: bs)
    rw [ih]
    rfl

def encodeNrziBytes (bytes : List (BitVec 8)) : List Bool :=
  nrziEncodeAux (usbBitStuff (bytesToBitsLsb bytes)) true

def decodeNrziBytes (levels : List Bool) : Option (List (BitVec 8)) :=
  match usbBitUnstuff (nrziDecodeAux levels true) with
  | none => none
  | some bits => splitChunks8 bits

theorem decode_encode_nrzi_bytes_roundtrip (bytes : List (BitVec 8)) :
    decodeNrziBytes (encodeNrziBytes bytes) = some bytes := by
  unfold decodeNrziBytes encodeNrziBytes
  rw [nrzi_decode_encode_bits]
  rw [usb_unstuff_stuff_roundtrip]
  exact splitChunks8_bytesToBitsLsb bytes

end SharpTestBenchFormal.Usb
