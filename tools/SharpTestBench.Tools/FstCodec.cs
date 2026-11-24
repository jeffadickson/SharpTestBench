using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace SharpTestBench.Tools;

/// <summary>
/// Unified waveform loader supporting plain VCD (<c>.vcd</c>), gzip-compressed VCD (<c>.vcd.gz</c>,
/// as emitted by VeloSim's <c>openVcdGz</c>), and GTKWave binary FST (<c>.fst</c>) traces.
/// </summary>
internal static class WaveReader
{
    internal static VcdWaveform ParseFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.EndsWith(".fst", StringComparison.OrdinalIgnoreCase) || FstCodec.IsFstFile(path))
            return FstCodec.Read(path);

        if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var sr = new StreamReader(gz, Encoding.UTF8);
            return VcdParser.Parse(sr.ReadToEnd());
        }

        return VcdParser.ParseFile(path);
    }
}

/// <summary>
/// Pure-C# GTKWave FST binary waveform reader and writer supporting FST header, zlib-compressed
/// geometry, scope/variable hierarchy, and 1-bit / multi-bit 4-state (<c>0/1/x/z</c>) value-change blocks.
/// </summary>
internal static class FstCodec
{
    const byte BlHdr = 0;
    const byte BlVcData = 1;
    const byte BlGeom = 3;
    const byte BlHier = 4;
    const byte BlVcDataDynAlias = 5;
    const byte BlVcDataDynAlias2 = 8;
    const byte BlZWrapper = 254;

    const byte ScopeVcdModule = 0;
    const byte ScopeUpscope = 255;
    const byte VarVcdReg = 13;
    const byte VarVcdWire = 16;

    const double EndianMagic = 2.7182818284590452354; // e (GTKWave FST endianness signature)

    internal static bool IsFstFile(string path)
    {
        if (!File.Exists(path)) return false;
        using var fs = File.OpenRead(path);
        if (fs.Length < 33) return false;
        Span<byte> head = stackalloc byte[33];
        if (fs.Read(head) < 33) return false;
        if (head[0] == BlZWrapper) return true;
        if (head[0] != BlHdr) return false;
        double e = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(head.Slice(25, 8)));
        return Math.Abs(e - EndianMagic) < 1e-12;
    }

    internal static void Write(string path, VcdWaveform waveform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(waveform);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var signals = waveform.Signals;
        var allTimes = waveform.ChangesById.Values
            .SelectMany(list => list.Select(c => c.Time))
            .Append(0UL)
            .Distinct()
            .OrderBy(t => t)
            .ToArray();
        ulong startTime = allTimes.Length > 0 ? allTimes[0] : 0UL;
        ulong endTime = Math.Max(waveform.MaxTime, allTimes.Length > 0 ? allTimes[^1] : 0UL);

        var timeToIndex = new Dictionary<ulong, int>(allTimes.Length);
        for (int i = 0; i < allTimes.Length; i++) timeToIndex[allTimes[i]] = i;

        using var ms = new MemoryStream();
        // 1. FST_BL_HDR (block type 0, 329-byte payload including 8-byte section length)
        WriteHeaderBlock(ms, startTime, endTime, signals, waveform.Timescale);
        // 2. FST_BL_GEOM (block type 3)
        WriteGeometryBlock(ms, signals);
        // 3. FST_BL_HIER (block type 4)
        WriteHierarchyBlock(ms, signals);
        // 4. FST_BL_VCDATA_DYN_ALIAS2 (block type 8)
        WriteVcDataBlock(ms, startTime, endTime, signals, waveform.ChangesById, allTimes, timeToIndex);

        File.WriteAllBytes(path, ms.ToArray());
    }

    internal static VcdWaveform Read(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (raw.Length < 10) throw new InvalidDataException("FST file is truncated.");
        if (raw[0] == BlZWrapper)
            throw new NotSupportedException("ZWrapper-compressed FST archives are not yet supported; use standard zlib FST blocks.");

        string timescale = "1ps";
        ulong maxTime = 0;
        int[] widths = [];
        var signals = new List<VcdSignal>();
        var changesById = new Dictionary<string, List<VcdChange>>(StringComparer.Ordinal);
        var handleToSignalIndex = new Dictionary<uint, int>();

        int pos = 0;
        while (pos < raw.Length)
        {
            byte blockType = raw[pos++];
            if (pos + 8 > raw.Length) throw new InvalidDataException("Truncated FST block length.");
            ulong blockLen = BinaryPrimitives.ReadUInt64BigEndian(raw.AsSpan(pos, 8));
            if (blockLen < 8 || pos + (long)blockLen > raw.Length)
                throw new InvalidDataException($"Invalid FST block length {blockLen} for block type {blockType}.");
            var payload = raw.AsSpan(pos + 8, checked((int)(blockLen - 8)));
            pos += checked((int)blockLen);

            switch (blockType)
            {
                case BlHdr:
                    ReadHeaderBlock(payload, out timescale, out maxTime);
                    break;
                case BlGeom:
                    widths = ReadGeometryBlock(payload);
                    break;
                case BlHier:
                    ReadHierarchyBlock(payload, widths, signals, changesById, handleToSignalIndex);
                    break;
                case BlVcData:
                case BlVcDataDynAlias:
                case BlVcDataDynAlias2:
                    ReadVcDataBlock(blockType, payload, signals, changesById, ref maxTime);
                    break;
                default:
                    break; // Skip unknown optional blocks (blackouts, etc.)
            }
        }

        return new VcdWaveform(timescale, signals, changesById, maxTime);
    }

    static void WriteHeaderBlock(Stream s, ulong startTime, ulong endTime, IReadOnlyList<VcdSignal> signals, string timescale)
    {
        var payload = new byte[321];
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(0, 8), startTime);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(8, 8), endTime);
        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(16, 8), BitConverter.DoubleToInt64Bits(EndianMagic));
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(24, 8), 64UL * 1024UL); // writer_memory_use
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(32, 8), CountUniqueScopes(signals));
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(40, 8), (ulong)signals.Count);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(48, 8), (ulong)signals.Count);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(56, 8), 1UL); // num_vc_blocks
        payload[64] = unchecked((byte)ParseTimescaleExponent(timescale));
        Encoding.ASCII.GetBytes("SharpTestBench FST Writer").CopyTo(payload.AsSpan(65, 128));
        Encoding.ASCII.GetBytes("2026-11-22").CopyTo(payload.AsSpan(193, 26));
        // remaining bytes zero (reserved, filetype=0 Verilog, timezero=0)
        WriteBlock(s, BlHdr, payload);
    }

    static void ReadHeaderBlock(ReadOnlySpan<byte> payload, out string timescale, out ulong endTime)
    {
        if (payload.Length < 65) throw new InvalidDataException("Truncated FST header block.");
        endTime = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(8, 8));
        double magic = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(payload.Slice(16, 8)));
        if (Math.Abs(magic - EndianMagic) > 1e-12)
            throw new InvalidDataException("Unsupported FST endianness or corrupted header.");
        sbyte exp = unchecked((sbyte)payload[64]);
        timescale = FormatTimescaleExponent(exp);
    }

    static void WriteGeometryBlock(Stream s, IReadOnlyList<VcdSignal> signals)
    {
        using var uncomp = new MemoryStream();
        foreach (var sig in signals)
            WriteVarInt(uncomp, (ulong)Math.Max(1, sig.Width));
        byte[] rawBytes = uncomp.ToArray();
        byte[] compBytes = ZlibCompress(rawBytes);

        using var payload = new MemoryStream();
        WriteU64BE(payload, (ulong)rawBytes.Length);
        WriteU64BE(payload, (ulong)signals.Count);
        payload.Write(compBytes);
        WriteBlock(s, BlGeom, payload.ToArray());
    }

    static int[] ReadGeometryBlock(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 16) throw new InvalidDataException("Truncated FST geometry block.");
        ulong uncompLen = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(0, 8));
        ulong count = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(8, 8));
        byte[] data = ZlibDecompress(payload.Slice(16), checked((int)uncompLen));
        var widths = new int[checked((int)count)];
        int pos = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            ulong w = ReadVarInt(data, ref pos);
            widths[i] = w == 0 ? 1 : checked((int)w);
        }
        return widths;
    }

    static void WriteHierarchyBlock(Stream s, IReadOnlyList<VcdSignal> signals)
    {
        using var uncomp = new MemoryStream();
        var openScopes = new List<string>();

        for (int i = 0; i < signals.Count; i++)
        {
            var sig = signals[i];
            var parts = sig.FullName.Split('.');
            var targetScopes = parts.Length > 1 ? parts[..^1] : [];
            string leaf = parts[^1];

            int common = 0;
            while (common < openScopes.Count && common < targetScopes.Length &&
                   string.Equals(openScopes[common], targetScopes[common], StringComparison.Ordinal))
                common++;

            while (openScopes.Count > common)
            {
                uncomp.WriteByte(ScopeUpscope);
                openScopes.RemoveAt(openScopes.Count - 1);
            }
            for (int j = common; j < targetScopes.Length; j++)
            {
                uncomp.WriteByte(ScopeVcdModule);
                WriteCString(uncomp, targetScopes[j]);
                WriteCString(uncomp, string.Empty); // component name
                openScopes.Add(targetScopes[j]);
            }

            uncomp.WriteByte(string.Equals(sig.Kind, "reg", StringComparison.OrdinalIgnoreCase) ? VarVcdReg : VarVcdWire);
            uncomp.WriteByte(0); // direction = implicit
            WriteCString(uncomp, leaf);
            WriteVarInt(uncomp, (ulong)sig.Width);
            WriteVarInt(uncomp, 0UL); // alias = 0 => new unique handle (1-based sequential)
        }

        while (openScopes.Count > 0)
        {
            uncomp.WriteByte(ScopeUpscope);
            openScopes.RemoveAt(openScopes.Count - 1);
        }

        byte[] rawBytes = uncomp.ToArray();
        byte[] compBytes = ZlibCompress(rawBytes);

        using var payload = new MemoryStream();
        WriteU64BE(payload, (ulong)rawBytes.Length);
        payload.Write(compBytes);
        WriteBlock(s, BlHier, payload.ToArray());
    }

    static void ReadHierarchyBlock(
        ReadOnlySpan<byte> payload,
        int[] widths,
        List<VcdSignal> signals,
        Dictionary<string, List<VcdChange>> changesById,
        Dictionary<uint, int> handleToSignalIndex)
    {
        if (payload.Length < 8) throw new InvalidDataException("Truncated FST hierarchy block.");
        ulong uncompLen = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(0, 8));
        byte[] data = ZlibDecompress(payload.Slice(8), checked((int)uncompLen));

        var scopes = new Stack<string>();
        int pos = 0;
        uint nextHandle = 1;
        while (pos < data.Length)
        {
            byte tag = data[pos++];
            if (tag == ScopeUpscope)
            {
                if (scopes.Count > 0) scopes.Pop();
                continue;
            }
            if (tag <= 5) // Scope entry (module, task, function, begin, fork, generate)
            {
                string scopeName = ReadCString(data, ref pos);
                _ = ReadCString(data, ref pos); // component name
                scopes.Push(scopeName);
                continue;
            }
            if (tag is >= 6 and <= 31) // Variable entry
            {
                _ = data[pos++]; // direction
                string name = ReadCString(data, ref pos);
                ulong len = ReadVarInt(data, ref pos);
                ulong alias = ReadVarInt(data, ref pos);
                uint handle = alias == 0 ? nextHandle++ : checked((uint)alias);
                int width = len > 0 ? checked((int)len)
                    : (handle - 1 < (uint)widths.Length ? widths[handle - 1] : 1);
                string fullName = scopes.Count == 0 ? name : string.Join('.', scopes.Reverse().Append(name));
                string id = "fst_" + handle;
                string kind = tag == VarVcdReg ? "reg" : "wire";
                if (!handleToSignalIndex.ContainsKey(handle))
                {
                    handleToSignalIndex[handle] = signals.Count;
                    signals.Add(new VcdSignal(id, fullName, width, kind));
                    changesById[id] = [];
                }
            }
        }
    }

    static void WriteVcDataBlock(
        Stream s,
        ulong startTime,
        ulong endTime,
        IReadOnlyList<VcdSignal> signals,
        IReadOnlyDictionary<string, List<VcdChange>> changesById,
        ulong[] allTimes,
        Dictionary<ulong, int> timeToIndex)
    {
        using var payload = new MemoryStream();
        WriteU64BE(payload, startTime);
        WriteU64BE(payload, endTime);
        WriteU64BE(payload, 0UL); // mem_required

        // Initial value frame (bits at t = startTime, stored as ASCII 0/1/x/z string).
        var initSb = new StringBuilder();
        var perSigWaves = new List<byte[]>(signals.Count);
        for (int i = 0; i < signals.Count; i++)
        {
            var sig = signals[i];
            var list = changesById.TryGetValue(sig.Id, out var c) ? c : [];
            string initVal = new('x', sig.Width);
            int startIdx = 0;
            if (list.Count > 0 && list[0].Time == startTime)
            {
                initVal = NormalizeBits(list[0].Value, sig.Width);
                startIdx = 1;
            }
            initSb.Append(initVal);

            using var chain = new MemoryStream();
            int prevTimeIdx = 0;
            for (int k = startIdx; k < list.Count; k++)
            {
                int tIdx = timeToIndex[list[k].Time];
                ulong delta = (ulong)(tIdx - prevTimeIdx);
                prevTimeIdx = tIdx;
                string val = NormalizeBits(list[k].Value, sig.Width);

                if (sig.Width == 1)
                {
                    // FST 1-bit encoding: (delta << 4) | (code << 1) | 0 for 0/1/x/z via 2-bit flag or extended form
                    byte enc = val[0] switch
                    {
                        '0' => 0,
                        '1' => 1,
                        'x' => 2,
                        'z' => 3,
                        _ => 2
                    };
                    WriteVarInt(chain, (delta << 4) | ((ulong)enc << 1) | 0UL);
                }
                else
                {
                    // Multi-bit uncompressed ASCII 4-state vector: (delta << 1) | 0 followed by width bytes
                    WriteVarInt(chain, (delta << 1) | 0UL);
                    byte[] ascii = Encoding.ASCII.GetBytes(val);
                    chain.Write(ascii);
                }
            }
            perSigWaves.Add(chain.ToArray());
        }

        byte[] initRaw = Encoding.ASCII.GetBytes(initSb.ToString());
        byte[] initComp = ZlibCompress(initRaw);
        WriteVarInt(payload, (ulong)initRaw.Length); // bits_uncomp_len
        WriteVarInt(payload, (ulong)initComp.Length); // bits_comp_len
        WriteVarInt(payload, (ulong)initRaw.Length); // bits_count
        payload.Write(initComp);

        // Waves section (pack_type = 'Z' = zlib)
        WriteVarInt(payload, (ulong)signals.Count);
        payload.WriteByte((byte)'Z');

        using var posTable = new MemoryStream();
        long prevOffset = 0;
        for (int i = 0; i < perSigWaves.Count; i++)
        {
            byte[] waveRaw = perSigWaves[i];
            if (waveRaw.Length == 0)
            {
                WriteSignedVarInt(posTable, 0L);
                continue;
            }
            byte[] waveComp = ZlibCompress(waveRaw);
            long waveStart = payload.Position;
            // Write uncompressed length + compressed payload if smaller, else 0 + raw
            if (waveComp.Length < waveRaw.Length)
            {
                WriteVarInt(payload, (ulong)waveRaw.Length);
                payload.Write(waveComp);
            }
            else
            {
                WriteVarInt(payload, 0UL);
                payload.Write(waveRaw);
            }
            long curLen = payload.Position - waveStart;
            WriteSignedVarInt(posTable, prevOffset == 0 ? 1L : prevOffset);
            prevOffset = curLen;
        }
        // Final length entry
        byte[] posBytes = posTable.ToArray();
        payload.Write(posBytes);
        WriteU64BE(payload, (ulong)posBytes.Length);

        // Time table (delta-encoded LEB128 varints, zlib compressed)
        using var timeRawMs = new MemoryStream();
        ulong prevT = 0;
        foreach (ulong t in allTimes)
        {
            WriteVarInt(timeRawMs, t - prevT);
            prevT = t;
        }
        byte[] timeRaw = timeRawMs.ToArray();
        byte[] timeComp = ZlibCompress(timeRaw);
        payload.Write(timeComp);
        WriteU64BE(payload, (ulong)timeRaw.Length);
        WriteU64BE(payload, (ulong)timeComp.Length);
        WriteU64BE(payload, (ulong)allTimes.Length);

        WriteBlock(s, BlVcDataDynAlias2, payload.ToArray());
    }

    static void ReadVcDataBlock(
        byte blockType,
        ReadOnlySpan<byte> payload,
        List<VcdSignal> signals,
        Dictionary<string, List<VcdChange>> changesById,
        ref ulong maxTime)
    {
        if (payload.Length < 24 + 24) throw new InvalidDataException("Truncated FST VC data block.");
        ulong startTime = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(0, 8));
        ulong endTime = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(8, 8));
        if (endTime > maxTime) maxTime = endTime;

        // Read trailing time table metadata (last 24 bytes of block)
        int end = payload.Length;
        ulong timeCount = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(end - 8, 8));
        ulong timeCompLen = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(end - 16, 8));
        ulong timeUncompLen = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(end - 24, 8));
        int timeStart = end - 24 - checked((int)timeCompLen);
        byte[] timeBytes = timeCompLen == timeUncompLen
            ? payload.Slice(timeStart, checked((int)timeCompLen)).ToArray()
            : ZlibDecompress(payload.Slice(timeStart, checked((int)timeCompLen)), checked((int)timeUncompLen));

        var times = new ulong[checked((int)timeCount)];
        int tPos = 0;
        ulong curT = 0;
        for (int i = 0; i < times.Length; i++)
        {
            curT += ReadVarInt(timeBytes, ref tPos);
            times[i] = curT;
        }

        // Read initial frame
        int pos = 24;
        ulong bitsUncompLen = ReadVarInt(payload, ref pos);
        ulong bitsCompLen = ReadVarInt(payload, ref pos);
        _ = ReadVarInt(payload, ref pos); // bits_count
        byte[] initBits = bitsCompLen == bitsUncompLen
            ? payload.Slice(pos, checked((int)bitsCompLen)).ToArray()
            : ZlibDecompress(payload.Slice(pos, checked((int)bitsCompLen)), checked((int)bitsUncompLen));
        pos += checked((int)bitsCompLen);

        int bitOffset = 0;
        for (int i = 0; i < signals.Count; i++)
        {
            var sig = signals[i];
            if (bitOffset + sig.Width <= initBits.Length)
            {
                string val = Encoding.ASCII.GetString(initBits, bitOffset, sig.Width);
                changesById[sig.Id].Add(new VcdChange(startTime, val));
            }
            bitOffset += sig.Width;
        }

        // Read waves header & position table length (8 bytes right before timeStart)
        ulong waveCount = ReadVarInt(payload, ref pos);
        byte packType = payload[pos++];
        int wavesStart = pos;

        ulong posTableLen = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(timeStart - 8, 8));
        int posTableStart = timeStart - 8 - checked((int)posTableLen);
        var posTableSpan = payload.Slice(posTableStart, checked((int)posTableLen));

        // Decode wave offsets for each signal
        var waveOffsets = new List<(int SigIndex, int Offset)>();
        int pPos = 0;
        int curOffset = 0;
        bool hasPrev = false;
        int prevSig = -1;
        for (int i = 0; i < checked((int)waveCount) && pPos < posTableSpan.Length; i++)
        {
            long entry = ReadSignedVarInt(posTableSpan, ref pPos);
            if (entry == 0) continue;
            if (entry < 0) continue; // alias
            if (!hasPrev)
            {
                hasPrev = true;
                prevSig = i;
                waveOffsets.Add((i, 0));
            }
            else
            {
                curOffset += checked((int)entry);
                prevSig = i;
                waveOffsets.Add((i, curOffset));
            }
        }
        _ = prevSig;
        int wavesEnd = posTableStart;

        for (int w = 0; w < waveOffsets.Count; w++)
        {
            int sigIdx = waveOffsets[w].SigIndex;
            if (sigIdx >= signals.Count) continue;
            var sig = signals[sigIdx];
            int chunkStart = wavesStart + waveOffsets[w].Offset;
            int chunkEnd = (w + 1 < waveOffsets.Count) ? wavesStart + waveOffsets[w + 1].Offset : wavesEnd;
            if (chunkStart >= chunkEnd) continue;

            int cPos = chunkStart;
            ulong rawLen = ReadVarInt(payload, ref cPos);
            byte[] chain = (rawLen > 0 && packType == (byte)'Z')
                ? ZlibDecompress(payload.Slice(cPos, chunkEnd - cPos), checked((int)rawLen))
                : payload.Slice(cPos, chunkEnd - cPos).ToArray();

            DecodeSignalChain(blockType, sig, chain, times, changesById[sig.Id]);
        }
    }

    static void DecodeSignalChain(byte blockType, VcdSignal sig, byte[] chain, ulong[] times, List<VcdChange> output)
    {
        _ = blockType;
        int pos = 0;
        int timeIdx = 0;
        while (pos < chain.Length)
        {
            ulong hdr = ReadVarInt(chain, ref pos);
            if (sig.Width == 1)
            {
                ulong delta;
                char ch;
                if ((hdr & 1UL) == 0UL)
                {
                    delta = hdr >> 4;
                    ch = ((hdr >> 1) & 0x7UL) switch
                    {
                        0 => '0',
                        1 => '1',
                        2 => 'x',
                        3 => 'z',
                        _ => 'x'
                    };
                }
                else
                {
                    delta = hdr >> 2;
                    ch = ((hdr >> 1) & 1UL) == 0UL ? '0' : '1';
                }
                timeIdx += checked((int)delta);
                ulong t = timeIdx < times.Length ? times[timeIdx] : times[^1];
                output.Add(new VcdChange(t, ch.ToString()));
            }
            else
            {
                ulong delta = hdr >> 1;
                timeIdx += checked((int)delta);
                ulong t = timeIdx < times.Length ? times[timeIdx] : times[^1];
                if (pos + sig.Width > chain.Length) break;
                string val = Encoding.ASCII.GetString(chain, pos, sig.Width);
                pos += sig.Width;
                output.Add(new VcdChange(t, val));
            }
        }
    }

    static string NormalizeBits(string raw, int width)
    {
        if (raw.Length == width) return raw.ToLowerInvariant();
        if (raw.Length > width) return raw[^width..].ToLowerInvariant();
        char pad = raw.Length > 0 && raw[0] is 'x' or 'X' or 'z' or 'Z' ? char.ToLowerInvariant(raw[0]) : '0';
        return new string(pad, width - raw.Length) + raw.ToLowerInvariant();
    }

    static ulong CountUniqueScopes(IReadOnlyList<VcdSignal> signals)
    {
        var scopes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in signals)
        {
            var parts = s.FullName.Split('.');
            for (int i = 1; i < parts.Length; i++)
                scopes.Add(string.Join('.', parts[..i]));
        }
        return (ulong)Math.Max(1, scopes.Count);
    }

    static sbyte ParseTimescaleExponent(string ts)
    {
        string t = ts.Trim().ToLowerInvariant();
        if (t.EndsWith("fs", StringComparison.Ordinal)) return -15;
        if (t.EndsWith("ps", StringComparison.Ordinal)) return -12;
        if (t.EndsWith("ns", StringComparison.Ordinal)) return -9;
        if (t.EndsWith("us", StringComparison.Ordinal)) return -6;
        if (t.EndsWith("ms", StringComparison.Ordinal)) return -3;
        return -12;
    }

    static string FormatTimescaleExponent(sbyte exp) => exp switch
    {
        -15 => "1fs",
        -12 => "1ps",
        -9 => "1ns",
        -6 => "1us",
        -3 => "1ms",
        0 => "1s",
        _ => $"1e{exp}s"
    };

    static void WriteBlock(Stream s, byte blockType, byte[] payload)
    {
        s.WriteByte(blockType);
        WriteU64BE(s, (ulong)(payload.Length + 8));
        s.Write(payload);
    }

    static void WriteU64BE(Stream s, ulong value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buf, value);
        s.Write(buf);
    }

    static void WriteCString(Stream s, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        s.Write(bytes);
        s.WriteByte(0);
    }

    static string ReadCString(byte[] data, ref int pos)
    {
        int start = pos;
        while (pos < data.Length && data[pos] != 0) pos++;
        string str = Encoding.UTF8.GetString(data, start, pos - start);
        if (pos < data.Length) pos++;
        return str;
    }

    static void WriteVarInt(Stream s, ulong value)
    {
        do
        {
            byte b = (byte)(value & 0x7FUL);
            value >>= 7;
            if (value != 0) b |= 0x80;
            s.WriteByte(b);
        } while (value != 0);
    }

    static ulong ReadVarInt(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong result = 0;
        int shift = 0;
        while (pos < data.Length)
        {
            byte b = data[pos++];
            result |= ((ulong)(b & 0x7F)) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
        throw new InvalidDataException("Truncated FST unsigned varint.");
    }

    static void WriteSignedVarInt(Stream s, long value)
    {
        bool more = true;
        while (more)
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if ((value == 0 && (b & 0x40) == 0) || (value == -1 && (b & 0x40) != 0))
                more = false;
            else
                b |= 0x80;
            s.WriteByte(b);
        }
    }

    static long ReadSignedVarInt(ReadOnlySpan<byte> data, ref int pos)
    {
        long result = 0;
        int shift = 0;
        byte b;
        do
        {
            if (pos >= data.Length) throw new InvalidDataException("Truncated FST signed varint.");
            b = data[pos++];
            result |= ((long)(b & 0x7F)) << shift;
            shift += 7;
        } while ((b & 0x80) != 0);
        if (shift < 64 && (b & 0x40) != 0)
            result |= -(1L << shift);
        return result;
    }

    static byte[] ZlibCompress(byte[] input)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(input);
        return output.ToArray();
    }

    static byte[] ZlibDecompress(ReadOnlySpan<byte> compressed, int expectedLength)
    {
        using var input = new MemoryStream(compressed.ToArray());
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        var output = new byte[expectedLength];
        int total = 0;
        while (total < expectedLength)
        {
            int n = zlib.Read(output, total, expectedLength - total);
            if (n == 0) break;
            total += n;
        }
        return output;
    }
}
