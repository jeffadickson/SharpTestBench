module PcieCore {
  newtype u64 = x: int | 0 <= x < 0x1_0000_0000_0000_0000
  newtype u32 = x: int | 0 <= x < 0x1_0000_0000
  newtype i32 = x: int | -0x8000_0000 <= x < 0x8000_0000

  const U64_LIMIT: int := 0x1_0000_0000_0000_0000

  // 1. 3DW & 4DW TLP Header Pack / Unpack

  function PackDw0(fmtType: bv32, tc: bv32, attr: bv32, td: bool, ep: bool, atField: bv32, lenField: bv32): bv32
  {
    var attr2: bv32 := if (attr & 0x4) != 0 then (1 as bv32) << 18 else 0;
    var attr10: bv32 := (attr & 0x3) << 12;
    ((fmtType & 0xFF) << 24) |
    ((tc & 0x7) << 20) |
    attr2 |
    (if td then (1 as bv32) << 15 else 0) |
    (if ep then (1 as bv32) << 14 else 0) |
    attr10 |
    ((atField & 0x3) << 10) |
    (lenField & 0x3FF)
  }

  function UnpackFmtType(dw0: bv32): bv32 { (dw0 >> 24) & 0xFF }
  function UnpackTc(dw0: bv32): bv32 { (dw0 >> 20) & 0x7 }
  function UnpackAttr(dw0: bv32): bv32 { ((dw0 >> 12) & 0x3) | (((dw0 >> 18) & 0x1) << 2) }
  function UnpackTd(dw0: bv32): bool { ((dw0 >> 15) & 1) != 0 }
  function UnpackEp(dw0: bv32): bool { ((dw0 >> 14) & 1) != 0 }
  function UnpackAt(dw0: bv32): bv32 { (dw0 >> 10) & 0x3 }
  function UnpackLen(dw0: bv32): bv32 { dw0 & 0x3FF }

  lemma Dw0RoundTrip(fmtType: bv32, tc: bv32, attr: bv32, td: bool, ep: bool, atField: bv32, lenField: bv32)
    requires (fmtType & 0xFF) == fmtType
    requires (tc & 0x7) == tc
    requires (attr & 0x7) == attr
    requires (atField & 0x3) == atField
    requires (lenField & 0x3FF) == lenField
    ensures var dw0 := PackDw0(fmtType, tc, attr, td, ep, atField, lenField);
      UnpackFmtType(dw0) == fmtType &&
      UnpackTc(dw0) == tc &&
      UnpackAttr(dw0) == attr &&
      UnpackTd(dw0) == td &&
      UnpackEp(dw0) == ep &&
      UnpackAt(dw0) == atField &&
      UnpackLen(dw0) == lenField
  {
    var dw0 := PackDw0(fmtType, tc, attr, td, ep, atField, lenField);
    assert UnpackFmtType(dw0) == fmtType;
    assert UnpackTc(dw0) == tc;
    assert UnpackAttr(dw0) == attr;
    assert UnpackTd(dw0) == td;
    assert UnpackEp(dw0) == ep;
    assert UnpackAt(dw0) == atField;
    assert UnpackLen(dw0) == lenField;
  }

  function PackMem3Dw1(reqId: bv32, tag: bv32, lastBe: bv32, firstBe: bv32): bv32
  {
    ((reqId & 0xFFFF) << 16) | ((tag & 0xFF) << 8) | ((lastBe & 0xF) << 4) | (firstBe & 0xF)
  }

  function PackMem3Dw2(addr: bv32): bv32 { addr & 0xFFFF_FFFC }
  function PackMem4Dw2(addr: bv64): bv32 { ((addr >> 32) & 0xFFFF_FFFF) as bv32 }
  function PackMem4Dw3(addr: bv64, atField: bv32): bv32 { ((addr & 0xFFFF_FFFC) as bv32) | (atField & 0x3) }
  function PackCfgDw2(cplId: bv32, regNum: bv32): bv32 { ((cplId & 0xFFFF) << 16) | ((regNum & 0x3FF) << 2) }
  function PackCplDw1(cplId: bv32, status: bv32, bc: bv32): bv32 { ((cplId & 0xFFFF) << 16) | ((status & 0x7) << 13) | (bc & 0xFFF) }
  function PackCplDw2(reqId: bv32, tag: bv32, lowerAddr: bv32): bv32 { ((reqId & 0xFFFF) << 16) | ((tag & 0xFF) << 8) | (lowerAddr & 0x7F) }
  function PackMsgDw1(reqId: bv32, tag: bv32, msgCode: bv32): bv32 { ((reqId & 0xFFFF) << 16) | ((tag & 0xFF) << 8) | (msgCode & 0xFF) }
  function PackMsgDw2(msgData: bv64): bv32 { ((msgData >> 32) & 0xFFFF_FFFF) as bv32 }
  function PackMsgDw3(msgData: bv64): bv32 { (msgData & 0xFFFF_FFFF) as bv32 }

  lemma Mem3DwRoundTrip(reqId: bv32, tag: bv32, lastBe: bv32, firstBe: bv32, addr: bv32)
    requires (reqId & 0xFFFF) == reqId
    requires (tag & 0xFF) == tag
    requires (lastBe & 0xF) == lastBe
    requires (firstBe & 0xF) == firstBe
    requires (addr & 0x3) == 0
    ensures var dw1 := PackMem3Dw1(reqId, tag, lastBe, firstBe);
      var dw2 := PackMem3Dw2(addr);
      ((dw1 >> 16) & 0xFFFF) == reqId &&
      ((dw1 >> 8) & 0xFF) == tag &&
      ((dw1 >> 4) & 0xF) == lastBe &&
      (dw1 & 0xF) == firstBe &&
      (dw2 & 0xFFFF_FFFC) == addr
  {
  }

  lemma Mem4DwRoundTrip(addr: bv64, atField: bv32)
    requires (addr & 0x3) == 0
    requires (atField & 0x3) == atField
    ensures var dw2 := PackMem4Dw2(addr);
      var dw3 := PackMem4Dw3(addr, atField);
      (((dw2 as bv64) << 32) | ((dw3 as bv64) & 0xFFFF_FFFC)) == addr
  {
  }

  lemma CfgRoundTrip(reqId: bv32, cplId: bv32, tag: bv32, lastBe: bv32, firstBe: bv32, regNum: bv32)
    requires (reqId & 0xFFFF) == reqId && (cplId & 0xFFFF) == cplId
    requires (tag & 0xFF) == tag && (lastBe & 0xF) == lastBe && (firstBe & 0xF) == firstBe
    requires (regNum & 0x3FF) == regNum
    ensures var dw1 := PackMem3Dw1(reqId, tag, lastBe, firstBe);
      var dw2 := PackCfgDw2(cplId, regNum);
      ((dw1 >> 16) & 0xFFFF) == reqId && ((dw1 >> 8) & 0xFF) == tag &&
      ((dw1 >> 4) & 0xF) == lastBe && (dw1 & 0xF) == firstBe &&
      ((dw2 >> 16) & 0xFFFF) == cplId && ((dw2 >> 2) & 0x3FF) == regNum
  {
  }

  lemma CplRoundTrip(cplId: bv32, reqId: bv32, status: bv32, bc: bv32, tag: bv32, lowerAddr: bv32)
    requires (cplId & 0xFFFF) == cplId && (reqId & 0xFFFF) == reqId
    requires (status & 0x7) == status && (bc & 0xFFF) == bc
    requires (tag & 0xFF) == tag && (lowerAddr & 0x7F) == lowerAddr
    ensures var cpl1 := PackCplDw1(cplId, status, bc);
      var cpl2 := PackCplDw2(reqId, tag, lowerAddr);
      ((cpl1 >> 16) & 0xFFFF) == cplId && ((cpl1 >> 13) & 0x7) == status && (cpl1 & 0xFFF) == bc &&
      ((cpl2 >> 16) & 0xFFFF) == reqId && ((cpl2 >> 8) & 0xFF) == tag && (cpl2 & 0x7F) == lowerAddr
  {
  }

  lemma MsgRoundTrip(reqId: bv32, tag: bv32, msgCode: bv32, msgData: bv64)
    requires (reqId & 0xFFFF) == reqId && (tag & 0xFF) == tag && (msgCode & 0xFF) == msgCode
    ensures var msg1 := PackMsgDw1(reqId, tag, msgCode);
      var msg2 := PackMsgDw2(msgData);
      var msg3 := PackMsgDw3(msgData);
      ((msg1 >> 16) & 0xFFFF) == reqId && ((msg1 >> 8) & 0xFF) == tag && (msg1 & 0xFF) == msgCode &&
      (((msg2 as bv64) << 32) | (msg3 as bv64)) == msgData
  {
  }

  // 2. Byte-Enable and DW-Length Helpers

  function FirstByteOffset(firstBe: u32): i32
    ensures 0 <= FirstByteOffset(firstBe) < 4
  {
    if (firstBe % 2) != 0 then 0
    else if ((firstBe / 2) % 2) != 0 then 1
    else if ((firstBe / 4) % 2) != 0 then 2
    else if ((firstBe / 8) % 2) != 0 then 3
    else 0
  }

  function TrailingZeroPad(be: u32): i32
    ensures 0 <= TrailingZeroPad(be) <= 4
  {
    if ((be / 8) % 2) != 0 then 0
    else if ((be / 4) % 2) != 0 then 1
    else if ((be / 2) % 2) != 0 then 2
    else if (be % 2) != 0 then 3
    else 4
  }

  function ComputeByteCount(lengthDwords: i32, firstBe: u32, lastBe: u32): i32
    requires lengthDwords <= 1024
    ensures lengthDwords <= 0 ==> ComputeByteCount(lengthDwords, firstBe, lastBe) == 0
    ensures lengthDwords >= 1 ==> 0 <= ComputeByteCount(lengthDwords, firstBe, lastBe) <= lengthDwords * 4
  {
    if lengthDwords <= 0 then 0
    else if lengthDwords == 1 then
      if (firstBe % 16) == 0 then 1
      else
        var first := FirstByteOffset(firstBe);
        var last := 3 - TrailingZeroPad(firstBe);
        if last >= first then last - first + 1 else 0
    else
      var startPad := if (firstBe % 16) == 0 then 4 else FirstByteOffset(firstBe);
      var endPad := TrailingZeroPad(lastBe);
      var raw := lengthDwords * 4 - startPad - endPad;
      if raw >= 0 then raw else 0
  }

  // 3. Payload & Completion Splitting (MPS & 4KB Boundary)

  datatype PayloadChunk = PayloadChunk(addr: u64, offset: i32, length: i32)

  ghost predicate ValidPayloadSplit(startAddr: u64, totalBytes: i32, mpsBytes: i32, chunks: seq<PayloadChunk>)
  {
    (totalBytes == 0 ==> |chunks| == 0) &&
    (totalBytes > 0 ==> (|chunks| > 0 &&
      chunks[0].offset == 0 &&
      (chunks[|chunks|-1].offset as int) + (chunks[|chunks|-1].length as int) == totalBytes as int &&
      (forall k: int :: 0 <= k < |chunks| ==>
        1 <= chunks[k].length <= mpsBytes &&
        chunks[k].addr as int == (startAddr as int) + (chunks[k].offset as int) &&
        (chunks[k].addr as int) / 4096 == ((chunks[k].addr as int) + (chunks[k].length as int) - 1) / 4096) &&
      (forall k: int :: 0 <= k < |chunks| - 1 ==>
        (chunks[k].offset as int) + (chunks[k].length as int) == chunks[k+1].offset as int)))
  }

  method SplitPayload(startAddr: u64, totalBytes: i32, mpsBytes: i32) returns (chunks: seq<PayloadChunk>)
    requires 0 <= totalBytes
    requires mpsBytes >= 1
    requires (startAddr as int) + (totalBytes as int) <= U64_LIMIT
    ensures ValidPayloadSplit(startAddr, totalBytes, mpsBytes, chunks)
  {
    chunks := [];
    if totalBytes == 0 {
      return;
    }
    var curAddr := startAddr;
    var off: i32 := 0;
    var rem := totalBytes;
    while rem > 0
      invariant 0 <= off <= totalBytes
      invariant rem == totalBytes - off
      invariant rem > 0 ==> (curAddr as int) == (startAddr as int) + (off as int)
      invariant rem > 0 ==> (curAddr as int) + (rem as int) <= U64_LIMIT
      invariant off == 0 ==> |chunks| == 0
      invariant off > 0 ==> (|chunks| > 0 &&
        chunks[0].offset == 0 &&
        (chunks[|chunks|-1].offset as int) + (chunks[|chunks|-1].length as int) == off as int &&
        (forall k: int :: 0 <= k < |chunks| ==>
          1 <= chunks[k].length <= mpsBytes &&
          chunks[k].addr as int == (startAddr as int) + (chunks[k].offset as int) &&
          (chunks[k].addr as int) / 4096 == ((chunks[k].addr as int) + (chunks[k].length as int) - 1) / 4096) &&
        (forall k: int :: 0 <= k < |chunks| - 1 ==>
          (chunks[k].offset as int) + (chunks[k].length as int) == chunks[k+1].offset as int))
      decreases rem as int
    {
      var bytesTo4Kb: i32 := (4096 - (curAddr % 4096)) as i32;
      var maxAllowed := if rem < mpsBytes then rem else mpsBytes;
      var chunk := if maxAllowed < bytesTo4Kb then maxAllowed else bytesTo4Kb;

      assert (curAddr as int) / 4096 == ((curAddr as int) + (chunk as int) - 1) / 4096 by {
        Same4KbPageLemma(curAddr as int, chunk as int);
      }

      chunks := chunks + [PayloadChunk(curAddr, off, chunk)];
      off := off + chunk;
      rem := rem - chunk;
      if rem > 0 {
        curAddr := curAddr + (chunk as u64);
      }
    }
  }

  lemma Same4KbPageLemma(addr: int, len: int)
    requires addr >= 0 && len >= 1
    requires len <= 4096 - (addr % 4096)
    ensures addr / 4096 == (addr + len - 1) / 4096
  {
    var p := addr / 4096;
    assert addr == p * 4096 + (addr % 4096);
    assert p * 4096 <= addr + len - 1 < (p + 1) * 4096;
  }

  datatype CplChunk = CplChunk(dwOffset: i32, takeDw: i32, remBytes: i32, lowerAddr: u32)

  method ComputeCplTakeDw(maxAllowed: i32, dwsToFirstRcb: i32, rcbDw: i32) returns (takeDw: i32)
    requires 1 <= maxAllowed <= 1024
    requires 0 <= dwsToFirstRcb <= rcbDw
    requires 1 <= rcbDw <= 1024
    ensures 1 <= takeDw <= maxAllowed
  {
    if dwsToFirstRcb == 0 || maxAllowed < dwsToFirstRcb {
      return maxAllowed;
    }
    var diff := maxAllowed - dwsToFirstRcb;
    var q := diff / rcbDw;
    assert q * rcbDw <= diff by {
      assert (diff / rcbDw) * rcbDw <= diff;
    }
    var extra := q * rcbDw + dwsToFirstRcb;
    takeDw := if extra < 1 then 1 else if extra > maxAllowed then maxAllowed else extra;
  }

  method SplitCompletionPlan(
    startAddr: u64,
    totalDwords: i32,
    firstByteOffset: i32,
    totalByteCount: i32,
    mpsBytes: i32,
    rcbBytes: i32) returns (chunks: seq<CplChunk>)
    requires 0 <= totalDwords <= 0x10_0000
    requires 0 <= firstByteOffset < 4
    requires 0 <= totalByteCount
    requires 4 <= mpsBytes <= 4096 && 4 <= rcbBytes <= 4096
    requires (startAddr as int) + (totalDwords as int) * 4 + 4 <= U64_LIMIT
    ensures |chunks| == 0 ==> totalDwords == 0
    ensures totalDwords > 0 ==> (|chunks| > 0 &&
      chunks[0].dwOffset == 0 &&
      (chunks[|chunks|-1].dwOffset as int) + (chunks[|chunks|-1].takeDw as int) == totalDwords as int)
    ensures forall k: int :: 0 <= k < |chunks| ==>
      1 <= chunks[k].takeDw <= mpsBytes / 4 &&
      0 <= chunks[k].dwOffset &&
      (chunks[k].dwOffset as int) + (chunks[k].takeDw as int) <= totalDwords as int &&
      chunks[k].remBytes >= 0
    ensures forall k: int :: 0 <= k < |chunks| - 1 ==>
      (chunks[k].dwOffset as int) + (chunks[k].takeDw as int) == chunks[k+1].dwOffset as int
  {
    chunks := [];
    if totalDwords == 0 {
      return;
    }
    var maxDw := mpsBytes / 4;
    var rcbDw := rcbBytes / 4;
    var dwPos: i32 := 0;
    var remBytes := totalByteCount;
    var curDw: u64 := startAddr / 4;

    while dwPos < totalDwords
      invariant 0 <= dwPos <= totalDwords
      invariant remBytes >= 0
      invariant (curDw as int) == ((startAddr as int) / 4) + (dwPos as int)
      invariant dwPos == 0 ==> |chunks| == 0
      invariant dwPos > 0 ==> (|chunks| > 0 &&
        chunks[0].dwOffset == 0 &&
        (chunks[|chunks|-1].dwOffset as int) + (chunks[|chunks|-1].takeDw as int) == dwPos as int)
      invariant forall k: int :: 0 <= k < |chunks| ==>
        1 <= chunks[k].takeDw <= maxDw &&
        0 <= chunks[k].dwOffset &&
        (chunks[k].dwOffset as int) + (chunks[k].takeDw as int) <= dwPos as int &&
        chunks[k].remBytes >= 0
      invariant forall k: int :: 0 <= k < |chunks| - 1 ==>
        (chunks[k].dwOffset as int) + (chunks[k].takeDw as int) == chunks[k+1].dwOffset as int
      decreases totalDwords - dwPos
    {
      var curDwOffsetInRcb: i32 := (curDw % (rcbDw as u64)) as i32;
      var dwsToFirstRcb := rcbDw - curDwOffsetInRcb;
      var remDw := totalDwords - dwPos;
      var maxAllowed := if maxDw < remDw then maxDw else remDw;
      var takeDw := ComputeCplTakeDw(maxAllowed, dwsToFirstRcb, rcbDw);

      var byteOffIn32 := ((curDw % 32) * 4) as u32;
      var lower := if dwPos == 0 then (byteOffIn32 + (firstByteOffset as u32)) % 128 else byteOffIn32;
      chunks := chunks + [CplChunk(dwPos, takeDw, remBytes, lower)];

      var bytesConsumed := if dwPos == 0 then takeDw * 4 - firstByteOffset else takeDw * 4;
      remBytes := if remBytes > bytesConsumed then remBytes - bytesConsumed else 0;
      dwPos := dwPos + takeDw;
      curDw := curDw + (takeDw as u64);
    }
  }

  // 4. ECRC IEEE 802.3 CRC-32

  function Crc32ByteStep(crc: bv32, octet: bv8): bv32
  {
    var c0 := crc ^ (octet as bv32);
    var c1 := if (c0 & 1) != 0 then (c0 >> 1) ^ 0xEDB8_8320 else c0 >> 1;
    var c2 := if (c1 & 1) != 0 then (c1 >> 1) ^ 0xEDB8_8320 else c1 >> 1;
    var c3 := if (c2 & 1) != 0 then (c2 >> 1) ^ 0xEDB8_8320 else c2 >> 1;
    var c4 := if (c3 & 1) != 0 then (c3 >> 1) ^ 0xEDB8_8320 else c3 >> 1;
    var c5 := if (c4 & 1) != 0 then (c4 >> 1) ^ 0xEDB8_8320 else c4 >> 1;
    var c6 := if (c5 & 1) != 0 then (c5 >> 1) ^ 0xEDB8_8320 else c5 >> 1;
    var c7 := if (c6 & 1) != 0 then (c6 >> 1) ^ 0xEDB8_8320 else c6 >> 1;
    if (c7 & 1) != 0 then (c7 >> 1) ^ 0xEDB8_8320 else c7 >> 1
  }

  method ComputeEcrc32(dwords: seq<bv32>) returns (crcOut: bv32)
  {
    var crc: bv32 := 0xFFFF_FFFF;
    var i := 0;
    while i < |dwords|
      invariant 0 <= i <= |dwords|
    {
      var dw := dwords[i];
      if i == 0 {
        dw := dw | ((1 as bv32) << 23) | ((1 as bv32) << 14);
      }
      crc := Crc32ByteStep(crc, (dw & 0xFF) as bv8);
      crc := Crc32ByteStep(crc, ((dw >> 8) & 0xFF) as bv8);
      crc := Crc32ByteStep(crc, ((dw >> 16) & 0xFF) as bv8);
      crc := Crc32ByteStep(crc, ((dw >> 24) & 0xFF) as bv8);
      i := i + 1;
    }
    return !crc;
  }

  lemma EcrcDw0VariantMaskIdempotent(dw0: bv32)
    ensures ((dw0 ^ ((1 as bv32) << 23) ^ ((1 as bv32) << 14)) | ((1 as bv32) << 23) | ((1 as bv32) << 14)) ==
      (dw0 | ((1 as bv32) << 23) | ((1 as bv32) << 14))
  {
  }

  // 5. PCIe Switch Routing & Bridge Windows

  datatype BridgePort = BridgePort(
    secBus: i32,
    subBus: i32,
    hasPeer: bool,
    ioEnabled: bool,
    memEnabled: bool,
    ioBase: u64,
    ioLimit: u64,
    memBase: u64,
    memLimit: u64,
    prefBase: u64,
    prefLimit: u64
  )

  // action: 0 = UR, 1 = forward downstream
  method RouteCfgFromUpstream(targetBus: i32, targetDev: i32, ports: seq<BridgePort>)
    returns (action: i32, portIdx: i32, fwdIsType0: bool)
    requires 0 <= targetBus <= 255 && 0 <= targetDev <= 31
    requires |ports| <= 0x7FFF_FFFF
    ensures action == 0 || action == 1
    ensures action == 1 ==> (0 <= portIdx as int < |ports| &&
      ports[portIdx].secBus != 0 &&
      ports[portIdx].secBus <= targetBus <= ports[portIdx].subBus &&
      ports[portIdx].hasPeer &&
      (fwdIsType0 <==> targetBus == ports[portIdx].secBus) &&
      (fwdIsType0 ==> targetDev == 0))
    ensures (forall k: int :: 0 <= k < |ports| ==> ports[k].secBus == 0) ==> action == 0
  {
    var i := 0;
    while i < |ports|
      invariant 0 <= i <= |ports|
    {
      var cfg := ports[i];
      if cfg.secBus != 0 && targetBus >= cfg.secBus && targetBus <= cfg.subBus && cfg.hasPeer {
        var isType0 := targetBus == cfg.secBus;
        if isType0 && targetDev != 0 {
          return 0, -1, false;
        }
        return 1, i as i32, isType0;
      }
      i := i + 1;
    }
    return 0, -1, false;
  }

  method RouteMemOrIo(addr: u64, isIo: bool, isMem: bool, excludeIdx: i32, ports: seq<BridgePort>)
    returns (portIdx: i32)
    requires |ports| <= 0x7FFF_FFFF
    ensures portIdx == -1 || (0 <= portIdx as int < |ports| && portIdx != excludeIdx && ports[portIdx].hasPeer)
  {
    var i := 0;
    while i < |ports|
      invariant 0 <= i <= |ports|
    {
      if i as i32 != excludeIdx && ports[i].hasPeer {
        var cfg := ports[i];
        var hit := false;
        if isIo && cfg.ioEnabled {
          hit := addr >= cfg.ioBase && addr <= cfg.ioLimit;
        } else if isMem && cfg.memEnabled {
          var mem32Hit := addr >= cfg.memBase && addr <= cfg.memLimit;
          var prefHit := cfg.prefBase <= cfg.prefLimit && addr >= cfg.prefBase && addr <= cfg.prefLimit;
          hit := mem32Hit || prefHit;
        }
        if hit {
          return i as i32;
        }
      }
      i := i + 1;
    }
    return -1;
  }

  function DecodeMemBase1Mb(reg16: bv16): bv32 { ((reg16 & 0xFFF0) as bv32) << 16 }
  function DecodeMemLimit1Mb(reg16: bv16): bv32 { (((reg16 & 0xFFF0) as bv32) << 16) | 0xF_FFFF }
  function DecodeIoBase4Kb(reg8: bv8, hi16: bv16): bv32 { (((reg8 & 0xF0) as bv32) << 8) | ((hi16 as bv32) << 16) }
  function DecodeIoLimit4Kb(reg8: bv8, hi16: bv16): bv32 { (((reg8 & 0xF0) as bv32) << 8) | ((hi16 as bv32) << 16) | 0xFFF }

  lemma BridgeWindowAlignmentLemma(reg16: bv16, reg8: bv8, hi16: bv16)
    ensures (DecodeMemBase1Mb(reg16) & 0xF_FFFF) == 0
    ensures (DecodeMemLimit1Mb(reg16) & 0xF_FFFF) == 0xF_FFFF
    ensures (DecodeIoBase4Kb(reg8, hi16) & 0xFFF) == 0
    ensures (DecodeIoLimit4Kb(reg8, hi16) & 0xFFF) == 0xFFF
  {
  }
}
