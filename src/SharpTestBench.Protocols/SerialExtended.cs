using System.Numerics;

namespace SharpTestBench.Protocols;

/// <summary>Configuration record for queued <see cref="UartSource"/> and <see cref="UartSink"/> serial endpoints.</summary>
public sealed class UartConfig
{
    int dataBits = 8;
    int stopBits = 1;
    int baudRate = 115_200;

    /// <summary>Nominal baud rate in bits per second when <see cref="TicksPerBit"/> is <see langword="null"/> (default 115200).</summary>
    public int BaudRate
    {
        get => baudRate;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            baudRate = value;
        }
    }

    /// <summary>Number of data bits per word (5..9, default 8).</summary>
    public int DataBits
    {
        get => dataBits;
        set
        {
            if (value is < 5 or > 9) throw new ArgumentOutOfRangeException(nameof(value), "DataBits must be 5..9.");
            dataBits = value;
        }
    }

    /// <summary>Parity mode (default <see cref="UartParity.None"/>).</summary>
    public UartParity Parity { get; set; } = UartParity.None;

    /// <summary>Number of stop bits per frame (1 or 2, default 1).</summary>
    public int StopBits
    {
        get => stopBits;
        set
        {
            if (value is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(value), "StopBits must be 1 or 2.");
            stopBits = value;
        }
    }

    /// <summary>When non-null, overrides <see cref="BaudRate"/> with a fixed number of rising clock edges per UART bit.</summary>
    public int? TicksPerBit { get; set; }

    /// <summary>Picoseconds per UART bit derived from <see cref="BaudRate"/>.</summary>
    public ulong BitPeriodPs => Math.Max(1UL, (ulong)Math.Round(1_000_000_000_000.0 / baudRate));
}

/// <summary>Decoded UART symbol emitted by <see cref="UartSink"/> containing word data and error flags.</summary>
/// <param name="Value">Data bits received (LSB-aligned).</param>
/// <param name="ParityError">True if configured parity did not match the received parity bit.</param>
/// <param name="FramingError">True if a stop bit was sampled low without triggering a full break.</param>
public readonly record struct UartSymbol(int Value, bool ParityError, bool FramingError);

/// <summary>Queued non-blocking UART transmitter BFM (<c>cocotbext-uart</c> parity) supporting configurable baud/ticks, 5..9N1/E/O, and break generation.</summary>
public sealed class UartSource : IDisposable
{
    readonly IProtocolClock clock;
    readonly IBitPin tx;
    readonly UartConfig config;
    readonly Queue<TxCommand> queue = new();
    readonly CancellationTokenSource cts = new();
    Task? workerTask;
    bool active;
    TaskCompletionSource? idleWaiter;

    readonly record struct TxCommand(bool IsBreak, int Word, int BreakBits);

    /// <summary>Creates a queued UART transmitter driving <paramref name="tx"/>.</summary>
    public UartSource(IProtocolClock clock, IBitPin tx, UartConfig? config = null)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.tx = tx ?? throw new ArgumentNullException(nameof(tx));
        this.config = config ?? new UartConfig();
        this.tx.Write(true);
    }

    /// <summary>Active UART configuration.</summary>
    public UartConfig Config => config;

    /// <summary>Number of queued bytes/commands awaiting transmission.</summary>
    public int Count => queue.Count;

    /// <summary>True when no frames are waiting in the TX queue.</summary>
    public bool Empty => queue.Count == 0;

    /// <summary>True when both the queue is empty and no frame is mid-transmission.</summary>
    public bool Idle => !active && queue.Count == 0;

    /// <summary>Enqueues a single byte for non-blocking UART transmission.</summary>
    public void WriteByteNowait(byte value)
    {
        EnsureStarted();
        queue.Enqueue(new TxCommand(false, value, 0));
    }

    /// <summary>Enqueues a 5..9-bit word for non-blocking UART transmission.</summary>
    public void WriteWordNowait(int value)
    {
        EnsureStarted();
        queue.Enqueue(new TxCommand(false, value, 0));
    }

    /// <summary>Enqueues raw bytes for non-blocking UART transmission.</summary>
    public void WriteNowait(ReadOnlySpan<byte> data)
    {
        EnsureStarted();
        for (int i = 0; i < data.Length; i++)
            queue.Enqueue(new TxCommand(false, data[i], 0));
    }

    /// <summary>Enqueues raw bytes and returns immediately unless canceled.</summary>
    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        WriteNowait(data.Span);
        return Task.CompletedTask;
    }

    /// <summary>Enqueues a UART break condition held low for <paramref name="bitPeriods"/> bit intervals.</summary>
    public void SendBreakNowait(int bitPeriods = 12)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bitPeriods, 1);
        EnsureStarted();
        queue.Enqueue(new TxCommand(true, 0, bitPeriods));
    }

    /// <summary>Waits until all queued frames and active bits finish transmission.</summary>
    public async Task WaitIdleAsync(CancellationToken ct = default)
    {
        if (Idle) return;
        idleWaiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(static s => ((TaskCompletionSource)s!).TrySetCanceled(), idleWaiter);
        await idleWaiter.Task;
    }

    void EnsureStarted()
    {
        workerTask ??= RunAsync(cts.Token);
    }

    async Task WaitBitAsync(CancellationToken ct)
    {
        if (config.TicksPerBit is int ticks && ticks > 0)
        {
            for (int i = 0; i < ticks; i++)
                await clock.RisingEdgeAsync(ct);
        }
        else
        {
            await clock.DelayPsAsync(config.BitPeriodPs, ct);
        }
    }

    async Task DriveBitAsync(bool level, CancellationToken ct)
    {
        tx.Write(level);
        await WaitBitAsync(ct);
    }

    async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (queue.Count == 0)
                {
                    active = false;
                    idleWaiter?.TrySetResult();
                    idleWaiter = null;
                    if (config.TicksPerBit is > 0)
                        await clock.RisingEdgeAsync(ct);
                    else
                        await clock.DelayPsAsync(Math.Max(1UL, config.BitPeriodPs / 4), ct);
                    continue;
                }

                active = true;
                var cmd = queue.Dequeue();
                if (cmd.IsBreak)
                {
                    tx.Write(false);
                    for (int i = 0; i < cmd.BreakBits; i++)
                        await WaitBitAsync(ct);
                    await DriveBitAsync(true, ct);
                    continue;
                }

                int word = cmd.Word & ((1 << config.DataBits) - 1);
                await DriveBitAsync(false, ct); // start
                int ones = 0;
                for (int i = 0; i < config.DataBits; i++)
                {
                    bool b = ((word >> i) & 1) != 0;
                    if (b) ones++;
                    await DriveBitAsync(b, ct);
                }
                if (config.Parity != UartParity.None)
                {
                    bool parityBit = config.Parity == UartParity.Even ? (ones & 1) != 0 : (ones & 1) == 0;
                    await DriveBitAsync(parityBit, ct);
                }
                for (int s = 0; s < config.StopBits; s++)
                    await DriveBitAsync(true, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>Queued non-blocking UART receiver BFM (<c>cocotbext-uart</c> parity) tracking received bytes, parity errors, framing errors, and breaks.</summary>
public sealed class UartSink : IDisposable
{
    readonly IProtocolClock clock;
    readonly IBitPin rx;
    readonly UartConfig config;
    readonly Queue<UartSymbol> queue = new();
    readonly List<TaskCompletionSource> waiters = [];
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts a UART sink sampling <paramref name="rx"/>.</summary>
    public UartSink(IProtocolClock clock, IBitPin rx, UartConfig? config = null)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.rx = rx ?? throw new ArgumentNullException(nameof(rx));
        this.config = config ?? new UartConfig();
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Number of received symbols buffered.</summary>
    public int Count => queue.Count;

    /// <summary>True when buffer is empty.</summary>
    public bool Empty => queue.Count == 0;

    /// <summary>Cumulative parity errors observed.</summary>
    public int ParityErrorCount { get; private set; }

    /// <summary>Cumulative framing errors (missing stop bit) observed.</summary>
    public int FramingErrorCount { get; private set; }

    /// <summary>Cumulative line break events observed.</summary>
    public int BreakCount { get; private set; }

    /// <summary>Clears buffered symbols and resets error counters.</summary>
    public void Clear()
    {
        queue.Clear();
        ParityErrorCount = 0;
        FramingErrorCount = 0;
        BreakCount = 0;
    }

    /// <summary>Attempts to dequeue the next received byte without waiting.</summary>
    public bool TryReadByte(out byte value)
    {
        if (queue.Count > 0)
        {
            value = (byte)(queue.Dequeue().Value & 0xFF);
            return true;
        }
        value = 0;
        return false;
    }

    /// <summary>Attempts to dequeue the next full <see cref="UartSymbol"/> without waiting.</summary>
    public bool TryReadSymbol(out UartSymbol symbol) => queue.TryDequeue(out symbol);

    /// <summary>Asynchronously waits for and returns the next received symbol.</summary>
    public async Task<UartSymbol> ReadSymbolAsync(CancellationToken ct = default)
    {
        while (queue.Count == 0)
            await WaitNextAsync(ct);
        return queue.Dequeue();
    }

    /// <summary>Asynchronously reads a single byte (or throws on parity/framing error if <paramref name="throwOnError"/> is true).</summary>
    public async Task<byte> ReadByteAsync(bool throwOnError = false, CancellationToken ct = default)
    {
        var sym = await ReadSymbolAsync(ct);
        if (throwOnError && sym.ParityError) throw new InvalidDataException("UART parity error.");
        if (throwOnError && sym.FramingError) throw new InvalidDataException("UART framing error.");
        return (byte)(sym.Value & 0xFF);
    }

    /// <summary>Asynchronously reads <paramref name="count"/> bytes from the receive buffer.</summary>
    public async Task<byte[]> ReadAsync(int count, bool throwOnError = false, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        byte[] buf = new byte[count];
        for (int i = 0; i < count; i++)
            buf[i] = await ReadByteAsync(throwOnError, ct);
        return buf;
    }

    async Task WaitNextAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        waiters.Add(tcs);
        using var reg = ct.Register(static s => ((TaskCompletionSource)s!).TrySetCanceled(), tcs);
        await tcs.Task;
    }

    async Task RunAsync(CancellationToken ct)
    {
        try
        {
            bool useTicks = config.TicksPerBit is > 0;
            int ticks = config.TicksPerBit ?? 1;
            ulong bitPs = config.BitPeriodPs;
            ulong pollPs = Math.Max(1UL, bitPs / 8);

            while (!ct.IsCancellationRequested)
            {
                // Wait for line low (start bit)
                if (useTicks)
                {
                    await clock.RisingEdgeAsync(ct);
                    if (rx.Read()) continue;
                    for (int i = 0; i < ticks / 2; i++)
                        await clock.RisingEdgeAsync(ct);
                }
                else
                {
                    await clock.DelayPsAsync(pollPs, ct);
                    if (rx.Read()) continue;
                    ulong toCenter = bitPs / 2 > pollPs / 2 ? bitPs / 2 - pollPs / 2 : 1UL;
                    await clock.DelayPsAsync(toCenter, ct);
                }

                if (rx.Read()) continue; // false start glitch

                int value = 0;
                int ones = 0;
                bool anyHigh = false;
                for (int bit = 0; bit < config.DataBits; bit++)
                {
                    if (useTicks)
                    {
                        for (int t = 0; t < ticks; t++) await clock.RisingEdgeAsync(ct);
                    }
                    else
                    {
                        await clock.DelayPsAsync(bitPs, ct);
                    }
                    if (rx.Read())
                    {
                        value |= 1 << bit;
                        ones++;
                        anyHigh = true;
                    }
                }

                bool parityErr = false;
                if (config.Parity != UartParity.None)
                {
                    if (useTicks)
                    {
                        for (int t = 0; t < ticks; t++) await clock.RisingEdgeAsync(ct);
                    }
                    else
                    {
                        await clock.DelayPsAsync(bitPs, ct);
                    }
                    bool p = rx.Read();
                    if (p) anyHigh = true;
                    bool expected = config.Parity == UartParity.Even ? (ones & 1) != 0 : (ones & 1) == 0;
                    parityErr = p != expected;
                }

                bool framingErr = false;
                bool stopLow = false;
                for (int s = 0; s < config.StopBits; s++)
                {
                    if (useTicks)
                    {
                        for (int t = 0; t < ticks; t++) await clock.RisingEdgeAsync(ct);
                    }
                    else
                    {
                        await clock.DelayPsAsync(bitPs, ct);
                    }
                    if (!rx.Read())
                    {
                        framingErr = true;
                        stopLow = true;
                    }
                }

                if (!anyHigh && stopLow)
                {
                    BreakCount++;
                    while (!ct.IsCancellationRequested && !rx.Read())
                    {
                        if (useTicks) await clock.RisingEdgeAsync(ct);
                        else await clock.DelayPsAsync(pollPs, ct);
                    }
                    continue;
                }

                if (parityErr) ParityErrorCount++;
                if (framingErr) FramingErrorCount++;
                queue.Enqueue(new UartSymbol(value, parityErr, framingErr));
                var items = waiters.ToArray();
                waiters.Clear();
                foreach (var w in items) w.TrySetResult();
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>Programmable I2C slave device supporting 7-bit and 10-bit addressing, repeated START, callbacks, and optional clock stretching.</summary>
public class I2cDevice : IDisposable
{
    readonly IProtocolClock clock;
    readonly IBitPin sclIn;
    readonly IBitPin sclOut;
    readonly IBitPin sdaIn;
    readonly IBitPin sdaOut;
    readonly ulong samplePeriodPs;
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    enum State { Idle, Address, Addr10Low, ReceiveData, TransmitData }

    /// <summary>Creates and starts an I2C slave responder wired onto open-drain pins.</summary>
    public I2cDevice(
        IProtocolClock clock,
        IBitPin sclIn,
        IBitPin sclOut,
        IBitPin sdaIn,
        IBitPin sdaOut,
        ushort address,
        bool tenBitAddressing = false,
        ulong samplePeriodPs = 0)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.sclIn = sclIn ?? throw new ArgumentNullException(nameof(sclIn));
        this.sclOut = sclOut ?? throw new ArgumentNullException(nameof(sclOut));
        this.sdaIn = sdaIn ?? throw new ArgumentNullException(nameof(sdaIn));
        this.sdaOut = sdaOut ?? throw new ArgumentNullException(nameof(sdaOut));
        Address = address;
        TenBitAddressing = tenBitAddressing;
        this.samplePeriodPs = samplePeriodPs;
        this.sclOut.Write(true);
        this.sdaOut.Write(true);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>7-bit or 10-bit I2C slave target address.</summary>
    public ushort Address { get; set; }

    /// <summary>True to match 10-bit addressing frames; false for standard 7-bit addressing.</summary>
    public bool TenBitAddressing { get; set; }

    /// <summary>Optional clock stretching cycles inserted (SCL held low) when preparing ACK or read data.</summary>
    public int ClockStretchCycles { get; set; }

    /// <summary>Invoked when a START or repeated START addresses this device; argument is <see langword="true"/> for Read, <see langword="false"/> for Write.</summary>
    protected virtual void OnStart(bool isRead) { }

    /// <summary>Invoked on a STOP condition after an addressed transfer.</summary>
    protected virtual void OnStop() { }

    /// <summary>Invoked for each byte received during an addressed write transfer; return <see langword="true"/> to ACK or <see langword="false"/> to NACK.</summary>
    protected virtual bool OnWriteByte(byte value)
    {
        WriteHandler?.Invoke(value);
        return true;
    }

    /// <summary>Invoked to supply the next byte during an addressed read transfer.</summary>
    protected virtual byte OnReadByte() => ReadHandler?.Invoke() ?? 0xFF;

    /// <summary>Optional write byte callback for ad-hoc test slaves.</summary>
    public Action<byte>? WriteHandler { get; set; }

    /// <summary>Optional read byte callback for ad-hoc test slaves.</summary>
    public Func<byte>? ReadHandler { get; set; }

    async Task WaitSampleAsync(CancellationToken ct)
    {
        if (samplePeriodPs > 0) await clock.DelayPsAsync(samplePeriodPs, ct);
        else await clock.RisingEdgeAsync(ct);
    }

    async Task StretchAsync(CancellationToken ct)
    {
        if (ClockStretchCycles <= 0) return;
        sclOut.Write(false);
        for (int i = 0; i < ClockStretchCycles; i++)
            await WaitSampleAsync(ct);
        sclOut.Write(true);
    }

    async Task RunAsync(CancellationToken ct)
    {
        try
        {
            bool prevScl = sclIn.Read();
            bool prevSda = sdaIn.Read();
            State state = State.Idle;
            bool selected = false;
            bool tenBitMatched = false;
            int bitIdx = 0;
            byte shift = 0;
            bool inAckPhase = false;
            bool sendAck = false;
            bool nextTxAfterAck = false;
            byte txByte = 0xFF;

            while (!ct.IsCancellationRequested)
            {
                await WaitSampleAsync(ct);
                bool scl = sclIn.Read();
                bool sda = sdaIn.Read();

                bool sclRise = !prevScl && scl;
                bool sclFall = prevScl && !scl;
                bool startCond = prevScl && scl && prevSda && !sda;
                bool stopCond = prevScl && scl && !prevSda && sda;

                prevScl = scl;
                prevSda = sda;

                if (startCond)
                {
                    sdaOut.Write(true);
                    state = State.Address;
                    bitIdx = 0;
                    shift = 0;
                    inAckPhase = false;
                    sendAck = false;
                    nextTxAfterAck = false;
                    continue;
                }

                if (stopCond)
                {
                    sdaOut.Write(true);
                    if (selected) OnStop();
                    state = State.Idle;
                    selected = false;
                    tenBitMatched = false;
                    inAckPhase = false;
                    continue;
                }

                if (state == State.Idle) continue;

                if (sclRise)
                {
                    if (!inAckPhase)
                    {
                        if (state != State.TransmitData)
                        {
                            shift = (byte)((shift << 1) | (sda ? 1 : 0));
                        }
                        bitIdx++;
                        if (bitIdx == 8)
                        {
                            inAckPhase = true;
                            if (state == State.Address)
                            {
                                bool isRead = (shift & 1) != 0;
                                if ((shift & 0xF8) == 0xF0 && TenBitAddressing)
                                {
                                    int upper = (shift >> 1) & 0x03;
                                    bool upperMatches = upper == ((Address >> 8) & 0x03);
                                    if (!isRead && upperMatches)
                                    {
                                        sendAck = true;
                                        state = State.Addr10Low;
                                        tenBitMatched = false;
                                        nextTxAfterAck = false;
                                    }
                                    else if (isRead && tenBitMatched && upperMatches)
                                    {
                                        sendAck = true;
                                        selected = true;
                                        OnStart(true);
                                        state = State.TransmitData;
                                        nextTxAfterAck = true;
                                    }
                                    else
                                    {
                                        sendAck = false;
                                        state = State.Idle;
                                    }
                                }
                                else if (!TenBitAddressing && (shift >> 1) == (Address & 0x7F))
                                {
                                    selected = true;
                                    sendAck = true;
                                    OnStart(isRead);
                                    if (isRead)
                                    {
                                        state = State.TransmitData;
                                        nextTxAfterAck = true;
                                    }
                                    else
                                    {
                                        state = State.ReceiveData;
                                        nextTxAfterAck = false;
                                    }
                                }
                                else
                                {
                                    sendAck = false;
                                    selected = false;
                                    tenBitMatched = false;
                                    state = State.Idle;
                                }
                            }
                            else if (state == State.Addr10Low)
                            {
                                if (shift == (byte)(Address & 0xFF))
                                {
                                    tenBitMatched = true;
                                    selected = true;
                                    sendAck = true;
                                    OnStart(false);
                                    state = State.ReceiveData;
                                    nextTxAfterAck = false;
                                }
                                else
                                {
                                    tenBitMatched = false;
                                    selected = false;
                                    sendAck = false;
                                    state = State.Idle;
                                }
                            }
                            else if (state == State.ReceiveData)
                            {
                                sendAck = OnWriteByte(shift);
                                nextTxAfterAck = false;
                            }
                            else if (state == State.TransmitData)
                            {
                                // End of slave TX 8 bits; slave releases SDA for master ACK/NACK next edge
                            }
                        }
                    }
                    else
                    {
                        // 9th bit rising edge
                        if (state == State.TransmitData && !nextTxAfterAck)
                        {
                            // Master ACK (0) vs NACK (1)
                            bool masterAck = !sda;
                            if (!masterAck)
                            {
                                state = State.Idle;
                                sdaOut.Write(true);
                            }
                        }
                    }
                }
                else if (sclFall)
                {
                    if (inAckPhase && bitIdx == 8)
                    {
                        bitIdx = 9;
                        if (state == State.TransmitData && !nextTxAfterAck)
                        {
                            // Slave just finished driving 8 data bits -> release SDA for master ACK/NACK
                            sdaOut.Write(true);
                        }
                        else
                        {
                            await StretchAsync(ct);
                            sdaOut.Write(!sendAck);
                        }
                    }
                    else if (inAckPhase && bitIdx == 9)
                    {
                        inAckPhase = false;
                        bitIdx = 0;
                        shift = 0;
                        if (state == State.TransmitData)
                        {
                            nextTxAfterAck = false;
                            await StretchAsync(ct);
                            txByte = OnReadByte();
                            sdaOut.Write((txByte & 0x80) != 0);
                        }
                        else
                        {
                            sdaOut.Write(true);
                        }
                    }
                    else if (!inAckPhase && state == State.TransmitData && bitIdx > 0 && bitIdx < 8)
                    {
                        sdaOut.Write(((txByte >> (7 - bitIdx)) & 1) != 0);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>I2C EEPROM/register-file slave memory (<c>cocotbext-i2c</c> <c>I2cMemory</c> parity) with configurable pointer width.</summary>
public sealed class I2cMemory : I2cDevice
{
    readonly int addrWidth;
    int addrBytesRemaining;
    uint currentAddr;

    /// <summary>Creates an I2C EEPROM slave backed by a <see cref="MemoryRegion"/> of <paramref name="size"/> bytes.</summary>
    public I2cMemory(
        IProtocolClock clock,
        IBitPin sclIn,
        IBitPin sclOut,
        IBitPin sdaIn,
        IBitPin sdaOut,
        ushort address,
        int size = 256,
        int addrWidth = 1,
        bool tenBitAddressing = false,
        ulong samplePeriodPs = 0)
        : base(clock, sclIn, sclOut, sdaIn, sdaOut, address, tenBitAddressing, samplePeriodPs)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        if (addrWidth is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(addrWidth), "AddrWidth must be 0, 1, or 2.");
        Memory = new MemoryRegion(size);
        this.addrWidth = addrWidth;
    }

    /// <summary>Backing random-access EEPROM memory region.</summary>
    public MemoryRegion Memory { get; }

    /// <summary>Directly reads <paramref name="length"/> bytes from <see cref="Memory"/> starting at <paramref name="address"/>.</summary>
    public byte[] ReadMem(int address, int length) => Memory.ReadBytes((ulong)address, length);

    /// <summary>Directly writes bytes into <see cref="Memory"/> starting at <paramref name="address"/>.</summary>
    public void WriteMem(int address, ReadOnlySpan<byte> data) => Memory.WriteBytes((ulong)address, data);

    /// <inheritdoc />
    protected override void OnStart(bool isRead)
    {
        if (!isRead)
        {
            addrBytesRemaining = addrWidth;
            currentAddr = addrWidth > 0 ? 0U : currentAddr;
        }
    }

    /// <inheritdoc />
    protected override bool OnWriteByte(byte value)
    {
        if (addrBytesRemaining > 0)
        {
            currentAddr = (currentAddr << 8) | value;
            addrBytesRemaining--;
            return true;
        }
        int offset = (int)(currentAddr % (uint)Memory.Size);
        Memory.Buffer[offset] = value;
        currentAddr = (currentAddr + 1U) % (uint)Memory.Size;
        return true;
    }

    /// <inheritdoc />
    protected override byte OnReadByte()
    {
        int offset = (int)(currentAddr % (uint)Memory.Size);
        byte val = Memory.Buffer[offset];
        currentAddr = (currentAddr + 1U) % (uint)Memory.Size;
        return val;
    }
}

/// <summary>SPI Slave BFM supporting Modes 0..3, MSB/LSB-first bit order, and 4..32-bit word widths.</summary>
public sealed class SpiSlave : IDisposable
{
    readonly SpiBus bus;
    readonly SpiMode mode;
    readonly bool lsbFirst;
    readonly int wordBits;
    readonly Queue<uint> txQueue = new();
    readonly Queue<uint> rxQueue = new();
    readonly List<TaskCompletionSource> rxWaiters = [];
    readonly List<uint[]> completedTransactions = [];
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts an SPI slave listening on <paramref name="bus"/>.</summary>
    public SpiSlave(SpiBus bus, SpiMode mode = SpiMode.Mode0, bool lsbFirst = false, int wordBits = 8)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        if (wordBits is < 4 or > 32) throw new ArgumentOutOfRangeException(nameof(wordBits), "WordBits must be 4..32.");
        this.mode = mode;
        this.lsbFirst = lsbFirst;
        this.wordBits = wordBits;
        this.bus.Miso.Write(false);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Completed CS-framed SPI word sequences observed.</summary>
    public IReadOnlyList<uint[]> CompletedTransactions => completedTransactions;

    /// <summary>Number of received words awaiting dequeue.</summary>
    public int RxCount => rxQueue.Count;

    /// <summary>Optional callback supplying TX response word whenever a word transfer begins (receives previous/default value).</summary>
    public Func<uint>? OnNextTxWord { get; set; }

    /// <summary>Enqueues a TX response word to shift out on MISO.</summary>
    public void EnqueueTxWord(uint word) => txQueue.Enqueue(word);

    /// <summary>Enqueues TX response bytes to shift out sequentially on MISO.</summary>
    public void EnqueueTxBytes(ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i++) txQueue.Enqueue(bytes[i]);
    }

    /// <summary>Attempts to dequeue the next received SPI word without blocking.</summary>
    public bool TryReadWord(out uint word) => rxQueue.TryDequeue(out word);

    /// <summary>Asynchronously waits for and returns the next received SPI word.</summary>
    public async Task<uint> ReadWordAsync(CancellationToken ct = default)
    {
        while (rxQueue.Count == 0)
        {
            ct.ThrowIfCancellationRequested();
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rxWaiters.Add(tcs);
            using var reg = ct.Register(static s => ((TaskCompletionSource)s!).TrySetCanceled(), tcs);
            await tcs.Task;
        }
        return rxQueue.Dequeue();
    }

    bool GetTxBit(uint txWord, int bitIdx)
        => lsbFirst ? ((txWord >> bitIdx) & 1U) != 0 : ((txWord >> (wordBits - 1 - bitIdx)) & 1U) != 0;

    uint SetRxBit(uint acc, int bitIdx, bool bit)
        => bit ? acc | (lsbFirst ? (1U << bitIdx) : (1U << (wordBits - 1 - bitIdx))) : acc;

    uint DequeueTxWord()
    {
        if (txQueue.Count > 0) return txQueue.Dequeue();
        return OnNextTxWord?.Invoke() ?? 0U;
    }

    async Task RunAsync(CancellationToken ct)
    {
        bool cpol = ((int)mode & 2) != 0;
        bool cpha = ((int)mode & 1) != 0;
        try
        {
            bool prevCsN = bus.CsN.Read();
            bool prevSclk = bus.Sclk.Read();
            bool active = false;
            int bitIdx = 0;
            uint rxWord = 0;
            uint txWord = 0;
            List<uint>? frameWords = null;

            bool pendingNextTx = false;

            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                bool csN = bus.CsN.Read();
                bool sclk = bus.Sclk.Read();

                if (prevCsN && !csN)
                {
                    active = true;
                    bitIdx = 0;
                    rxWord = 0;
                    pendingNextTx = false;
                    frameWords = [];
                    txWord = DequeueTxWord();
                    if (!cpha)
                        bus.Miso.Write(GetTxBit(txWord, 0));
                }
                else if (!prevCsN && csN)
                {
                    active = false;
                    pendingNextTx = false;
                    bus.Miso.Write(false);
                    if (frameWords is not null)
                        completedTransactions.Add(frameWords.ToArray());
                    frameWords = null;
                }
                else if (active && sclk != prevSclk)
                {
                    bool leading = cpol ? (prevSclk && !sclk) : (!prevSclk && sclk);
                    bool trailing = !leading;

                    bool doSample = (!cpha && leading) || (cpha && trailing);
                    bool doShift = (!cpha && trailing) || (cpha && leading);

                    if (cpha && doShift)
                        bus.Miso.Write(GetTxBit(txWord, bitIdx));

                    if (doSample)
                    {
                        rxWord = SetRxBit(rxWord, bitIdx, bus.Mosi.Read());
                        bitIdx++;
                        if (bitIdx == wordBits)
                        {
                            rxQueue.Enqueue(rxWord);
                            frameWords?.Add(rxWord);
                            var waiters = rxWaiters.ToArray();
                            rxWaiters.Clear();
                            foreach (var w in waiters) w.TrySetResult();
                            rxWord = 0;
                            bitIdx = 0;
                            txWord = DequeueTxWord();
                            if (!cpha) pendingNextTx = true;
                        }
                    }
                    else if (!cpha && doShift)
                    {
                        if (pendingNextTx)
                        {
                            pendingNextTx = false;
                            bus.Miso.Write(GetTxBit(txWord, 0));
                        }
                        else if (bitIdx > 0 && bitIdx < wordBits)
                        {
                            bus.Miso.Write(GetTxBit(txWord, bitIdx));
                        }
                    }
                }

                prevCsN = csN;
                prevSclk = sclk;
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>QSPI instruction / address / data lane width configuration.</summary>
public enum QspiIoMode
{
    /// <summary>Standard 1-1-1 SPI (cmd 1-bit, addr 1-bit on IO0, data 1-bit on IO0/IO1).</summary>
    Single111 = 0,
    /// <summary>Quad Output Fast Read 1-1-4 (cmd &amp; addr on IO0, read data on IO[3:0]).</summary>
    QuadOut114 = 1,
    /// <summary>Quad I/O Fast Read 1-4-4 (cmd on IO0, addr+mode &amp; data on IO[3:0]).</summary>
    QuadIo144 = 2
}

/// <summary>4-bit Quad-SPI signal bundle supporting tri-state IO[3:0] directionality for RTL and virtual simulation.</summary>
public sealed class QspiBus
{
    /// <summary>Protocol clock pacing QSPI transitions.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Serial clock line.</summary>
    public required IBitPin Sclk { get; init; }
    /// <summary>Active-low chip select.</summary>
    public required IBitPin CsN { get; init; }
    /// <summary>4-bit outgoing data driven onto IO[3:0].</summary>
    public required IWideVectorPin IoOut { get; init; }
    /// <summary>4-bit observed bus voltage sampled on IO[3:0].</summary>
    public required IWideVectorPin IoIn { get; init; }
    /// <summary>Optional 4-bit per-pin output-enable mask (<c>bit k = 1</c> when this endpoint drives IO[k]).</summary>
    public IWideVectorPin? IoOe { get; init; }

    /// <summary>Creates a matched pair of virtual master/slave <see cref="QspiBus"/> instances sharing four 1-bit <see cref="VirtualTriStateNet"/> lines.</summary>
    public static (QspiBus Master, QspiBus Slave, VirtualTriStateNet[] Nets) CreateVirtualPair(VirtualProtocolClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var nets = new VirtualTriStateNet[4];
        var mDrv = new VirtualTriStateDriver[4];
        var sDrv = new VirtualTriStateDriver[4];
        for (int i = 0; i < 4; i++)
        {
            nets[i] = new VirtualTriStateNet(1, clock, BigInteger.One);
            mDrv[i] = nets[i].CreateDriver(false);
            sDrv[i] = nets[i].CreateDriver(false);
        }
        var sclk = new VirtualBitPin(clock);
        var csn = new VirtualBitPin(clock) { Value = true };
        var master = new QspiBus
        {
            Clock = clock,
            Sclk = sclk,
            CsN = csn,
            IoOut = new TriStateGroupPin(mDrv, false),
            IoIn = new TriStateGroupPin(mDrv, true),
            IoOe = new TriStateGroupOePin(mDrv)
        };
        var slave = new QspiBus
        {
            Clock = clock,
            Sclk = sclk,
            CsN = csn,
            IoOut = new TriStateGroupPin(sDrv, false),
            IoIn = new TriStateGroupPin(sDrv, true),
            IoOe = new TriStateGroupOePin(sDrv)
        };
        return (master, slave, nets);
    }

    sealed class TriStateGroupPin(VirtualTriStateDriver[] drivers, bool isRead) : IWideVectorPin
    {
        public int Width => 4;
        public BigInteger ReadBigInt()
        {
            ulong val = 0;
            for (int i = 0; i < 4; i++)
                if (isRead ? drivers[i].Read() : ((drivers[i].LatchValue & 1) != 0))
                    val |= 1UL << i;
            return new BigInteger(val);
        }
        public void WriteBigInt(BigInteger value)
        {
            ulong v = (ulong)(value & 0xF);
            for (int i = 0; i < 4; i++)
                drivers[i].Write(((v >> i) & 1UL) != 0);
        }
    }

    sealed class TriStateGroupOePin(VirtualTriStateDriver[] drivers) : IWideVectorPin
    {
        public int Width => 4;
        public BigInteger ReadBigInt()
        {
            ulong val = 0;
            for (int i = 0; i < 4; i++)
                if (drivers[i].DriveEnabled) val |= 1UL << i;
            return new BigInteger(val);
        }
        public void WriteBigInt(BigInteger value)
        {
            ulong v = (ulong)(value & 0xF);
            for (int i = 0; i < 4; i++)
                drivers[i].DriveEnabled = ((v >> i) & 1UL) != 0;
        }
    }
}

/// <summary>Quad-SPI NOR flash controller master supporting JEDEC ID, status register, single/fast/quad reads, page program, and sector erase.</summary>
public sealed class QspiMaster
{
    readonly QspiBus bus;

    /// <summary>Creates a QSPI master bound to <paramref name="bus"/>.</summary>
    public QspiMaster(QspiBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        bus.Sclk.Write(false);
        bus.CsN.Write(true);
        bus.IoOe?.WriteUInt64(0);
    }

    async Task ShiftOutSingleByteAsync(byte value, CancellationToken ct)
    {
        bus.IoOe?.WriteUInt64(0x1); // Drive IO0 only
        for (int i = 7; i >= 0; i--)
        {
            bus.IoOut.WriteUInt64((ulong)(((value >> i) & 1) | 0b1100));
            bus.Sclk.Write(false);
            await bus.Clock.RisingEdgeAsync(ct);
            bus.Sclk.Write(true);
            await bus.Clock.RisingEdgeAsync(ct);
        }
        bus.Sclk.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
    }

    async Task<byte> ShiftInSingleByteAsync(CancellationToken ct)
    {
        bus.IoOe?.WriteUInt64(0x1); // IO1 input from slave
        bus.IoOut.WriteUInt64(0b1100);
        byte val = 0;
        for (int i = 7; i >= 0; i--)
        {
            bus.Sclk.Write(false);
            await bus.Clock.RisingEdgeAsync(ct);
            bus.Sclk.Write(true);
            await bus.Clock.RisingEdgeAsync(ct);
            if (((bus.IoIn.ReadUInt64() >> 1) & 1UL) != 0)
                val |= (byte)(1 << i);
        }
        bus.Sclk.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
        return val;
    }

    async Task ShiftOutQuadByteAsync(byte value, CancellationToken ct)
    {
        bus.IoOe?.WriteUInt64(0xF);
        for (int shift = 4; shift >= 0; shift -= 4)
        {
            bus.IoOut.WriteUInt64((ulong)((value >> shift) & 0xF));
            bus.Sclk.Write(false);
            await bus.Clock.RisingEdgeAsync(ct);
            bus.Sclk.Write(true);
            await bus.Clock.RisingEdgeAsync(ct);
        }
        bus.Sclk.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
    }

    async Task<byte> ShiftInQuadByteAsync(CancellationToken ct)
    {
        bus.IoOe?.WriteUInt64(0x0); // Hi-Z all 4 IO for slave drive
        byte val = 0;
        for (int shift = 4; shift >= 0; shift -= 4)
        {
            bus.Sclk.Write(false);
            await bus.Clock.RisingEdgeAsync(ct);
            bus.Sclk.Write(true);
            await bus.Clock.RisingEdgeAsync(ct);
            val |= (byte)((bus.IoIn.ReadUInt64() & 0xF) << shift);
        }
        bus.Sclk.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
        return val;
    }

    async Task DummyClocksAsync(int count, CancellationToken ct)
    {
        bus.IoOe?.WriteUInt64(0x0);
        for (int i = 0; i < count; i++)
        {
            bus.Sclk.Write(false);
            await bus.Clock.RisingEdgeAsync(ct);
            bus.Sclk.Write(true);
            await bus.Clock.RisingEdgeAsync(ct);
        }
        bus.Sclk.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
    }

    async Task BeginCsAsync(CancellationToken ct)
    {
        bus.Sclk.Write(false);
        bus.CsN.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
    }

    async Task EndCsAsync(CancellationToken ct)
    {
        bus.Sclk.Write(false);
        bus.IoOe?.WriteUInt64(0x0);
        bus.CsN.Write(true);
        await bus.Clock.RisingEdgeAsync(ct);
    }

    /// <summary>Reads the 3-byte JEDEC manufacturer/device ID (command <c>0x9F</c>).</summary>
    public async Task<byte[]> ReadJedecIdAsync(CancellationToken ct = default)
    {
        await BeginCsAsync(ct);
        try
        {
            await ShiftOutSingleByteAsync(0x9F, ct);
            byte[] id = new byte[3];
            for (int i = 0; i < 3; i++)
                id[i] = await ShiftInSingleByteAsync(ct);
            return id;
        }
        finally { await EndCsAsync(ct); }
    }

    /// <summary>Reads Status Register 1 (command <c>0x05</c>).</summary>
    public async Task<byte> ReadStatusAsync(CancellationToken ct = default)
    {
        await BeginCsAsync(ct);
        try
        {
            await ShiftOutSingleByteAsync(0x05, ct);
            return await ShiftInSingleByteAsync(ct);
        }
        finally { await EndCsAsync(ct); }
    }

    /// <summary>Issues Write Enable (<c>0x06</c>).</summary>
    public async Task WriteEnableAsync(CancellationToken ct = default)
    {
        await BeginCsAsync(ct);
        try { await ShiftOutSingleByteAsync(0x06, ct); }
        finally { await EndCsAsync(ct); }
    }

    /// <summary>Issues Write Disable (<c>0x04</c>).</summary>
    public async Task WriteDisableAsync(CancellationToken ct = default)
    {
        await BeginCsAsync(ct);
        try { await ShiftOutSingleByteAsync(0x04, ct); }
        finally { await EndCsAsync(ct); }
    }

    /// <summary>Reads <paramref name="length"/> bytes from <paramref name="address"/> using the selected <paramref name="mode"/>.</summary>
    public async Task<byte[]> ReadAsync(uint address, int length, QspiIoMode mode = QspiIoMode.Single111, bool fastRead = false, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        byte[] result = new byte[length];
        await BeginCsAsync(ct);
        try
        {
            byte cmd = mode switch
            {
                QspiIoMode.Single111 => fastRead ? (byte)0x0B : (byte)0x03,
                QspiIoMode.QuadOut114 => 0x6B,
                QspiIoMode.QuadIo144 => 0xEB,
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            await ShiftOutSingleByteAsync(cmd, ct);

            if (mode == QspiIoMode.QuadIo144)
            {
                await ShiftOutQuadByteAsync((byte)(address >> 16), ct);
                await ShiftOutQuadByteAsync((byte)(address >> 8), ct);
                await ShiftOutQuadByteAsync((byte)address, ct);
                await ShiftOutQuadByteAsync(0x00, ct); // Mode byte (continuous read off)
                await DummyClocksAsync(4, ct);
                for (int i = 0; i < length; i++) result[i] = await ShiftInQuadByteAsync(ct);
            }
            else if (mode == QspiIoMode.QuadOut114)
            {
                await ShiftOutSingleByteAsync((byte)(address >> 16), ct);
                await ShiftOutSingleByteAsync((byte)(address >> 8), ct);
                await ShiftOutSingleByteAsync((byte)address, ct);
                await DummyClocksAsync(8, ct);
                for (int i = 0; i < length; i++) result[i] = await ShiftInQuadByteAsync(ct);
            }
            else
            {
                await ShiftOutSingleByteAsync((byte)(address >> 16), ct);
                await ShiftOutSingleByteAsync((byte)(address >> 8), ct);
                await ShiftOutSingleByteAsync((byte)address, ct);
                if (fastRead) await DummyClocksAsync(8, ct);
                for (int i = 0; i < length; i++) result[i] = await ShiftInSingleByteAsync(ct);
            }
            return result;
        }
        finally { await EndCsAsync(ct); }
    }

    /// <summary>Executes Page Program (<c>0x02</c> single or <c>0x32</c> quad) at <paramref name="address"/>.</summary>
    public async Task PageProgramAsync(uint address, ReadOnlyMemory<byte> data, bool quad = false, CancellationToken ct = default)
    {
        await BeginCsAsync(ct);
        try
        {
            await ShiftOutSingleByteAsync(quad ? (byte)0x32 : (byte)0x02, ct);
            await ShiftOutSingleByteAsync((byte)(address >> 16), ct);
            await ShiftOutSingleByteAsync((byte)(address >> 8), ct);
            await ShiftOutSingleByteAsync((byte)address, ct);
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data.Span[i];
                if (quad) await ShiftOutQuadByteAsync(b, ct);
                else await ShiftOutSingleByteAsync(b, ct);
            }
        }
        finally { await EndCsAsync(ct); }
    }

    /// <summary>Executes 4 KB Sector Erase (<c>0x20</c>) containing <paramref name="address"/>.</summary>
    public async Task SectorEraseAsync(uint address, CancellationToken ct = default)
    {
        await BeginCsAsync(ct);
        try
        {
            await ShiftOutSingleByteAsync(0x20, ct);
            await ShiftOutSingleByteAsync((byte)(address >> 16), ct);
            await ShiftOutSingleByteAsync((byte)(address >> 8), ct);
            await ShiftOutSingleByteAsync((byte)address, ct);
        }
        finally { await EndCsAsync(ct); }
    }
}

/// <summary>Behavioral JEDEC QSPI NOR Flash slave backed by a <see cref="MemoryRegion"/> supporting 0x9F, 0x05, 0x06/0x04, 0x03, 0x0B, 0x6B, 0xEB, 0x02, 0x32, and 0x20.</summary>
public sealed class QspiFlashSlave : IDisposable
{
    readonly QspiBus bus;
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates a QSPI flash slave initialized to erased <c>0xFF</c> across <paramref name="size"/> bytes.</summary>
    public QspiFlashSlave(QspiBus bus, int size = 64 * 1024, byte[]? jedecId = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        Memory = new MemoryRegion(size);
        Array.Fill(Memory.Buffer, (byte)0xFF);
        JedecId = jedecId is { Length: 3 } ? (byte[])jedecId.Clone() : [0xEF, 0x40, 0x18];
        this.bus.IoOe?.WriteUInt64(0);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Backing NOR flash storage (erased bits = 1 / <c>0xFF</c>).</summary>
    public MemoryRegion Memory { get; }

    /// <summary>3-byte JEDEC manufacturer/device ID returned for opcode <c>0x9F</c>.</summary>
    public byte[] JedecId { get; }

    /// <summary>Current Write Enable Latch (WEL) bit state.</summary>
    public bool WriteEnabled { get; private set; }

    enum Phase { WaitCommand, CollectAddr, CollectModeByte, DummyClocks, StreamOut, StreamIn }

    async Task RunAsync(CancellationToken ct)
    {
        try
        {
            bool prevCsN = bus.CsN.Read();
            bool prevSclk = bus.Sclk.Read();
            Phase phase = Phase.WaitCommand;
            byte cmd = 0;
            uint addr = 0;
            int addrBytesExpected = 0;
            int dummyRemaining = 0;
            bool quadAddr = false;
            bool quadData = false;
            bool needWel = false;
            bool isErase = false;
            int bitPos = 0;
            byte shift = 0;
            byte outByte = 0xFF;
            int respIdx = 0;
            int pageMask = 0xFF;
            uint pageBase = 0;
            uint pageOffset = 0;

            void LoadNextOutByte()
            {
                if (cmd == 0x9F) outByte = JedecId[respIdx++ % JedecId.Length];
                else if (cmd == 0x05) outByte = (byte)(WriteEnabled ? 0x02 : 0x00);
                else outByte = Memory.Buffer[addr++ % (uint)Memory.Size];
            }

            void DriveOutPhase(bool isQuad, byte value, int step)
            {
                if (isQuad)
                {
                    bus.IoOe?.WriteUInt64(0xF);
                    bus.IoOut.WriteUInt64((ulong)((value >> (step == 0 ? 4 : 0)) & 0xF));
                }
                else
                {
                    bus.IoOe?.WriteUInt64(0x2); // IO1 = MISO
                    bus.IoOut.WriteUInt64((ulong)(((value >> (7 - step)) & 1) << 1));
                }
            }

            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                bool csN = bus.CsN.Read();
                bool sclk = bus.Sclk.Read();

                if (prevCsN && !csN)
                {
                    phase = Phase.WaitCommand;
                    cmd = 0;
                    addr = 0;
                    bitPos = 0;
                    shift = 0;
                    respIdx = 0;
                    quadAddr = false;
                    quadData = false;
                    needWel = false;
                    isErase = false;
                    bus.IoOe?.WriteUInt64(0);
                }
                else if (!prevCsN && csN)
                {
                    if (phase == Phase.StreamIn && isErase && WriteEnabled)
                    {
                        uint sectorStart = addr & ~0xFFFU;
                        for (uint i = 0; i < 4096 && sectorStart + i < Memory.Size; i++)
                            Memory.Buffer[(int)(sectorStart + i)] = 0xFF;
                        WriteEnabled = false;
                    }
                    else if (phase == Phase.StreamIn && needWel)
                    {
                        WriteEnabled = false;
                    }
                    bus.IoOe?.WriteUInt64(0);
                    phase = Phase.WaitCommand;
                }
                else if (!csN && sclk != prevSclk)
                {
                    bool sclkRise = !prevSclk && sclk;
                    bool sclkFall = prevSclk && !sclk;

                    if (sclkRise)
                    {
                        ulong io = bus.IoIn.ReadUInt64();
                        switch (phase)
                        {
                            case Phase.WaitCommand:
                                shift = (byte)((shift << 1) | (int)(io & 1));
                                bitPos++;
                                if (bitPos == 8)
                                {
                                    cmd = shift;
                                    bitPos = 0;
                                    shift = 0;
                                    switch (cmd)
                                    {
                                        case 0x06: WriteEnabled = true; break;
                                        case 0x04: WriteEnabled = false; break;
                                        case 0x9F:
                                        case 0x05:
                                            quadData = false;
                                            phase = Phase.StreamOut;
                                            break;
                                        case 0x03:
                                            addrBytesExpected = 3; quadAddr = false; quadData = false; dummyRemaining = 0;
                                            phase = Phase.CollectAddr; break;
                                        case 0x0B:
                                            addrBytesExpected = 3; quadAddr = false; quadData = false; dummyRemaining = 8;
                                            phase = Phase.CollectAddr; break;
                                        case 0x6B:
                                            addrBytesExpected = 3; quadAddr = false; quadData = true; dummyRemaining = 8;
                                            phase = Phase.CollectAddr; break;
                                        case 0xEB:
                                            addrBytesExpected = 3; quadAddr = true; quadData = true; dummyRemaining = 4;
                                            phase = Phase.CollectAddr; break;
                                        case 0x02:
                                            addrBytesExpected = 3; quadAddr = false; quadData = false; needWel = true;
                                            phase = Phase.CollectAddr; break;
                                        case 0x32:
                                            addrBytesExpected = 3; quadAddr = false; quadData = true; needWel = true;
                                            phase = Phase.CollectAddr; break;
                                        case 0x20:
                                            addrBytesExpected = 3; quadAddr = false; isErase = true; needWel = true;
                                            phase = Phase.CollectAddr; break;
                                    }
                                }
                                break;

                            case Phase.CollectAddr:
                                if (quadAddr)
                                {
                                    addr = (addr << 4) | (uint)(io & 0xF);
                                    bitPos += 4;
                                }
                                else
                                {
                                    addr = (addr << 1) | (uint)(io & 1);
                                    bitPos++;
                                }
                                if (bitPos == addrBytesExpected * 8)
                                {
                                    bitPos = 0;
                                    pageBase = addr & ~(uint)pageMask;
                                    pageOffset = addr & (uint)pageMask;
                                    if (cmd == 0xEB) phase = Phase.CollectModeByte;
                                    else if (dummyRemaining > 0) phase = Phase.DummyClocks;
                                    else if (needWel) phase = Phase.StreamIn;
                                    else phase = Phase.StreamOut;
                                }
                                break;

                            case Phase.CollectModeByte:
                                bitPos += quadAddr ? 4 : 1;
                                if (bitPos == 8)
                                {
                                    bitPos = 0;
                                    phase = dummyRemaining > 0 ? Phase.DummyClocks : Phase.StreamOut;
                                }
                                break;

                            case Phase.DummyClocks:
                                dummyRemaining--;
                                if (dummyRemaining == 0)
                                    phase = Phase.StreamOut;
                                break;

                            case Phase.StreamOut:
                                bitPos += quadData ? 4 : 1;
                                if (bitPos >= 8) bitPos = 0;
                                break;

                            case Phase.StreamIn:
                                if (quadData)
                                {
                                    shift = (byte)((shift << 4) | (int)(io & 0xF));
                                    bitPos += 4;
                                }
                                else
                                {
                                    shift = (byte)((shift << 1) | (int)(io & 1));
                                    bitPos++;
                                }
                                if (bitPos == 8)
                                {
                                    if (WriteEnabled && !isErase)
                                    {
                                        uint dst = (pageBase + pageOffset) % (uint)Memory.Size;
                                        Memory.Buffer[(int)dst] &= shift;
                                        pageOffset = (pageOffset + 1U) & (uint)pageMask;
                                    }
                                    shift = 0;
                                    bitPos = 0;
                                }
                                break;
                        }
                    }
                    else if (sclkFall)
                    {
                        if (phase == Phase.StreamOut)
                        {
                            if (bitPos == 0) LoadNextOutByte();
                            DriveOutPhase(quadData, outByte, quadData ? (bitPos / 4) : bitPos);
                        }
                        else
                        {
                            bus.IoOe?.WriteUInt64(0);
                        }
                    }
                }

                prevCsN = csN;
                prevSclk = sclk;
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}
