using SharpTestBench.Protocols;
using SharpTestBench.Protocols.Pcie;
using Xunit;

namespace SharpTestBench.Tests;

/// <summary>Regression cases for allocation and transaction identity in issue 68.</summary>
public sealed class ProtocolIsolationTests
{
    [Fact]
    public void OnlyLiveOwnerCanReleaseWindow()
    {
        var ram = new MemoryRegion(16);
        var pool = new MemoryPool(ram, 0, 16);
        var stale = pool.AllocWindow(16);
        pool.Free(stale);
        var live = pool.AllocWindow(16);
        Assert.Throws<ArgumentException>(() => pool.Free(stale));
        Assert.Throws<ArgumentException>(() => pool.Free(new MemoryWindow(ram, 0, 16)));
        Assert.Throws<OutOfMemoryException>(() => pool.AllocWindow(16));
        pool.Free(live);
        Assert.Equal(0UL, pool.AllocWindow(16).BaseAddress);
    }

    [Fact]
    public async Task SparseWritesRespectEveryLane()
    {
        var root = new PcieRootComplex();
        var peer = new PciePort();
        root.Connect(peer);
        var fn = new PcieFunction();
        var ram = new MemoryRegion(4096);
        fn.RegisterBar(0, 4096, backing: ram).BaseAddress = 4096;
        fn.Config.Command = PcieCommandFlags.MemorySpace;
        var ct = Xunit.TestContext.Current.CancellationToken;
        // Independent byte oracle, including the all-disabled single DWORD.
        for (int mask = 0; mask < 272; mask++)
        {
            bool pair = mask >= 16;
            int lanes = pair ? mask - 16 : mask;
            byte[] sentinel = Enumerable.Repeat((byte)0xAA, 8).ToArray();
            byte[] expected = Enumerable.Range(0, 8).Select(i =>
                (byte)((lanes & (1 << i)) == 0 ? 0xAA : i + 1)).ToArray();
            var write = new Tlp { FmtType = TlpType.MWr32, LengthDwords = pair ? 2 : 1,
                FirstBe = (byte)(lanes & 15), LastBe = (byte)(lanes >> 4),
                Data = pair ? [0x04030201, 0x08070605] : [0x04030201] };
            await root.HostRam.WriteAsync(0, sentinel, ct);
            await peer.SendTlpAsync(write);
            Assert.Equal(expected, await root.HostRam.ReadAsync(0, 8, ct));
            write.Address = 4096;
            await ram.WriteAsync(0, sentinel, ct);
            await fn.HandleTlpAsync(write);
            Assert.Equal(expected, await ram.ReadAsync(0, 8, ct));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OutstandingTagsSurviveWrapAndCancellation(bool host)
    {
        var ep = new PcieDevice();
        var fn = ep.Functions[0];
        var bar = fn.RegisterBar(0, 4096);
        var root = new PcieRootComplex();
        var port = root.Connect(ep.UpstreamPort);
        var ct = Xunit.TestContext.Current.CancellationToken;
        await root.EnumerateAsync(ct);
        var receiver = host ? ep.UpstreamPort : port;
        var requests = new List<Tlp>();
        Task<byte[]> Read(int i, CancellationToken token) => host
            ? root.MemReadAsync(bar.BaseAddress + (uint)i * 4, 4, token)
            : fn.MemReadAsync((uint)i * 4, 4, token);
        Task Reply(int i) => receiver.SendTlpAsync(new Tlp { FmtType = TlpType.CplD,
            RequesterId = requests[i].RequesterId, Tag = requests[i].Tag,
            ByteCount = 4, LengthDwords = 1, Data = [(uint)i] });

        receiver.ReceiveHandler = _ => throw new IOException("send failed");
        await Assert.ThrowsAsync<IOException>(() => Read(0, ct));
        receiver.ReceiveHandler = t => { requests.Add(t); return Task.CompletedTask; };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reads = Enumerable.Range(0, 256).Select(i => Read(i, i == 1 ? cancel.Token : ct)).ToArray();
        Assert.Equal(256, requests.Select(t => t.Tag).Distinct().Count());
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reads[1]);
        // A canceled waiter can still receive a late completion on the wire.
        var overflow = Read(256, ct);
        Assert.True(overflow.IsFaulted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => overflow);
        Assert.Equal(256, requests.Count);
        // Leave one free slot near wraparound to exercise the full scan.
        await Reply(254);
        Assert.Equal(254, BitConverter.ToInt32(await reads[254]));
        var replacement = Read(256, ct);
        Assert.False(replacement.IsFaulted);
        Assert.Equal(requests[254].Tag, requests[256].Tag);
        await Reply(1);
        Assert.False(replacement.IsCompleted);
        for (int i = 256; i >= 0; i--)
        {
            if (i is 1 or 254) continue;
            await Reply(i);
            Assert.Equal(i, BitConverter.ToInt32(await (i == 256 ? replacement : reads[i])));
        }
    }
}
