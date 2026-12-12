using System.Buffers.Binary;
using System.Text;

namespace SharpTestBench.Protocols;

/// <summary>Byte-addressed memory and MMIO interface providing byte, word (16-bit), dword (32-bit), qword (64-bit), and multi-element operations.</summary>
public interface IMemoryInterface
{
    /// <summary>Addressable size of this region or bus in bytes.</summary>
    ulong Size { get; }

    /// <summary>Reads <paramref name="length"/> bytes starting at <paramref name="address"/>.</summary>
    Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default);

    /// <summary>Writes <paramref name="data"/> starting at <paramref name="address"/>.</summary>
    Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default);

    /// <summary>Reads a single byte at <paramref name="address"/>.</summary>
    Task<byte> ReadByteAsync(ulong address, CancellationToken ct = default);

    /// <summary>Writes a single byte at <paramref name="address"/>.</summary>
    Task WriteByteAsync(ulong address, byte value, CancellationToken ct = default);

    /// <summary>Reads a 16-bit word at <paramref name="address"/>.</summary>
    Task<ushort> ReadWordAsync(ulong address, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Writes a 16-bit word at <paramref name="address"/>.</summary>
    Task WriteWordAsync(ulong address, ushort value, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Reads a 32-bit dword at <paramref name="address"/>.</summary>
    Task<uint> ReadDwordAsync(ulong address, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Writes a 32-bit dword at <paramref name="address"/>.</summary>
    Task WriteDwordAsync(ulong address, uint value, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Reads a 64-bit qword at <paramref name="address"/>.</summary>
    Task<ulong> ReadQwordAsync(ulong address, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Writes a 64-bit qword at <paramref name="address"/>.</summary>
    Task WriteQwordAsync(ulong address, ulong value, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Reads <paramref name="count"/> contiguous 16-bit words starting at <paramref name="address"/>.</summary>
    Task<ushort[]> ReadWordsAsync(ulong address, int count, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Writes contiguous 16-bit words starting at <paramref name="address"/>.</summary>
    Task WriteWordsAsync(ulong address, ReadOnlyMemory<ushort> values, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Reads <paramref name="count"/> contiguous 32-bit dwords starting at <paramref name="address"/>.</summary>
    Task<uint[]> ReadDwordsAsync(ulong address, int count, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Writes contiguous 32-bit dwords starting at <paramref name="address"/>.</summary>
    Task WriteDwordsAsync(ulong address, ReadOnlyMemory<uint> values, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Reads <paramref name="count"/> contiguous 64-bit qwords starting at <paramref name="address"/>.</summary>
    Task<ulong[]> ReadQwordsAsync(ulong address, int count, bool bigEndian = false, CancellationToken ct = default);

    /// <summary>Writes contiguous 64-bit qwords starting at <paramref name="address"/>.</summary>
    Task WriteQwordsAsync(ulong address, ReadOnlyMemory<ulong> values, bool bigEndian = false, CancellationToken ct = default);
}

/// <summary>Abstract base implementing <see cref="IMemoryInterface"/> typed word/dword/qword helpers over <see cref="ReadAsync"/> and <see cref="WriteAsync"/>.</summary>
public abstract class MemoryInterfaceBase : IMemoryInterface
{
    /// <inheritdoc />
    public abstract ulong Size { get; }

    /// <inheritdoc />
    public abstract Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default);

    /// <inheritdoc />
    public abstract Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default);

    /// <inheritdoc />
    public async Task<byte> ReadByteAsync(ulong address, CancellationToken ct = default)
        => (await ReadAsync(address, 1, ct))[0];

    /// <inheritdoc />
    public Task WriteByteAsync(ulong address, byte value, CancellationToken ct = default)
        => WriteAsync(address, new[] { value }, ct);

    /// <inheritdoc />
    public async Task<ushort> ReadWordAsync(ulong address, bool bigEndian = false, CancellationToken ct = default)
    {
        byte[] b = await ReadAsync(address, 2, ct);
        return bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(b) : BinaryPrimitives.ReadUInt16LittleEndian(b);
    }

    /// <inheritdoc />
    public Task WriteWordAsync(ulong address, ushort value, bool bigEndian = false, CancellationToken ct = default)
    {
        byte[] b = new byte[2];
        if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(b, value);
        else BinaryPrimitives.WriteUInt16LittleEndian(b, value);
        return WriteAsync(address, b, ct);
    }

    /// <inheritdoc />
    public async Task<uint> ReadDwordAsync(ulong address, bool bigEndian = false, CancellationToken ct = default)
    {
        byte[] b = await ReadAsync(address, 4, ct);
        return bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(b) : BinaryPrimitives.ReadUInt32LittleEndian(b);
    }

    /// <inheritdoc />
    public Task WriteDwordAsync(ulong address, uint value, bool bigEndian = false, CancellationToken ct = default)
    {
        byte[] b = new byte[4];
        if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(b, value);
        else BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        return WriteAsync(address, b, ct);
    }

    /// <inheritdoc />
    public async Task<ulong> ReadQwordAsync(ulong address, bool bigEndian = false, CancellationToken ct = default)
    {
        byte[] b = await ReadAsync(address, 8, ct);
        return bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(b) : BinaryPrimitives.ReadUInt64LittleEndian(b);
    }

    /// <inheritdoc />
    public Task WriteQwordAsync(ulong address, ulong value, bool bigEndian = false, CancellationToken ct = default)
    {
        byte[] b = new byte[8];
        if (bigEndian) BinaryPrimitives.WriteUInt64BigEndian(b, value);
        else BinaryPrimitives.WriteUInt64LittleEndian(b, value);
        return WriteAsync(address, b, ct);
    }

    /// <inheritdoc />
    public async Task<ushort[]> ReadWordsAsync(ulong address, int count, bool bigEndian = false, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count == 0) return [];
        byte[] b = await ReadAsync(address, count * 2, ct);
        var res = new ushort[count];
        for (int i = 0; i < count; i++)
            res[i] = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i * 2, 2)) : BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(i * 2, 2));
        return res;
    }

    /// <inheritdoc />
    public Task WriteWordsAsync(ulong address, ReadOnlyMemory<ushort> values, bool bigEndian = false, CancellationToken ct = default)
    {
        if (values.IsEmpty) return Task.CompletedTask;
        byte[] b = new byte[values.Length * 2];
        var span = values.Span;
        for (int i = 0; i < span.Length; i++)
        {
            if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(i * 2, 2), span[i]);
            else BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(i * 2, 2), span[i]);
        }
        return WriteAsync(address, b, ct);
    }

    /// <inheritdoc />
    public async Task<uint[]> ReadDwordsAsync(ulong address, int count, bool bigEndian = false, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count == 0) return [];
        byte[] b = await ReadAsync(address, count * 4, ct);
        var res = new uint[count];
        for (int i = 0; i < count; i++)
            res[i] = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(i * 4, 4)) : BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(i * 4, 4));
        return res;
    }

    /// <inheritdoc />
    public Task WriteDwordsAsync(ulong address, ReadOnlyMemory<uint> values, bool bigEndian = false, CancellationToken ct = default)
    {
        if (values.IsEmpty) return Task.CompletedTask;
        byte[] b = new byte[values.Length * 4];
        var span = values.Span;
        for (int i = 0; i < span.Length; i++)
        {
            if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(i * 4, 4), span[i]);
            else BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 4, 4), span[i]);
        }
        return WriteAsync(address, b, ct);
    }

    /// <inheritdoc />
    public async Task<ulong[]> ReadQwordsAsync(ulong address, int count, bool bigEndian = false, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count == 0) return [];
        byte[] b = await ReadAsync(address, count * 8, ct);
        var res = new ulong[count];
        for (int i = 0; i < count; i++)
            res[i] = bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(i * 8, 8)) : BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(i * 8, 8));
        return res;
    }

    /// <inheritdoc />
    public Task WriteQwordsAsync(ulong address, ReadOnlyMemory<ulong> values, bool bigEndian = false, CancellationToken ct = default)
    {
        if (values.IsEmpty) return Task.CompletedTask;
        byte[] b = new byte[values.Length * 8];
        var span = values.Span;
        for (int i = 0; i < span.Length; i++)
        {
            if (bigEndian) BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(i * 8, 8), span[i]);
            else BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(i * 8, 8), span[i]);
        }
        return WriteAsync(address, b, ct);
    }
}

/// <summary>Base class for synchronous/asynchronous addressable memory or peripheral regions (matching <c>cocotbext.axi.Region</c>).</summary>
public abstract class Region : MemoryInterfaceBase
{
    /// <summary>Synchronously reads bytes from <paramref name="address"/> into <paramref name="destination"/>.</summary>
    public abstract void ReadBytes(ulong address, Span<byte> destination);

    /// <summary>Synchronously writes bytes from <paramref name="data"/> starting at <paramref name="address"/>.</summary>
    public abstract void WriteBytes(ulong address, ReadOnlySpan<byte> data);

    /// <summary>Synchronously reads <paramref name="length"/> bytes starting at <paramref name="address"/>.</summary>
    public byte[] ReadBytes(ulong address, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        byte[] buf = new byte[length];
        ReadBytes(address, buf);
        return buf;
    }

    /// <inheritdoc />
    public override Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(ReadBytes(address, length));
    }

    /// <inheritdoc />
    public override Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        WriteBytes(address, data.Span);
        return Task.CompletedTask;
    }

    /// <summary>Validates that [<paramref name="address"/>, <paramref name="address"/> + <paramref name="length"/>) falls within <see cref="MemoryInterfaceBase.Size"/>.</summary>
    protected void ValidateBounds(ulong address, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length == 0)
        {
            if (address > Size) throw new ArgumentOutOfRangeException(nameof(address), $"Address 0x{address:X} exceeds region size 0x{Size:X}.");
            return;
        }
        ulong ulen = (ulong)length;
        if (address > Size || ulen > Size - address)
            throw new ArgumentOutOfRangeException(nameof(address), $"Access [0x{address:X}..0x{address:X}+0x{ulen:X}) exceeds region size 0x{Size:X}.");
    }

    /// <summary>Formats a canonical hex+ASCII dump of <paramref name="length"/> bytes at <paramref name="address"/>.</summary>
    public string HexDump(ulong address, int length, string prefix = "")
    {
        var sw = new StringWriter();
        HexDump(sw, address, length, prefix);
        return sw.ToString();
    }

    /// <summary>Writes a canonical hex+ASCII dump of <paramref name="length"/> bytes at <paramref name="address"/> to <paramref name="writer"/>.</summary>
    public void HexDump(TextWriter writer, ulong address, int length, string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(writer);
        byte[] data = ReadBytes(address, length);
        for (int offset = 0; offset < data.Length; offset += 16)
        {
            int count = Math.Min(16, data.Length - offset);
            var line = new StringBuilder();
            if (!string.IsNullOrEmpty(prefix)) line.Append(prefix).Append(' ');
            line.Append($"{address + (ulong)offset:x8}: ");
            for (int i = 0; i < 16; i++)
            {
                if (i < count) line.Append($"{data[offset + i]:x2} ");
                else line.Append("   ");
                if (i == 7) line.Append(' ');
            }
            line.Append(" |");
            for (int i = 0; i < count; i++)
            {
                byte b = data[offset + i];
                line.Append(b is >= 32 and < 127 ? (char)b : '.');
            }
            line.Append('|');
            writer.WriteLine(line.ToString());
        }
    }
}

/// <summary>Contiguous RAM region backed by a managed <see cref="byte"/> array.</summary>
public sealed class MemoryRegion : Region
{
    readonly byte[] storage;

    /// <summary>Creates a zero-initialized memory region of <paramref name="size"/> bytes.</summary>
    public MemoryRegion(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        storage = new byte[size];
    }

    /// <summary>Creates a memory region initialized from <paramref name="initialContents"/> (optionally larger <paramref name="size"/>).</summary>
    public MemoryRegion(byte[] initialContents, int? size = null)
    {
        ArgumentNullException.ThrowIfNull(initialContents);
        int actual = size ?? initialContents.Length;
        ArgumentOutOfRangeException.ThrowIfLessThan(actual, initialContents.Length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actual);
        storage = new byte[actual];
        initialContents.CopyTo(storage, 0);
    }

    /// <summary>Direct access to the underlying backing buffer.</summary>
    public byte[] Buffer => storage;

    /// <inheritdoc />
    public override ulong Size => (ulong)storage.Length;

    /// <inheritdoc />
    public override void ReadBytes(ulong address, Span<byte> destination)
    {
        ValidateBounds(address, destination.Length);
        storage.AsSpan((int)address, destination.Length).CopyTo(destination);
    }

    /// <inheritdoc />
    public override void WriteBytes(ulong address, ReadOnlySpan<byte> data)
    {
        ValidateBounds(address, data.Length);
        data.CopyTo(storage.AsSpan((int)address, data.Length));
    }
}

/// <summary>Page-backed sparse byte memory supporting up to full 64-bit address spaces with zero-initialized unwritten pages.</summary>
public sealed class SparseMemory
{
    const int PageShift = 12;
    const int PageSize = 1 << PageShift;
    const ulong PageMask = PageSize - 1UL;

    readonly Dictionary<ulong, byte[]> pages = [];

    /// <summary>Creates a sparse memory store up to <paramref name="size"/> bytes.</summary>
    public SparseMemory(ulong size = ulong.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfZero(size);
        Size = size;
    }

    /// <summary>Maximum addressable size in bytes.</summary>
    public ulong Size { get; }

    /// <summary>Number of 4 KB pages currently allocated.</summary>
    public int PageCount => pages.Count;

    /// <summary>Reads bytes from <paramref name="address"/> into <paramref name="destination"/> (unwritten bytes return 0).</summary>
    public void Read(ulong address, Span<byte> destination)
    {
        int remaining = destination.Length;
        int dstOffset = 0;
        ulong cur = address;
        while (remaining > 0)
        {
            ulong pageIdx = cur >> PageShift;
            int pageOff = (int)(cur & PageMask);
            int chunk = Math.Min(remaining, PageSize - pageOff);
            if (pages.TryGetValue(pageIdx, out var page))
                page.AsSpan(pageOff, chunk).CopyTo(destination.Slice(dstOffset, chunk));
            else
                destination.Slice(dstOffset, chunk).Clear();
            cur += (ulong)chunk;
            dstOffset += chunk;
            remaining -= chunk;
        }
    }

    /// <summary>Writes bytes from <paramref name="source"/> starting at <paramref name="address"/>.</summary>
    public void Write(ulong address, ReadOnlySpan<byte> source)
    {
        int remaining = source.Length;
        int srcOffset = 0;
        ulong cur = address;
        while (remaining > 0)
        {
            ulong pageIdx = cur >> PageShift;
            int pageOff = (int)(cur & PageMask);
            int chunk = Math.Min(remaining, PageSize - pageOff);
            if (!pages.TryGetValue(pageIdx, out var page))
                pages[pageIdx] = page = new byte[PageSize];
            source.Slice(srcOffset, chunk).CopyTo(page.AsSpan(pageOff, chunk));
            cur += (ulong)chunk;
            srcOffset += chunk;
            remaining -= chunk;
        }
    }

    /// <summary>Clears all allocated pages.</summary>
    public void Clear() => pages.Clear();
}

/// <summary>Sparse byte-addressed <see cref="Region"/> backed by <see cref="Protocols.SparseMemory"/>.</summary>
public sealed class SparseMemoryRegion : Region
{
    /// <summary>Creates a sparse memory region covering <paramref name="size"/> bytes.</summary>
    public SparseMemoryRegion(ulong size = 1UL << 32)
    {
        ArgumentOutOfRangeException.ThrowIfZero(size);
        SparseMemory = new SparseMemory(size);
    }

    /// <summary>Wraps an existing <see cref="Protocols.SparseMemory"/> store as a shareable region.</summary>
    public SparseMemoryRegion(SparseMemory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        SparseMemory = memory;
    }

    /// <summary>Underlying sparse memory store.</summary>
    public SparseMemory SparseMemory { get; }

    /// <inheritdoc />
    public override ulong Size => SparseMemory.Size;

    /// <inheritdoc />
    public override void ReadBytes(ulong address, Span<byte> destination)
    {
        ValidateBounds(address, destination.Length);
        SparseMemory.Read(address, destination);
    }

    /// <inheritdoc />
    public override void WriteBytes(ulong address, ReadOnlySpan<byte> data)
    {
        ValidateBounds(address, data.Length);
        SparseMemory.Write(address, data);
    }
}

/// <summary>Callback-backed peripheral region wrapping an <see cref="IMemoryInterface"/> or custom read/write delegates.</summary>
public sealed class PeripheralRegion : Region
{
    readonly Func<ulong, int, CancellationToken, Task<byte[]>> readAsync;
    readonly Func<ulong, ReadOnlyMemory<byte>, CancellationToken, Task> writeAsync;

    /// <summary>Wraps an <see cref="IMemoryInterface"/> (e.g. <see cref="AxiLitePipelinedMaster"/>) as a <see cref="Region"/>.</summary>
    public PeripheralRegion(IMemoryInterface target, ulong? size = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        Size = size ?? target.Size;
        readAsync = target.ReadAsync;
        writeAsync = target.WriteAsync;
    }

    /// <summary>Wraps asynchronous read and write callbacks as an addressable <see cref="Region"/>.</summary>
    public PeripheralRegion(
        ulong size,
        Func<ulong, int, CancellationToken, Task<byte[]>> readAsync,
        Func<ulong, ReadOnlyMemory<byte>, CancellationToken, Task> writeAsync)
    {
        ArgumentOutOfRangeException.ThrowIfZero(size);
        ArgumentNullException.ThrowIfNull(readAsync);
        ArgumentNullException.ThrowIfNull(writeAsync);
        Size = size;
        this.readAsync = readAsync;
        this.writeAsync = writeAsync;
    }

    /// <inheritdoc />
    public override ulong Size { get; }

    /// <inheritdoc />
    public override void ReadBytes(ulong address, Span<byte> destination)
    {
        ValidateBounds(address, destination.Length);
        byte[] data = readAsync(address, destination.Length, CancellationToken.None).GetAwaiter().GetResult();
        data.AsSpan(0, destination.Length).CopyTo(destination);
    }

    /// <inheritdoc />
    public override void WriteBytes(ulong address, ReadOnlySpan<byte> data)
    {
        ValidateBounds(address, data.Length);
        writeAsync(address, data.ToArray(), CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public override Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ValidateBounds(address, length);
        return readAsync(address, length, ct);
    }

    /// <inheritdoc />
    public override Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        ValidateBounds(address, data.Length);
        return writeAsync(address, data, ct);
    }
}

/// <summary>Registered child mapping inside an <see cref="AddressSpace"/>.</summary>
/// <param name="BaseAddress">Inclusive base address in the address space.</param>
/// <param name="Size">Mapped byte length.</param>
/// <param name="Offset">Optional translation offset added to local offset; null passes absolute address directly.</param>
/// <param name="Target">Backing region or peripheral.</param>
public sealed record AddressSpaceMapping(ulong BaseAddress, ulong Size, ulong? Offset, Region Target);

/// <summary>Hierarchical memory map routing reads/writes across non-overlapping regions with translation and cross-region request splitting (matching <c>cocotbext.axi.AddressSpace</c>).</summary>
public class AddressSpace : Region
{
    readonly List<AddressSpaceMapping> mappings = [];
    Dafny.ISequence<AddressSpaceCore._IRegionSpec> verifiedRegions = Dafny.Sequence<AddressSpaceCore._IRegionSpec>.Empty;

    /// <summary>Creates an address space spanning <paramref name="size"/> bytes.</summary>
    public AddressSpace(ulong size = 1UL << 32)
    {
        ArgumentOutOfRangeException.ThrowIfZero(size);
        Size = size;
    }

    /// <inheritdoc />
    public override ulong Size { get; }

    /// <summary>Registered non-overlapping region mappings sorted by base address.</summary>
    public IReadOnlyList<AddressSpaceMapping> Mappings => mappings;

    /// <summary>Registers a <paramref name="target"/> (or <see cref="IMemoryInterface"/> wrapped as <see cref="PeripheralRegion"/>) at <paramref name="baseAddress"/>.</summary>
    /// <param name="target">Target region or peripheral interface.</param>
    /// <param name="baseAddress">Base address in this address space.</param>
    /// <param name="size">Mapped size (defaults to target size).</param>
    /// <param name="offset">Translation offset (<c>0</c> translates baseAddress+N to N; <c>null</c> passes baseAddress+N unchanged).</param>
    public void RegisterRegion(IMemoryInterface target, ulong baseAddress, ulong? size = null, ulong? offset = 0)
    {
        ArgumentNullException.ThrowIfNull(target);
        ulong mappedSize = size ?? target.Size;
        ArgumentOutOfRangeException.ThrowIfZero(mappedSize);
        if (baseAddress > Size || mappedSize > Size - baseAddress)
            throw new ArgumentOutOfRangeException(nameof(baseAddress), $"Mapping [0x{baseAddress:X}..+0x{mappedSize:X}) exceeds AddressSpace size 0x{Size:X}.");

        if (!AddressSpaceCore.__default.CanRegister(Size, verifiedRegions, baseAddress, mappedSize))
        {
            ulong newEnd = baseAddress + mappedSize - 1;
            foreach (var m in mappings)
            {
                ulong existingEnd = m.BaseAddress + m.Size - 1;
                if (baseAddress <= existingEnd && m.BaseAddress <= newEnd)
                    throw new ArgumentException($"Mapping [0x{baseAddress:X}..0x{newEnd:X}] overlaps existing mapping [0x{m.BaseAddress:X}..0x{existingEnd:X}].");
            }
            throw new ArgumentException($"Mapping [0x{baseAddress:X}..0x{newEnd:X}] cannot be registered.");
        }

        var spec = AddressSpaceCore.RegionSpec.create(baseAddress, mappedSize, offset.HasValue, offset ?? 0UL);
        verifiedRegions = AddressSpaceCore.__default.InsertRegion(Size, verifiedRegions, spec);

        var region = target as Region ?? new PeripheralRegion(target, mappedSize);
        mappings.Add(new AddressSpaceMapping(baseAddress, mappedSize, offset, region));
        mappings.Sort((a, b) => a.BaseAddress.CompareTo(b.BaseAddress));
    }

    /// <summary>Removes a mapping registered at <paramref name="baseAddress"/>.</summary>
    public bool UnregisterRegion(ulong baseAddress)
    {
        int idx = mappings.FindIndex(m => m.BaseAddress == baseAddress);
        if (idx < 0) return false;
        mappings.RemoveAt(idx);
        RebuildVerifiedRegions();
        return true;
    }

    void RebuildVerifiedRegions()
    {
        var arr = new AddressSpaceCore._IRegionSpec[mappings.Count];
        for (int i = 0; i < mappings.Count; i++)
        {
            var m = mappings[i];
            arr[i] = AddressSpaceCore.RegionSpec.create(m.BaseAddress, m.Size, m.Offset.HasValue, m.Offset ?? 0UL);
        }
        verifiedRegions = Dafny.Sequence<AddressSpaceCore._IRegionSpec>.FromArray(arr);
    }

    /// <summary>Creates a bounded <see cref="MemoryWindow"/> referencing [<paramref name="baseAddress"/>, <paramref name="baseAddress"/> + <paramref name="size"/>).</summary>
    public MemoryWindow CreateWindow(ulong baseAddress, ulong size)
    {
        if (baseAddress > Size || size > Size - baseAddress)
            throw new ArgumentOutOfRangeException(nameof(baseAddress));
        return new MemoryWindow(this, baseAddress, size);
    }

    /// <summary>Creates a dynamically allocatable <see cref="MemoryPool"/> covering [<paramref name="baseAddress"/>, <paramref name="baseAddress"/> + <paramref name="size"/>).</summary>
    public MemoryPool CreateWindowPool(ulong baseAddress, ulong size)
    {
        if (baseAddress > Size || size > Size - baseAddress)
            throw new ArgumentOutOfRangeException(nameof(baseAddress));
        return new MemoryPool(this, baseAddress, size);
    }

    /// <inheritdoc />
    public override void ReadBytes(ulong address, Span<byte> destination)
    {
        ValidateBounds(address, destination.Length);
        if (destination.Length == 0) return;
        AddressSpaceCore.__default.PlanSlices(verifiedRegions, address, (ulong)destination.Length, out bool ok, out var slices, out ulong missingAddr);
        if (!ok) throw new KeyNotFoundException($"No region mapped at address 0x{missingAddr:X} in AddressSpace.");
        foreach (var step in slices)
        {
            var m = mappings[step.dtor_regionIdx];
            m.Target.ReadBytes(step.dtor_targetAddr, destination.Slice((int)step.dtor_bufOffset, (int)step.dtor_length));
        }
    }

    /// <inheritdoc />
    public override void WriteBytes(ulong address, ReadOnlySpan<byte> data)
    {
        ValidateBounds(address, data.Length);
        if (data.Length == 0) return;
        AddressSpaceCore.__default.PlanSlices(verifiedRegions, address, (ulong)data.Length, out bool ok, out var slices, out ulong missingAddr);
        if (!ok) throw new KeyNotFoundException($"No region mapped at address 0x{missingAddr:X} in AddressSpace.");
        foreach (var step in slices)
        {
            var m = mappings[step.dtor_regionIdx];
            m.Target.WriteBytes(step.dtor_targetAddr, data.Slice((int)step.dtor_bufOffset, (int)step.dtor_length));
        }
    }

    /// <inheritdoc />
    public override async Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ValidateBounds(address, length);
        if (length == 0) return [];
        AddressSpaceCore.__default.PlanSlices(verifiedRegions, address, (ulong)length, out bool ok, out var slices, out ulong missingAddr);
        if (!ok) throw new KeyNotFoundException($"No region mapped at address 0x{missingAddr:X} in AddressSpace.");
        byte[] result = new byte[length];
        foreach (var step in slices)
        {
            var m = mappings[step.dtor_regionIdx];
            int chunk = (int)step.dtor_length;
            byte[] part = await m.Target.ReadAsync(step.dtor_targetAddr, chunk, ct);
            part.AsSpan(0, chunk).CopyTo(result.AsSpan((int)step.dtor_bufOffset, chunk));
        }
        return result;
    }

    /// <inheritdoc />
    public override async Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        ValidateBounds(address, data.Length);
        if (data.Length == 0) return;
        AddressSpaceCore.__default.PlanSlices(verifiedRegions, address, (ulong)data.Length, out bool ok, out var slices, out ulong missingAddr);
        if (!ok) throw new KeyNotFoundException($"No region mapped at address 0x{missingAddr:X} in AddressSpace.");
        foreach (var step in slices)
        {
            var m = mappings[step.dtor_regionIdx];
            await m.Target.WriteAsync(step.dtor_targetAddr, data.Slice((int)step.dtor_bufOffset, (int)step.dtor_length), ct);
        }
    }
}

/// <summary>Address-offset window projecting a slice of a parent <see cref="Region"/>.</summary>
public sealed class MemoryWindow : Region
{
    readonly Region parent;

    /// <summary>Creates a window of <paramref name="size"/> bytes at <paramref name="baseAddress"/> inside <paramref name="parent"/>.</summary>
    public MemoryWindow(Region parent, ulong baseAddress, ulong size)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentOutOfRangeException.ThrowIfZero(size);
        this.parent = parent;
        BaseAddress = baseAddress;
        Size = size;
    }

    /// <summary>Base offset in the parent region.</summary>
    public ulong BaseAddress { get; }

    /// <inheritdoc />
    public override ulong Size { get; }

    /// <summary>Returns the absolute address inside the parent region corresponding to <paramref name="offset"/>.</summary>
    public ulong GetAbsoluteAddress(ulong offset = 0)
    {
        if (offset > Size) throw new ArgumentOutOfRangeException(nameof(offset));
        if (BaseAddress > ulong.MaxValue - Size) throw new ArgumentOutOfRangeException(nameof(offset));
        return AddressSpaceCore.__default.WindowTranslate(BaseAddress, Size, offset);
    }

    /// <inheritdoc />
    public override void ReadBytes(ulong address, Span<byte> destination)
    {
        ValidateBounds(address, destination.Length);
        parent.ReadBytes(BaseAddress + address, destination);
    }

    /// <inheritdoc />
    public override void WriteBytes(ulong address, ReadOnlySpan<byte> data)
    {
        ValidateBounds(address, data.Length);
        parent.WriteBytes(BaseAddress + address, data);
    }

    /// <inheritdoc />
    public override Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ValidateBounds(address, length);
        return parent.ReadAsync(BaseAddress + address, length, ct);
    }

    /// <inheritdoc />
    public override Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        ValidateBounds(address, data.Length);
        return parent.WriteAsync(BaseAddress + address, data, ct);
    }
}

/// <summary>Dynamic naturally-aligned DMA buffer allocator over a parent <see cref="Region"/> (matching <c>cocotbext.axi.Pool</c>).</summary>
public sealed class MemoryPool : AddressSpace
{
    readonly Region backing;
    // A reused address identifies a block, not the lease that owns it.
    readonly HashSet<MemoryWindow> liveWindows = new(ReferenceEqualityComparer.Instance);
    Dafny.ISequence<AddressSpaceCore._IBlock> verifiedFree;
    Dafny.ISequence<AddressSpaceCore._IBlock> verifiedAlloc;

    /// <summary>Creates an allocation pool spanning [<paramref name="baseAddress"/>, <paramref name="baseAddress"/> + <paramref name="size"/>) in <paramref name="backing"/>.</summary>
    public MemoryPool(Region backing, ulong baseAddress, ulong size) : base(size)
    {
        ArgumentNullException.ThrowIfNull(backing);
        this.backing = backing;
        BaseAddress = baseAddress;
        RegisterRegion(backing, 0, size, baseAddress);
        verifiedFree = Dafny.Sequence<AddressSpaceCore._IBlock>.FromElements(AddressSpaceCore.Block.create(0UL, size));
        verifiedAlloc = Dafny.Sequence<AddressSpaceCore._IBlock>.Empty;
    }

    /// <summary>Base address of this pool inside its backing region.</summary>
    public ulong BaseAddress { get; }

    /// <summary>Allocates a naturally-aligned <see cref="MemoryWindow"/> of at least <paramref name="size"/> bytes.</summary>
    public MemoryWindow AllocWindow(ulong size)
    {
        ArgumentOutOfRangeException.ThrowIfZero(size);
        AddressSpaceCore.__default.PoolAlloc(
            Size, verifiedFree, verifiedAlloc, size,
            out bool ok, out ulong relStart, out ulong allocSize, out var nextFree, out var nextAlloc);
        if (!ok)
            throw new OutOfMemoryException($"Insufficient aligned pool space for 0x{size:X} bytes.");
        verifiedFree = nextFree;
        verifiedAlloc = nextAlloc;
        var window = new MemoryWindow(backing, BaseAddress + relStart, allocSize);
        liveWindows.Add(window);
        return window;
    }

    /// <summary>Allocates a naturally-aligned <see cref="Region"/> of at least <paramref name="size"/> bytes.</summary>
    public Region AllocRegion(ulong size) => AllocWindow(size);

    /// <summary>Returns a previously allocated <see cref="MemoryWindow"/> back to the free list and coalesces adjacent blocks.</summary>
    public void Free(MemoryWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!liveWindows.Contains(window))
            throw new ArgumentException($"Window at 0x{window.BaseAddress:X} was not allocated from this pool.");
        ulong relStart = window.BaseAddress - BaseAddress;
        AddressSpaceCore.__default.PoolFree(
            Size, verifiedFree, verifiedAlloc, relStart, window.Size,
            out bool ok, out var nextFree, out var nextAlloc);
        if (!ok)
            throw new ArgumentException($"Window at 0x{window.BaseAddress:X} was not allocated from this pool.");
        liveWindows.Remove(window);
        verifiedFree = nextFree;
        verifiedAlloc = nextAlloc;
    }
}
