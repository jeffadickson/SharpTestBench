namespace SharpTestBench.Protocols;

/// <summary>SPI clock polarity and phase mode (Modes 0..3).</summary>
public enum SpiMode
{
    /// <summary>CPOL=0, CPHA=0: clock idles low, sample on rising edge.</summary>
    Mode0 = 0,
    /// <summary>CPOL=0, CPHA=1: clock idles low, sample on falling edge.</summary>
    Mode1 = 1,
    /// <summary>CPOL=1, CPHA=0: clock idles high, sample on falling edge.</summary>
    Mode2 = 2,
    /// <summary>CPOL=1, CPHA=1: clock idles high, sample on rising edge.</summary>
    Mode3 = 3
}

/// <summary>Pin bundle for a 4-wire SPI bus.</summary>
public sealed class SpiBus
{
    /// <summary>Reference timing clock pacing SPI bit ticks.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>SPI serial clock driven by master.</summary>
    public required IBitPin Sclk { get; init; }
    /// <summary>Active-low chip select driven by master.</summary>
    public required IBitPin CsN { get; init; }
    /// <summary>Master-out slave-in data pin.</summary>
    public required IBitPin Mosi { get; init; }
    /// <summary>Master-in slave-out data pin.</summary>
    public required IBitPin Miso { get; init; }
}

/// <summary>Configurable SPI master BFM supporting Modes 0..3 and MSB/LSB-first byte transfers.</summary>
public sealed class SpiMaster
{
    readonly SpiBus bus;
    readonly SpiMode mode;
    readonly bool lsbFirst;

    /// <summary>Creates an SPI master bound to <paramref name="bus"/>.</summary>
    public SpiMaster(SpiBus bus, SpiMode mode = SpiMode.Mode0, bool lsbFirst = false)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.mode = mode;
        this.lsbFirst = lsbFirst;
        bool cpol = mode is SpiMode.Mode2 or SpiMode.Mode3;
        bus.Sclk.Write(cpol);
        bus.CsN.Write(true);
        bus.Mosi.Write(false);
    }

    /// <summary>Executes a full-duplex SPI byte frame transfer while asserting <c>CsN</c> low.</summary>
    public async Task<byte[]> TransferAsync(ReadOnlyMemory<byte> txBytes, CancellationToken ct = default)
    {
        bool cpol = mode is SpiMode.Mode2 or SpiMode.Mode3;
        bool cpha = mode is SpiMode.Mode1 or SpiMode.Mode3;
        var rx = new byte[txBytes.Length];

        bus.Sclk.Write(cpol);
        bus.CsN.Write(false);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);

        try
        {
            for (int b = 0; b < txBytes.Length; b++)
            {
                byte tx = txBytes.Span[b];
                byte acc = 0;
                for (int i = 0; i < 8; i++)
                {
                    int bitPos = lsbFirst ? i : (7 - i);
                    bool outBit = ((tx >> bitPos) & 1) != 0;

                    if (!cpha)
                    {
                        bus.Mosi.Write(outBit);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                        bus.Sclk.Write(!cpol);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                        if (bus.Miso.Read()) acc |= (byte)(1 << bitPos);
                        bus.Sclk.Write(cpol);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                    }
                    else
                    {
                        bus.Sclk.Write(!cpol);
                        bus.Mosi.Write(outBit);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                        bus.Sclk.Write(cpol);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                        if (bus.Miso.Read()) acc |= (byte)(1 << bitPos);
                    }
                }
                rx[b] = acc;
            }
            return rx;
        }
        finally
        {
            bus.Sclk.Write(cpol);
            bus.CsN.Write(true);
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        }
    }
}

/// <summary>UART parity bit configuration.</summary>
public enum UartParity
{
    /// <summary>No parity bit.</summary>
    None = 0,
    /// <summary>Even parity (total 1-bits including parity is even).</summary>
    Even = 1,
    /// <summary>Odd parity (total 1-bits including parity is odd).</summary>
    Odd = 2
}

/// <summary>UART serial transceiver framing configurable 5..9-bit data, parity, and stop bits over a 1-bit TX/RX pin pair.</summary>
public sealed class UartTransceiver
{
    readonly IProtocolClock clock;
    readonly IBitPin tx;
    readonly IBitPin rx;
    readonly int ticksPerBit;
    readonly int dataBits;
    readonly UartParity parity;
    readonly int stopBits;

    /// <summary>Creates an 8N1 UART transceiver operating at <paramref name="ticksPerBit"/> clock edges per baud bit.</summary>
    public UartTransceiver(IProtocolClock clock, IBitPin tx, IBitPin rx, int ticksPerBit = 4)
        : this(clock, tx, rx, ticksPerBit, 8, UartParity.None, 1) { }

    /// <summary>Creates a configurable UART transceiver specifying data width, parity, and stop bit count.</summary>
    public UartTransceiver(
        IProtocolClock clock,
        IBitPin tx,
        IBitPin rx,
        int ticksPerBit,
        int dataBits,
        UartParity parity = UartParity.None,
        int stopBits = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ticksPerBit, 1);
        if (dataBits is < 5 or > 9) throw new ArgumentOutOfRangeException(nameof(dataBits), "UART data bits must be 5..9.");
        if (stopBits is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(stopBits), "UART stop bits must be 1 or 2.");
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.tx = tx ?? throw new ArgumentNullException(nameof(tx));
        this.rx = rx ?? throw new ArgumentNullException(nameof(rx));
        this.ticksPerBit = ticksPerBit;
        this.dataBits = dataBits;
        this.parity = parity;
        this.stopBits = stopBits;
        this.tx.Write(true); // UART idle high
    }

    /// <summary>Transmits a single UART byte using the configured framing (default 8N1).</summary>
    public Task SendByteAsync(byte value, CancellationToken ct = default) => SendWordAsync(value, ct);

    /// <summary>Transmits a 5..9-bit UART word (1 start bit low, <c>dataBits</c> LSB-first, optional parity, and <c>stopBits</c> stop bits high).</summary>
    public async Task SendWordAsync(int value, CancellationToken ct = default)
    {
        int mask = (1 << dataBits) - 1;
        int word = value & mask;

        // Start bit (0)
        await DriveBitAsync(false, ct);

        int ones = 0;
        for (int i = 0; i < dataBits; i++)
        {
            bool b = ((word >> i) & 1) != 0;
            if (b) ones++;
            await DriveBitAsync(b, ct);
        }

        if (parity != UartParity.None)
        {
            bool parityBit = parity == UartParity.Even ? (ones & 1) != 0 : (ones & 1) == 0;
            await DriveBitAsync(parityBit, ct);
        }

        for (int s = 0; s < stopBits; s++)
            await DriveBitAsync(true, ct);
    }

    /// <summary>Drives a UART break condition (line held low for <paramref name="bitPeriods"/> bit intervals, then returned high).</summary>
    public async Task SendBreakAsync(int bitPeriods = 12, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bitPeriods, 1);
        for (int i = 0; i < bitPeriods; i++)
            await DriveBitAsync(false, ct);
        await DriveBitAsync(true, ct);
    }

    /// <summary>Receives a single UART byte, sampling near mid-bit and verifying parity and stop bits.</summary>
    public async Task<byte> ReceiveByteAsync(CancellationToken ct = default)
        => (byte)(await ReceiveWordAsync(ct) & 0xFF);

    /// <summary>Receives a single configured 5..9-bit UART word, sampling near mid-bit and validating parity and stop bits.</summary>
    public async Task<int> ReceiveWordAsync(CancellationToken ct = default)
    {
        // Wait for start bit (low)
        while (true)
        {
            await clock.RisingEdgeAsync(ct);
            if (!rx.Read()) break;
        }

        // Advance to mid-bit of start bit, then step 1 bit per sample
        int half = ticksPerBit / 2;
        for (int i = 0; i < half; i++)
            await clock.RisingEdgeAsync(ct);

        int result = 0;
        int ones = 0;
        for (int bit = 0; bit < dataBits; bit++)
        {
            for (int t = 0; t < ticksPerBit; t++)
                await clock.RisingEdgeAsync(ct);
            if (rx.Read())
            {
                result |= 1 << bit;
                ones++;
            }
        }

        if (parity != UartParity.None)
        {
            for (int t = 0; t < ticksPerBit; t++)
                await clock.RisingEdgeAsync(ct);
            bool sampledParity = rx.Read();
            bool expectedParity = parity == UartParity.Even ? (ones & 1) != 0 : (ones & 1) == 0;
            if (sampledParity != expectedParity)
                throw new InvalidDataException("UART parity error.");
        }

        for (int s = 0; s < stopBits; s++)
        {
            for (int t = 0; t < ticksPerBit; t++)
                await clock.RisingEdgeAsync(ct);
            if (!rx.Read())
                throw new InvalidDataException("UART framing error: missing high stop bit.");
        }
        return result;
    }

    async Task DriveBitAsync(bool level, CancellationToken ct)
    {
        tx.Write(level);
        for (int i = 0; i < ticksPerBit; i++)
            await clock.RisingEdgeAsync(ct);
    }
}

/// <summary>Pin bundle for a 2-wire open-drain I2C bus supporting optional observed SCL clock stretching.</summary>
public sealed class I2cBus
{
    /// <summary>Reference timing clock pacing I2C quarter-bit phases.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>I2C serial clock line driven by master (open-drain high=true).</summary>
    public required IBitPin Scl { get; init; }
    /// <summary>Optional observed I2C serial clock line (for slave clock stretching).</summary>
    public IBitPin? SclIn { get; init; }
    /// <summary>I2C serial data line driven by master (open-drain high=true).</summary>
    public required IBitPin SdaOut { get; init; }
    /// <summary>Observed I2C serial data line (wired-AND of master and slave).</summary>
    public required IBitPin SdaIn { get; init; }
}

/// <summary>I2C master BFM implementing 7-bit/10-bit addressing, START/repeated-START/STOP, read/write/combined transfers, ACK/NACK, and SCL clock stretching.</summary>
public sealed class I2cMaster
{
    readonly I2cBus bus;
    readonly ulong quarterPeriodPs;

    /// <summary>Creates a cycle-paced I2C master bound to <paramref name="bus"/>.</summary>
    public I2cMaster(I2cBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        bus.Scl.Write(true);
        bus.SdaOut.Write(true);
    }

    /// <summary>Creates a simulation-time-paced I2C master operating at <paramref name="speedHz"/> SCL frequency.</summary>
    public I2cMaster(I2cBus bus, double speedHz)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(speedHz);
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        quarterPeriodPs = (ulong)Math.Max(1.0, Math.Round(1_000_000_000_000.0 / (speedHz * 4.0)));
        bus.Scl.Write(true);
        bus.SdaOut.Write(true);
    }

    Task WaitPhaseAsync(CancellationToken ct)
        => quarterPeriodPs > 0 ? bus.Clock.DelayPsAsync(quarterPeriodPs, ct) : bus.Clock.RisingEdgeAsync(ct);

    async Task RaiseSclAsync(CancellationToken ct)
    {
        bus.Scl.Write(true);
        await WaitPhaseAsync(ct);
        if (bus.SclIn is not null)
        {
            while (!bus.SclIn.Read())
                await WaitPhaseAsync(ct);
        }
    }

    /// <summary>Issues an I2C START or repeated-START condition (SDA falling while SCL high).</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        bus.SdaOut.Write(true);
        await RaiseSclAsync(ct);
        bus.SdaOut.Write(false);
        await WaitPhaseAsync(ct);
        bus.Scl.Write(false);
        await WaitPhaseAsync(ct);
    }

    /// <summary>Issues an I2C STOP condition (SDA rising while SCL high).</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        bus.SdaOut.Write(false);
        bus.Scl.Write(false);
        await WaitPhaseAsync(ct);
        await RaiseSclAsync(ct);
        bus.SdaOut.Write(true);
        await WaitPhaseAsync(ct);
    }

    /// <summary>Transmits one MSB-first byte and returns true when the target pulls SDA low (ACK).</summary>
    public async Task<bool> WriteByteAsync(byte value, CancellationToken ct = default)
    {
        for (int i = 7; i >= 0; i--)
        {
            bus.SdaOut.Write(((value >> i) & 1) != 0);
            await WaitPhaseAsync(ct);
            await RaiseSclAsync(ct);
            bus.Scl.Write(false);
            await WaitPhaseAsync(ct);
        }

        // Release SDA for slave ACK bit
        bus.SdaOut.Write(true);
        await WaitPhaseAsync(ct);
        await RaiseSclAsync(ct);
        bool ack = !bus.SdaIn.Read();
        bus.Scl.Write(false);
        await WaitPhaseAsync(ct);
        return ack;
    }

    /// <summary>Receives one MSB-first byte and drives master ACK (<paramref name="ack"/>=<see langword="true"/>) or NACK (<see langword="false"/>).</summary>
    public async Task<byte> ReadByteAsync(bool ack = true, CancellationToken ct = default)
    {
        byte result = 0;
        for (int i = 7; i >= 0; i--)
        {
            bus.SdaOut.Write(true);
            await WaitPhaseAsync(ct);
            await RaiseSclAsync(ct);
            if (bus.SdaIn.Read())
                result |= (byte)(1 << i);
            bus.Scl.Write(false);
            await WaitPhaseAsync(ct);
        }

        // Master drives ACK (low) or NACK (high)
        bus.SdaOut.Write(!ack);
        await WaitPhaseAsync(ct);
        await RaiseSclAsync(ct);
        bus.Scl.Write(false);
        await WaitPhaseAsync(ct);
        bus.SdaOut.Write(true);
        return result;
    }

    /// <summary>Performs a complete 7-bit addressed I2C write transaction; returns false on NACK.</summary>
    public async Task<bool> WriteTransactionAsync(byte address7Bit, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        if (address7Bit > 0x7F) throw new ArgumentOutOfRangeException(nameof(address7Bit));
        await StartAsync(ct);
        try
        {
            if (!await WriteByteAsync((byte)(address7Bit << 1), ct))
                return false;
            for (int i = 0; i < payload.Length; i++)
            {
                if (!await WriteByteAsync(payload.Span[i], ct))
                    return false;
            }
            return true;
        }
        finally
        {
            await StopAsync(ct);
        }
    }

    /// <summary>Performs a complete 7-bit addressed I2C read transaction, returning the received bytes (throws <see cref="IOException"/> on address NACK).</summary>
    public async Task<byte[]> ReadTransactionAsync(byte address7Bit, int length, CancellationToken ct = default)
    {
        if (address7Bit > 0x7F) throw new ArgumentOutOfRangeException(nameof(address7Bit));
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        byte[] result = new byte[length];
        await StartAsync(ct);
        try
        {
            if (!await WriteByteAsync((byte)((address7Bit << 1) | 1), ct))
                throw new IOException($"I2C address 0x{address7Bit:X2} NACKed on read.");
            for (int i = 0; i < length; i++)
                result[i] = await ReadByteAsync(ack: i + 1 < length, ct);
            return result;
        }
        finally
        {
            await StopAsync(ct);
        }
    }

    /// <summary>Performs a combined write-then-repeated-START-read transaction on a 7-bit target (typically register pointer write followed by read).</summary>
    public async Task<byte[]> WriteReadTransactionAsync(
        byte address7Bit,
        ReadOnlyMemory<byte> writePayload,
        int readLength,
        CancellationToken ct = default)
    {
        if (address7Bit > 0x7F) throw new ArgumentOutOfRangeException(nameof(address7Bit));
        ArgumentOutOfRangeException.ThrowIfNegative(readLength);
        await StartAsync(ct);
        try
        {
            if (!await WriteByteAsync((byte)(address7Bit << 1), ct))
                throw new IOException($"I2C address 0x{address7Bit:X2} NACKed on write phase.");
            for (int i = 0; i < writePayload.Length; i++)
            {
                if (!await WriteByteAsync(writePayload.Span[i], ct))
                    throw new IOException($"I2C write byte {i} NACKed.");
            }
            if (readLength == 0) return [];

            // Repeated START
            await StartAsync(ct);
            if (!await WriteByteAsync((byte)((address7Bit << 1) | 1), ct))
                throw new IOException($"I2C address 0x{address7Bit:X2} NACKed on repeated-START read.");
            byte[] result = new byte[readLength];
            for (int i = 0; i < readLength; i++)
                result[i] = await ReadByteAsync(ack: i + 1 < readLength, ct);
            return result;
        }
        finally
        {
            await StopAsync(ct);
        }
    }

    /// <summary>Performs a complete 10-bit addressed I2C write transaction; returns false on NACK.</summary>
    public async Task<bool> WriteTransaction10BitAsync(ushort address10Bit, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        if (address10Bit > 0x3FF) throw new ArgumentOutOfRangeException(nameof(address10Bit));
        byte hdr1 = (byte)(0xF0 | ((address10Bit >> 8) << 1));
        byte hdr2 = (byte)(address10Bit & 0xFF);
        await StartAsync(ct);
        try
        {
            if (!await WriteByteAsync(hdr1, ct)) return false;
            if (!await WriteByteAsync(hdr2, ct)) return false;
            for (int i = 0; i < payload.Length; i++)
            {
                if (!await WriteByteAsync(payload.Span[i], ct)) return false;
            }
            return true;
        }
        finally
        {
            await StopAsync(ct);
        }
    }

    /// <summary>Performs a complete 10-bit addressed I2C read transaction (10-bit write header + repeated START + 10-bit read header).</summary>
    public async Task<byte[]> ReadTransaction10BitAsync(ushort address10Bit, int length, CancellationToken ct = default)
    {
        if (address10Bit > 0x3FF) throw new ArgumentOutOfRangeException(nameof(address10Bit));
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        byte hdrWrite1 = (byte)(0xF0 | ((address10Bit >> 8) << 1));
        byte hdrWrite2 = (byte)(address10Bit & 0xFF);
        byte hdrRead1 = (byte)(hdrWrite1 | 1);
        await StartAsync(ct);
        try
        {
            if (!await WriteByteAsync(hdrWrite1, ct) || !await WriteByteAsync(hdrWrite2, ct))
                throw new IOException($"I2C 10-bit address 0x{address10Bit:X3} NACKed on write header.");
            await StartAsync(ct);
            if (!await WriteByteAsync(hdrRead1, ct))
                throw new IOException($"I2C 10-bit address 0x{address10Bit:X3} NACKed on read header.");
            byte[] result = new byte[length];
            for (int i = 0; i < length; i++)
                result[i] = await ReadByteAsync(ack: i + 1 < length, ct);
            return result;
        }
        finally
        {
            await StopAsync(ct);
        }
    }
}
