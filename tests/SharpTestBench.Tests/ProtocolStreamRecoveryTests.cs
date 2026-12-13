using SharpTestBench.Protocols;
using SharpTestBench.Protocols.Ethernet;
using Xunit;

namespace SharpTestBench.Tests;

/// <summary>Exercise ownership changes at clock edges without wall-clock waits.</summary>
public sealed class ProtocolStreamRecoveryTests
{
    static AxiStreamBus Bus(VirtualProtocolClock clock, VirtualBitPin? reset = null) => new()
    {
        Clock = clock, TData = new VirtualWidePin(8, clock), TValid = new VirtualBitPin(clock),
        TReady = new VirtualBitPin(clock), TLast = new VirtualBitPin(clock),
        Reset = reset, ResetActiveHigh = true
    };

    static void Tick(VirtualProtocolClock clock, int count)
    {
        for (int i = 0; i < count; i++) clock.Tick();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearPreservesOfferedFrame(bool replace)
    {
        var rng = new Random(20261212);
        for (int trial = 0; trial < 64; trial++)
        {
            var clock = new VirtualProtocolClock();
            var bus = Bus(clock);
            bool hold = true;
            using var source = new AxiStreamSource(bus);
            using var sink = new AxiStreamSink(bus, PauseGenerator.FromFunc(_ => hold));
            sink.Start();
            byte[] payload = new byte[rng.Next(1, 17)];
            rng.NextBytes(payload);
            source.SendNowait(payload);
            var dropped = new TaskCompletionSource<AxiStreamFrame>();
            source.SendNowait(new AxiStreamFrame(new byte[] { 99 }) { TxComplete = dropped });
            Tick(clock, rng.Next(2, 12));
            Assert.True(bus.TValid.Read());
            source.Clear();
            var sent = new TaskCompletionSource<AxiStreamFrame>();
            if (replace) source.SendNowait(new AxiStreamFrame(new byte[] { 42 }) { TxComplete = sent });
            hold = false;
            Tick(clock, 24);
            Assert.True(source.Idle);
            Assert.False(bus.TValid.Read());
            Assert.Equal(payload, sink.RecvNowait()!.Data);
            if (replace) Assert.Equal(new byte[] { 42 }, sink.RecvNowait()!.Data);
            Assert.Equal(replace, sent.Task.IsCompletedSuccessfully);
            Assert.True(dropped.Task.IsCanceled);
            Assert.True(sink.Empty);
            Assert.Equal(0, source.QueueOccupancyBytes);
            Assert.Equal(0, source.QueueOccupancyFrames);
        }
    }

    [Fact]
    public void ResetAtHandshakeAbortsOnlyStartedFrame()
    {
        var clock = new VirtualProtocolClock();
        var reset = new VirtualBitPin(clock);
        var bus = Bus(clock, reset);
        using var source = new AxiStreamSource(bus);
        using var sink = new AxiStreamSink(bus);
        sink.Start();
        var interrupted = new TaskCompletionSource<AxiStreamFrame>();
        source.SendNowait(new AxiStreamFrame(new byte[] { 1, 2 }) { TxComplete = interrupted });
        source.SendNowait(new byte[] { 3 });
        Tick(clock, 2);
        Assert.True(bus.TValid.Read() && bus.TReady!.Read() && bus.TLast!.Read());
        reset.Write(true);
        clock.Tick();
        Assert.True(interrupted.Task.IsCanceled);
        Assert.True(sink.Empty);
        reset.Write(false);
        Tick(clock, 6);
        Assert.Equal(new byte[] { 3 }, sink.ReadNowait());
    }

    [Fact]
    public void CanceledOperationsPreserveData()
    {
        var clock = new VirtualProtocolClock();
        var bus = Bus(clock);
        using var source = new AxiStreamSource(bus);
        using var sink = new AxiStreamSink(bus);
        sink.Start();
        var stopped = new CancellationToken(true);
        Assert.True(source.SendAsync(new byte[] { 99 }, stopped).IsCanceled);
        source.SendNowait(new byte[] { 1, 2 });
        Tick(clock, 6);
        Assert.True(sink.RecvAsync(ct: stopped).IsCanceled);
        Assert.True(sink.ReadAsync(1, stopped).IsCanceled);
        Assert.Equal(1, sink.Count);
        using var stop = new CancellationTokenSource();
        var read = sink.ReadAsync(3, stop.Token);
        stop.Cancel();
        Assert.True(read.IsCanceled);
        source.SendNowait(new byte[] { 3 });
        Tick(clock, 6);
        Assert.Equal(new byte[] { 1, 2, 3 }, sink.ReadNowait());
    }

    [Fact]
    public void DisposalReleasesBlockedOperations()
    {
        var clock = new VirtualProtocolClock();
        using var source = new AxiStreamSource(Bus(clock)) { QueueOccupancyLimitFrames = 1 };
        using var sink = new AxiStreamSink(Bus(clock));
        var tx = new TaskCompletionSource<AxiStreamFrame>();
        source.SendNowait(new AxiStreamFrame(new byte[] { 1 }) { TxComplete = tx });
        Task[] pending = [tx.Task, source.SendAsync(new byte[] { 2 }, Xunit.TestContext.Current.CancellationToken), source.WaitIdleAsync(Xunit.TestContext.Current.CancellationToken), sink.RecvAsync(ct: Xunit.TestContext.Current.CancellationToken)];
        Tick(clock, 2);
        source.Dispose();
        sink.Dispose();
        Assert.All(pending, task => Assert.True(task.IsCanceled));
        Assert.Throws<ObjectDisposedException>(() => source.SendNowait(new byte[] { 3 }));
    }

    [Theory]
    [InlineData("MII")]
    [InlineData("GMII")]
    [InlineData("DDR")]
    [InlineData("SDR")]
    public async Task EthernetResetDropsTailAndTimestamp(string mode)
    {
        var clock = new VirtualProtocolClock();
        var reset = new VirtualBitPin(clock);
        var data = new VirtualWidePin(mode == "GMII" ? 8 : 4, clock);
        var valid = new VirtualBitPin(clock);
        using var m = new MiiSource(data, valid, clock, reset: reset);
        using var g = new GmiiSource(data, valid, clock, reset: reset);
        using var r = new RgmiiSource(data, valid, clock, reset, mode == "DDR");
        using var ms = new MiiSink(data, valid, clock, reset: reset);
        using var gs = new GmiiSink(data, valid, clock, reset: reset);
        using var rs = new RgmiiSink(data, valid, clock, reset, mode == "DDR");
        Action<GmiiFrame> send = mode switch { "MII" => m.SendNowait, "GMII" => g.SendNowait, _ => r.SendNowait };
        Func<CancellationToken, Task<GmiiFrame>> receive = mode switch
        {
            "MII" => ms.RecvAsync, "GMII" => gs.RecvAsync, _ => rs.RecvAsync
        };
        var first = GmiiFrame.FromPayload(new byte[60]);
        first.TxComplete = new();
        var next = GmiiFrame.FromPayload(new byte[80]);
        var pending = receive(Xunit.TestContext.Current.CancellationToken);
        send(first);
        send(next);
        // Alternate both edges for DDR and interrupt between the two nibbles.
        void Advance(int edges)
        {
            if (mode != "DDR") Tick(clock, edges);
            else for (int i = 0; i < edges; i++) clock.TickHalfCycle();
        }
        Advance(mode == "DDR" ? 41 : 25);
        Assert.True(valid.Read());
        reset.Write(true);
        Advance(3);
        Assert.False(valid.Read());
        Assert.True(first.TxComplete.Task.IsCanceled);
        Assert.False(pending.IsCompleted);
        reset.Write(false);
        Advance(250);
        Assert.True(pending.IsCompletedSuccessfully);
        var received = await pending;
        Assert.Equal(next.Data, received.Data);
        Assert.InRange(received.SimTimeSfd, received.SimTimeStart, received.SimTimeEnd);
        send(first);
        Advance(200);
        Assert.True(receive(new CancellationToken(true)).IsCanceled);
        Assert.True(receive(Xunit.TestContext.Current.CancellationToken).IsCompletedSuccessfully);
        var blocked = receive(Xunit.TestContext.Current.CancellationToken);
        ms.Dispose();
        gs.Dispose();
        rs.Dispose();
        Assert.True(blocked.IsCanceled);
    }

    [Fact]
    public void XgmiiResetAndDisposalSettleCompletions()
    {
        var clock = new VirtualProtocolClock();
        var reset = new VirtualBitPin(clock);
        var data = new VirtualWidePin(64, clock);
        IWideVectorPin ctrl = new VirtualWidePin(8, clock);
        using var source = new XgmiiSource(data, ctrl, clock, reset: reset);
        using var sink = new XgmiiSink(data, ctrl, clock, reset: reset);
        sink.Start();
        var frame = XgmiiFrame.FromPayload(new byte[60]);
        frame.TxComplete = new();
        source.SendNowait(frame);
        var idle = source.WaitIdleAsync(Xunit.TestContext.Current.CancellationToken);
        Tick(clock, 4);
        reset.Write(true);
        Tick(clock, 2);
        Assert.True(frame.TxComplete.Task.IsCanceled);
        Assert.True(idle.IsCompletedSuccessfully);
        Assert.Equal(255UL, ctrl.ReadUInt64());
        reset.Write(false);
        var next = XgmiiFrame.FromPayload(new byte[80]);
        source.SendNowait(next);
        Tick(clock, 32);
        Assert.True(sink.RecvAsync(new CancellationToken(true)).IsCanceled);
        Assert.Equal(next.Data, sink.RecvNowait()!.Data);
        var blocked = sink.RecvAsync(ct: Xunit.TestContext.Current.CancellationToken);
        next.TxComplete = new();
        source.SendNowait(next);
        clock.Tick();
        idle = source.WaitIdleAsync(Xunit.TestContext.Current.CancellationToken);
        source.Dispose();
        sink.Dispose();
        Assert.True(blocked.IsCanceled && idle.IsCanceled && next.TxComplete.Task.IsCanceled);
    }
}
