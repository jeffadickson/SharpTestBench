using System.Buffers.Binary;

namespace SharpTestBench.Protocols.Pcie;

/// <summary>Tracks PCIe Posted, Non-Posted, and Completion flow-control header/data credits.</summary>
public sealed class PcieFlowControlCredits
{
    /// <summary>Posted header credits available.</summary>
    public int PostedHeader { get; set; } = 64;
    /// <summary>Posted data credits available (16-byte units).</summary>
    public int PostedData { get; set; } = 1024;
    /// <summary>Non-Posted header credits available.</summary>
    public int NonPostedHeader { get; set; } = 64;
    /// <summary>Non-Posted data credits available.</summary>
    public int NonPostedData { get; set; } = 64;
    /// <summary>Completion header credits available.</summary>
    public int CompletionHeader { get; set; } = 64;
    /// <summary>Completion data credits available.</summary>
    public int CompletionData { get; set; } = 1024;

    /// <summary>Consumes credits corresponding to <paramref name="tlp"/>.</summary>
    public void Consume(Tlp tlp)
    {
        ArgumentNullException.ThrowIfNull(tlp);
        int dataCredits = tlp.HasData ? Math.Max(1, (tlp.Data.Length + 3) / 4) : 0;
        if (tlp.IsCompletion)
        {
            CompletionHeader = Math.Max(0, CompletionHeader - 1);
            CompletionData = Math.Max(0, CompletionData - dataCredits);
        }
        else if (tlp.HasData && tlp.IsMemory)
        {
            PostedHeader = Math.Max(0, PostedHeader - 1);
            PostedData = Math.Max(0, PostedData - dataCredits);
        }
        else
        {
            NonPostedHeader = Math.Max(0, NonPostedHeader - 1);
            NonPostedData = Math.Max(0, NonPostedData - dataCredits);
        }
    }
}

/// <summary>Bidirectional PCI Express port transmitting and receiving TLPs across a <see cref="PcieLink"/>.</summary>
public sealed class PciePort
{
    /// <summary>Diagnostic port name.</summary>
    public string Name { get; }
    /// <summary>Flow-control credit state.</summary>
    public PcieFlowControlCredits Credits { get; } = new();
    /// <summary>Connected peer port across the link.</summary>
    public PciePort? Peer { get; internal set; }
    /// <summary>Optional bridge Type 1 config space associated with this port (for Root Ports / Switch Downstream Ports).</summary>
    public PcieConfigSpace? BridgeConfig { get; set; }
    /// <summary>Maximum link speed.</summary>
    public PcieSpeed MaxSpeed { get; set; } = PcieSpeed.Gen4;
    /// <summary>Maximum link width.</summary>
    public PcieWidth MaxWidth { get; set; } = PcieWidth.X16;
    /// <summary>Callback invoked when a TLP arrives from <see cref="Peer"/>.</summary>
    public Func<Tlp, Task>? ReceiveHandler { get; set; }

    /// <summary>Optional wait for local non-posted request readiness before reserving a tag.</summary>
    /// <remarks>
    /// Applies to root and function request APIs. Return a task that completes when dispatch
    /// may proceed. The callback must not transmit the packet or reserve resources. Cancellation
    /// abandons the wait even if the returned task is shared. Forwarding, raw sends, posted
    /// writes and completions bypass this wait so a blocked requester can still make progress.
    /// </remarks>
    public Func<CancellationToken, Task>? WaitForRequestReadyAsync { get; set; }

    /// <summary>Creates a named <see cref="PciePort"/>.</summary>
    public PciePort(string name = "port") => Name = name;

    /// <summary>Transmits a TLP across the attached link to <see cref="Peer"/>.</summary>
    public async Task SendTlpAsync(Tlp tlp)
    {
        ArgumentNullException.ThrowIfNull(tlp);
        Credits.Consume(tlp);
        if (Peer?.ReceiveHandler is null)
            throw new InvalidOperationException($"PCIe port '{Name}' is not connected to a peer receiver.");
        await Peer.ReceiveHandler(tlp);
    }
}

/// <summary>Connects an upstream PCIe port and downstream PCIe port with bidirectional TLP transport.</summary>
public static class PcieLink
{
    /// <summary>Binds <paramref name="upstream"/> and <paramref name="downstream"/> ports together.</summary>
    public static void Connect(PciePort upstream, PciePort downstream)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(downstream);
        upstream.Peer = downstream;
        downstream.Peer = upstream;
    }
}

/// <summary>PCIe Function model implementing 4 KB Config Space, up to 6 BARs, DMA Read/Write/IO, completion reassembly, and MSI/MSI-X generation.</summary>
public class PcieFunction
{
    readonly Dictionary<byte, PendingCompletion> pendingTags = [];
    byte nextTag;

    sealed class PendingCompletion(int expectedBytes, TaskCompletionSource<byte[]> tcs)
    {
        public readonly byte[] Buffer = new byte[expectedBytes];
        public int Offset;
        public readonly TaskCompletionSource<byte[]> Tcs = tcs;
    }

    /// <summary>Assigned Bus/Device/Function ID (updated automatically during <see cref="PcieRootComplex.EnumerateAsync"/>).</summary>
    public PcieId Id { get; set; } = new(0, 0, 0);

    /// <summary>4 KB PCIe configuration space.</summary>
    public PcieConfigSpace Config { get; }

    /// <summary>Owning device's upstream port.</summary>
    public PciePort? UpstreamPort { get; internal set; }

    /// <summary>Creates a PCIe Function with optional config space (automatically includes Power Management and PCIe Express capabilities if absent).</summary>
    public PcieFunction(ushort vendorId = 0x1234, ushort deviceId = 0x0001, PcieConfigSpace? config = null)
    {
        Config = config ?? new PcieConfigSpace(vendorId, deviceId);
        if (Config.GetCapability<PmCapability>() is null)
            Config.RegisterCapability(new PmCapability());
        if (Config.GetCapability<PcieExpressCapability>() is null)
            Config.RegisterCapability(new PcieExpressCapability());
    }

    /// <summary>Configures a BAR slot on this function.</summary>
    public BarConfig RegisterBar(int index, ulong size, BarType type = BarType.Mem32, bool prefetchable = false, Region? backing = null)
        => Config.RegisterBar(index, size, type, prefetchable, backing);

    /// <summary>Performs a non-posted PCIe Memory Read DMA from this function toward the fabric.</summary>
    public async Task<byte[]> MemReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length == 0) return [];
        if ((Config.Command & PcieCommandFlags.BusMaster) == 0)
            throw new InvalidOperationException($"Function {Id} attempted DMA read with Bus Master disabled.");
        var pcieCap = Config.GetCapability<PcieExpressCapability>();
        int mrrs = pcieCap?.MaxReadRequestSize ?? 512;

        byte[] result = new byte[length];
        int pos = 0;
        while (pos < length)
        {
            int chunk = Math.Min(length - pos, mrrs);
            int alignOffset = (int)((address + (ulong)pos) & 3UL);
            int dwords = (alignOffset + chunk + 3) / 4;
            byte fbe = ComputeFirstBe(alignOffset, chunk);
            byte lbe = ComputeLastBe(alignOffset, chunk, dwords);

            await PcieTransactions.WaitForReadyAsync(UpstreamPort, ct);
            byte tag = PcieTransactions.AvailableTag(pendingTags, ref nextTag, ct);
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.None);

            ulong reqAddr = address + (ulong)pos;
            var req = new Tlp
            {
                FmtType = reqAddr > uint.MaxValue ? TlpType.MRd64 : TlpType.MRd32,
                Address = reqAddr,
                LengthDwords = dwords,
                FirstBe = fbe,
                LastBe = lbe,
                RequesterId = Id,
                Tag = tag
            };
            byte[] part = await PcieTransactions.RequestAsync(tcs.Task, ct, pendingTags, new PendingCompletion(chunk, tcs),
                SendUpstreamAsync, req);
            part.CopyTo(result, pos);
            pos += chunk;
        }
        return result;
    }

    /// <summary>Performs a posted PCIe Memory Write DMA from this function toward the fabric.</summary>
    public async Task MemWriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.IsEmpty) return;
        ct.ThrowIfCancellationRequested();
        if ((Config.Command & PcieCommandFlags.BusMaster) == 0)
            throw new InvalidOperationException($"Function {Id} attempted DMA write with Bus Master disabled.");
        var pcieCap = Config.GetCapability<PcieExpressCapability>();
        int mps = pcieCap?.MaxPayloadSize ?? 128;

        if (mps is >= 1 and <= 4096 && address <= ulong.MaxValue - (ulong)data.Length)
        {
            var chunks = PcieCore.__default.SplitPayload(address, data.Length, mps);
            foreach (var c in chunks.Elements)
            {
                var req = new Tlp
                {
                    FmtType = c.dtor_addr > uint.MaxValue ? TlpType.MWr64 : TlpType.MWr32,
                    Address = c.dtor_addr,
                    RequesterId = Id,
                    Tag = unchecked(nextTag++)
                };
                req.SetPayloadBytes(data.Span.Slice(c.dtor_offset, c.dtor_length), c.dtor_addr);
                await SendUpstreamAsync(req);
            }
            return;
        }

        int pos = 0;
        while (pos < data.Length)
        {
            int chunk = Math.Min(data.Length - pos, mps);
            ulong reqAddr = address + (ulong)pos;
            var req = new Tlp
            {
                FmtType = reqAddr > uint.MaxValue ? TlpType.MWr64 : TlpType.MWr32,
                Address = reqAddr,
                RequesterId = Id,
                Tag = unchecked(nextTag++)
            };
            req.SetPayloadBytes(data.Span.Slice(pos, chunk), reqAddr);
            await SendUpstreamAsync(req);
            pos += chunk;
        }
    }

    /// <summary>Performs a PCIe I/O Write DMA (1..4 bytes).</summary>
    public async Task IoWriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.Length < 1 || data.Length > 4) throw new ArgumentOutOfRangeException(nameof(data), "PCIe IO writes must be 1..4 bytes.");
        ct.ThrowIfCancellationRequested();
        int first = PcieTransactions.FirstIoPart(address, data.Length);
        if (first < data.Length)
        {
            ulong next = address + (uint)first;
            await IoWriteAsync(address, data[..first], ct);
            await IoWriteAsync(next, data[first..], ct);
            return;
        }
        await PcieTransactions.WaitForReadyAsync(UpstreamPort, ct);
        byte tag = PcieTransactions.AvailableTag(pendingTags, ref nextTag, ct);
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.None);
        var req = new Tlp { FmtType = TlpType.IoWr, Address = address, RequesterId = Id, Tag = tag };
        req.SetPayloadBytes(data.Span, address);
        await PcieTransactions.RequestAsync(tcs.Task, ct, pendingTags, new PendingCompletion(0, tcs),
            SendUpstreamAsync, req);
    }

    /// <summary>Performs a PCIe I/O Read DMA (1..4 bytes).</summary>
    public async Task<byte[]> IoReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        if (length < 1 || length > 4) throw new ArgumentOutOfRangeException(nameof(length), "PCIe IO reads must be 1..4 bytes.");
        ct.ThrowIfCancellationRequested();
        int first = PcieTransactions.FirstIoPart(address, length);
        if (first < length)
        {
            ulong next = address + (uint)first;
            byte[] low = await IoReadAsync(address, first, ct);
            byte[] high = await IoReadAsync(next, length - first, ct);
            return [.. low, .. high];
        }
        await PcieTransactions.WaitForReadyAsync(UpstreamPort, ct);
        byte tag = PcieTransactions.AvailableTag(pendingTags, ref nextTag, ct);
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.None);
        int align = (int)(address & 3UL);
        var req = new Tlp
        {
            FmtType = TlpType.IoRd,
            Address = address,
            LengthDwords = 1,
            FirstBe = ComputeFirstBe(align, length),
            RequesterId = Id,
            Tag = tag
        };
        return await PcieTransactions.RequestAsync(tcs.Task, ct, pendingTags, new PendingCompletion(length, tcs),
            SendUpstreamAsync, req);
    }

    /// <summary>Triggers an MSI interrupt vector by emitting a posted <see cref="TlpType.MWr64"/>/<see cref="TlpType.MWr32"/> TLP.</summary>
    public async Task SendMsiAsync(int vector = 0, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var msi = Config.GetCapability<MsiCapability>() ?? throw new InvalidOperationException("MSI capability not registered.");
        if (!msi.Enabled) throw new InvalidOperationException("MSI capability is not enabled.");
        int maxVectors = 1 << msi.MultiMessageEnable;
        if (vector < 0 || vector >= maxVectors) throw new ArgumentOutOfRangeException(nameof(vector));
        if (msi.PerVectorMasking && ((msi.MaskBits >> vector) & 1U) != 0)
        {
            msi.PendingBits |= 1U << vector;
            return;
        }
        uint msgData = (uint)((msi.MessageData & ~(maxVectors - 1)) | vector);
        byte[] payload = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, msgData);
        var tlp = new Tlp
        {
            FmtType = msi.MessageAddress > uint.MaxValue ? TlpType.MWr64 : TlpType.MWr32,
            Address = msi.MessageAddress,
            RequesterId = Id,
            Tag = unchecked(nextTag++)
        };
        tlp.SetPayloadBytes(payload, msi.MessageAddress);
        await SendUpstreamAsync(tlp);
    }

    /// <summary>Triggers an MSI-X interrupt vector from <see cref="MsixCapability.TableRegion"/>.</summary>
    public async Task SendMsixAsync(int vector = 0, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var msix = Config.GetCapability<MsixCapability>() ?? throw new InvalidOperationException("MSI-X capability not registered.");
        if (!msix.Enabled) throw new InvalidOperationException("MSI-X capability is not enabled.");
        var (addr, data, vecMasked) = msix.GetVector(vector);
        if (msix.FunctionMask || vecMasked)
        {
            int qwordIdx = vector / 64;
            int bit = vector % 64;
            ulong cur = msix.PbaRegion.ReadQwordAsync((ulong)(qwordIdx * 8), false, ct).GetAwaiter().GetResult();
            msix.PbaRegion.WriteQwordAsync((ulong)(qwordIdx * 8), cur | (1UL << bit), false, ct).GetAwaiter().GetResult();
            return;
        }
        byte[] payload = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, data);
        var tlp = new Tlp
        {
            FmtType = addr > uint.MaxValue ? TlpType.MWr64 : TlpType.MWr32,
            Address = addr,
            RequesterId = Id,
            Tag = unchecked(nextTag++)
        };
        tlp.SetPayloadBytes(payload, addr);
        await SendUpstreamAsync(tlp);
    }

    /// <summary>Processes an inbound TLP directed to this function.</summary>
    public virtual async Task HandleTlpAsync(Tlp tlp)
    {
        ArgumentNullException.ThrowIfNull(tlp);
        if (tlp.IsCompletion)
        {
            if (!pendingTags.TryGetValue(tlp.Tag, out var pending)) return;
            if (tlp.Status != TlpCompletionStatus.SuccessfulCompletion)
            {
                pendingTags.Remove(tlp.Tag);
                pending.Tcs.TrySetException(new InvalidOperationException($"PCIe completion failed with status {tlp.Status}."));
                return;
            }
            if (PcieTransactions.InvalidRead(tlp, pending.Buffer.Length - pending.Offset))
            {
                pendingTags.Remove(tlp.Tag);
                pending.Tcs.TrySetException(new InvalidOperationException("Incomplete PCIe read completion."));
                return;
            }
            if (tlp.HasData && pending.Offset < pending.Buffer.Length)
            {
                byte[] bytes = tlp.GetPayloadBytes();
                int start = tlp.LowerAddress & 3;
                int take = Math.Min(bytes.Length - start, pending.Buffer.Length - pending.Offset);
                if (take > 0)
                {
                    bytes.AsSpan(start, take).CopyTo(pending.Buffer.AsSpan(pending.Offset, take));
                    pending.Offset += take;
                }
            }
            if (pending.Offset >= pending.Buffer.Length || tlp.ByteCount <= (tlp.Data.Length * 4 - (tlp.LowerAddress & 3)))
            {
                pendingTags.Remove(tlp.Tag);
                pending.Tcs.TrySetResult(pending.Buffer);
            }
            return;
        }

        if (tlp.FmtType == TlpType.CfgRd0)
        {
            uint val = Config.ReadDword(tlp.RegisterNumber);
            var cpl = new Tlp
            {
                FmtType = TlpType.CplD,
                CompleterId = Id,
                RequesterId = tlp.RequesterId,
                Tag = tlp.Tag,
                Status = TlpCompletionStatus.SuccessfulCompletion,
                ByteCount = 4,
                LowerAddress = 0,
                LengthDwords = 1,
                Data = [val]
            };
            await SendUpstreamAsync(cpl);
            return;
        }

        if (tlp.FmtType == TlpType.CfgWr0)
        {
            uint val = tlp.Data.Length > 0 ? tlp.Data[0] : 0U;
            Config.WriteDword(tlp.RegisterNumber, val, tlp.FirstBe);
            if (tlp.RegisterNumber == 1) SyncMsixTableBacking();
            var cpl = new Tlp
            {
                FmtType = TlpType.Cpl,
                CompleterId = Id,
                RequesterId = tlp.RequesterId,
                Tag = tlp.Tag,
                Status = TlpCompletionStatus.SuccessfulCompletion,
                ByteCount = 4,
                LengthDwords = 0
            };
            await SendUpstreamAsync(cpl);
            return;
        }

        if (tlp.IsMemory || tlp.IsIo)
        {
            var bar = MatchBar(tlp.Address, tlp.IsIo);
            if (bar is null || bar.Backing is null)
            {
                if (tlp.IsIo || !tlp.HasData)
                {
                    await SendUpstreamAsync(new Tlp
                    {
                        FmtType = TlpType.Cpl,
                        CompleterId = Id,
                        RequesterId = tlp.RequesterId,
                        Tag = tlp.Tag,
                        Status = TlpCompletionStatus.UnsupportedRequest
                    });
                }
                return;
            }
            ulong localOffset = tlp.Address - bar.BaseAddress;
            if (tlp.HasData)
            {
                await PcieTransactions.WriteAsync(bar.Backing, localOffset & ~3UL, tlp);
                if (tlp.IsIo)
                {
                    await SendUpstreamAsync(new Tlp
                    {
                        FmtType = TlpType.Cpl,
                        CompleterId = Id,
                        RequesterId = tlp.RequesterId,
                        Tag = tlp.Tag,
                        Status = TlpCompletionStatus.SuccessfulCompletion
                    });
                }
            }
            else
            {
                ulong alignedLocal = localOffset & ~3UL;
                byte[] raw = await bar.Backing.ReadAsync(alignedLocal, tlp.LengthDwords * 4);
                uint[] dwords = new uint[tlp.LengthDwords];
                for (int i = 0; i < dwords.Length; i++)
                    dwords[i] = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i * 4, 4));
                var pcieCap = Config.GetCapability<PcieExpressCapability>();
                int mps = pcieCap?.MaxPayloadSize ?? 128;
                int rcb = pcieCap?.ReadCompletionBoundary ?? 64;
                foreach (var cpl in Tlp.SplitCompletions(tlp, dwords, Id, mps, rcb))
                    await SendUpstreamAsync(cpl);
            }
        }
    }

    internal BarConfig? MatchBar(ulong address, bool isIo)
    {
        bool enabled = isIo
            ? (Config.Command & PcieCommandFlags.IoSpace) != 0
            : (Config.Command & PcieCommandFlags.MemorySpace) != 0;
        if (!enabled) return null;

        for (int i = 0; i < Config.Bars.Count; i++)
        {
            var bar = Config.Bars[i];
            if (bar is null || bar.Index != i) continue;
            if (isIo != (bar.Type == BarType.Io)) continue;
            if (bar.BaseAddress == 0 && bar.Size > 0) continue;
            if (address >= bar.BaseAddress && address - bar.BaseAddress < bar.Size)
                return bar;
        }
        return null;
    }

    void SyncMsixTableBacking()
    {
        var msix = Config.GetCapability<MsixCapability>();
        if (msix is null) return;
        var bar = Config.Bars[msix.TableBir];
        if (bar?.Backing is MemoryRegion mem)
        {
            // Keep MSI-X table accessible inside the BAR if within range and unset.
            if (msix.TableOffset + (uint)msix.TableRegion.Size <= mem.Size)
                bar.Backing = CreateMsixOverlay(bar.Backing, msix);
        }
    }

    static Region CreateMsixOverlay(Region original, MsixCapability msix)
    {
        if (original is AddressSpace) return original;
        var space = new AddressSpace(original.Size);
        if (msix.TableOffset > 0)
            space.RegisterRegion(new MemoryWindow(original, 0, msix.TableOffset), 0, msix.TableOffset, 0);
        space.RegisterRegion(msix.TableRegion, msix.TableOffset, msix.TableRegion.Size, 0);
        ulong afterTable = msix.TableOffset + msix.TableRegion.Size;
        if (afterTable < original.Size)
            space.RegisterRegion(new MemoryWindow(original, afterTable, original.Size - afterTable), afterTable, original.Size - afterTable, 0);
        return space;
    }

    /// <summary>Sends a TLP upstream through the owning device's upstream port.</summary>
    protected Task SendUpstreamAsync(Tlp tlp)
    {
        if (UpstreamPort is null)
            throw new InvalidOperationException($"Function {Id} is not attached to a connected PcieDevice.");
        return UpstreamPort.SendTlpAsync(tlp);
    }


    static byte ComputeFirstBe(int alignOffset, int len)
    {
        byte mask = 0;
        for (int b = alignOffset; b < Math.Min(4, alignOffset + len); b++)
            mask |= (byte)(1 << b);
        return mask;
    }

    static byte ComputeLastBe(int alignOffset, int len, int dwords)
    {
        if (dwords <= 1) return 0;
        int rem = (alignOffset + len) - (dwords - 1) * 4;
        byte mask = 0;
        for (int b = 0; b < Math.Min(4, rem); b++)
            mask |= (byte)(1 << b);
        return mask;
    }
}

/// <summary>PCI Express Endpoint device container hosting 1..8 <see cref="PcieFunction"/> instances and an upstream <see cref="PciePort"/>.</summary>
public class PcieDevice
{
    readonly List<PcieFunction> functions = [];

    /// <summary>Upstream PCIe link port.</summary>
    public PciePort UpstreamPort { get; } = new("ep_upstream");

    /// <summary>Functions hosted by this device (Function 0..7).</summary>
    public IReadOnlyList<PcieFunction> Functions => functions;

    /// <summary>Primary Bus number assigned to this device.</summary>
    public byte BusNumber => functions.Count > 0 ? functions[0].Id.Bus : (byte)0;

    /// <summary>Device number assigned to this device.</summary>
    public byte DeviceNumber => functions.Count > 0 ? functions[0].Id.Device : (byte)0;

    /// <summary>Creates a PCIe device (optionally creating a default Function 0 when <paramref name="createDefaultFunction"/> is true).</summary>
    public PcieDevice(ushort vendorId = 0x1234, ushort deviceId = 0x0001, bool createDefaultFunction = true)
    {
        UpstreamPort.ReceiveHandler = HandleDownstreamTlpAsync;
        if (createDefaultFunction)
            AddFunction(new PcieFunction(vendorId, deviceId));
    }

    /// <summary>Adds a function to this device and assigns its function index (0..7).</summary>
    public T AddFunction<T>(T fn) where T : PcieFunction
    {
        ArgumentNullException.ThrowIfNull(fn);
        if (functions.Count >= 8) throw new InvalidOperationException("PCIe devices support at most 8 functions.");
        byte fnNum = (byte)functions.Count;
        fn.Id = new PcieId(BusNumber, DeviceNumber, fnNum);
        fn.UpstreamPort = UpstreamPort;
        functions.Add(fn);
        if (functions.Count > 1)
            functions[0].Config.HeaderType |= 0x80; // Multi-function bit
        return fn;
    }

    /// <summary>Handles TLPs arriving from the upstream PCIe link (virtual for vendor hard-IP device overrides).</summary>
    protected virtual async Task HandleDownstreamTlpAsync(Tlp tlp)
    {
        ArgumentNullException.ThrowIfNull(tlp);
        if (tlp.FmtType is TlpType.CfgRd0 or TlpType.CfgWr0)
        {
            byte fnIdx = tlp.CompleterId.Function;
            if (fnIdx < functions.Count && tlp.CompleterId.Device == 0)
            {
                functions[fnIdx].Id = new PcieId(tlp.CompleterId.Bus, 0, fnIdx);
                await functions[fnIdx].HandleTlpAsync(tlp);
                return;
            }
            await UpstreamPort.SendTlpAsync(new Tlp
            {
                FmtType = TlpType.Cpl,
                CompleterId = tlp.CompleterId,
                RequesterId = tlp.RequesterId,
                Tag = tlp.Tag,
                Status = TlpCompletionStatus.UnsupportedRequest
            });
            return;
        }

        if (tlp.IsCompletion)
        {
            byte fnIdx = tlp.RequesterId.Function;
            if (fnIdx < functions.Count)
                await functions[fnIdx].HandleTlpAsync(tlp);
            return;
        }

        if (tlp.IsMemory || tlp.IsIo)
        {
            foreach (var fn in functions)
            {
                if (fn.MatchBar(tlp.Address, tlp.IsIo) is not null)
                {
                    await fn.HandleTlpAsync(tlp);
                    return;
                }
            }
            if (tlp.IsIo || !tlp.HasData)
            {
                await UpstreamPort.SendTlpAsync(new Tlp
                {
                    FmtType = TlpType.Cpl,
                    CompleterId = functions[0].Id,
                    RequesterId = tlp.RequesterId,
                    Tag = tlp.Tag,
                    Status = TlpCompletionStatus.UnsupportedRequest
                });
            }
        }
    }
}

/// <summary>PCI Express Switch supporting multi-port Type 1 bridge configuration spaces, bus routing, and peer-to-peer DMA.</summary>
public sealed class PcieSwitch
{
    readonly List<PciePort> downstreamPorts = [];

    /// <summary>Upstream switch port connecting toward the Root Complex or parent switch.</summary>
    public PciePort UpstreamPort { get; } = new("sw_upstream");

    /// <summary>Upstream switch bridge config space (Type 1).</summary>
    public PcieConfigSpace UpstreamConfig { get; } = new(0x1234, 0x8001, isType1Bridge: true);

    /// <summary>Downstream switch ports.</summary>
    public IReadOnlyList<PciePort> DownstreamPorts => downstreamPorts;

    /// <summary>Creates a PCIe Switch with <paramref name="downstreamPortCount"/> downstream ports.</summary>
    public PcieSwitch(int downstreamPortCount = 2)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(downstreamPortCount, 1);
        UpstreamConfig.RegisterCapability(new PcieExpressCapability(devicePortType: 5));
        UpstreamPort.BridgeConfig = UpstreamConfig;
        UpstreamPort.ReceiveHandler = HandleFromUpstreamAsync;
        for (int i = 0; i < downstreamPortCount; i++)
            AddDownstreamPort();
    }

    /// <summary>Adds a new Type 1 downstream port to the switch.</summary>
    public PciePort AddDownstreamPort()
    {
        int idx = downstreamPorts.Count;
        var cfg = new PcieConfigSpace(0x1234, 0x8002, isType1Bridge: true);
        cfg.RegisterCapability(new PcieExpressCapability(devicePortType: 6));
        var port = new PciePort($"sw_dn_{idx}") { BridgeConfig = cfg };
        port.ReceiveHandler = tlp => HandleFromDownstreamAsync(port, tlp);
        downstreamPorts.Add(port);
        return port;
    }

    async Task HandleFromUpstreamAsync(Tlp tlp)
    {
        // Config Type 0 arriving on the switch's upstream port always targets the upstream bridge port itself (Dev 0 Fn 0).
        if (tlp.FmtType is TlpType.CfgRd0 or TlpType.CfgWr0)
        {
            if (tlp.CompleterId.Device == 0 && tlp.CompleterId.Function == 0)
            {
                await ServeBridgeConfigAsync(UpstreamPort, UpstreamConfig, tlp.CompleterId, tlp);
                return;
            }
            await SendUrCompletionAsync(UpstreamPort, tlp);
            return;
        }

        if (tlp.FmtType is TlpType.CfgRd1 or TlpType.CfgWr1)
        {
            byte targetBus = tlp.CompleterId.Bus;
            if (targetBus == UpstreamConfig.SecondaryBus)
            {
                int idx = tlp.CompleterId.Device;
                if (idx < downstreamPorts.Count && tlp.CompleterId.Function == 0)
                {
                    await ServeBridgeConfigAsync(UpstreamPort, downstreamPorts[idx].BridgeConfig!, tlp.CompleterId, tlp);
                    return;
                }
                await SendUrCompletionAsync(UpstreamPort, tlp);
                return;
            }
            PcieCore.__default.RouteCfgFromUpstream(targetBus, tlp.CompleterId.Device, BuildBridgePorts(), out int action, out int portIdx, out bool fwdIsType0);
            if (action == 1 && portIdx >= 0)
            {
                var dn = downstreamPorts[portIdx];
                var forwarded = fwdIsType0
                    ? CloneWithType(tlp, tlp.FmtType == TlpType.CfgRd1 ? TlpType.CfgRd0 : TlpType.CfgWr0)
                    : tlp;
                await dn.SendTlpAsync(forwarded);
                return;
            }
            await SendUrCompletionAsync(UpstreamPort, tlp);
            return;
        }

        if (tlp.IsCompletion)
        {
            byte destBus = tlp.RequesterId.Bus;
            foreach (var dn in downstreamPorts)
            {
                var cfg = dn.BridgeConfig!;
                if (cfg.SecondaryBus != 0 && destBus >= cfg.SecondaryBus && destBus <= cfg.SubordinateBus && dn.Peer is not null)
                {
                    await dn.SendTlpAsync(tlp);
                    return;
                }
            }
            return;
        }

        if (!await RouteDownstreamMemoryOrIoAsync(null, tlp))
        {
            if (tlp.IsIo || !tlp.HasData) await SendUrCompletionAsync(UpstreamPort, tlp);
        }
    }

    async Task HandleFromDownstreamAsync(PciePort sourcePort, Tlp tlp)
    {
        if (tlp.IsCompletion)
        {
            byte destBus = tlp.RequesterId.Bus;
            foreach (var dn in downstreamPorts)
            {
                if (dn == sourcePort) continue;
                var cfg = dn.BridgeConfig!;
                if (cfg.SecondaryBus != 0 && destBus >= cfg.SecondaryBus && destBus <= cfg.SubordinateBus && dn.Peer is not null)
                {
                    await dn.SendTlpAsync(tlp);
                    return;
                }
            }
            await UpstreamPort.SendTlpAsync(tlp);
            return;
        }

        if (tlp.IsMemory || tlp.IsIo)
        {
            // Peer-to-peer across switch downstream ports if address hits another sibling window.
            if (await RouteDownstreamMemoryOrIoAsync(sourcePort, tlp))
                return;
        }

        if (UpstreamPort.Peer is not null)
            await UpstreamPort.SendTlpAsync(tlp);
    }

    Dafny.ISequence<PcieCore._IBridgePort> BuildBridgePorts()
    {
        var arr = new PcieCore._IBridgePort[downstreamPorts.Count];
        for (int i = 0; i < downstreamPorts.Count; i++)
        {
            var dn = downstreamPorts[i];
            var cfg = dn.BridgeConfig!;
            arr[i] = PcieCore.BridgePort.create(
                cfg.SecondaryBus,
                cfg.SubordinateBus,
                dn.Peer is not null,
                (cfg.Command & PcieCommandFlags.IoSpace) != 0,
                (cfg.Command & PcieCommandFlags.MemorySpace) != 0,
                cfg.IoBase,
                cfg.IoLimit,
                cfg.MemBase,
                cfg.MemLimit,
                cfg.PrefetchMemBase,
                cfg.PrefetchMemLimit);
        }
        return Dafny.Sequence<PcieCore._IBridgePort>.FromArray(arr);
    }

    async Task<bool> RouteDownstreamMemoryOrIoAsync(PciePort? excludePort, Tlp tlp)
    {
        int excludeIdx = excludePort is null ? -1 : downstreamPorts.IndexOf(excludePort);
        int portIdx = PcieCore.__default.RouteMemOrIo(tlp.Address, tlp.IsIo, tlp.IsMemory, excludeIdx, BuildBridgePorts());
        if (portIdx >= 0)
        {
            await downstreamPorts[portIdx].SendTlpAsync(tlp);
            return true;
        }
        return false;
    }

    static async Task ServeBridgeConfigAsync(PciePort replyPort, PcieConfigSpace cfg, PcieId completerId, Tlp req)
    {
        if (req.FmtType is TlpType.CfgRd0 or TlpType.CfgRd1)
        {
            uint val = cfg.ReadDword(req.RegisterNumber);
            await replyPort.SendTlpAsync(new Tlp
            {
                FmtType = TlpType.CplD,
                CompleterId = completerId,
                RequesterId = req.RequesterId,
                Tag = req.Tag,
                Status = TlpCompletionStatus.SuccessfulCompletion,
                ByteCount = 4,
                LengthDwords = 1,
                Data = [val]
            });
        }
        else
        {
            cfg.WriteDword(req.RegisterNumber, req.Data.Length > 0 ? req.Data[0] : 0U, req.FirstBe);
            await replyPort.SendTlpAsync(new Tlp
            {
                FmtType = TlpType.Cpl,
                CompleterId = completerId,
                RequesterId = req.RequesterId,
                Tag = req.Tag,
                Status = TlpCompletionStatus.SuccessfulCompletion,
                ByteCount = 4
            });
        }
    }

    static Task SendUrCompletionAsync(PciePort replyPort, Tlp req)
        => replyPort.SendTlpAsync(new Tlp
        {
            FmtType = TlpType.Cpl,
            CompleterId = req.CompleterId,
            RequesterId = req.RequesterId,
            Tag = req.Tag,
            Status = TlpCompletionStatus.UnsupportedRequest
        });

    static Tlp CloneWithType(Tlp src, TlpType newType) => new()
    {
        FmtType = newType,
        Tc = src.Tc,
        Attr = src.Attr,
        LengthDwords = src.LengthDwords,
        RequesterId = src.RequesterId,
        CompleterId = src.CompleterId,
        Tag = src.Tag,
        FirstBe = src.FirstBe,
        LastBe = src.LastBe,
        Address = src.Address,
        RegisterNumber = src.RegisterNumber,
        Data = src.Data
    };
}

/// <summary>PCI Express Root Complex providing host DMA RAM pools, bus enumeration, BAR allocation, MMIO/IO routing, and MSI/MSI-X delivery.</summary>
public sealed class PcieRootComplex
{
    readonly List<PciePort> rootPorts = [];
    readonly List<(byte SecondaryBus, byte SubordinateBus, PciePort Port)> busRoutes = [];
    readonly List<(ulong Base, ulong Size, bool IsIo, PciePort Port)> barRoutes = [];
    readonly Dictionary<byte, PendingHostOp> pendingOps = [];
    readonly Dictionary<ulong, Action<ulong, uint>> msiHandlers = [];
    readonly List<Action<ulong, uint>> globalMsiHandlers = [];
    byte nextTag;
    byte nextBus = 1;
    ulong nextMmio32 = 0x8000_0000UL;
    ulong nextMmio64 = 0x0001_0000_0000UL;
    uint nextIo = 0x1000U;

    sealed class PendingHostOp(int expectedBytes, TaskCompletionSource<Tlp[]> tcs)
    {
        public readonly List<Tlp> Completions = [];
        public int ReceivedBytes;
        public readonly int ExpectedBytes = expectedBytes;
        public readonly TaskCompletionSource<Tlp[]> Tcs = tcs;
    }

    /// <summary>Root Complex BDF (default <c>00:00.0</c>).</summary>
    public PcieId Id { get; } = new(0, 0, 0);

    /// <summary>Full 64-bit host address space.</summary>
    public AddressSpace HostAddressSpace { get; } = new(1UL << 48);

    /// <summary>Host RAM region mapped at <c>0x0000_0000</c> for device DMA access.</summary>
    public SparseMemoryRegion HostRam { get; } = new(1UL << 31); // 2 GB low host memory

    /// <summary>Dynamic naturally-aligned DMA memory allocator inside <see cref="HostRam"/>.</summary>
    public MemoryPool DmaPool { get; }

    /// <summary>Root ports hosted by this Root Complex.</summary>
    public IReadOnlyList<PciePort> RootPorts => rootPorts;

    /// <summary>Discovered endpoint/switch BDFs populated by <see cref="EnumerateAsync"/>.</summary>
    public List<PcieId> DiscoveredFunctions { get; } = [];

    /// <summary>Creates a PCIe Root Complex with an initial host RAM mapping and MSI doorbell address window.</summary>
    public PcieRootComplex()
    {
        HostAddressSpace.RegisterRegion(HostRam, 0, HostRam.Size, 0);
        DmaPool = HostAddressSpace.CreateWindowPool(0x0010_0000UL, 0x1000_0000UL);
    }

    /// <summary>Creates and attaches a new Root Port.</summary>
    public PciePort AddRootPort()
    {
        int idx = rootPorts.Count;
        var port = new PciePort($"rc_rp_{idx}")
        {
            BridgeConfig = new PcieConfigSpace(0x1234, 0x0000, isType1Bridge: true)
        };
        port.ReceiveHandler = tlp => HandleFromRootPortAsync(port, tlp);
        rootPorts.Add(port);
        return port;
    }

    /// <summary>Connects a <see cref="PcieDevice"/> or <see cref="PcieSwitch"/> upstream port directly to a new Root Port.</summary>
    public PciePort Connect(PciePort downstreamUpstreamPort)
    {
        var rp = AddRootPort();
        PcieLink.Connect(rp, downstreamUpstreamPort);
        return rp;
    }

    /// <summary>Allocates a naturally-aligned DMA-accessible host memory window.</summary>
    public MemoryWindow AllocDmaWindow(ulong size) => DmaPool.AllocWindow(size);

    /// <summary>Registers an MSI/MSI-X interrupt callback invoked when any device writes to <paramref name="msiAddress"/> (or all MSI writes when null).</summary>
    public void RegisterMsiHandler(Action<ulong, uint> handler, ulong? msiAddress = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (msiAddress.HasValue) msiHandlers[msiAddress.Value] = handler;
        else globalMsiHandlers.Add(handler);
    }

    /// <summary>Enumerates all attached Root Ports, assigns bus numbers, allocates 32-bit/64-bit/IO BARs, and enables Bus Master &amp; Memory/IO spaces.</summary>
    public async Task EnumerateAsync(CancellationToken ct = default)
    {
        DiscoveredFunctions.Clear();
        busRoutes.Clear();
        barRoutes.Clear();
        nextBus = 1;

        foreach (var rp in rootPorts)
        {
            if (rp.Peer is null) continue;
            byte sec = nextBus++;
            rp.BridgeConfig!.PrimaryBus = 0;
            rp.BridgeConfig.SecondaryBus = sec;
            rp.BridgeConfig.Command = PcieCommandFlags.MemorySpace | PcieCommandFlags.IoSpace | PcieCommandFlags.BusMaster;
            var entry = (sec, (byte)255, rp);
            busRoutes.Add(entry);
            byte sub = await EnumerateBusAsync(rp, sec, ct);
            rp.BridgeConfig.SubordinateBus = sub;
            busRoutes[^1] = (sec, sub, rp);
        }
    }

    async Task<byte> EnumerateBusAsync(PciePort rootPort, byte bus, CancellationToken ct)
    {
        byte maxBus = bus;
        var portCfg = await TryConfigRead32Async(new PcieId(bus, 0, 0), 0, ct);
        if (portCfg is null || (portCfg.Value & 0xFFFFU) == 0xFFFFU)
            return maxBus;

        uint hdrWord = await ConfigRead32Async(new PcieId(bus, 0, 0), 3, ct);
        byte hdrType = (byte)((hdrWord >> 16) & 0xFFU);
        bool isBridge = (hdrType & 0x7F) == 1;
        bool isMulti = (hdrType & 0x80) != 0;

        if (!isBridge)
        {
            int maxFn = isMulti ? 8 : 1;
            for (byte fn = 0; fn < maxFn; fn++)
            {
                var id = new PcieId(bus, 0, fn);
                var vid = await TryConfigRead32Async(id, 0, ct);
                if (vid is null || (vid.Value & 0xFFFFU) == 0xFFFFU) continue;
                DiscoveredFunctions.Add(id);
                await ConfigureEndpointAsync(rootPort, id, ct);
            }
            return maxBus;
        }

        // Switch upstream port on bus -> probe downstream switch ports (bus + 1 devices 0..N).
        byte internalBus = nextBus++;
        await ConfigWrite32Async(new PcieId(bus, 0, 0), 6, (uint)(bus | (internalBus << 8) | (255 << 16)), ct);
        await ConfigWrite32Async(new PcieId(bus, 0, 0), 1, 0x0007U, ct);

        uint dnMmioMin = uint.MaxValue, dnMmioMax = 0;
        ulong dnPrefMin = ulong.MaxValue, dnPrefMax = 0;
        uint dnIoMin = uint.MaxValue, dnIoMax = 0;

        for (byte dev = 0; dev < 32; dev++)
        {
            var dnId = new PcieId(internalBus, dev, 0);
            var dnVid = await TryConfigRead32Async(dnId, 0, ct);
            if (dnVid is null || (dnVid.Value & 0xFFFFU) == 0xFFFFU) continue;

            byte dnSec = nextBus++;
            await ConfigWrite32Async(dnId, 6, (uint)(internalBus | (dnSec << 8) | (255 << 16)), ct);

            nextMmio32 = (nextMmio32 + 0xFFFFFUL) & ~0xFFFFFUL;
            nextMmio64 = (nextMmio64 + 0xFFFFFUL) & ~0xFFFFFUL;
            nextIo = (nextIo + 0xFFFU) & ~0xFFFU;
            uint mmioBefore = (uint)nextMmio32;
            ulong prefBefore = nextMmio64;
            uint ioBefore = nextIo;

            byte dnSub = await EnumerateBusAsync(rootPort, dnSec, ct);
            if (dnSub > maxBus) maxBus = dnSub;

            nextMmio32 = (nextMmio32 + 0xFFFFFUL) & ~0xFFFFFUL;
            nextMmio64 = (nextMmio64 + 0xFFFFFUL) & ~0xFFFFFUL;
            nextIo = (nextIo + 0xFFFU) & ~0xFFFU;
            uint mmioAfter = (uint)nextMmio32;
            ulong prefAfter = nextMmio64;
            uint ioAfter = nextIo;

            if (mmioAfter > mmioBefore)
            {
                uint baseReg = (mmioBefore >> 16) & 0xFFF0U;
                uint limReg = ((mmioAfter - 1U) >> 16) & 0xFFF0U;
                await ConfigWrite32Async(dnId, 8, baseReg | (limReg << 16), ct);
                dnMmioMin = Math.Min(dnMmioMin, mmioBefore);
                dnMmioMax = Math.Max(dnMmioMax, mmioAfter - 1U);
            }
            else
            {
                await ConfigWrite32Async(dnId, 8, 0x0000_FFF0U, ct);
            }
            if (prefAfter > prefBefore)
            {
                uint baseLo = (uint)(((prefBefore >> 16) & 0xFFF0UL) | 1UL);
                uint limLo = (uint)((((prefAfter - 1UL) >> 16) & 0xFFF0UL) | 1UL);
                await ConfigWrite32Async(dnId, 9, baseLo | (limLo << 16), ct);
                await ConfigWrite32Async(dnId, 10, (uint)(prefBefore >> 32), ct);
                await ConfigWrite32Async(dnId, 11, (uint)((prefAfter - 1UL) >> 32), ct);
                dnPrefMin = Math.Min(dnPrefMin, prefBefore);
                dnPrefMax = Math.Max(dnPrefMax, prefAfter - 1UL);
            }
            else
            {
                await ConfigWrite32Async(dnId, 9, 0x0001_FFF1U, ct);
                await ConfigWrite32Async(dnId, 10, 0xFFFFFFFFU, ct);
                await ConfigWrite32Async(dnId, 11, 0U, ct);
            }
            if (ioAfter > ioBefore)
            {
                uint ioBaseLo = ((ioBefore >> 8) & 0xF0U) | 1U;
                uint ioLimLo = (((ioAfter - 1U) >> 8) & 0xF0U) | 1U;
                uint dw7 = await ConfigRead32Async(dnId, 7, ct);
                await ConfigWrite32Async(dnId, 7, (dw7 & 0xFFFF0000U) | ioBaseLo | (ioLimLo << 8), ct);
                await ConfigWrite32Async(dnId, 12, (ioBefore >> 16) | (((ioAfter - 1U) >> 16) << 16), ct);
                dnIoMin = Math.Min(dnIoMin, ioBefore);
                dnIoMax = Math.Max(dnIoMax, ioAfter - 1U);
            }
            else
            {
                uint dw7 = await ConfigRead32Async(dnId, 7, ct);
                await ConfigWrite32Async(dnId, 7, (dw7 & 0xFFFF0000U) | 0x01F1U, ct);
                await ConfigWrite32Async(dnId, 12, 0x0000_FFFFU, ct);
            }

            await ConfigWrite32Async(dnId, 6, (uint)(internalBus | (dnSec << 8) | (dnSub << 16)), ct);
            await ConfigWrite32Async(dnId, 1, 0x0007U, ct);
        }

        if (dnMmioMax >= dnMmioMin)
            await ConfigWrite32Async(new PcieId(bus, 0, 0), 8, ((dnMmioMin >> 16) & 0xFFF0U) | (((dnMmioMax >> 16) & 0xFFF0U) << 16), ct);
        if (dnPrefMax >= dnPrefMin)
        {
            await ConfigWrite32Async(new PcieId(bus, 0, 0), 9, (uint)(((dnPrefMin >> 16) & 0xFFF0UL) | 1UL) | ((uint)(((dnPrefMax >> 16) & 0xFFF0UL) | 1UL) << 16), ct);
            await ConfigWrite32Async(new PcieId(bus, 0, 0), 10, (uint)(dnPrefMin >> 32), ct);
            await ConfigWrite32Async(new PcieId(bus, 0, 0), 11, (uint)(dnPrefMax >> 32), ct);
        }
        if (dnIoMax >= dnIoMin)
        {
            uint dw7 = await ConfigRead32Async(new PcieId(bus, 0, 0), 7, ct);
            await ConfigWrite32Async(new PcieId(bus, 0, 0), 7, (dw7 & 0xFFFF0000U) | (((dnIoMin >> 8) & 0xF0U) | 1U) | ((((dnIoMax >> 8) & 0xF0U) | 1U) << 8), ct);
            await ConfigWrite32Async(new PcieId(bus, 0, 0), 12, (dnIoMin >> 16) | ((dnIoMax >> 16) << 16), ct);
        }

        await ConfigWrite32Async(new PcieId(bus, 0, 0), 6, (uint)(bus | (internalBus << 8) | (maxBus << 16)), ct);
        return maxBus;
    }

    async Task ConfigureEndpointAsync(PciePort rootPort, PcieId id, CancellationToken ct)
    {
        for (int bi = 0; bi < 6; bi++)
        {
            await ConfigWrite32Async(id, 4 + bi, 0xFFFFFFFFU, ct);
            uint probe = await ConfigRead32Async(id, 4 + bi, ct);
            if (probe == 0) continue;

            bool isIo = (probe & 1U) != 0;
            if (isIo)
            {
                uint size = (~(probe & 0xFFFFFFFCU)) + 1U;
                nextIo = (nextIo + size - 1U) & ~(size - 1U);
                uint baseAddr = nextIo;
                nextIo += size;
                await ConfigWrite32Async(id, 4 + bi, baseAddr | 1U, ct);
                barRoutes.Add((baseAddr, size, true, rootPort));
            }
            else if ((probe & 0x6U) == 0x4U && bi < 5)
            {
                await ConfigWrite32Async(id, 4 + bi + 1, 0xFFFFFFFFU, ct);
                uint probeHi = await ConfigRead32Async(id, 4 + bi + 1, ct);
                ulong mask = ((ulong)probeHi << 32) | (probe & 0xFFFFFFF0U);
                ulong size = (~mask) + 1UL;
                nextMmio64 = (nextMmio64 + size - 1UL) & ~(size - 1UL);
                ulong baseAddr = nextMmio64;
                nextMmio64 += size;
                await ConfigWrite32Async(id, 4 + bi, (uint)(baseAddr & 0xFFFFFFFFUL), ct);
                await ConfigWrite32Async(id, 4 + bi + 1, (uint)(baseAddr >> 32), ct);
                barRoutes.Add((baseAddr, size, false, rootPort));
                bi++;
            }
            else
            {
                uint size = (~(probe & 0xFFFFFFF0U)) + 1U;
                nextMmio32 = (nextMmio32 + size - 1UL) & ~(size - 1UL);
                ulong baseAddr = nextMmio32;
                nextMmio32 += size;
                await ConfigWrite32Async(id, 4 + bi, (uint)baseAddr, ct);
                barRoutes.Add((baseAddr, size, false, rootPort));
            }
        }
        await ConfigWrite32Async(id, 1, (uint)(PcieCommandFlags.IoSpace | PcieCommandFlags.MemorySpace | PcieCommandFlags.BusMaster), ct);
    }

    async Task<uint?> TryConfigRead32Async(PcieId target, int regIndex, CancellationToken ct)
    {
        var route = FindBusRoute(target.Bus);
        if (route is null) return null;
        await PcieTransactions.WaitForReadyAsync(route, ct);
        byte tag = PcieTransactions.AvailableTag(pendingOps, ref nextTag, ct);
        var tcs = new TaskCompletionSource<Tlp[]>(TaskCreationOptions.None);
        var req = new Tlp
        {
            FmtType = target.Bus == route.BridgeConfig!.SecondaryBus ? TlpType.CfgRd0 : TlpType.CfgRd1,
            RequesterId = Id,
            CompleterId = target,
            RegisterNumber = regIndex,
            FirstBe = 0xF,
            Tag = tag,
            LengthDwords = 1
        };
        var cpls = await PcieTransactions.RequestAsync(tcs.Task, ct, pendingOps, new PendingHostOp(4, tcs),
            route.SendTlpAsync, req);
        if (cpls.Length == 0 || cpls[0].Status != TlpCompletionStatus.SuccessfulCompletion || cpls[0].Data.Length == 0)
            return null;
        return cpls[0].Data[0];
    }

    /// <summary>Reads a 32-bit configuration register from <paramref name="target"/>.</summary>
    public async Task<uint> ConfigRead32Async(PcieId target, int regIndex, CancellationToken ct = default)
        => await TryConfigRead32Async(target, regIndex, ct)
           ?? throw new InvalidOperationException($"Configuration read failed at {target} reg {regIndex}.");

    /// <summary>Writes a 32-bit configuration register on <paramref name="target"/>.</summary>
    public async Task ConfigWrite32Async(PcieId target, int regIndex, uint value, CancellationToken ct = default)
    {
        var route = FindBusRoute(target.Bus) ?? throw new KeyNotFoundException($"No PCIe route to bus {target.Bus}.");
        await PcieTransactions.WaitForReadyAsync(route, ct);
        byte tag = PcieTransactions.AvailableTag(pendingOps, ref nextTag, ct);
        var tcs = new TaskCompletionSource<Tlp[]>(TaskCreationOptions.None);
        var req = new Tlp
        {
            FmtType = target.Bus == route.BridgeConfig!.SecondaryBus ? TlpType.CfgWr0 : TlpType.CfgWr1,
            RequesterId = Id,
            CompleterId = target,
            RegisterNumber = regIndex,
            FirstBe = 0xF,
            Tag = tag,
            LengthDwords = 1,
            Data = [value]
        };
        var cpls = await PcieTransactions.RequestAsync(tcs.Task, ct, pendingOps, new PendingHostOp(0, tcs),
            route.SendTlpAsync, req);
        if (cpls.Length == 0 || cpls[0].Status != TlpCompletionStatus.SuccessfulCompletion)
            throw new InvalidOperationException($"Configuration write failed at {target} reg {regIndex}.");
    }

    /// <summary>Performs a host MMIO read from a device BAR address.</summary>
    public async Task<byte[]> MemReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length == 0) return [];
        var port = FindBarPort(address, false) ?? throw new KeyNotFoundException($"No PCIe device BAR mapped at 0x{address:X}.");
        int align = (int)(address & 3UL);
        int dwords = (align + length + 3) / 4;
        byte fbe = ComputeFirstBe(align, length);
        byte lbe = ComputeLastBe(align, length, dwords);

        await PcieTransactions.WaitForReadyAsync(port, ct);
        byte tag = PcieTransactions.AvailableTag(pendingOps, ref nextTag, ct);
        var tcs = new TaskCompletionSource<Tlp[]>(TaskCreationOptions.None);
        var cpls = await PcieTransactions.RequestAsync(tcs.Task, ct, pendingOps, new PendingHostOp(length, tcs),
            port.SendTlpAsync, new Tlp
        {
            FmtType = address > uint.MaxValue ? TlpType.MRd64 : TlpType.MRd32,
            Address = address,
            LengthDwords = dwords,
            FirstBe = fbe,
            LastBe = lbe,
            RequesterId = Id,
            Tag = tag
        });
        byte[] result = new byte[length];
        int pos = 0;
        foreach (var c in cpls)
        {
            if (c.Status != TlpCompletionStatus.SuccessfulCompletion)
                throw new InvalidOperationException($"PCIe MMIO read completion error {c.Status} at 0x{address:X}.");
            byte[] part = c.GetPayloadBytes();
            int start = pos == 0 ? align : 0;
            int take = Math.Min(part.Length - start, length - pos);
            if (take > 0)
            {
                part.AsSpan(start, take).CopyTo(result.AsSpan(pos, take));
                pos += take;
            }
        }
        return result;
    }

    /// <summary>Performs a host MMIO write to a device BAR address.</summary>
    public async Task MemWriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.IsEmpty) return;
        ct.ThrowIfCancellationRequested();
        var port = FindBarPort(address, false) ?? throw new KeyNotFoundException($"No PCIe device BAR mapped at 0x{address:X}.");
        var req = new Tlp
        {
            FmtType = address > uint.MaxValue ? TlpType.MWr64 : TlpType.MWr32,
            Address = address,
            RequesterId = Id,
            Tag = unchecked(nextTag++)
        };
        req.SetPayloadBytes(data.Span, address);
        await port.SendTlpAsync(req);
    }

    /// <summary>Performs a host I/O write to a device I/O BAR address.</summary>
    public async Task IoWriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.Length < 1 || data.Length > 4) throw new ArgumentOutOfRangeException(nameof(data));
        var port = FindBarPort(address, true) ?? throw new KeyNotFoundException($"No PCIe I/O BAR mapped at 0x{address:X}.");
        int first = PcieTransactions.FirstIoPart(address, data.Length);
        if (first < data.Length)
        {
            ulong next = address + (uint)first;
            // Resolve the second address before dispatching the first part.
            if (FindBarPort(next, true) is null)
                throw new KeyNotFoundException($"No PCIe I/O BAR mapped at 0x{next:X}.");
            await IoWriteAsync(address, data[..first], ct);
            await IoWriteAsync(next, data[first..], ct);
            return;
        }
        await PcieTransactions.WaitForReadyAsync(port, ct);
        byte tag = PcieTransactions.AvailableTag(pendingOps, ref nextTag, ct);
        var tcs = new TaskCompletionSource<Tlp[]>(TaskCreationOptions.None);
        var req = new Tlp { FmtType = TlpType.IoWr, Address = address, RequesterId = Id, Tag = tag };
        req.SetPayloadBytes(data.Span, address);
        var replies = await PcieTransactions.RequestAsync(tcs.Task, ct, pendingOps, new PendingHostOp(0, tcs),
            port.SendTlpAsync, req);
        PcieTransactions.CheckIo(replies[0]);
    }

    /// <summary>Performs a host I/O read from a device I/O BAR address.</summary>
    public async Task<byte[]> IoReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        if (length < 1 || length > 4) throw new ArgumentOutOfRangeException(nameof(length));
        var port = FindBarPort(address, true) ?? throw new KeyNotFoundException($"No PCIe I/O BAR mapped at 0x{address:X}.");
        int first = PcieTransactions.FirstIoPart(address, length);
        if (first < length)
        {
            ulong next = address + (uint)first;
            // Resolve the second address before dispatching the first part.
            if (FindBarPort(next, true) is null)
                throw new KeyNotFoundException($"No PCIe I/O BAR mapped at 0x{next:X}.");
            byte[] low = await IoReadAsync(address, first, ct);
            byte[] high = await IoReadAsync(next, length - first, ct);
            return [.. low, .. high];
        }
        await PcieTransactions.WaitForReadyAsync(port, ct);
        byte tag = PcieTransactions.AvailableTag(pendingOps, ref nextTag, ct);
        var tcs = new TaskCompletionSource<Tlp[]>(TaskCreationOptions.None);
        var cpls = await PcieTransactions.RequestAsync(tcs.Task, ct, pendingOps, new PendingHostOp(length, tcs),
            port.SendTlpAsync, new Tlp
        {
            FmtType = TlpType.IoRd,
            Address = address,
            LengthDwords = 1,
            FirstBe = ComputeFirstBe((int)(address & 3UL), length),
            RequesterId = Id,
            Tag = tag
        });
        PcieTransactions.CheckIo(cpls[0]);
        byte[] raw = cpls[0].GetPayloadBytes();
        return raw.AsSpan((int)(address & 3UL), length).ToArray();
    }

    async Task HandleFromRootPortAsync(PciePort sourcePort, Tlp tlp)
    {
        if (tlp.IsCompletion)
        {
            if (tlp.RequesterId != Id)
            {
                var route = FindBusRoute(tlp.RequesterId.Bus);
                if (route is not null) await route.SendTlpAsync(tlp);
                return;
            }
            if (!pendingOps.TryGetValue(tlp.Tag, out var pending)) return;
            if (PcieTransactions.InvalidRead(tlp, pending.ExpectedBytes - pending.ReceivedBytes))
            {
                pendingOps.Remove(tlp.Tag);
                pending.Tcs.TrySetException(new InvalidOperationException("Incomplete PCIe read completion."));
                return;
            }
            pending.Completions.Add(tlp);
            pending.ReceivedBytes += tlp.HasData ? (tlp.Data.Length * 4 - (tlp.LowerAddress & 3)) : 0;
            if (tlp.Status != TlpCompletionStatus.SuccessfulCompletion || !tlp.HasData || pending.ReceivedBytes >= pending.ExpectedBytes)
            {
                pendingOps.Remove(tlp.Tag);
                pending.Tcs.TrySetResult([.. pending.Completions]);
            }
            return;
        }

        // There is no host I/O backing store. Complete unsupported requests
        // explicitly so a device can reclaim its non-posted request tag.
        if (tlp.IsIo)
        {
            var peer = FindBarPort(tlp.Address, true);
            if (peer is not null && peer != sourcePort)
                await peer.SendTlpAsync(tlp);
            else
                await sourcePort.SendTlpAsync(new Tlp { FmtType = TlpType.Cpl, CompleterId = Id,
                    RequesterId = tlp.RequesterId, Tag = tlp.Tag, Status = TlpCompletionStatus.UnsupportedRequest });
            return;
        }
        if (tlp.IsMemory)
        {
            // Check MSI/MSI-X doorbell range (0xFEE0_0000..0xFEF0_0000) or registered MSI handler.
            if (tlp.HasData && (msiHandlers.ContainsKey(tlp.Address) || (tlp.Address >= 0xFEE0_0000UL && tlp.Address < 0xFEF0_0000UL)))
            {
                uint vecData = tlp.Data.Length > 0 ? tlp.Data[0] : 0U;
                if (msiHandlers.TryGetValue(tlp.Address, out var exact)) exact(tlp.Address, vecData);
                foreach (var h in globalMsiHandlers) h(tlp.Address, vecData);
                return;
            }

            // Route to another Root Port / BAR if DMA targets a peer device across Root Ports.
            var peerPort = FindBarPort(tlp.Address, false);
            if (peerPort is not null && peerPort != sourcePort)
            {
                await peerPort.SendTlpAsync(tlp);
                return;
            }

            // Otherwise target HostAddressSpace.
            if (tlp.HasData)
            {
                await PcieTransactions.WriteAsync(HostAddressSpace, tlp.Address & ~3UL, tlp);
            }
            else
            {
                ulong aligned = tlp.Address & ~3UL;
                byte[] raw = await HostAddressSpace.ReadAsync(aligned, tlp.LengthDwords * 4);
                uint[] dwords = new uint[tlp.LengthDwords];
                for (int i = 0; i < dwords.Length; i++)
                    dwords[i] = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i * 4, 4));
                foreach (var cpl in Tlp.SplitCompletions(tlp, dwords, Id, 512, 64))
                    await sourcePort.SendTlpAsync(cpl);
            }
        }
    }

    PciePort? FindBusRoute(byte bus)
    {
        foreach (var (sec, sub, port) in busRoutes)
            if (bus >= sec && bus <= sub) return port;
        return null;
    }

    PciePort? FindBarPort(ulong address, bool isIo)
    {
        foreach (var (b, s, io, port) in barRoutes)
            if (io == isIo && address >= b && address - b < s) return port;
        return null;
    }


    static byte ComputeFirstBe(int alignOffset, int len)
    {
        byte mask = 0;
        for (int b = alignOffset; b < Math.Min(4, alignOffset + len); b++) mask |= (byte)(1 << b);
        return mask;
    }

    static byte ComputeLastBe(int alignOffset, int len, int dwords)
    {
        if (dwords <= 1) return 0;
        int rem = (alignOffset + len) - (dwords - 1) * 4;
        byte mask = 0;
        for (int b = 0; b < Math.Min(4, rem); b++) mask |= (byte)(1 << b);
        return mask;
    }
}

// Requests run on the simulator thread. Keep canceled wire transactions
// registered until their completion arrives, even after the waiter exits.
internal static class PcieTransactions
{
    // A successful read must make progress. A terminal packet must supply
    // all remaining bytes, excluding leading alignment padding.
    internal static bool InvalidRead(Tlp reply, int remaining)
    {
        if (remaining <= 0 || reply.Status != TlpCompletionStatus.SuccessfulCompletion) return false;
        int available = reply.Data.Length * 4 - (reply.LowerAddress & 3);
        return !reply.HasData || available <= 0 || reply.LengthDwords != reply.Data.Length ||
            reply.ByteCount < remaining;
    }

    internal static int FirstIoPart(ulong address, int length)
    {
        _ = checked(address + (ulong)(length - 1));
        return Math.Min(4 - (int)(address & 3), length);
    }

    internal static void CheckIo(Tlp reply)
    {
        if (reply.Status != TlpCompletionStatus.SuccessfulCompletion)
            throw new InvalidOperationException($"PCIe I/O completion failed with status {reply.Status}.");
    }

    // Do not hold a tag while waiting for readiness. Once handed off, only the
    // response or a failed send can safely release the reservation.
    internal static Task WaitForReadyAsync(PciePort? port, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return port?.WaitForRequestReadyAsync is { } wait
            ? wait(ct).WaitAsync(ct)
            : Task.CompletedTask;
    }

    internal static byte AvailableTag<T>(Dictionary<byte, T> pending, ref byte next, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        for (int i = 0; i < 256; i++)
        {
            byte candidate = unchecked(next++);
            if (!pending.ContainsKey(candidate)) return candidate;
        }
        throw new InvalidOperationException("All 256 PCIe request tags are outstanding.");
    }

    // Cancellation ends the caller's wait, not the transaction on the link.
    // Keep the reservation until the send fails or a terminal reply arrives.
    internal static Task<TResult> RequestAsync<T, TResult>(Task<TResult> response, CancellationToken ct,
        Dictionary<byte, T> pending, T operation, Func<Tlp, Task> send, Tlp request) where T : class
    {
        async Task<TResult> ExchangeAsync()
        {
            await SendAsync(pending, operation, send, request);
            return await response;
        }

        return ExchangeAsync().WaitAsync(ct);
    }

    static async Task SendAsync<T>(Dictionary<byte, T> pending, T operation,
        Func<Tlp, Task> send, Tlp request) where T : class
    {
        byte tag = request.Tag;
        pending.Add(tag, operation);
        try { await send(request); }
        catch
        {
            // An inline completion may already have released and reused this tag.
            if (pending.TryGetValue(tag, out var current) && ReferenceEquals(current, operation))
                pending.Remove(tag);
            throw;
        }
    }

    // Split at disabled lanes. Reading and rewriting a whole word would also
    // touch disabled peripheral registers, which can have side effects.
    internal static async Task WriteAsync(Region target, ulong address, Tlp request)
    {
        byte[] bytes = new byte[checked(request.Data.Length * 4)];
        for (int i = 0; i < request.Data.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), request.Data[i]);

        int start = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            int mask = i < 4 ? request.FirstBe : i >= bytes.Length - 4 ? request.LastBe : 15;
            if ((mask & (1 << (i & 3))) != 0) continue;
            if (start < i)
                await target.WriteAsync(checked(address + (ulong)start), bytes.AsMemory(start, i - start));
            start = i + 1;
        }
        if (start < bytes.Length)
            await target.WriteAsync(checked(address + (ulong)start), bytes.AsMemory(start));
    }
}
