module AddressSpaceCore {
  newtype u64 = x: int | 0 <= x < 0x1_0000_0000_0000_0000
  newtype i32 = x: int | -0x8000_0000 <= x < 0x8000_0000

  const U64_LIMIT: int := 0x1_0000_0000_0000_0000
  const MAX_U64: u64 := 0xFFFF_FFFF_FFFF_FFFF

  datatype RegionSpec = RegionSpec(
    baseAddr: u64,
    size: u64,
    hasOffset: bool,
    offset: u64
  )

  datatype SliceStep = SliceStep(
    regionIdx: i32,
    targetAddr: u64,
    bufOffset: u64,
    length: u64
  )

  datatype Block = Block(start: u64, size: u64)

  ghost predicate RegionInSpace(spaceSize: u64, r: RegionSpec)
  {
    r.size as int > 0 &&
    (r.baseAddr as int) + (r.size as int) <= spaceSize as int
  }

  ghost predicate NonOverlapping(rs: seq<RegionSpec>)
  {
    (forall i: int :: 0 <= i < |rs| ==>
      rs[i].size as int > 0 &&
      (rs[i].baseAddr as int) + (rs[i].size as int) <= U64_LIMIT) &&
    (forall i, j: int :: 0 <= i < j < |rs| ==>
      (rs[i].baseAddr as int) + (rs[i].size as int) <= rs[j].baseAddr as int)
  }

  ghost predicate ValidAddressSpace(spaceSize: u64, rs: seq<RegionSpec>)
  {
    NonOverlapping(rs) &&
    (forall i: int :: 0 <= i < |rs| ==> RegionInSpace(spaceSize, rs[i]))
  }

  function IntervalsOverlap(b1: u64, s1: u64, b2: u64, s2: u64): bool
    requires s1 as int > 0 && s2 as int > 0
    requires (b1 as int) + (s1 as int) <= U64_LIMIT
    requires (b2 as int) + (s2 as int) <= U64_LIMIT
    ensures IntervalsOverlap(b1, s1, b2, s2) <==>
      ((b1 as int) < (b2 as int) + (s2 as int) && (b2 as int) < (b1 as int) + (s1 as int))
  {
    var end1: u64 := b1 + (s1 - 1);
    var end2: u64 := b2 + (s2 - 1);
    b1 <= end2 && b2 <= end1
  }

  function CanRegister(spaceSize: u64, rs: seq<RegionSpec>, baseAddr: u64, size: u64): bool
    requires ValidAddressSpace(spaceSize, rs)
    ensures CanRegister(spaceSize, rs, baseAddr, size) <==> (
      size as int > 0 &&
      (baseAddr as int) + (size as int) <= spaceSize as int &&
      (forall i: int :: 0 <= i < |rs| ==>
        (baseAddr as int) + (size as int) <= rs[i].baseAddr as int ||
        (rs[i].baseAddr as int) + (rs[i].size as int) <= baseAddr as int)
    )
  {
    if size == 0 || baseAddr > spaceSize || size > spaceSize - baseAddr then
      false
    else
      NoOverlapLoop(rs, baseAddr, size, 0)
  }

  function NoOverlapLoop(rs: seq<RegionSpec>, baseAddr: u64, size: u64, idx: int): bool
    requires 0 <= idx <= |rs|
    requires NonOverlapping(rs)
    requires size as int > 0 && (baseAddr as int) + (size as int) <= U64_LIMIT
    ensures NoOverlapLoop(rs, baseAddr, size, idx) <==>
      (forall i: int :: idx <= i < |rs| ==>
        (baseAddr as int) + (size as int) <= rs[i].baseAddr as int ||
        (rs[i].baseAddr as int) + (rs[i].size as int) <= baseAddr as int)
    decreases |rs| - idx
  {
    if idx == |rs| then true
    else !IntervalsOverlap(baseAddr, size, rs[idx].baseAddr, rs[idx].size) && NoOverlapLoop(rs, baseAddr, size, idx + 1)
  }

  function InsertRegion(spaceSize: u64, rs: seq<RegionSpec>, r: RegionSpec): seq<RegionSpec>
    requires ValidAddressSpace(spaceSize, rs)
    requires CanRegister(spaceSize, rs, r.baseAddr, r.size)
    ensures ValidAddressSpace(spaceSize, InsertRegion(spaceSize, rs, r))
    ensures |InsertRegion(spaceSize, rs, r)| == |rs| + 1
  {
    InsertRegionSorted(rs, r, 0)
  }

  function InsertRegionSorted(rs: seq<RegionSpec>, r: RegionSpec, idx: int): seq<RegionSpec>
    requires 0 <= idx <= |rs|
    requires NonOverlapping(rs)
    requires r.size as int > 0 && (r.baseAddr as int) + (r.size as int) <= U64_LIMIT
    requires forall i: int :: 0 <= i < |rs| ==>
      (r.baseAddr as int) + (r.size as int) <= rs[i].baseAddr as int ||
      (rs[i].baseAddr as int) + (rs[i].size as int) <= r.baseAddr as int
    requires forall i: int :: 0 <= i < idx ==>
      (rs[i].baseAddr as int) + (rs[i].size as int) <= r.baseAddr as int
    ensures NonOverlapping(InsertRegionSorted(rs, r, idx))
    ensures |InsertRegionSorted(rs, r, idx)| == |rs| + 1
    ensures forall k: int :: 0 <= k < |InsertRegionSorted(rs, r, idx)| ==>
      InsertRegionSorted(rs, r, idx)[k] == r ||
      (exists i: int :: 0 <= i < |rs| && InsertRegionSorted(rs, r, idx)[k] == rs[i])
    decreases |rs| - idx
  {
    if idx == |rs| || r.baseAddr < rs[idx].baseAddr then
      rs[..idx] + [r] + rs[idx..]
    else
      InsertRegionSorted(rs, r, idx + 1)
  }

  function WindowTranslate(baseAddr: u64, windowSize: u64, offset: u64): u64
    requires offset <= windowSize
    requires (baseAddr as int) + (windowSize as int) <= MAX_U64 as int
    ensures WindowTranslate(baseAddr, windowSize, offset) as int == (baseAddr as int) + (offset as int)
    ensures baseAddr <= WindowTranslate(baseAddr, windowSize, offset) <= baseAddr + windowSize
  {
    baseAddr + offset
  }

  function FindRegionIndex(rs: seq<RegionSpec>, addr: u64): i32
    requires NonOverlapping(rs)
    requires |rs| <= 0x7FFF_FFFF
    ensures FindRegionIndex(rs, addr) < 0 ==>
      FindRegionIndex(rs, addr) == -1 &&
      (forall i: int :: 0 <= i < |rs| ==>
        !(rs[i].baseAddr <= addr && (addr as int) < (rs[i].baseAddr as int) + (rs[i].size as int)))
    ensures FindRegionIndex(rs, addr) >= 0 ==>
      0 <= FindRegionIndex(rs, addr) as int < |rs| &&
      var idx := FindRegionIndex(rs, addr) as int;
      rs[idx].baseAddr <= addr && (addr as int) < (rs[idx].baseAddr as int) + (rs[idx].size as int)
  {
    FindRegionIndexFrom(rs, addr, 0)
  }

  function FindRegionIndexFrom(rs: seq<RegionSpec>, addr: u64, idx: int): i32
    requires 0 <= idx <= |rs| <= 0x7FFF_FFFF
    requires NonOverlapping(rs)
    ensures FindRegionIndexFrom(rs, addr, idx) < 0 ==>
      FindRegionIndexFrom(rs, addr, idx) == -1 &&
      (forall i: int :: idx <= i < |rs| ==>
        !(rs[i].baseAddr <= addr && (addr as int) < (rs[i].baseAddr as int) + (rs[i].size as int)))
    ensures FindRegionIndexFrom(rs, addr, idx) >= 0 ==>
      idx <= FindRegionIndexFrom(rs, addr, idx) as int < |rs| &&
      var k := FindRegionIndexFrom(rs, addr, idx) as int;
      rs[k].baseAddr <= addr && (addr as int) < (rs[k].baseAddr as int) + (rs[k].size as int)
    decreases |rs| - idx
  {
    if idx == |rs| then -1
    else if rs[idx].baseAddr <= addr && addr - rs[idx].baseAddr < rs[idx].size then idx as i32
    else FindRegionIndexFrom(rs, addr, idx + 1)
  }

  ghost predicate ValidSliceList(rs: seq<RegionSpec>, addr: u64, covered: u64, slices: seq<SliceStep>)
    requires NonOverlapping(rs)
  {
    (|slices| == 0 ==> covered == 0) &&
    (|slices| > 0 ==> (
      slices[0].bufOffset == 0 &&
      (slices[|slices|-1].bufOffset as int) + (slices[|slices|-1].length as int) == covered as int &&
      (forall k: int :: 0 <= k < |slices| ==>
        0 <= slices[k].regionIdx as int < |rs| &&
        slices[k].length as int > 0 &&
        (slices[k].bufOffset as int) + (slices[k].length as int) <= covered as int &&
        var r := rs[slices[k].regionIdx];
        var curAddr := (addr as int) + (slices[k].bufOffset as int);
        r.baseAddr as int <= curAddr &&
        curAddr + (slices[k].length as int) <= (r.baseAddr as int) + (r.size as int) &&
        var local := curAddr - (r.baseAddr as int);
        (if r.hasOffset then slices[k].targetAddr as int == ((r.offset as int) + local) % U64_LIMIT
         else slices[k].targetAddr as int == curAddr)
      ) &&
      (forall k: int :: 0 <= k < |slices| - 1 ==>
        (slices[k].bufOffset as int) + (slices[k].length as int) == slices[k+1].bufOffset as int)
    ))
  }

  method PlanSlices(rs: seq<RegionSpec>, addr: u64, len: u64)
    returns (ok: bool, slices: seq<SliceStep>, missingAddr: u64)
    requires NonOverlapping(rs)
    requires |rs| <= 0x7FFF_FFFF
    requires (addr as int) + (len as int) <= U64_LIMIT
    ensures ok ==> ValidSliceList(rs, addr, len, slices)
    ensures !ok ==> forall i: int :: 0 <= i < |rs| ==>
      !(rs[i].baseAddr <= missingAddr && (missingAddr as int) < (rs[i].baseAddr as int) + (rs[i].size as int))
    ensures !ok ==> (addr as int) <= (missingAddr as int) < (addr as int) + (len as int)
  {
    slices := [];
    missingAddr := 0;
    if len == 0 {
      ok := true;
      return;
    }

    var remaining := len;
    var bufOff: u64 := 0;
    var cur := addr;

    while remaining > 0
      invariant remaining as int >= 0
      invariant (bufOff as int) + (remaining as int) == len as int
      invariant remaining > 0 ==> (cur as int) == (addr as int) + (bufOff as int)
      invariant remaining > 0 ==> (cur as int) + (remaining as int) <= U64_LIMIT
      invariant ValidSliceList(rs, addr, bufOff, slices)
      decreases remaining as int
    {
      var idx := FindRegionIndex(rs, cur);
      if idx < 0 {
        ok := false;
        missingAddr := cur;
        return;
      }

      var r := rs[idx];
      var local := cur - r.baseAddr;
      var avail := r.size - local;
      var chunk := if remaining < avail then remaining else avail;
      var target: u64;
      if r.hasOffset {
        var offVal := r.offset;
        if offVal <= MAX_U64 - local {
          target := offVal + local;
        } else {
          // Modulo 2^64 wrapping (consistent with C# unchecked ulong addition)
          target := local - (MAX_U64 - offVal) - 1;
        }
      } else {
        target := cur;
      }

      var step := SliceStep(idx, target, bufOff, chunk);
      slices := slices + [step];
      bufOff := bufOff + chunk;
      remaining := remaining - chunk;
      if remaining > 0 {
        cur := cur + chunk;
      } else {
        // On final iteration cur + chunk might equal 2^64, so no need to update cur.
      }
    }

    ok := true;
  }

  // ---- MemoryPool ----

  ghost predicate IsPow2(n: int)
  {
    n >= 1 && (n == 1 || (n % 2 == 0 && IsPow2(n / 2)))
  }

  lemma Pow2Double(p: int)
    requires IsPow2(p)
    ensures IsPow2(p * 2)
  {
    assert (p * 2) % 2 == 0;
    assert (p * 2) / 2 == p;
  }

  lemma Pow2DoubleBound(p: int, limit: int)
    requires IsPow2(p) && IsPow2(limit) && p < limit
    ensures p * 2 <= limit
    decreases p
  {
    if p == 1 {
    } else {
      Pow2DoubleBound(p / 2, limit / 2);
    }
  }

  lemma Pow2Step8(x: int)
    requires IsPow2(x)
    ensures IsPow2(x * 256)
  {
    Pow2Double(x);
    Pow2Double(x * 2);
    Pow2Double(x * 4);
    Pow2Double(x * 8);
    Pow2Double(x * 16);
    Pow2Double(x * 32);
    Pow2Double(x * 64);
    Pow2Double(x * 128);
  }

  lemma Pow2Of63()
    ensures IsPow2(0x8000_0000_0000_0000)
  {
    Pow2Step8(1);
    Pow2Step8(0x100);
    Pow2Step8(0x1_0000);
    Pow2Step8(0x100_0000);
    Pow2Step8(0x1_0000_0000);
    Pow2Step8(0x100_0000_0000);
    Pow2Step8(0x1_0000_0000_0000);
    Pow2Double(0x100_0000_0000_0000);
    Pow2Double(0x200_0000_0000_0000);
    Pow2Double(0x400_0000_0000_0000);
    Pow2Double(0x800_0000_0000_0000);
    Pow2Double(0x1000_0000_0000_0000);
    Pow2Double(0x2000_0000_0000_0000);
    Pow2Double(0x4000_0000_0000_0000);
  }

  method RoundUpPow2(v: u64) returns (res: u64)
    ensures v == 0 || (v as int) > 0x8000_0000_0000_0000 ==> res == 0
    ensures 1 <= v as int <= 0x8000_0000_0000_0000 ==>
      res >= v && IsPow2(res as int) && (res as int) <= 0x8000_0000_0000_0000
  {
    if v == 0 || v > 0x8000_0000_0000_0000 {
      return 0;
    }
    var p: u64 := 1;
    Pow2Of63();
    while p < v
      invariant IsPow2(p as int)
      invariant (p as int) <= 0x8000_0000_0000_0000
      decreases 0x8000_0000_0000_0000 - p as int
    {
      Pow2DoubleBound(p as int, 0x8000_0000_0000_0000);
      Pow2Double(p as int);
      p := p * 2;
    }
    return p;
  }

  ghost predicate ValidBlocks(poolSize: u64, bs: seq<Block>)
  {
    (forall i: int :: 0 <= i < |bs| ==>
      bs[i].size as int > 0 &&
      (bs[i].start as int) + (bs[i].size as int) <= poolSize as int) &&
    (forall i, j: int :: 0 <= i < j < |bs| ==>
      (bs[i].start as int) + (bs[i].size as int) <= bs[j].start as int)
  }

  ghost predicate AlignedBlocks(bs: seq<Block>)
  {
    forall i: int :: 0 <= i < |bs| ==>
      IsPow2(bs[i].size as int) && (bs[i].start as int) % (bs[i].size as int) == 0
  }

  ghost predicate BlocksDisjoint(a: Block, b: Block)
  {
    (a.start as int) + (a.size as int) <= b.start as int ||
    (b.start as int) + (b.size as int) <= a.start as int
  }

  ghost predicate DisjointBlockSeqs(a: seq<Block>, b: seq<Block>)
  {
    forall i, j: int :: 0 <= i < |a| && 0 <= j < |b| ==> BlocksDisjoint(a[i], b[j])
  }

  ghost predicate ValidPool(poolSize: u64, freeBlocks: seq<Block>, allocBlocks: seq<Block>)
  {
    ValidBlocks(poolSize, freeBlocks) &&
    ValidBlocks(poolSize, allocBlocks) &&
    AlignedBlocks(allocBlocks) &&
    DisjointBlockSeqs(freeBlocks, allocBlocks)
  }

  function InsertBlockSorted(bs: seq<Block>, blk: Block): seq<Block>
    requires blk.size as int > 0 && (blk.start as int) + (blk.size as int) <= U64_LIMIT
    requires forall i: int :: 0 <= i < |bs| ==> bs[i].size as int > 0 && (bs[i].start as int) + (bs[i].size as int) <= U64_LIMIT
    requires forall i, j: int :: 0 <= i < j < |bs| ==> (bs[i].start as int) + (bs[i].size as int) <= bs[j].start as int
    requires forall i: int :: 0 <= i < |bs| ==> BlocksDisjoint(blk, bs[i])
    ensures forall i, j: int :: 0 <= i < j < |InsertBlockSorted(bs, blk)| ==>
      (InsertBlockSorted(bs, blk)[i].start as int) + (InsertBlockSorted(bs, blk)[i].size as int) <= InsertBlockSorted(bs, blk)[j].start as int
    ensures forall k: int :: 0 <= k < |InsertBlockSorted(bs, blk)| ==>
      InsertBlockSorted(bs, blk)[k] == blk || InsertBlockSorted(bs, blk)[k] in bs
    ensures blk in InsertBlockSorted(bs, blk)
    ensures |InsertBlockSorted(bs, blk)| == |bs| + 1
  {
    InsertBlockSortedAt(bs, blk, 0)
  }

  function InsertBlockSortedAt(bs: seq<Block>, blk: Block, idx: int): seq<Block>
    requires 0 <= idx <= |bs|
    requires blk.size as int > 0 && (blk.start as int) + (blk.size as int) <= U64_LIMIT
    requires forall i: int :: 0 <= i < |bs| ==> bs[i].size as int > 0 && (bs[i].start as int) + (bs[i].size as int) <= U64_LIMIT
    requires forall i, j: int :: 0 <= i < j < |bs| ==> (bs[i].start as int) + (bs[i].size as int) <= bs[j].start as int
    requires forall i: int :: 0 <= i < |bs| ==> BlocksDisjoint(blk, bs[i])
    requires forall i: int :: 0 <= i < idx ==> (bs[i].start as int) + (bs[i].size as int) <= blk.start as int
    ensures forall i, j: int :: 0 <= i < j < |InsertBlockSortedAt(bs, blk, idx)| ==>
      (InsertBlockSortedAt(bs, blk, idx)[i].start as int) + (InsertBlockSortedAt(bs, blk, idx)[i].size as int) <= InsertBlockSortedAt(bs, blk, idx)[j].start as int
    ensures forall k: int :: 0 <= k < |InsertBlockSortedAt(bs, blk, idx)| ==>
      InsertBlockSortedAt(bs, blk, idx)[k] == blk || InsertBlockSortedAt(bs, blk, idx)[k] in bs
    ensures blk in InsertBlockSortedAt(bs, blk, idx)
    ensures |InsertBlockSortedAt(bs, blk, idx)| == |bs| + 1
    decreases |bs| - idx
  {
    if idx == |bs| then
      bs + [blk]
    else if blk.start < bs[idx].start then
      assert BlocksDisjoint(blk, bs[idx]);
      assert (blk.start as int) + (blk.size as int) <= bs[idx].start as int;
      bs[..idx] + [blk] + bs[idx..]
    else
      InsertBlockSortedAt(bs, blk, idx + 1)
  }

  lemma MergeDisjoint(last: Block, cur: Block, merged: Block, b: Block)
    requires last.size as int > 0 && cur.size as int > 0 && b.size as int > 0
    requires (last.size as int) + (cur.size as int) < U64_LIMIT
    requires (last.start as int) + (last.size as int) == cur.start as int
    requires merged == Block(last.start, last.size + cur.size)
    requires BlocksDisjoint(last, b) && BlocksDisjoint(cur, b)
    ensures BlocksDisjoint(merged, b)
  {
  }

  method CoalesceFree(poolSize: u64, bs: seq<Block>, ghost allocBlocks: seq<Block>) returns (res: seq<Block>)
    requires ValidBlocks(poolSize, bs)
    requires ValidBlocks(poolSize, allocBlocks)
    requires DisjointBlockSeqs(bs, allocBlocks)
    ensures ValidBlocks(poolSize, res)
    ensures DisjointBlockSeqs(res, allocBlocks)
  {
    if |bs| <= 1 {
      return bs;
    }
    res := [bs[0]];
    var idx := 1;
    while idx < |bs|
      invariant 1 <= idx <= |bs|
      invariant |res| >= 1
      invariant ValidBlocks(poolSize, res)
      invariant DisjointBlockSeqs(res, allocBlocks)
      invariant (res[|res|-1].start as int) + (res[|res|-1].size as int) <= bs[idx-1].start as int + bs[idx-1].size as int
      decreases |bs| - idx
    {
      var last := res[|res| - 1];
      var cur := bs[idx];
      if last.start + last.size == cur.start {
        var merged := Block(last.start, last.size + cur.size);
        forall j: int | 0 <= j < |allocBlocks|
          ensures BlocksDisjoint(merged, allocBlocks[j])
        {
          MergeDisjoint(last, cur, merged, allocBlocks[j]);
        }
        res := res[..|res| - 1] + [merged];
      } else {
        res := res + [cur];
      }
      idx := idx + 1;
    }
  }

  method PoolAlloc(poolSize: u64, freeBlocks: seq<Block>, allocBlocks: seq<Block>, reqSize: u64)
    returns (ok: bool, relStart: u64, allocSize: u64, newFree: seq<Block>, newAlloc: seq<Block>)
    requires ValidPool(poolSize, freeBlocks, allocBlocks)
    requires reqSize > 0
    ensures ok ==> (
      IsPow2(allocSize as int) &&
      allocSize >= reqSize &&
      (relStart as int) % (allocSize as int) == 0 &&
      (relStart as int) + (allocSize as int) <= poolSize as int &&
      Block(relStart, allocSize) in newAlloc &&
      Block(relStart, allocSize) !in allocBlocks &&
      ValidPool(poolSize, newFree, newAlloc) &&
      (forall j: int :: 0 <= j < |allocBlocks| ==> BlocksDisjoint(Block(relStart, allocSize), allocBlocks[j]))
    )
    ensures !ok ==> newFree == freeBlocks && newAlloc == allocBlocks && relStart == 0 && allocSize == 0
  {
    allocSize := RoundUpPow2(reqSize);
    if allocSize == 0 || allocSize > poolSize {
      return false, 0, 0, freeBlocks, allocBlocks;
    }

    var i := 0;
    while i < |freeBlocks|
      invariant 0 <= i <= |freeBlocks|
    {
      var blk := freeBlocks[i];
      var s := blk.start;
      var sz := blk.size;
      if sz >= allocSize {
        var rem := s % allocSize;
        var delta := if rem == 0 then 0 else allocSize - rem;
        if delta <= sz - allocSize {
          var alignedStart := s + delta;
          assert (alignedStart as int) % (allocSize as int) == 0 by {
            AlignLemma(s as int, allocSize as int);
          }
          var allocBlk := Block(alignedStart, allocSize);

          var prefix := freeBlocks[..i];
          var suffix := freeBlocks[i + 1..];
          var updated := prefix;
          if alignedStart > s {
            updated := updated + [Block(s, alignedStart - s)];
          }
          var blockEnd := s + sz;
          var allocEnd := alignedStart + allocSize;
          if allocEnd < blockEnd {
            updated := updated + [Block(allocEnd, blockEnd - allocEnd)];
          }
          updated := updated + suffix;

          assert ValidBlocks(poolSize, updated);
          assert DisjointBlockSeqs(updated, allocBlocks);
          assert forall j: int :: 0 <= j < |allocBlocks| ==> BlocksDisjoint(allocBlk, allocBlocks[j]);
          assert DisjointBlockSeqs(updated, [allocBlk]);
          assert allocBlk !in allocBlocks;

          newFree := updated;
          newAlloc := InsertBlockSorted(allocBlocks, allocBlk);
          return true, alignedStart, allocSize, newFree, newAlloc;
        }
      }
      i := i + 1;
    }

    return false, 0, 0, freeBlocks, allocBlocks;
  }

  lemma MulModZero(k: int, a: int)
    requires k >= 0 && a >= 1
    ensures (k * a) % a == 0
    decreases k
  {
    if k > 0 {
      MulModZero(k - 1, a);
      assert k * a == (k - 1) * a + a;
    }
  }

  lemma AlignLemma(s: int, a: int)
    requires s >= 0 && a >= 1
    ensures var rem := s % a;
      var delta := if rem == 0 then 0 else a - rem;
      0 <= delta < a && (s + delta) % a == 0
  {
    var rem := s % a;
    var q := s / a;
    assert s == q * a + rem;
    if rem == 0 {
      MulModZero(q, a);
    } else {
      assert s + (a - rem) == (q + 1) * a;
      MulModZero(q + 1, a);
    }
  }

  method PoolFree(poolSize: u64, freeBlocks: seq<Block>, allocBlocks: seq<Block>, relStart: u64, blockSize: u64)
    returns (ok: bool, newFree: seq<Block>, newAlloc: seq<Block>)
    requires ValidPool(poolSize, freeBlocks, allocBlocks)
    ensures ok <==> Block(relStart, blockSize) in allocBlocks
    ensures ok ==> (
      ValidPool(poolSize, newFree, newAlloc) &&
      Block(relStart, blockSize) !in newAlloc &&
      |newAlloc| == |allocBlocks| - 1
    )
    ensures !ok ==> newFree == freeBlocks && newAlloc == allocBlocks
  {
    var target := Block(relStart, blockSize);
    var foundIdx := -1;
    var i := 0;
    while i < |allocBlocks|
      invariant 0 <= i <= |allocBlocks|
      invariant foundIdx == -1 ==> forall j: int :: 0 <= j < i ==> allocBlocks[j] != target
      invariant foundIdx != -1 ==> 0 <= foundIdx < |allocBlocks| && allocBlocks[foundIdx] == target
    {
      if allocBlocks[i] == target {
        foundIdx := i;
        break;
      }
      i := i + 1;
    }

    if foundIdx < 0 {
      return false, freeBlocks, allocBlocks;
    }

    newAlloc := allocBlocks[..foundIdx] + allocBlocks[foundIdx + 1..];
    var insertedFree := InsertBlockSorted(freeBlocks, target);
    newFree := CoalesceFree(poolSize, insertedFree, newAlloc);
    return true, newFree, newAlloc;
  }
}
