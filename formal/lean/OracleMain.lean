import SharpTestBenchFormal

open SharpTestBenchFormal

private def parseBool01 (s : String) : Bool :=
  s == "1" || s == "true"

private def parseBits (s : String) : List Bool :=
  s.toList.filterMap fun c =>
    if c == '1' then some true
    else if c == '0' then some false
    else none

private def formatBits (bs : List Bool) : String :=
  String.ofList (bs.map fun b => if b then '1' else '0')

private def hexVal (c : Char) : Nat :=
  if '0' ≤ c ∧ c ≤ '9' then c.toNat - '0'.toNat
  else if 'a' ≤ c ∧ c ≤ 'f' then c.toNat - 'a'.toNat + 10
  else if 'A' ≤ c ∧ c ≤ 'F' then c.toNat - 'A'.toNat + 10
  else 0

private def parseHexBytes (s : String) : List (BitVec 8) :=
  let cs := s.toList
  let rec go : List Char → List (BitVec 8)
    | a :: b :: rest => BitVec.ofNat 8 (hexVal a * 16 + hexVal b) :: go rest
    | _ => []
  go cs

private def hexChar (n : Nat) : Char :=
  if n < 10 then Char.ofNat ('0'.toNat + n)
  else Char.ofNat ('A'.toNat + (n - 10))

private def formatHexBytes (bs : List (BitVec 8)) : String :=
  String.ofList (bs.flatMap fun b => [hexChar (b.toNat / 16), hexChar (b.toNat % 16)])

private def parseRegions (spec : String) : List AddressSpace.RegionSpec :=
  if spec.isEmpty then []
  else
    (spec.splitOn ";").filterMap fun item =>
      match item.splitOn ":" with
      | [b, sz, hasOff, off] =>
        some { baseAddr := b.toNat!, size := sz.toNat!, hasOffset := parseBool01 hasOff, offset := off.toNat! }
      | _ => none

private def runPoolOps (poolSize : Nat) (opsStr : String) : String :=
  let ops := if opsStr.isEmpty then [] else opsStr.splitOn ";"
  let initFree : List AddressSpace.Block := [{ start := 0, size := poolSize }]
  let initAlloc : List AddressSpace.Block := []
  let (_, _, results) := ops.foldl (fun (acc : List AddressSpace.Block × List AddressSpace.Block × List String) op =>
    let (free, alloc, out) := acc
    if op.startsWith "A" then
      let sz := (op.drop 1).toString.toNat!
      match AddressSpace.poolAlloc poolSize free alloc sz with
      | none => (free, alloc, out ++ ["0:0:0"])
      | some (s, aSz, nf, na) => (nf, na, out ++ [s!"1:{s}:{aSz}"])
    else if op.startsWith "F" then
      match ((op.drop 1).toString).splitOn ":" with
      | [sStr, szStr] =>
        match AddressSpace.poolFree free alloc sStr.toNat! szStr.toNat! with
        | none => (free, alloc, out ++ ["0"])
        | some (nf, na) => (nf, na, out ++ ["1"])
      | _ => (free, alloc, out ++ ["0"])
    else acc) (initFree, initAlloc, [])
  String.intercalate ";" results

private def trimStr (s : String) : String :=
  s.trimAscii.toString

private def parseBridgePorts (spec : String) : List Pcie.BridgePort :=
  if spec.isEmpty then []
  else
    (spec.splitOn ";").zipIdx.filterMap fun (item, idx) =>
      match item.splitOn ":" with
      | [sec, sub, peer] =>
        some { portId := idx, secBus := sec.toNat!, subBus := sub.toNat!, hasPeer := parseBool01 peer }
      | _ => none

private def computeEcrc32Dwords (dwords : List (BitVec 32)) : BitVec 32 :=
  let rec feedBytes (crc : BitVec 32) (dw : BitVec 32) : BitVec 32 :=
    let c0 := Pcie.crc32ByteTable crc ((dw &&& 0xFF).truncate 8)
    let c1 := Pcie.crc32ByteTable c0 (((dw >>> 8) &&& 0xFF).truncate 8)
    let c2 := Pcie.crc32ByteTable c1 (((dw >>> 16) &&& 0xFF).truncate 8)
    Pcie.crc32ByteTable c2 (((dw >>> 24) &&& 0xFF).truncate 8)
  let rec go (idx : Nat) (crc : BitVec 32) : List (BitVec 32) → BitVec 32
    | [] => ~~~crc
    | dw :: rest =>
      let dw' := if idx == 0 then dw ||| ((1 : BitVec 32) <<< 23) ||| ((1 : BitVec 32) <<< 14) else dw
      go (idx + 1) (feedBytes crc dw') rest
  go 0 0xFFFFFFFF dwords

private def evalCommand (line : String) : String :=
  let parts := (trimStr line).splitOn " "
  match parts with
  | ["addr_window", b, sz, off] =>
    toString (AddressSpace.windowTranslate b.toNat! sz.toNat! off.toNat!)
  | ["addr_split", addr, len, spec] =>
    match AddressSpace.planSlices (parseRegions spec) addr.toNat! len.toNat! with
    | none => "ERR"
    | some steps =>
      let strs := steps.map fun (s : AddressSpace.SliceStep) => s!"{s.regionIdx}:{s.targetAddr}:{s.bufOffset}:{s.length}"
      "OK " ++ String.intercalate ";" strs
  | ["pool_sim", psz, ops] =>
    runPoolOps psz.toNat! ops
  | ["jtag_next", s, tms] =>
    let st : Fin 16 := ⟨s.toNat! % 16, Nat.mod_lt _ (by decide)⟩
    toString (JtagTap.nextState st (parseBool01 tms)).val
  | ["jtag_path", f, t] =>
    let fs : Fin 16 := ⟨f.toNat! % 16, Nat.mod_lt _ (by decide)⟩
    let ts : Fin 16 := ⟨t.toNat! % 16, Nat.mod_lt _ (by decide)⟩
    formatBits (JtagTap.shortestPath fs ts)
  | ["hyperbus_pack", r, reg, lin, hw] =>
    let res := HyperBusCa.packCa (parseBool01 r) (parseBool01 reg) (parseBool01 lin) (BitVec.ofNat 64 hw.toNat!)
    toString res.toNat
  | ["hyperbus_unpack", ca] =>
    let f := HyperBusCa.unpackCa (BitVec.ofNat 64 ca.toNat!)
    let b2s (b : Bool) := if b then "1" else "0"
    s!"{b2s f.isRead} {b2s f.registerSpace} {b2s f.linearBurst} {f.halfWordAddress.toNat}"
  | ["axi4_beat", s, idx, cnt, sz, b] =>
    let burst := match b.toNat! with | 0 => Axi4.BurstType.fixed | 1 => Axi4.BurstType.incr | _ => Axi4.BurstType.wrap
    toString (Axi4.computeBeatAddress s.toNat! idx.toNat! cnt.toNat! sz.toNat! burst)
  | ["axi4_4kb", s, cnt, sz] =>
    if Axi4.crosses4KbBoundary s.toNat! cnt.toNat! sz.toNat! then "1" else "0"
  | ["axi4_lanes", addr, sz, busB] =>
    let (s, e) := Axi4.narrowLaneRange addr.toNat! sz.toNat! busB.toNat!
    s!"{s} {e}"
  | ["pcie_dw0", fmt, tc, attr, td, ep, atF, len] =>
    let dw0 := Pcie.packDw0 (BitVec.ofNat 8 fmt.toNat!) (BitVec.ofNat 3 tc.toNat!)
      (BitVec.ofNat 3 attr.toNat!) (parseBool01 td) (parseBool01 ep)
      (BitVec.ofNat 2 atF.toNat!) (BitVec.ofNat 10 len.toNat!)
    toString dw0.toNat
  | "pcie_ecrc" :: dwStrs =>
    let dws := dwStrs.map fun (s : String) => BitVec.ofNat 32 s.toNat!
    toString (computeEcrc32Dwords dws).toNat
  | ["pcie_split", sAddr, tot, mps] =>
    let chunks := Pcie.splitPayload sAddr.toNat! tot.toNat! mps.toNat!
    String.intercalate ";" (chunks.map fun (c : Pcie.PayloadChunk) => s!"{c.addr}:{c.offset}:{c.length}")
  | ["pcie_route_cfg", bus, dev, spec] =>
    match Pcie.routeCfgDownstream (parseBridgePorts spec) bus.toNat! dev.toNat! with
    | .ur => "UR"
    | .serveLocal idx => s!"LOCAL:{idx}"
    | .forwardType0 pid => s!"T0:{pid}"
    | .forwardType1 pid => s!"T1:{pid}"
  | ["pcie_bridge_win", mb, ml, ib, il, ihb, ihl] =>
    let mBase := Pcie.decodeMemBase1Mb (BitVec.ofNat 16 mb.toNat!)
    let mLim := Pcie.decodeMemLimit1Mb (BitVec.ofNat 16 ml.toNat!)
    let iBase := Pcie.decodeIoBase4Kb (BitVec.ofNat 8 ib.toNat!) (BitVec.ofNat 16 ihb.toNat!)
    let iLim := Pcie.decodeIoLimit4Kb (BitVec.ofNat 8 il.toNat!) (BitVec.ofNat 16 ihl.toNat!)
    s!"{mBase.toNat} {mLim.toNat} {iBase.toNat} {iLim.toNat}"
  | "xgmii_dic" :: initDic :: nomIfg :: lenStrs =>
    let lens := lenStrs.map String.toNat!
    let (fd, tot) := XgmiiDic.runDic initDic.toNat! nomIfg.toNat! lens
    s!"{fd} {tot}"
  | ["can_stuff", bits] =>
    formatBits (Can.bitStuff (parseBits bits))
  | ["can_destuff", bits] =>
    match Can.bitDestuff (parseBits bits) with
    | none => "ERR"
    | some out => "OK " ++ formatBits out
  | ["can_crc15", bits] =>
    toString (Can.computeCrc15 (parseBits bits)).toNat
  | ["can_fdcrc", use21, bits] =>
    toString (Can.computeFdCrc (parseBits bits) (parseBool01 use21)).toNat
  | ["usb_crc5", tok] =>
    toString (Usb.computeCrc5 (BitVec.ofNat 11 tok.toNat!)).toNat
  | ["usb_crc16", hex] =>
    toString (Usb.computeCrc16 (parseHexBytes hex)).toNat
  | ["usb_nrzi_enc", hex] =>
    formatBits (Usb.encodeNrziBytes (parseHexBytes hex))
  | ["usb_nrzi_dec", bits] =>
    match Usb.decodeNrziBytes (parseBits bits) with
    | none => "ERR"
    | some bs => "OK " ++ formatHexBytes bs
  | ["tlc_probe", curStr, capStr] =>
    let parsePerm (n : Nat) : TileLinkC.Perm :=
      match n with | 0 => .tip | 1 => .branch | _ => .nothing
    toString (TileLinkC.computeProbeShrink (parsePerm curStr.toNat!) (parsePerm capStr.toNat!))
  | _ => "ERR_CMD"

partial def repl (stdin stdout : IO.FS.Stream) : IO Unit := do
  let line ← stdin.getLine
  if line.isEmpty then return ()
  let trimmed := trimStr line
  if !trimmed.isEmpty then
    stdout.putStrLn (evalCommand trimmed)
    stdout.flush
  repl stdin stdout

def main : IO Unit := do
  let stdin ← IO.getStdin
  let stdout ← IO.getStdout
  repl stdin stdout
