module Axi4Core {
  newtype u64 = x: int | 0 <= x < 0x1_0000_0000_0000_0000
  newtype i32 = x: int | -0x8000_0000 <= x < 0x8000_0000

  const U64_LIMIT: int := 0x1_0000_0000_0000_0000

  function {:opaque} Pow2U64(k: i32): u64
    requires 0 <= k <= 12
    ensures 1 <= Pow2U64(k) as int <= 4096
    ensures k <= 9 ==> Pow2U64(k) as int <= 512
    ensures k <= 7 ==> Pow2U64(k) as int <= 128
  {
    if k == 0 then 1
    else if k == 1 then 2
    else if k == 2 then 4
    else if k == 3 then 8
    else if k == 4 then 16
    else if k == 5 then 32
    else if k == 6 then 64
    else if k == 7 then 128
    else if k == 8 then 256
    else if k == 9 then 512
    else if k == 10 then 1024
    else if k == 11 then 2048
    else 4096
  }

  lemma DivMulBounds(a: int, b: int)
    requires a >= 0 && b >= 1
    ensures (a / b) * b <= a < (a / b) * b + b
    ensures a - (a % b) == (a / b) * b
  {
  }

  lemma WrapMulDiv(start: int, beatBytes: int, beatCount: int)
    requires start >= 0 && beatBytes >= 1 && beatCount >= 1
    ensures var wrapBytes := beatCount * beatBytes;
      (start / wrapBytes) * wrapBytes <= (start / beatBytes) * beatBytes <= start < (start / wrapBytes) * wrapBytes + wrapBytes
  {
    var wrapBytes := beatCount * beatBytes;
    var q := start / wrapBytes;
    assert q * wrapBytes == (q * beatCount) * beatBytes;
    assert (q * beatCount) * beatBytes <= start;
    if q * beatCount > start / beatBytes {
      assert q * beatCount >= start / beatBytes + 1;
      assert (q * beatCount) * beatBytes >= (start / beatBytes + 1) * beatBytes;
      assert false;
    }
  }

  function {:opaque} AlignDown(x: u64, d: u64): u64
    requires d >= 1
    ensures AlignDown(x, d) <= x
    ensures (x as int) < (AlignDown(x, d) as int) + (d as int)
  {
    DivMulBounds(x as int, d as int);
    (x / d) * d
  }

  lemma AlignDownDef(x: u64, d: u64)
    requires d >= 1
    ensures (AlignDown(x, d) as int) == ((x as int) / (d as int)) * (d as int)
  {
    reveal AlignDown();
  }

  lemma MulMono(a: int, b: int, c: int)
    requires 0 <= a <= b && c >= 0
    ensures a * c <= b * c
  {
  }

  function ComputeIncrBeat(startAddress: u64, beatIndex: i32, beatCount: i32, beatBytes: u64): u64
    requires 1 <= beatBytes <= 512
    requires 1 <= beatCount <= 256
    requires 0 <= beatIndex < beatCount
    requires (startAddress as int) + (beatCount as int) * (beatBytes as int) <= U64_LIMIT
  {
    if beatIndex == 0 then
      startAddress
    else
      var alignedStart := AlignDown(startAddress, beatBytes);
      MulMono((beatIndex as int) + 1, beatCount as int, beatBytes as int);
      var delta := (beatIndex as u64) * beatBytes;
      alignedStart + delta
  }

  function ComputeWrapBeat(startAddress: u64, beatIndex: i32, beatCount: i32, beatBytes: u64): u64
    requires 1 <= beatBytes <= 512
    requires 1 <= beatCount <= 256
    requires 0 <= beatIndex < beatCount
    requires (startAddress as int) + (beatCount as int) * (beatBytes as int) <= U64_LIMIT
    ensures var wrapBytes := (beatCount as int) * (beatBytes as int);
      var wrapBase := ((startAddress as int) / wrapBytes) * wrapBytes;
      wrapBase <= (ComputeWrapBeat(startAddress, beatIndex, beatCount, beatBytes) as int) < wrapBase + wrapBytes
  {
    WrapMulDiv(startAddress as int, beatBytes as int, beatCount as int);
    var alignedStart := AlignDown(startAddress, beatBytes);
    var wrapBytes: u64 := (beatCount as u64) * beatBytes;
    var wrapBoundary := AlignDown(startAddress, wrapBytes);
    AlignDownDef(startAddress, beatBytes);
    AlignDownDef(startAddress, wrapBytes);
    var off0 := alignedStart - wrapBoundary;
    var off1 := (beatIndex as u64) * beatBytes;
    assert (off0 as int) < (wrapBytes as int);
    assert (off1 as int) < (wrapBytes as int);
    var offset := off0 + off1;
    wrapBoundary + (offset % wrapBytes)
  }

  function ComputeBeatAddress(startAddress: u64, beatIndex: i32, beatCount: i32, sizeLog2: i32, burst: i32): u64
    requires 0 <= sizeLog2 <= 9
    requires 1 <= beatCount <= 256
    requires 0 <= beatIndex < beatCount
    requires 0 <= burst <= 2
    requires (startAddress as int) + (beatCount as int) * (Pow2U64(sizeLog2) as int) <= U64_LIMIT
  {
    var beatBytes := Pow2U64(sizeLog2);
    if burst == 0 then startAddress
    else if burst == 1 then ComputeIncrBeat(startAddress, beatIndex, beatCount, beatBytes)
    else ComputeWrapBeat(startAddress, beatIndex, beatCount, beatBytes)
  }

  lemma WrapContainment(startAddress: u64, beatIndex: i32, beatCount: i32, sizeLog2: i32)
    requires 0 <= sizeLog2 <= 7
    requires beatCount == 2 || beatCount == 4 || beatCount == 8 || beatCount == 16
    requires 0 <= beatIndex < beatCount
    requires (startAddress as int) + (beatCount as int) * (Pow2U64(sizeLog2) as int) <= U64_LIMIT
    ensures var beatBytes := Pow2U64(sizeLog2) as int;
      var wrapBytes := (beatCount as int) * beatBytes;
      var wrapBase := ((startAddress as int) / wrapBytes) * wrapBytes;
      var addr := ComputeBeatAddress(startAddress, beatIndex, beatCount, sizeLog2, 2) as int;
      wrapBase <= addr < wrapBase + wrapBytes
  {
  }

  function Crosses4KbBoundary(startAddress: u64, beatCount: i32, sizeLog2: i32): bool
    requires 0 <= sizeLog2 <= 12
    requires 1 <= beatCount <= 256
    requires (startAddress as int) + (beatCount as int) * (Pow2U64(sizeLog2) as int) <= U64_LIMIT
  {
    var beatBytes := Pow2U64(sizeLog2);
    var alignedStart := (startAddress / beatBytes) * beatBytes;
    var span := (beatCount as u64) * beatBytes;
    var endAddr := alignedStart + (span - 1);
    (startAddress / 4096) != (endAddr / 4096)
  }

  lemma FourKbPredicateSound(startAddress: u64, beatIndex: i32, beatCount: i32, sizeLog2: i32)
    requires 0 <= sizeLog2 <= 9
    requires 1 <= beatCount <= 256
    requires 0 <= beatIndex < beatCount
    requires (startAddress as int) + (beatCount as int) * (Pow2U64(sizeLog2) as int) <= U64_LIMIT
    requires !Crosses4KbBoundary(startAddress, beatCount, sizeLog2)
    ensures var beatAddr := ComputeBeatAddress(startAddress, beatIndex, beatCount, sizeLog2, 1) as int;
      beatAddr / 4096 == (startAddress as int) / 4096
  {
    var beatBytesU64 := Pow2U64(sizeLog2);
    var beatBytes := beatBytesU64 as int;
    AlignDownDef(startAddress, beatBytesU64);
    var alignedStart := ((startAddress as int) / beatBytes) * beatBytes;
    var endAddr := alignedStart + (beatCount as int) * beatBytes - 1;
    DivMulBounds(startAddress as int, beatBytes);
    if beatIndex > 0 {
      var beatAddr := alignedStart + (beatIndex as int) * beatBytes;
      assert (startAddress as int) <= beatAddr;
      assert beatAddr <= endAddr by {
        assert (beatIndex as int) + 1 <= beatCount as int;
        assert (beatIndex as int) * beatBytes + beatBytes == ((beatIndex as int) + 1) * beatBytes;
      }
      assert (startAddress as int) / 4096 <= beatAddr / 4096 <= endAddr / 4096;
    }
  }

  method NarrowLaneRange(beatAddr: u64, sizeLog2: i32, busBytes: i32)
    returns (startLane: i32, endLane: i32)
    requires 0 <= sizeLog2 <= 9
    requires busBytes >= 1 && busBytes <= 512
    requires (Pow2U64(sizeLog2) as int) <= busBytes as int
    requires (busBytes as int) % (Pow2U64(sizeLog2) as int) == 0
    ensures 0 <= startLane < endLane <= busBytes
    ensures (endLane - startLane) as int <= Pow2U64(sizeLog2) as int
  {
    var beatBytes: i32 := Pow2U64(sizeLog2) as i32;
    var laneInBus: i32 := (beatAddr % (busBytes as u64)) as i32;
    var beatInBus: i32 := (laneInBus / beatBytes) * beatBytes;

    LaneInBusBoundLemma(laneInBus as int, beatBytes as int, busBytes as int);

    startLane := laneInBus;
    endLane := beatInBus + beatBytes;
  }

  lemma LaneInBusBoundLemma(laneInBus: int, beatBytes: int, busBytes: int)
    requires 0 <= laneInBus < busBytes && beatBytes >= 1 && busBytes % beatBytes == 0
    ensures (laneInBus / beatBytes) * beatBytes <= laneInBus < (laneInBus / beatBytes) * beatBytes + beatBytes <= busBytes
  {
    var m := busBytes / beatBytes;
    assert busBytes == m * beatBytes;
    var q := laneInBus / beatBytes;
    assert q * beatBytes <= laneInBus < (q + 1) * beatBytes;
    if q >= m {
      assert q * beatBytes >= m * beatBytes;
      assert false;
    }
    assert q + 1 <= m;
    assert (q + 1) * beatBytes <= m * beatBytes;
  }

  function CheckAddressPhaseMask(address: u64, beatCount: i32, sizeLog2: i32, burst: i32, busBytes: i32): i32
    requires 0 <= sizeLog2 <= 12
    requires 0 <= burst <= 2
  {
    var beatBytes := Pow2U64(sizeLog2);
    var m0: i32 := if beatCount < 1 || beatCount > 256 then 1 else 0;
    var m1: i32 := if (beatBytes as int) > (busBytes as int) then 2 else 0;
    var m2: i32 := if burst == 2 && beatCount != 2 && beatCount != 4 && beatCount != 8 && beatCount != 16 then 4 else 0;
    var m3: i32 := if burst == 2 && (address % beatBytes) != 0 then 8 else 0;
    var m4: i32 :=
      if burst == 1 && 1 <= beatCount <= 256 then
        var alignedStart := (address / beatBytes) * beatBytes;
        var span := (beatCount as u64) * beatBytes;
        if alignedStart <= 0xFFFF_FFFF_FFFF_FFFF - (span - 1) then
          var endAddr := alignedStart + (span - 1);
          if (address / 4096) != (endAddr / 4096) then 16 else 0
        else 16
      else 0;
    m0 + m1 + m2 + m3 + m4
  }
}
