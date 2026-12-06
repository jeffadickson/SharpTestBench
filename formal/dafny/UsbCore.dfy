module UsbCore {
  newtype u8 = x: int | 0 <= x < 256
  newtype u16 = x: int | 0 <= x < 65536

  function BitReverse5(crc: bv32): u8
    requires crc <= 0x1F
  {
    var b0 := if (crc & 0x10) != 0 then 1 else 0;
    var b1 := if (crc & 0x08) != 0 then 2 else 0;
    var b2 := if (crc & 0x04) != 0 then 4 else 0;
    var b3 := if (crc & 0x02) != 0 then 8 else 0;
    var b4 := if (crc & 0x01) != 0 then 16 else 0;
    (31 - (b0 + b1 + b2 + b3 + b4)) as u8
  }

  function BitReverse16(crc: bv32): u16
    requires crc <= 0xFFFF
  {
    var b0 := if (crc & 0x8000) != 0 then 1 else 0;
    var b1 := if (crc & 0x4000) != 0 then 2 else 0;
    var b2 := if (crc & 0x2000) != 0 then 4 else 0;
    var b3 := if (crc & 0x1000) != 0 then 8 else 0;
    var b4 := if (crc & 0x0800) != 0 then 16 else 0;
    var b5 := if (crc & 0x0400) != 0 then 32 else 0;
    var b6 := if (crc & 0x0200) != 0 then 64 else 0;
    var b7 := if (crc & 0x0100) != 0 then 128 else 0;
    var b8 := if (crc & 0x0080) != 0 then 256 else 0;
    var b9 := if (crc & 0x0040) != 0 then 512 else 0;
    var b10 := if (crc & 0x0020) != 0 then 1024 else 0;
    var b11 := if (crc & 0x0010) != 0 then 2048 else 0;
    var b12 := if (crc & 0x0008) != 0 then 4096 else 0;
    var b13 := if (crc & 0x0004) != 0 then 8192 else 0;
    var b14 := if (crc & 0x0002) != 0 then 16384 else 0;
    var b15 := if (crc & 0x0001) != 0 then 32768 else 0;
    (65535 - (b0 + b1 + b2 + b3 + b4 + b5 + b6 + b7 + b8 + b9 + b10 + b11 + b12 + b13 + b14 + b15)) as u16
  }

  function Crc5BitStep(crc: bv32, bit: bool): bv32
    requires crc <= 0x1F
    ensures Crc5BitStep(crc, bit) <= 0x1F
  {
    var inv: bool := bit != ((crc & 0x10) != 0);
    var shifted := (crc << 1) & 0x1F;
    if inv then (shifted ^ 0x05) & 0x1F else shifted
  }

  method ComputeCrc5(token11: u16) returns (crcOut: u8)
    ensures (crcOut as int) < 32
  {
    var crc: bv32 := 0x1F;
    var tok: bv32 := (token11 as int) as bv32;
    var i: nat := 0;
    while i < 11
      invariant i <= 11
      invariant crc <= 0x1F
    {
      var bit: bool := ((tok >> i) & 1) != 0;
      crc := Crc5BitStep(crc, bit);
      i := i + 1;
    }
    crcOut := BitReverse5(crc);
  }

  function Crc16BitStep(crc: bv32, dBit: bool): bv32
    requires crc <= 0xFFFF
    ensures Crc16BitStep(crc, dBit) <= 0xFFFF
  {
    var xorFlag: bool := dBit != ((crc & 0x8000) != 0);
    var shifted := (crc << 1) & 0xFFFF;
    if xorFlag then (shifted ^ 0x8005) & 0xFFFF else shifted
  }

  method ComputeCrc16(data: seq<u8>) returns (crcOut: u16)
  {
    var crc: bv32 := 0xFFFF;
    var idx: nat := 0;
    while idx < |data|
      invariant idx <= |data|
      invariant crc <= 0xFFFF
    {
      var b: bv32 := (data[idx] as int) as bv32;
      var bit: nat := 0;
      while bit < 8
        invariant bit <= 8
        invariant crc <= 0xFFFF
      {
        var dBit: bool := ((b >> bit) & 1) != 0;
        crc := Crc16BitStep(crc, dBit);
        bit := bit + 1;
      }
      idx := idx + 1;
    }
    crcOut := BitReverse16(crc);
  }

  // LSB-first byte <-> bit serialization.
  function ByteToBits(b: u8): seq<bool>
    ensures |ByteToBits(b)| == 8
  {
    var n := b as int;
    [
      (n % 2) == 1,
      ((n / 2) % 2) == 1,
      ((n / 4) % 2) == 1,
      ((n / 8) % 2) == 1,
      ((n / 16) % 2) == 1,
      ((n / 32) % 2) == 1,
      ((n / 64) % 2) == 1,
      ((n / 128) % 2) == 1
    ]
  }

  function BitsToByte(bits: seq<bool>): u8
    requires |bits| == 8
  {
    ((if bits[0] then 1 else 0) +
     (if bits[1] then 2 else 0) +
     (if bits[2] then 4 else 0) +
     (if bits[3] then 8 else 0) +
     (if bits[4] then 16 else 0) +
     (if bits[5] then 32 else 0) +
     (if bits[6] then 64 else 0) +
     (if bits[7] then 128 else 0)) as u8
  }

  lemma ByteBitsRoundTrip(b: u8)
    ensures BitsToByte(ByteToBits(b)) == b
  {
  }

  function BytesToBits(bs: seq<u8>): seq<bool>
    decreases |bs|
    ensures |BytesToBits(bs)| == 8 * |bs|
  {
    if |bs| == 0 then []
    else ByteToBits(bs[0]) + BytesToBits(bs[1..])
  }

  function BitsToBytes(bits: seq<bool>): (bool, seq<u8>)
    decreases |bits|
    ensures !BitsToBytes(bits).0 ==> BitsToBytes(bits).1 == []
  {
    if |bits| == 0 then (true, [])
    else if |bits| < 8 then (false, [])
    else
      var tail := BitsToBytes(bits[8..]);
      if !tail.0 then (false, [])
      else (true, [BitsToByte(bits[..8])] + tail.1)
  }

  lemma BytesBitsRoundTrip(bs: seq<u8>)
    decreases |bs|
    ensures BitsToBytes(BytesToBits(bs)) == (true, bs)
  {
    if |bs| == 0 {
    } else {
      var all := BytesToBits(bs);
      var b0 := ByteToBits(bs[0]);
      assert bs == [bs[0]] + bs[1..];
      assert all == b0 + BytesToBits(bs[1..]);
      assert all[..8] == b0 && all[8..] == BytesToBits(bs[1..]);
      ByteBitsRoundTrip(bs[0]);
      BytesBitsRoundTrip(bs[1..]);
    }
  }

  // USB 6-ones bit stuffing / de-stuffing.
  function Stuff6Go(bits: seq<bool>, ones: nat): seq<bool>
    requires ones < 6
    decreases |bits|
  {
    if |bits| == 0 then []
    else if bits[0] then
      var nextOnes := ones + 1;
      if nextOnes == 6 then
        [true, false] + Stuff6Go(bits[1..], 0)
      else
        [true] + Stuff6Go(bits[1..], nextOnes)
    else
      [false] + Stuff6Go(bits[1..], 0)
  }

  function Destuff6Go(stuffed: seq<bool>, ones: nat): (bool, seq<bool>)
    requires ones < 6
    decreases |stuffed|
    ensures !Destuff6Go(stuffed, ones).0 ==> Destuff6Go(stuffed, ones).1 == []
  {
    if |stuffed| == 0 then (true, [])
    else if !stuffed[0] then
      var tail := Destuff6Go(stuffed[1..], 0);
      if !tail.0 then (false, []) else (true, [false] + tail.1)
    else
      var nextOnes := ones + 1;
      if nextOnes < 6 then
        var tail := Destuff6Go(stuffed[1..], nextOnes);
        if !tail.0 then (false, []) else (true, [true] + tail.1)
      else
        if |stuffed| < 2 || stuffed[1] != false then
          (false, [])
        else
          var tail := Destuff6Go(stuffed[2..], 0);
          if !tail.0 then (false, []) else (true, [true] + tail.1)
  }

  lemma StuffDestuff6RoundTrip(bits: seq<bool>, ones: nat)
    requires ones < 6
    decreases |bits|
    ensures Destuff6Go(Stuff6Go(bits, ones), ones) == (true, bits)
  {
    if |bits| == 0 {
    } else if bits[0] {
      assert bits == [true] + bits[1..];
      var nextOnes := ones + 1;
      var st := Stuff6Go(bits, ones);
      if nextOnes == 6 {
        assert st == [true, false] + Stuff6Go(bits[1..], 0);
        assert |st| >= 2 && st[0] && !st[1] && st[2..] == Stuff6Go(bits[1..], 0);
        StuffDestuff6RoundTrip(bits[1..], 0);
      } else {
        assert st == [true] + Stuff6Go(bits[1..], nextOnes);
        assert |st| >= 1 && st[0] && st[1..] == Stuff6Go(bits[1..], nextOnes);
        StuffDestuff6RoundTrip(bits[1..], nextOnes);
      }
    } else {
      assert bits == [false] + bits[1..];
      var st := Stuff6Go(bits, ones);
      assert st == [false] + Stuff6Go(bits[1..], 0);
      assert |st| >= 1 && !st[0] && st[1..] == Stuff6Go(bits[1..], 0);
      StuffDestuff6RoundTrip(bits[1..], 0);
    }
  }

  // NRZI encoding / decoding (transition on 0, idle J = true).
  function NrziEncGo(bits: seq<bool>, state: bool): seq<bool>
    decreases |bits|
    ensures |NrziEncGo(bits, state)| == |bits|
  {
    if |bits| == 0 then []
    else
      var nextState := if bits[0] then state else !state;
      [nextState] + NrziEncGo(bits[1..], nextState)
  }

  function NrziDecGo(levels: seq<bool>, state: bool): seq<bool>
    decreases |levels|
    ensures |NrziDecGo(levels, state)| == |levels|
  {
    if |levels| == 0 then []
    else
      var bit := levels[0] == state;
      [bit] + NrziDecGo(levels[1..], levels[0])
  }

  lemma NrziRoundTrip(bits: seq<bool>, state: bool)
    decreases |bits|
    ensures NrziDecGo(NrziEncGo(bits, state), state) == bits
  {
    if |bits| == 0 {
    } else {
      assert bits == [bits[0]] + bits[1..];
      var nextState := if bits[0] then state else !state;
      var enc := NrziEncGo(bits, state);
      assert |enc| >= 1 && enc[0] == nextState && enc[1..] == NrziEncGo(bits[1..], nextState);
      NrziRoundTrip(bits[1..], nextState);
    }
  }

  function EncodeNrziBytesSpec(bs: seq<u8>): seq<bool> {
    NrziEncGo(Stuff6Go(BytesToBits(bs), 0), true)
  }

  function DecodeNrziBytesSpec(levels: seq<bool>): (bool, seq<u8>)
    ensures !DecodeNrziBytesSpec(levels).0 ==> DecodeNrziBytesSpec(levels).1 == []
  {
    var raw := NrziDecGo(levels, true);
    var unstuffed := Destuff6Go(raw, 0);
    if !unstuffed.0 then (false, [])
    else BitsToBytes(unstuffed.1)
  }

  lemma EncodeDecodeNrziBytesRoundTrip(bs: seq<u8>)
    ensures DecodeNrziBytesSpec(EncodeNrziBytesSpec(bs)) == (true, bs)
  {
    var rawBits := BytesToBits(bs);
    var stuffed := Stuff6Go(rawBits, 0);
    NrziRoundTrip(stuffed, true);
    StuffDestuff6RoundTrip(rawBits, 0);
    BytesBitsRoundTrip(bs);
  }

  method EncodeNrziBytes(bytes: seq<u8>) returns (nrzi: seq<bool>)
    ensures nrzi == EncodeNrziBytesSpec(bytes)
  {
    var bits := [];
    var idx: nat := 0;
    while idx < |bytes|
      invariant idx <= |bytes|
      invariant bits + BytesToBits(bytes[idx..]) == BytesToBits(bytes)
    {
      assert bytes[idx..][0] == bytes[idx] && bytes[idx..][1..] == bytes[idx + 1..];
      bits := bits + ByteToBits(bytes[idx]);
      idx := idx + 1;
    }
    assert bytes[|bytes|..] == [];
    assert bits == BytesToBits(bytes);

    var stuffed := [];
    var ones: nat := 0;
    var bi: nat := 0;
    while bi < |bits|
      invariant bi <= |bits|
      invariant ones < 6
      invariant stuffed + Stuff6Go(bits[bi..], ones) == Stuff6Go(bits, 0)
    {
      assert bits[bi..][0] == bits[bi] && bits[bi..][1..] == bits[bi + 1..];
      if bits[bi] {
        var nextOnes := ones + 1;
        if nextOnes == 6 {
          stuffed := stuffed + [true, false];
          ones := 0;
        } else {
          stuffed := stuffed + [true];
          ones := nextOnes;
        }
      } else {
        stuffed := stuffed + [false];
        ones := 0;
      }
      bi := bi + 1;
    }
    assert bits[|bits|..] == [];
    assert stuffed == Stuff6Go(bits, 0);

    nrzi := [];
    var state := true;
    var si: nat := 0;
    while si < |stuffed|
      invariant si <= |stuffed|
      invariant nrzi + NrziEncGo(stuffed[si..], state) == NrziEncGo(stuffed, true)
    {
      assert stuffed[si..][0] == stuffed[si] && stuffed[si..][1..] == stuffed[si + 1..];
      if !stuffed[si] {
        state := !state;
      }
      nrzi := nrzi + [state];
      si := si + 1;
    }
    assert stuffed[|stuffed|..] == [];
    assert nrzi == NrziEncGo(stuffed, true);
  }

  lemma BitsToBytesMod8(bits: seq<bool>)
    decreases |bits|
    ensures BitsToBytes(bits).0 <==> (|bits| % 8 == 0)
  {
    if |bits| == 0 {
    } else if |bits| < 8 {
    } else {
      BitsToBytesMod8(bits[8..]);
      assert |bits| == 8 + |bits[8..]|;
    }
  }

  method DecodeNrziBytes(nrzi: seq<bool>) returns (ok: bool, bytes: seq<u8>)
    ensures (ok, bytes) == DecodeNrziBytesSpec(nrzi)
  {
    var raw := [];
    var state := true;
    var ni: nat := 0;
    while ni < |nrzi|
      invariant ni <= |nrzi|
      invariant raw + NrziDecGo(nrzi[ni..], state) == NrziDecGo(nrzi, true)
    {
      assert nrzi[ni..][0] == nrzi[ni] && nrzi[ni..][1..] == nrzi[ni + 1..];
      var bit := nrzi[ni] == state;
      raw := raw + [bit];
      state := nrzi[ni];
      ni := ni + 1;
    }
    assert nrzi[|nrzi|..] == [];
    assert raw == NrziDecGo(nrzi, true);

    var unstuffed := [];
    var ones: nat := 0;
    var ri: nat := 0;
    while ri < |raw|
      invariant ri <= |raw|
      invariant ones < 6
      invariant Destuff6Go(raw, 0).0 <==> Destuff6Go(raw[ri..], ones).0
      invariant Destuff6Go(raw, 0).0 ==>
        unstuffed + Destuff6Go(raw[ri..], ones).1 == Destuff6Go(raw, 0).1
    {
      assert raw[ri..][0] == raw[ri];
      if !raw[ri] {
        assert raw[ri..][1..] == raw[ri + 1..];
        unstuffed := unstuffed + [false];
        ones := 0;
        ri := ri + 1;
      } else {
        var nextOnes := ones + 1;
        if nextOnes < 6 {
          assert raw[ri..][1..] == raw[ri + 1..];
          unstuffed := unstuffed + [true];
          ones := nextOnes;
          ri := ri + 1;
        } else {
          if ri + 1 >= |raw| || raw[ri + 1] != false {
            if ri + 1 < |raw| {
              assert raw[ri..][1] == raw[ri + 1];
            }
            assert !Destuff6Go(raw[ri..], ones).0;
            assert !Destuff6Go(raw, 0).0;
            assert DecodeNrziBytesSpec(nrzi) == (false, []);
            return false, [];
          }
          assert raw[ri..][1] == raw[ri + 1] && raw[ri..][2..] == raw[ri + 2..];
          unstuffed := unstuffed + [true];
          ones := 0;
          ri := ri + 2;
        }
      }
    }
    assert raw[|raw|..] == [];
    assert Destuff6Go(raw[ri..], ones) == (true, []);
    assert unstuffed == Destuff6Go(raw, 0).1;

    BitsToBytesMod8(unstuffed);
    if |unstuffed| % 8 != 0 {
      assert !BitsToBytes(unstuffed).0;
      return false, [];
    }

    bytes := [];
    var ui: nat := 0;
    while ui < |unstuffed|
      invariant ui <= |unstuffed|
      invariant ui % 8 == 0
      invariant |unstuffed| % 8 == 0
      invariant BitsToBytes(unstuffed).0 &&
        bytes + BitsToBytes(unstuffed[ui..]).1 == BitsToBytes(unstuffed).1
    {
      assert unstuffed[ui..][..8] == unstuffed[ui..ui + 8];
      assert unstuffed[ui..][8..] == unstuffed[ui + 8..];
      BitsToBytesMod8(unstuffed[ui + 8..]);
      bytes := bytes + [BitsToByte(unstuffed[ui..ui + 8])];
      ui := ui + 8;
    }
    assert unstuffed[|unstuffed|..] == [];
    assert BitsToBytes(unstuffed[ui..]) == (true, []);
    assert bytes == BitsToBytes(unstuffed).1;
    ok := true;
    assert ok == DecodeNrziBytesSpec(nrzi).0 && bytes == DecodeNrziBytesSpec(nrzi).1;
  }
}
