module HyperBusCaCore {
  datatype CaFields = CaFields(
    isRead: bool,
    registerSpace: bool,
    linearBurst: bool,
    halfWordAddress: bv64
  )

  function PackCa(isRead: bool, registerSpace: bool, linearBurst: bool, halfWordAddress: bv64): bv64
  {
    (if isRead then (1 as bv64) << 47 else 0) |
    (if registerSpace then (1 as bv64) << 46 else 0) |
    (if linearBurst then (1 as bv64) << 45 else 0) |
    (((halfWordAddress >> 3) & 0x1FFF_FFFF) << 16) |
    (halfWordAddress & 0x7)
  }

  function UnpackCa(ca: bv64): CaFields
  {
    CaFields(
      isRead := ((ca >> 47) & 1) != 0,
      registerSpace := ((ca >> 46) & 1) != 0,
      linearBurst := ((ca >> 45) & 1) != 0,
      halfWordAddress := (((ca >> 16) & 0x1FFF_FFFF) << 3) | (ca & 0x7)
    )
  }

  lemma UnpackFlagBits(isRead: bool, registerSpace: bool, linearBurst: bool, addrPart: bv64)
    requires (addrPart & 0x0000_1FFF_FFFF_0007) == addrPart
    ensures var ca :=
      (if isRead then (1 as bv64) << 47 else 0) |
      (if registerSpace then (1 as bv64) << 46 else 0) |
      (if linearBurst then (1 as bv64) << 45 else 0) |
      addrPart;
      (((ca >> 47) & 1) != 0) == isRead &&
      (((ca >> 46) & 1) != 0) == registerSpace &&
      (((ca >> 45) & 1) != 0) == linearBurst &&
      ((ca >> 16) & 0x1FFF_FFFF) == ((addrPart >> 16) & 0x1FFF_FFFF) &&
      (ca & 0x7) == (addrPart & 0x7)
  {
  }

  lemma ReassembleAddr32(hwAddr: bv64)
    requires (hwAddr & 0xFFFF_FFFF) == hwAddr
    ensures var hi := ((hwAddr >> 3) & 0x1FFF_FFFF);
      var lo := hwAddr & 0x7;
      var packed := (hi << 16) | lo;
      (packed & 0x0000_1FFF_FFFF_0007) == packed &&
      ((((packed >> 16) & 0x1FFF_FFFF) << 3) | (packed & 0x7)) == hwAddr
  {
    var hi := ((hwAddr >> 3) & 0x1FFF_FFFF);
    var lo := hwAddr & 0x7;
    assert (hi << 3) | lo == hwAddr;
  }

  lemma PackUnpackRoundTrip(isRead: bool, registerSpace: bool, linearBurst: bool, hwAddr: bv64)
    requires hwAddr < (1 as bv64 << 32)
    ensures UnpackCa(PackCa(isRead, registerSpace, linearBurst, hwAddr)) ==
      CaFields(isRead, registerSpace, linearBurst, hwAddr)
  {
    assert (hwAddr & 0xFFFF_FFFF) == hwAddr;
    var hi := ((hwAddr >> 3) & 0x1FFF_FFFF);
    var lo := hwAddr & 0x7;
    var addrPart := (hi << 16) | lo;
    ReassembleAddr32(hwAddr);
    UnpackFlagBits(isRead, registerSpace, linearBurst, addrPart);
  }

  lemma PackReservedBitsZero(isRead: bool, registerSpace: bool, linearBurst: bool, hwAddr: bv64)
    ensures (PackCa(isRead, registerSpace, linearBurst, hwAddr) >> 48) == 0
    ensures (PackCa(isRead, registerSpace, linearBurst, hwAddr) & 0x0000_0000_0000_FFF8) == 0
  {
  }
}
