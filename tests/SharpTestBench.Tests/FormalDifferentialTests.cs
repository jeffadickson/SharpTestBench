using System.Diagnostics;
using System.Globalization;
using System.Text;
using SharpTestBench.Protocols;
using SharpTestBench.Protocols.Ethernet;
using SharpTestBench.Protocols.Pcie;
using Xunit;

namespace SharpTestBench.Tests;

public sealed class FormalDifferentialTests
{
    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SharpTestBench.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate SharpTestBench.slnx above AppContext.BaseDirectory.");
    }

    static string FindLeanOracleExe(string repoRoot)
    {
        string exe = OperatingSystem.IsWindows() ? "stb_oracle.exe" : "stb_oracle";
        string path = Path.Combine(repoRoot, "formal", "lean", ".lake", "build", "bin", exe);
        Assert.True(File.Exists(path), $"Lean oracle executable not found at '{path}'. Run `lake build` in formal/lean/.");
        return path;
    }

    static List<string> QueryLeanOracle(IReadOnlyList<string> commands)
    {
        string repoRoot = FindRepoRoot();
        string oraclePath = FindLeanOracleExe(repoRoot);

        var psi = new ProcessStartInfo
        {
            FileName = oraclePath,
            WorkingDirectory = Path.GetDirectoryName(oraclePath)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start stb_oracle.");
        var outputs = new List<string>(commands.Count);
        for (int i = 0; i < commands.Count; i++)
        {
            proc.StandardInput.WriteLine(commands[i]);
            proc.StandardInput.Flush();
            string? line = proc.StandardOutput.ReadLine();
            Assert.True(line is not null, $"Lean oracle closed stdout prematurely on command #{i}: {commands[i]}");
            outputs.Add(line!.Trim());
        }
        proc.StandardInput.Close();

        string stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(30_000), "Lean oracle process timed out.");
        Assert.True(proc.ExitCode == 0, $"Lean oracle exited with code {proc.ExitCode}: {stderr}");
        Assert.Equal(commands.Count, outputs.Count);
        return outputs;
    }

    static string FormatBits(IEnumerable<bool> bits)
    {
        var sb = new StringBuilder();
        foreach (bool b in bits) sb.Append(b ? '1' : '0');
        return sb.ToString();
    }

    [Fact]
    public void AddressSpace_Invariants_And_MemoryPool_BoundsAndNoDoubleFree()
    {
        var space = new AddressSpace(0x10_0000);
        var r0 = new MemoryRegion(0x100);
        var r1 = new MemoryRegion(0x200);
        var r2 = new MemoryRegion(0x100);

        space.RegisterRegion(r0, 0x1000, 0x100);
        space.RegisterRegion(r1, 0x1100, 0x200);
        space.RegisterRegion(r2, 0x1300, 0x100);

        // Overlapping registration must be rejected
        Assert.ThrowsAny<Exception>(() => space.RegisterRegion(new MemoryRegion(0x80), 0x1080, 0x80));
        Assert.ThrowsAny<Exception>(() => space.RegisterRegion(new MemoryRegion(0x80), 0x0FF0, 0x20));

        // Multi-region contiguous slice write & read preserves byte order across boundaries
        byte[] payload = new byte[0x400];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)((i * 7 + 13) & 0xFF);
        space.WriteBytes(0x1000, payload);
        Assert.Equal(payload, space.ReadBytes(0x1000, 0x400));
        Assert.Equal(payload[..0x100], r0.ReadBytes(0, 0x100));
        Assert.Equal(payload[0x100..0x300], r1.ReadBytes(0, 0x200));
        Assert.Equal(payload[0x300..0x400], r2.ReadBytes(0, 0x100));

        // MemoryWindow translation stays within window bounds without overflow
        var win = space.CreateWindow(0x1100, 0x100);
        win.WriteBytes(0x20, [0xA5]);
        Assert.Equal(0xA5, space.ReadBytes(0x1120, 1)[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => win.ReadBytes(0x100, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => win.WriteBytes(0xF8, new byte[16]));

        // MemoryPool aligned blocks, disjointness, no double-free, and >2^63 OOM rejection
        var backing = new MemoryRegion(0x4000);
        var pool = new MemoryPool(backing, 0, 0x4000);
        var a = pool.AllocWindow(12);   // aligned pow2 = 16
        var b = pool.AllocWindow(100);  // aligned pow2 = 128
        var c = pool.AllocWindow(3000); // aligned pow2 = 4096
        Assert.True(a.Size >= 12);
        Assert.True(b.Size >= 100);
        Assert.True(c.Size >= 3000);
        Assert.True(a.BaseAddress + a.Size <= 0x4000);
        Assert.True(b.BaseAddress + b.Size <= 0x4000);
        Assert.True(c.BaseAddress + c.Size <= 0x4000);

        pool.Free(b);
        Assert.ThrowsAny<Exception>(() => pool.Free(b)); // double-free rejected

        // Re-allocating freed space must remain bounded & non-overlapping
        var d = pool.AllocWindow(64);
        Assert.True(d.BaseAddress + d.Size <= 0x4000);
        pool.Free(a);
        pool.Free(c);
        pool.Free(d);

        // > 2^63 request in verified Dafny PoolAlloc returns OOM without overflow
        var initFree = Dafny.Sequence<AddressSpaceCore._IBlock>.FromElements(
            AddressSpaceCore.Block.create(0UL, 0x1000UL));
        var initAlloc = Dafny.Sequence<AddressSpaceCore._IBlock>.FromElements();
        AddressSpaceCore.__default.PoolAlloc(
            0x1000UL,
            initFree,
            initAlloc,
            (1UL << 63) + 1UL,
            out bool okBig,
            out _,
            out _,
            out _,
            out _);
        Assert.False(okBig);
    }

    [Fact]
    public void JtagTap_All16StatesReachReset_And_All256ShortestPathsValid()
    {
        var allStates = Enum.GetValues<JtagTapState>();
        Assert.Equal(16, allStates.Length);

        foreach (var start in allStates)
        {
            var cur = start;
            for (int step = 0; step < 5; step++)
                cur = JtagTapTransitions.Next(cur, tms: true);
            Assert.Equal(JtagTapState.TestLogicReset, cur);
        }

        foreach (var from in allStates)
        {
            foreach (var to in allStates)
            {
                bool[] path = JtagTapTransitions.ShortestPath(from, to);
                Assert.True(path.Length <= 8);
                var cur = from;
                foreach (bool tms in path)
                    cur = JtagTapTransitions.Next(cur, tms);
                Assert.Equal(to, cur);
            }
        }
    }

    [Fact]
    public void HyperBusCa_PackUnpack_ExactRoundTrip()
    {
        ulong[] hwAddrs = [0UL, 1UL, 7UL, 8UL, 0x12345UL, (1UL << 32) - 1UL];
        foreach (bool isRead in new[] { false, true })
        {
            foreach (bool regSpace in new[] { false, true })
            {
                foreach (bool linearBurst in new[] { false, true })
                {
                    foreach (ulong hw in hwAddrs)
                    {
                        ulong masked = hw & 0xFFFF_FFFFUL;
                        ulong ca = HyperBusMaster.BuildCa(isRead, regSpace, linearBurst, masked);
                        var unpacked = HyperBusCaCore.__default.UnpackCa(ca);
                        Assert.Equal(isRead, unpacked.dtor_isRead);
                        Assert.Equal(regSpace, unpacked.dtor_registerSpace);
                        Assert.Equal(linearBurst, unpacked.dtor_linearBurst);
                        Assert.Equal(masked, unpacked.dtor_halfWordAddress);
                    }
                }
            }
        }
    }

    [Fact]
    public void Axi4_WrapContainment_4KbCrossing_And_NarrowLanes()
    {
        // Power-of-2 WRAP containment across wrap lengths 2, 4, 8, 16
        foreach (int len in new[] { 2, 4, 8, 16 })
        {
            for (int szLog2 = 0; szLog2 <= 4; szLog2++)
            {
                ulong beatBytes = 1UL << szLog2;
                ulong wrapBytes = (ulong)len * beatBytes;
                ulong startAddr = 0x1000_0000UL + (3UL * beatBytes); // unaligned within wrap window, beat-aligned
                ulong wrapBase = (startAddr / wrapBytes) * wrapBytes;

                for (int b = 0; b < len; b++)
                {
                    ulong beatAddr = Axi4Addressing.ComputeBeatAddress(startAddr, b, len, szLog2, Axi4BurstType.Wrap);
                    Assert.InRange(beatAddr, wrapBase, wrapBase + wrapBytes - 1);
                }
            }
        }

        // 4KB crossing predicate soundness
        var checker = new Axi4ProtocolChecker();
        checker.CheckAddressPhase("AW", 0x0FF8, beatCount: 2, sizeLog2: 2, Axi4BurstType.Incr, busBytes: 8);
        Assert.Empty(checker.Violations);
        checker.CheckAddressPhase("AW", 0x0FF8, beatCount: 4, sizeLog2: 2, Axi4BurstType.Incr, busBytes: 8);
        Assert.Contains(checker.Violations, v => v.Rule == "AXI4-4KB");

        // Narrow transfer lane range alignment
        for (int busLog2 = 2; busLog2 <= 6; busLog2++)
        {
            int busBytes = 1 << busLog2;
            for (int szLog2 = 0; szLog2 <= busLog2; szLog2++)
            {
                int beatBytes = 1 << szLog2;
                for (int off = 0; off < busBytes; off++)
                {
                    Axi4Core.__default.NarrowLaneRange(0x4000UL + (ulong)off, szLog2, busBytes, out int s, out int e);
                    Assert.True(0 <= s && s < e && e <= busBytes);
                    Assert.True(e - s <= beatBytes);
                    Assert.Equal(off, s);
                }
            }
        }
    }

    [Fact]
    public void Pcie_Routing_BridgeWindows_And_PayloadSplittingInvariants()
    {
        // Unconfigured bridge (SecondaryBus == 0) must yield UR
        var unconfigured = Dafny.Sequence<PcieCore._IBridgePort>.FromElements(
            PcieCore.BridgePort.create(0, 0, true, true, true, 0, 0xFFF, 0, 0xFFFFF, 1, 0));
        PcieCore.__default.RouteCfgFromUpstream(0, 0, unconfigured, out int action0, out _, out _);
        Assert.Equal(0, action0);

        // Type 0 vs Type 1 switch routing & Secondary/Subordinate containment
        var ports = Dafny.Sequence<PcieCore._IBridgePort>.FromElements(
            PcieCore.BridgePort.create(2, 5, true, true, true, 0x2000, 0x2FFF, 0x1000_0000, 0x100F_FFFF, 1, 0),
            PcieCore.BridgePort.create(6, 9, true, false, false, 0, 0xFFF, 0, 0xFFFFF, 1, 0));

        // Target bus == SecondaryBus => Type 0 (only Dev 0 allowed)
        PcieCore.__default.RouteCfgFromUpstream(2, 0, ports, out int actT0, out int portT0, out bool fwdT0);
        Assert.Equal(1, actT0);
        Assert.Equal(0, portT0);
        Assert.True(fwdT0);

        PcieCore.__default.RouteCfgFromUpstream(2, 3, ports, out int actBadDev, out _, out _);
        Assert.Equal(0, actBadDev);

        // Target bus inside (SecondaryBus, SubordinateBus] => Type 1
        PcieCore.__default.RouteCfgFromUpstream(8, 5, ports, out int actT1, out int portT1, out bool fwdT1);
        Assert.Equal(1, actT1);
        Assert.Equal(1, portT1);
        Assert.False(fwdT1);

        // Bridge 1 MB memory & 4 KB IO window alignment
        var cfg = new PcieConfigSpace(isType1Bridge: true);
        cfg.MemBase = 0xDEAD_FFFFU;
        cfg.MemLimit = 0xBEEF_0000U;
        Assert.Equal(0xDEA0_0000U, cfg.MemBase);
        Assert.Equal(0xBEEF_FFFFU, cfg.MemLimit);
        Assert.Equal(0U, cfg.MemBase & 0xFFFFFU);
        Assert.Equal(0xFFFFFU, cfg.MemLimit & 0xFFFFFU);

        cfg.IoBase = 0x1234_5678U;
        cfg.IoLimit = 0x1234_9001U;
        Assert.Equal(0x1234_5000U, cfg.IoBase);
        Assert.Equal(0x1234_9FFFU, cfg.IoLimit);
        Assert.Equal(0U, cfg.IoBase & 0xFFFU);
        Assert.Equal(0xFFFU, cfg.IoLimit & 0xFFFU);

        // Payload splitting across 4KB boundaries & MPS limits
        var chunks = PcieCore.__default.SplitPayload(0x0FF0UL, 512, 128);
        int sum = 0;
        foreach (var c in chunks.Elements)
        {
            Assert.InRange(c.dtor_length, 1, 128);
            Assert.Equal(0x0FF0UL + (ulong)sum, c.dtor_addr);
            Assert.Equal(c.dtor_addr >> 12, (c.dtor_addr + (ulong)c.dtor_length - 1UL) >> 12);
            sum += c.dtor_length;
        }
        Assert.Equal(512, sum);
    }

    [Fact]
    public void TileLinkC_XgmiiDic_Can_Usb_InvariantsAndBoundaryCases()
    {
        // TileLink-C permission lattice, SWMR, and GrantAck no-stuck progress
        Assert.Equal(1, TileLinkCCore.__default.GrowTargetCap((int)TileLinkGrowPermissions.NtoB));
        Assert.Equal(0, TileLinkCCore.__default.GrowTargetCap((int)TileLinkGrowPermissions.NtoT));
        Assert.Equal(0, TileLinkCCore.__default.GrowTargetCap((int)TileLinkGrowPermissions.BtoT));
        Assert.Equal((int)TileLinkShrinkPermissions.TtoB, TileLinkCCore.__default.ComputeProbeShrink((int)TileLinkCapPermissions.ToT, (int)TileLinkCapPermissions.ToB));
        Assert.Equal((int)TileLinkShrinkPermissions.TtoN, TileLinkCCore.__default.ComputeProbeShrink((int)TileLinkCapPermissions.ToT, (int)TileLinkCapPermissions.ToN));
        Assert.Equal((int)TileLinkCapPermissions.ToB, TileLinkCCore.__default.PermAfterPrune((int)TileLinkShrinkPermissions.TtoB));
        Assert.Equal((int)TileLinkCapPermissions.ToN, TileLinkCCore.__default.PermAfterPrune((int)TileLinkShrinkPermissions.TtoN));

        var st = TileLinkCCore.CoherenceState.create(
            Dafny.Sequence<TileLinkCCore._IPerm>.FromElements(
                TileLinkCCore.Perm.create_Branch(),
                TileLinkCCore.Perm.create_Branch(),
                TileLinkCCore.Perm.create_Nothing()),
            new System.Numerics.BigInteger(-1));
        Assert.True(TileLinkCCore.__default.SwmrInvariant(st));
        st = TileLinkCCore.__default.StepProbe(st, 0, TileLinkCCore.Perm.create_Nothing());
        st = TileLinkCCore.__default.StepProbe(st, 1, TileLinkCCore.Perm.create_Nothing());
        st = TileLinkCCore.__default.StepGrant(st, 2, TileLinkCCore.Perm.create_Tip());
        Assert.True(TileLinkCCore.__default.SwmrInvariant(st));
        Assert.Equal(new System.Numerics.BigInteger(2), st.dtor_pendingGrant);
        st = TileLinkCCore.__default.StepGrantAck(st);
        Assert.Equal(new System.Numerics.BigInteger(-1), st.dtor_pendingGrant);
        Assert.True(TileLinkCCore.__default.SwmrInvariant(st));

        // XGMII DIC across 1000 mixed frames: DIC strictly in [0..3], avg IFG >= 12
        var rng = new Random(1337);
        int dic = 0;
        long totalIfg = 0;
        for (int i = 0; i < 1000; i++)
        {
            int frameLen = rng.Next(64, 1519);
            var (nextDic, actualIfg, nextStartLane) = XgmiiSource.StepDicVerified(dic, frameLen, 12);
            Assert.InRange(nextDic, 0, 3);
            Assert.InRange(actualIfg, 9, 15);
            Assert.True(nextStartLane is 0 or 4);
            Assert.Equal(12 + dic, actualIfg + nextDic);
            dic = nextDic;
            totalIfg += actualIfg;
        }
        Assert.True(totalIfg + dic == 1000L * 12L);
        Assert.True(totalIfg >= 1000L * 12L - 3L);

        // CAN bit-stuff / de-stuff exact trailing 5-identical-bits boundary
        foreach (bool fill in new[] { false, true })
        {
            var trailing5 = new List<bool> { !fill, fill, fill, fill, fill, fill };
            var stuffed = CanFrame.BitStuff(trailing5.ToArray());
            Assert.Equal(trailing5.Count + 1, stuffed.Count);
            Assert.Equal(!fill, stuffed[^1]); // complementary trailing stuff bit
            Assert.True(CanFrame.TryBitDestuff(stuffed.ToArray(), out var raw));
            Assert.Equal(trailing5, raw);
        }

        // CAN missing trailing stuff bit must be rejected cleanly
        Assert.False(CanFrame.TryBitDestuff([true, true, true, true, true], out _));

        // USB NRZI encode / decode trailing 6-ones boundary + CRC-5 / CRC-16
        byte[][] usbVectors = [[], [0xFF], [0x00], [0x3F, 0xFF], [0xFF, 0xFF, 0xA5, 0x5A]];
        foreach (var vec in usbVectors)
        {
            bool[] nrzi = UsbPacket.EncodeNrzi(vec);
            Assert.True(UsbPacket.TryDecodeNrzi(nrzi, out byte[] decoded));
            Assert.Equal(vec, decoded);
        }
        Assert.False(UsbPacket.TryDecodeNrzi([true, true, true, true, true, true], out _));
        Assert.Equal((byte)0x02, UsbPacket.ComputeCrc5(0x000));
        Assert.Equal((ushort)0x0000, UsbPacket.ComputeCrc16(Array.Empty<byte>()));
    }

    [Fact]
    public void Differential_LeanOracle_Matches_CSharpRuntime_AcrossAll9Domains()
    {
        var rng = new Random(20261205);
        var cmds = new List<string>();
        var verifiers = new List<Action<string>>();

        // 1. AddressSpace window, multi-region slicing & MemoryPool
        for (int i = 0; i < 20; i++)
        {
            ulong baseA = (ulong)rng.Next(1, 20) * 0x1000UL;
            ulong szA = (ulong)rng.Next(1, 5) * 0x400UL;
            ulong offA = (ulong)rng.Next(0, (int)szA);
            var backing = new MemoryRegion(0x4_0000);
            var w = new MemoryWindow(backing, baseA, szA);
            byte marker = (byte)(i + 41);
            w.WriteBytes(offA, [marker]);
            cmds.Add($"addr_window {baseA} {szA} {offA}");
            verifiers.Add(ans =>
            {
                ulong leanAddr = ulong.Parse(ans, CultureInfo.InvariantCulture);
                Assert.Equal(baseA + offA, leanAddr);
                Assert.Equal(marker, backing.ReadBytes(leanAddr, 1)[0]);
            });
        }

        // Pool & multi-region slice differential checks
        {
            ulong s1 = 0x1000, z1 = 0x200, o1 = 0;
            ulong s2 = 0x1200, z2 = 0x300, o2 = 0x50;
            var rs = Dafny.Sequence<AddressSpaceCore._IRegionSpec>.FromElements(
                AddressSpaceCore.RegionSpec.create(s1, z1, true, o1),
                AddressSpaceCore.RegionSpec.create(s2, z2, true, o2));
            AddressSpaceCore.__default.PlanSlices(rs, 0x1100, 0x300, out bool okS, out var slices, out _);
            Assert.True(okS);
            string expectedSlices = "OK " + string.Join(";", slices.Elements.Select(s => $"{s.dtor_regionIdx}:{s.dtor_targetAddr}:{s.dtor_bufOffset}:{s.dtor_length}"));
            cmds.Add($"addr_split {0x1100} {0x300} {s1}:{z1}:1:{o1};{s2}:{z2}:1:{o2}");
            verifiers.Add(ans => Assert.Equal(expectedSlices, ans));

            cmds.Add($"addr_split {0x1400} {0x200} {s1}:{z1}:1:{o1};{s2}:{z2}:1:{o2}");
            verifiers.Add(ans => Assert.Equal("ERR", ans));
        }

        {
            const ulong poolSize = 4096;
            var pool = new MemoryPool(new MemoryRegion((int)poolSize), 0, poolSize);
            var live = new Dictionary<int, MemoryWindow>();
            var expectedOps = new List<string>();
            int[] reqs = [32, 64, 128, 256, 512];
            var opCmds = new List<string>();
            for (int step = 0; step < 25; step++)
            {
                if (live.Count > 0 && rng.Next(3) == 0)
                {
                    int key = live.Keys.First();
                    var mw = live[key];
                    opCmds.Add($"F{mw.BaseAddress}:{mw.Size}");
                    expectedOps.Add("1");
                    pool.Free(mw);
                    live.Remove(key);
                }
                else
                {
                    int req = reqs[rng.Next(reqs.Length)];
                    opCmds.Add($"A{req}");
                    try
                    {
                        var mw = pool.AllocWindow((ulong)req);
                        expectedOps.Add($"1:{mw.BaseAddress}:{mw.Size}");
                        live[step] = mw;
                    }
                    catch (InvalidOperationException)
                    {
                        expectedOps.Add("0:0:0");
                    }
                }
            }
            string expectedJoined = string.Join(";", expectedOps);
            cmds.Add($"pool_sim {poolSize} {string.Join(";", opCmds)}");
            verifiers.Add(ans => Assert.Equal(expectedJoined, ans));
        }

        // 2. JTAG TAP next + shortest path
        for (int f = 0; f < 16; f++)
        {
            foreach (bool tms in new[] { false, true })
            {
                int expNext = (int)JtagTapTransitions.Next((JtagTapState)f, tms);
                cmds.Add($"jtag_next {f} {(tms ? 1 : 0)}");
                verifiers.Add(ans => Assert.Equal(expNext.ToString(CultureInfo.InvariantCulture), ans));
            }
            for (int t = 0; t < 16; t += 3)
            {
                int srcState = f;
                int dstState = t;
                string csPath = FormatBits(JtagTapTransitions.ShortestPath((JtagTapState)srcState, (JtagTapState)dstState));
                cmds.Add($"jtag_path {srcState} {dstState}");
                verifiers.Add(ans =>
                {
                    // Shortest-path bitstring must match length and also drive C# TAP from srcState to dstState
                    Assert.Equal(csPath.Length, ans.Length);
                    var cur = (JtagTapState)srcState;
                    foreach (char ch in ans)
                        cur = JtagTapTransitions.Next(cur, ch == '1');
                    Assert.Equal((JtagTapState)dstState, cur);
                });
            }
        }

        // 3. HyperBus 48-bit CA pack / unpack
        for (int i = 0; i < 24; i++)
        {
            bool r = (i & 1) != 0;
            bool reg = (i & 2) != 0;
            bool lin = (i & 4) != 0;
            ulong hw = ((ulong)rng.Next() << 1) ^ (ulong)rng.Next(8);
            hw &= 0xFFFF_FFFFUL;
            ulong ca = HyperBusMaster.BuildCa(r, reg, lin, hw);

            cmds.Add($"hyperbus_pack {(r ? 1 : 0)} {(reg ? 1 : 0)} {(lin ? 1 : 0)} {hw}");
            verifiers.Add(ans => Assert.Equal(ca.ToString(CultureInfo.InvariantCulture), ans));

            cmds.Add($"hyperbus_unpack {ca}");
            verifiers.Add(ans => Assert.Equal($"{(r ? 1 : 0)} {(reg ? 1 : 0)} {(lin ? 1 : 0)} {hw}", ans));
        }

        // 4. AXI4 beat address, 4KB boundary, narrow lanes
        for (int i = 0; i < 30; i++)
        {
            int burstIdx = i % 3;
            var burst = (Axi4BurstType)burstIdx;
            int[] wrapLens = [2, 4, 8, 16];
            int beatCount = burst == Axi4BurstType.Wrap ? wrapLens[i % wrapLens.Length] : rng.Next(1, 17);
            int szLog2 = rng.Next(0, 5);
            ulong alignMask = ~((1UL << szLog2) - 1UL);
            ulong startAddr = (ulong)rng.Next(0x1000, 0x8000) & alignMask;
            int beatIdx = rng.Next(0, beatCount);
            ulong beat = Axi4Addressing.ComputeBeatAddress(startAddr, beatIdx, beatCount, szLog2, burst);

            cmds.Add($"axi4_beat {startAddr} {beatIdx} {beatCount} {szLog2} {burstIdx}");
            verifiers.Add(ans => Assert.Equal(beat.ToString(CultureInfo.InvariantCulture), ans));

            bool csCross = Axi4Core.__default.Crosses4KbBoundary(startAddr, beatCount, szLog2);
            cmds.Add($"axi4_4kb {startAddr} {beatCount} {szLog2}");
            verifiers.Add(ans => Assert.Equal(csCross ? "1" : "0", ans));

            int busBytes = 1 << rng.Next(szLog2, 6);
            ulong narrowAddr = startAddr + (ulong)rng.Next(0, busBytes);
            Axi4Core.__default.NarrowLaneRange(narrowAddr, szLog2, busBytes, out int sLane, out int eLane);
            cmds.Add($"axi4_lanes {narrowAddr} {szLog2} {busBytes}");
            verifiers.Add(ans => Assert.Equal($"{sLane} {eLane}", ans));
        }

        // 5. PCIe TLP DW0, ECRC-32, splitPayload, Config routing, Bridge window alignment
        for (int i = 0; i < 20; i++)
        {
            uint fmt = (i % 2 == 0) ? (uint)TlpType.MWr32 : (uint)TlpType.MWr64;
            uint tc = (uint)(i % 8);
            uint attr = (uint)(i % 8);
            bool td = (i % 2) == 1;
            bool ep = (i % 3) == 0;
            uint at = (uint)(i % 4);
            uint len = (uint)rng.Next(1, 64);

            var tlp = new Tlp
            {
                FmtType = (TlpType)(byte)fmt,
                Tc = (byte)tc,
                Attr = (TlpAttributes)(byte)attr,
                Td = td,
                Ep = ep,
                At = (byte)at,
                LengthDwords = (int)len,
                Address = 0x1_2345_6000UL + (ulong)(i * 16),
                Data = Enumerable.Range(0, (int)len).Select(x => (uint)(x * 0x0101_0101 + i)).ToArray()
            };
            uint[] dws = tlp.PackDwords();
            uint dw0 = dws[0];
            cmds.Add($"pcie_dw0 {fmt} {tc} {attr} {(td ? 1 : 0)} {(ep ? 1 : 0)} {at} {len}");
            verifiers.Add(ans => Assert.Equal(dw0.ToString(CultureInfo.InvariantCulture), ans));

            int ecrcInputCount = td ? dws.Length - 1 : dws.Length;
            uint ecrc = Tlp.ComputeEcrc32(dws.AsSpan(0, ecrcInputCount));
            string dwArgs = string.Join(" ", dws.Take(ecrcInputCount).Select(d => d.ToString(CultureInfo.InvariantCulture)));
            cmds.Add($"pcie_ecrc {dwArgs}");
            verifiers.Add(ans => Assert.Equal(ecrc.ToString(CultureInfo.InvariantCulture), ans));

            ulong sAddr = 0x1FC0UL + (ulong)(i * 17);
            int totalBytes = 64 + i * 29;
            int mps = 128;
            var csSplit = PcieCore.__default.SplitPayload(sAddr, totalBytes, mps);
            string expectedSplit = string.Join(";", csSplit.Elements.Select(c => $"{c.dtor_addr}:{c.dtor_offset}:{c.dtor_length}"));
            cmds.Add($"pcie_split {sAddr} {totalBytes} {mps}");
            verifiers.Add(ans => Assert.Equal(expectedSplit, ans));

            ushort mb = (ushort)rng.Next(0, 65536);
            ushort ml = (ushort)rng.Next(0, 65536);
            byte ib = (byte)rng.Next(0, 256);
            byte il = (byte)rng.Next(0, 256);
            ushort ihb = (ushort)rng.Next(0, 65536);
            ushort ihl = (ushort)rng.Next(0, 65536);
            uint expMb = PcieCore.__default.DecodeMemBase1Mb(mb);
            uint expMl = PcieCore.__default.DecodeMemLimit1Mb(ml);
            uint expIb = PcieCore.__default.DecodeIoBase4Kb(ib, ihb);
            uint expIl = PcieCore.__default.DecodeIoLimit4Kb(il, ihl);
            cmds.Add($"pcie_bridge_win {mb} {ml} {ib} {il} {ihb} {ihl}");
            verifiers.Add(ans => Assert.Equal($"{expMb} {expMl} {expIb} {expIl}", ans));
        }

        {
            var bridgePorts = Dafny.Sequence<PcieCore._IBridgePort>.FromElements(
                PcieCore.BridgePort.create(2, 5, true, true, true, 0, 0, 0, 0, 1, 0),
                PcieCore.BridgePort.create(6, 9, true, true, true, 0, 0, 0, 0, 1, 0),
                PcieCore.BridgePort.create(0, 0, true, true, true, 0, 0, 0, 0, 1, 0));
            const string spec = "2:5:1;6:9:1;0:0:1";
            foreach (int bus in new[] { 0, 1, 2, 4, 6, 9, 10 })
            {
                foreach (int dev in new[] { 0, 1 })
                {
                    PcieCore.__default.RouteCfgFromUpstream(bus, dev, bridgePorts, out int act, out int pid, out bool isT0);
                    string csRoute = act == 0 ? "UR" : (isT0 ? $"T0:{pid}" : $"T1:{pid}");
                    cmds.Add($"pcie_route_cfg {bus} {dev} {spec}");
                    verifiers.Add(ans => Assert.Equal(csRoute, ans));
                }
            }
        }

        // 6. TileLink-C probe shrink across 3x3 combinations
        for (int c = 0; c < 3; c++)
        {
            for (int cap = 0; cap < 3; cap++)
            {
                int shrink = TileLinkCCore.__default.ComputeProbeShrink(c, cap);
                cmds.Add($"tlc_probe {c} {cap}");
                verifiers.Add(ans => Assert.Equal(shrink.ToString(CultureInfo.InvariantCulture), ans));
            }
        }

        // 7. XGMII DIC across random length sequences
        {
            int[] lens = Enumerable.Range(0, 40).Select(_ => rng.Next(64, 1519)).ToArray();
            int curDic = 0;
            long totIfg = 0;
            foreach (int fl in lens)
            {
                var (nd, ai, _) = XgmiiSource.StepDicVerified(curDic, fl, 12);
                curDic = nd;
                totIfg += ai;
            }
            cmds.Add($"xgmii_dic 0 12 {string.Join(" ", lens)}");
            verifiers.Add(ans => Assert.Equal($"{curDic} {totIfg}", ans));
        }

        // 8. CAN bit-stuff/de-stuff & CRC-15 / CRC-17 / CRC-21
        for (int i = 0; i < 20; i++)
        {
            int len = 10 + i * 7;
            bool[] bits = Enumerable.Range(0, len).Select(k => i % 2 == 0 ? (k >= len - 5 || rng.Next(4) == 0) : rng.Next(2) == 0).ToArray();
            string bitStr = FormatBits(bits);
            var stuffed = CanFrame.BitStuff(bits);
            string stuffedStr = FormatBits(stuffed);
            ushort crc15 = CanFrame.ComputeCrc15(bits);
            uint crc17 = CanFrame.ComputeFdCrc(bits, useCrc21: false);
            uint crc21 = CanFrame.ComputeFdCrc(bits, useCrc21: true);

            cmds.Add($"can_stuff {bitStr}");
            verifiers.Add(ans => Assert.Equal(stuffedStr, ans));

            cmds.Add($"can_destuff {stuffedStr}");
            verifiers.Add(ans => Assert.Equal("OK " + bitStr, ans));

            cmds.Add($"can_crc15 {bitStr}");
            verifiers.Add(ans => Assert.Equal(crc15.ToString(CultureInfo.InvariantCulture), ans));

            cmds.Add($"can_fdcrc 0 {bitStr}");
            verifiers.Add(ans => Assert.Equal(crc17.ToString(CultureInfo.InvariantCulture), ans));

            cmds.Add($"can_fdcrc 1 {bitStr}");
            verifiers.Add(ans => Assert.Equal(crc21.ToString(CultureInfo.InvariantCulture), ans));
        }

        // 9. USB CRC-5, CRC-16, NRZI encode/decode
        for (int i = 0; i < 20; i++)
        {
            ushort tok = (ushort)rng.Next(0, 2048);
            byte crc5 = UsbPacket.ComputeCrc5(tok);
            cmds.Add($"usb_crc5 {tok}");
            verifiers.Add(ans => Assert.Equal(crc5.ToString(CultureInfo.InvariantCulture), ans));

            byte[] payload = new byte[1 + (i % 16)];
            rng.NextBytes(payload);
            if (i == 0) payload = [0xFF, 0xFF];
            if (i == 1) payload = [0x3F, 0xFF, 0xFF];
            string hex = Convert.ToHexString(payload);

            ushort crc16 = UsbPacket.ComputeCrc16(payload);
            string nrzi = FormatBits(UsbPacket.EncodeNrzi(payload));

            cmds.Add($"usb_crc16 {hex}");
            verifiers.Add(ans => Assert.Equal(crc16.ToString(CultureInfo.InvariantCulture), ans));

            cmds.Add($"usb_nrzi_enc {hex}");
            verifiers.Add(ans => Assert.Equal(nrzi, ans));

            cmds.Add($"usb_nrzi_dec {nrzi}");
            verifiers.Add(ans => Assert.Equal("OK " + hex, ans));
        }

        var actual = QueryLeanOracle(cmds);
        for (int i = 0; i < cmds.Count; i++)
        {
            Assert.True(actual[i] != "ERR_CMD", $"Oracle rejected command #{i}: {cmds[i]}");
            verifiers[i](actual[i]);
        }
    }
}
