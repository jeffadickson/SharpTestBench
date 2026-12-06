module CanCore {
  newtype u16 = x: int | 0 <= x < 65536
  newtype u32 = x: int | 0 <= x < 4294967296

  function Crc15BitStep(crc: bv32, b: bool): bv32
    requires (crc as int) < 32768
    ensures (Crc15BitStep(crc, b) as int) < 32768
  {
    var topBit: bool := (crc & 0x4000) != 0;
    var crcNext: bool := b != topBit;
    var shifted := (crc << 1) & 0x7FFF;
    if crcNext then shifted ^ 0x4599 else shifted
  }

  // CAN classic CRC-15 (polynomial 0x4599, initial seed 0, MSB-first).
  method ComputeCrc15(bits: seq<bool>) returns (crcOut: u16)
    ensures 0 <= (crcOut as int) < 32768
  {
    var crc: bv32 := 0;
    var i: nat := 0;
    while i < |bits|
      invariant i <= |bits|
      invariant (crc as int) < 32768
    {
      crc := Crc15BitStep(crc, bits[i]);
      i := i + 1;
    }
    crcOut := (crc as int) as u16;
  }

  function Crc17BitStep(crc: bv32, b: bool): bv32
    requires crc <= 0x1FFFF
    ensures Crc17BitStep(crc, b) <= 0x1FFFF
  {
    var topBit: bool := (crc & 0x10000) != 0;
    var nxt: bool := b != topBit;
    var shifted := (crc << 1) & 0x1FFFF;
    if nxt then (shifted ^ 0x1685B) & 0x1FFFF else shifted
  }

  function Crc21BitStep(crc: bv32, b: bool): bv32
    requires crc <= 0x1FFFFF
    ensures Crc21BitStep(crc, b) <= 0x1FFFFF
  {
    var topBit: bool := (crc & 0x100000) != 0;
    var nxt: bool := b != topBit;
    var shifted := (crc << 1) & 0x1FFFFF;
    if nxt then (shifted ^ 0x102899) & 0x1FFFFF else shifted
  }

  // CAN-FD CRC-17 (<=16B, seed 1<<16, poly 0x1685B) or CRC-21 (>16B, seed 1<<20, poly 0x102899).
  method ComputeFdCrc(bits: seq<bool>, useCrc21: bool) returns (crcOut: u32)
    ensures !useCrc21 ==> (crcOut as int) < 131072
    ensures useCrc21 ==> (crcOut as int) < 2097152
  {
    var crc: bv32 := if useCrc21 then 0x100000 else 0x10000;
    var i: nat := 0;
    while i < |bits|
      invariant i <= |bits|
      invariant !useCrc21 ==> crc <= 0x1FFFF
      invariant useCrc21 ==> crc <= 0x1FFFFF
    {
      if useCrc21 {
        crc := Crc21BitStep(crc, bits[i]);
      } else {
        crc := Crc17BitStep(crc, bits[i]);
      }
      i := i + 1;
    }
    crcOut := (crc as int) as u32;
  }

  // Pure functional CAN 5-identical-bit stuffing / de-stuffing specification & round-trip theorem.
  function BitStuffGo(bits: seq<bool>, last: bool, run: nat): seq<bool>
    requires run < 5
    decreases |bits|
  {
    if |bits| == 0 then []
    else
      var b := bits[0];
      var nextRun := if run == 0 || b != last then 1 else run + 1;
      if nextRun == 5 then
        [b, !b] + BitStuffGo(bits[1..], !b, 1)
      else
        [b] + BitStuffGo(bits[1..], b, nextRun)
  }

  function BitDestuffGo(stuffed: seq<bool>, last: bool, run: nat): (bool, seq<bool>)
    requires run < 5
    decreases |stuffed|
    ensures !BitDestuffGo(stuffed, last, run).0 ==> BitDestuffGo(stuffed, last, run).1 == []
  {
    if |stuffed| == 0 then (true, [])
    else
      var s := stuffed[0];
      var nextRun := if run == 0 || s != last then 1 else run + 1;
      if nextRun < 5 then
        var tail := BitDestuffGo(stuffed[1..], s, nextRun);
        if !tail.0 then (false, []) else (true, [s] + tail.1)
      else
        if |stuffed| < 2 || stuffed[1] != !s then
          (false, [])
        else
          var tail := BitDestuffGo(stuffed[2..], !s, 1);
          if !tail.0 then (false, []) else (true, [s] + tail.1)
  }

  function BitStuffSpec(bits: seq<bool>): seq<bool> {
    BitStuffGo(bits, false, 0)
  }

  function BitDestuffSpec(stuffed: seq<bool>): (bool, seq<bool>) {
    BitDestuffGo(stuffed, false, 0)
  }

  lemma BitStuffDestuffGoRoundTrip(bits: seq<bool>, last: bool, run: nat)
    requires run < 5
    decreases |bits|
    ensures BitDestuffGo(BitStuffGo(bits, last, run), last, run) == (true, bits)
  {
    if |bits| == 0 {
    } else {
      var b := bits[0];
      assert bits == [b] + bits[1..];
      var nextRun := if run == 0 || b != last then 1 else run + 1;
      if nextRun == 5 {
        var st := BitStuffGo(bits, last, run);
        assert st == [b, !b] + BitStuffGo(bits[1..], !b, 1);
        assert |st| >= 2 && st[0] == b && st[1] == !b && st[2..] == BitStuffGo(bits[1..], !b, 1);
        BitStuffDestuffGoRoundTrip(bits[1..], !b, 1);
      } else {
        var st := BitStuffGo(bits, last, run);
        assert st == [b] + BitStuffGo(bits[1..], b, nextRun);
        assert |st| >= 1 && st[0] == b && st[1..] == BitStuffGo(bits[1..], b, nextRun);
        BitStuffDestuffGoRoundTrip(bits[1..], b, nextRun);
      }
    }
  }

  lemma BitStuffDestuffRoundTrip(bits: seq<bool>)
    ensures BitDestuffSpec(BitStuffSpec(bits)) == (true, bits)
  {
    BitStuffDestuffGoRoundTrip(bits, false, 0);
  }

  // Exact trailing 5-identical-bits boundary theorem: even when the final 5 bits of `bits`
  // are identical, BitStuff emits the complementary trailing stuff bit and BitDestuff strips it.
  lemma TrailingFiveRunBoundaryTheorem(prefix: seq<bool>, bit: bool)
    ensures var msg := prefix + [bit, bit, bit, bit, bit];
      BitDestuffSpec(BitStuffSpec(msg)) == (true, msg)
  {
    BitStuffDestuffRoundTrip(prefix + [bit, bit, bit, bit, bit]);
  }

  method BitStuff(bits: seq<bool>) returns (stuffed: seq<bool>)
    ensures stuffed == BitStuffSpec(bits)
  {
    stuffed := [];
    var last := false;
    var run: nat := 0;
    var i: nat := 0;
    while i < |bits|
      invariant i <= |bits|
      invariant run < 5
      invariant stuffed + BitStuffGo(bits[i..], last, run) == BitStuffSpec(bits)
    {
      var b := bits[i];
      var nextRun := if run == 0 || b != last then 1 else run + 1;
      assert bits[i..][0] == b && bits[i..][1..] == bits[i + 1..];
      if nextRun == 5 {
        stuffed := stuffed + [b, !b];
        last := !b;
        run := 1;
      } else {
        stuffed := stuffed + [b];
        last := b;
        run := nextRun;
      }
      i := i + 1;
    }
    assert bits[|bits|..] == [];
  }

  method BitDestuff(stuffed: seq<bool>) returns (ok: bool, raw: seq<bool>)
    ensures (ok, raw) == BitDestuffSpec(stuffed)
  {
    raw := [];
    ok := true;
    var last := false;
    var run: nat := 0;
    var i: nat := 0;
    while i < |stuffed|
      invariant i <= |stuffed|
      invariant run < 5
      invariant BitDestuffSpec(stuffed).0 <==> BitDestuffGo(stuffed[i..], last, run).0
      invariant BitDestuffSpec(stuffed).0 ==>
        raw + BitDestuffGo(stuffed[i..], last, run).1 == BitDestuffSpec(stuffed).1
    {
      var s := stuffed[i];
      var nextRun := if run == 0 || s != last then 1 else run + 1;
      assert stuffed[i..][0] == s;
      if nextRun < 5 {
        assert stuffed[i..][1..] == stuffed[i + 1..];
        raw := raw + [s];
        last := s;
        run := nextRun;
        i := i + 1;
      } else {
        if i + 1 >= |stuffed| || stuffed[i + 1] != !s {
          if i + 1 < |stuffed| {
            assert stuffed[i..][1] == stuffed[i + 1];
          }
          ok := false;
          raw := [];
          return;
        }
        assert stuffed[i..][1] == stuffed[i + 1] && stuffed[i..][2..] == stuffed[i + 2..];
        raw := raw + [s];
        last := !s;
        run := 1;
        i := i + 2;
      }
    }
    assert stuffed[|stuffed|..] == [];
    assert BitDestuffGo(stuffed[i..], last, run) == (true, []);
    assert raw + [] == raw;
    assert ok == BitDestuffSpec(stuffed).0 && raw == BitDestuffSpec(stuffed).1;
  }
}
