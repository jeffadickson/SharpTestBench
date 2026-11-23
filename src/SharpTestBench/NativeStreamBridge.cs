using System.Runtime.InteropServices;

namespace SharpTestBench;

/// <summary>One valid/ready stream beat transferred across the native burst bridge.</summary>
/// <param name="Data">Unsigned beat payload (masked to the configured signal width).</param>
/// <param name="Last">True when the beat marks packet end (<c>tlast</c>).</param>
/// <param name="PreIdleCycles">Number of idle (<c>valid=0</c>) clock cycles inserted before presenting this beat.</param>
public readonly record struct StreamBeat(uint Data, bool Last = false, ushort PreIdleCycles = 0);

/// <summary>Completion summary returned by a native or managed fallback stream burst.</summary>
/// <param name="CompletedBeats">Number of beats transferred before completion or termination.</param>
/// <param name="StatusCode">Native status code (0 success, 3 unknown X/Z control/data, 8 callback error, 9 cycle timeout).</param>
/// <param name="UsedNativeBridge">True when paced inside the C++20 native bridge with zero per-beat managed callbacks.</param>
public sealed record StreamTransferResult(int CompletedBeats, int StatusCode, bool UsedNativeBridge)
{
    /// <summary>True when every requested beat transferred with status 0.</summary>
    public bool Succeeded => StatusCode == 0;
}

/// <summary>Native-paced streaming DMA/burst driver and capture helper over valid/ready interfaces.
/// Falls back cleanly to managed coroutine pacing when ABI bit 7 is unavailable.</summary>
public static class NativeStreamBridge
{
    const byte FlagLast = 1;

    /// <summary>Drive a sequence of valid/ready beats, using the C++20 native stream engine when available.</summary>
    /// <param name="clk">1-bit clock signal.</param>
    /// <param name="valid">1-bit valid output driven by this master.</param>
    /// <param name="ready">Optional 1-bit ready backpressure input; null assumes always ready.</param>
    /// <param name="data">Data vector signal (1..32 bits).</param>
    /// <param name="beats">Ordered beats to transmit.</param>
    /// <param name="last">Optional 1-bit packet-end (<c>tlast</c>) output.</param>
    /// <param name="maxCycles">Cycle watchdog limit (0 disables).</param>
    /// <param name="cancellation">Optional cancellation token.</param>
    /// <returns>Completion summary describing beats transferred and path taken.</returns>
    public static async Task<StreamTransferResult> DriveAsync(
        Signal<W1> clk,
        Signal<W1> valid,
        Signal<W1>? ready,
        Signal data,
        IReadOnlyList<StreamBeat> beats,
        Signal<W1>? last = null,
        uint maxCycles = 0,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(clk);
        ArgumentNullException.ThrowIfNull(valid);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(beats);
        if (beats.Count == 0) return new(0, 0, false);
        var runtime = clk.Runtime;
        runtime.CheckThread();
        int width = data.Width;
        if (width is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(data), "NativeStreamBridge supports 1..32-bit data vectors.");

        if ((runtime.NativeFeatures & 128) != 0 && runtime.Capabilities.Family is SimulatorFamily.Icarus or SimulatorFamily.Verilator)
            return await RunNativeAsync(runtime, clk, valid, ready, data, last, width, beats, null, maxCycles, isCapture: false, cancellation);

        return await DriveManagedAsync(clk, valid, ready, data, last, beats, maxCycles, cancellation);
    }

    /// <summary>Capture a fixed number of handshaked valid/ready beats into a result array.</summary>
    /// <param name="clk">1-bit clock signal.</param>
    /// <param name="valid">1-bit valid input.</param>
    /// <param name="ready">Optional 1-bit ready input; null assumes always ready.</param>
    /// <param name="data">Data vector signal (1..32 bits).</param>
    /// <param name="count">Number of beats to capture.</param>
    /// <param name="last">Optional 1-bit packet-end (<c>tlast</c>) input.</param>
    /// <param name="maxCycles">Cycle watchdog limit (0 disables).</param>
    /// <param name="cancellation">Optional cancellation token.</param>
    /// <returns>Captured beats together with transfer metadata.</returns>
    public static async Task<(StreamBeat[] Beats, StreamTransferResult Result)> CaptureAsync(
        Signal<W1> clk,
        Signal<W1> valid,
        Signal<W1>? ready,
        Signal data,
        int count,
        Signal<W1>? last = null,
        uint maxCycles = 0,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(clk);
        ArgumentNullException.ThrowIfNull(valid);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 0);
        if (count == 0) return ([], new(0, 0, false));
        var runtime = clk.Runtime;
        runtime.CheckThread();
        int width = data.Width;
        if (width is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(data), "NativeStreamBridge supports 1..32-bit data vectors.");

        var output = new StreamBeat[count];
        if ((runtime.NativeFeatures & 128) != 0 && runtime.Capabilities.Family is SimulatorFamily.Icarus or SimulatorFamily.Verilator)
        {
            var result = await RunNativeAsync(runtime, clk, valid, ready, data, last, width, null, output, maxCycles, isCapture: true, cancellation);
            return (output[..result.CompletedBeats], result);
        }

        var managed = await CaptureManagedAsync(clk, valid, ready, data, last, output, maxCycles, cancellation);
        return (output[..managed.CompletedBeats], managed);
    }

    static readonly System.Buffers.SearchValues<char> UnknownLogicChars = System.Buffers.SearchValues.Create("XZUW-");

    static unsafe nint StartNativeStream(Native.StreamConfig cfg, nint beatsAddress, uint count, Native.Callback onDone, bool isCapture, out int status)
    {
        var pointer = (Native.StreamBeat*)beatsAddress;
        return isCapture
            ? Native.cs_v1_stream_capture_start(&cfg, pointer, count, onDone, 0, out status)
            : Native.cs_v1_stream_drive_start(&cfg, pointer, count, onDone, 0, out status);
    }

    static Task<StreamTransferResult> RunNativeAsync(
        SimRuntime runtime,
        Signal<W1> clk,
        Signal<W1> valid,
        Signal<W1>? ready,
        Signal data,
        Signal<W1>? last,
        int width,
        IReadOnlyList<StreamBeat>? driveBeats,
        StreamBeat[]? captureTarget,
        uint maxCycles,
        bool isCapture,
        CancellationToken cancellation)
    {
        int count = isCapture ? captureTarget!.Length : driveBeats!.Count;
        var nativeBeats = new Native.StreamBeat[count];
        if (!isCapture)
        {
            for (int i = 0; i < count; i++)
            {
                var beat = driveBeats![i];
                nativeBeats[i] = new()
                {
                    Data = beat.Data,
                    PreIdle = beat.PreIdleCycles,
                    Flags = beat.Last ? FlagLast : (byte)0
                };
            }
        }

        var pinned = GCHandle.Alloc(nativeBeats, GCHandleType.Pinned);
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        nint handle = 0;
        Native.Callback onDone = _ =>
        {
            done.TrySetResult(0);
            return 0;
        };
        var callbackPin = GCHandle.Alloc(onDone);
        var cfg = new Native.StreamConfig
        {
            Clk = clk.Handle,
            Valid = valid.Handle,
            Ready = ready?.Handle ?? 0,
            Data = data.Handle,
            Last = last?.Handle ?? 0,
            DataBits = (uint)width,
            MaxCycles = maxCycles
        };

        int startStatus;
        try
        {
            handle = StartNativeStream(cfg, pinned.AddrOfPinnedObject(), (uint)count, onDone, isCapture, out startStatus);
        }
        catch
        {
            pinned.Free();
            callbackPin.Free();
            throw;
        }

        if (handle == 0 || startStatus != 0)
        {
            pinned.Free();
            callbackPin.Free();
            throw new InvalidOperationException($"Native stream {(isCapture ? "capture" : "drive")} failed to start (status {startStatus}).");
        }

        return AwaitNativeAsync();

        async Task<StreamTransferResult> AwaitNativeAsync()
        {
            using var cancelReg = cancellation.Register(() => done.TrySetCanceled(cancellation));
            int completedCount = 0;
            int statusOut = 0;
            try
            {
                await done.Task;
            }
            finally
            {
                int stopRc = Native.cs_v1_stream_stop(handle, out uint completed, out int finalStatus);
                completedCount = (int)completed;
                statusOut = finalStatus;
                if (isCapture)
                {
                    int limit = Math.Min(completedCount, captureTarget!.Length);
                    for (int i = 0; i < limit; i++)
                    {
                        captureTarget[i] = new(nativeBeats[i].Data, (nativeBeats[i].Flags & FlagLast) != 0, nativeBeats[i].PreIdle);
                    }
                }
                pinned.Free();
                callbackPin.Free();
                if (stopRc != 0)
                    throw new InvalidOperationException($"Native stream teardown failed (status {stopRc}).");
            }

            return new(completedCount, statusOut, true);
        }
    }

    static async Task<StreamTransferResult> DriveManagedAsync(
        Signal<W1> clk, Signal<W1> valid, Signal<W1>? ready, Signal data, Signal<W1>? last,
        IReadOnlyList<StreamBeat> beats, uint maxCycles, CancellationToken cancellation)
    {
        uint cycles = 0;
        int sent = 0;
        foreach (var beat in beats)
        {
            for (int idle = 0; idle < beat.PreIdleCycles; idle++)
            {
                valid.Write(new UInt<W1>(0));
                last?.Write(new UInt<W1>(0));
                await Triggers.RisingEdge(clk).AsTask(cancellation);
                if (maxCycles > 0 && ++cycles > maxCycles) return new(sent, 9, false);
            }

            data.WriteBits(Convert.ToString(beat.Data, 2).PadLeft(data.Width, '0')[^data.Width..]);
            valid.Write(new UInt<W1>(1));
            last?.Write(new UInt<W1>(beat.Last ? 1 : 0));
            while (true)
            {
                await Triggers.RisingEdge(clk).AsTask(cancellation);
                if (maxCycles > 0 && ++cycles > maxCycles) return new(sent, 9, false);
                if (ready is null) break;
                var r = ready.Read();
                if (!r.IsKnown) return new(sent, 3, false);
                if (r.ToUInt().Value != 0) break;
            }
            sent++;
        }

        valid.Write(new UInt<W1>(0));
        last?.Write(new UInt<W1>(0));
        return new(sent, 0, false);
    }

    static async Task<StreamTransferResult> CaptureManagedAsync(
        Signal<W1> clk, Signal<W1> valid, Signal<W1>? ready, Signal data, Signal<W1>? last,
        StreamBeat[] output, uint maxCycles, CancellationToken cancellation)
    {
        uint cycles = 0;
        int captured = 0;
        while (captured < output.Length)
        {
            await Triggers.RisingEdge(clk).AsTask(cancellation);
            cycles++;
            var v = valid.Read();
            if (!v.IsKnown) return new(captured, 3, false);
            bool rHigh = true;
            if (ready is not null)
            {
                var r = ready.Read();
                if (!r.IsKnown) return new(captured, 3, false);
                rHigh = r.ToUInt().Value != 0;
            }
            if (v.ToUInt().Value != 0 && rHigh)
            {
                string bits = data.ReadBits();
                if (bits.AsSpan().ContainsAny(UnknownLogicChars)) return new(captured, 3, false);
                uint payload = Convert.ToUInt32(bits, 2);
                bool isLast = false;
                if (last is not null)
                {
                    var l = last.Read();
                    if (!l.IsKnown) return new(captured, 3, false);
                    isLast = l.ToUInt().Value != 0;
                }
                output[captured++] = new(payload, isLast);
            }
            if (maxCycles > 0 && cycles >= maxCycles && captured < output.Length)
                return new(captured, 9, false);
        }
        return new(captured, 0, false);
    }
}
