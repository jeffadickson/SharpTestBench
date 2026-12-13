# Memory pool and PCIe transaction isolation

[Issue 68](https://github.com/jeffadickson/SharpTestBench/issues/68) tracks STB-FLG-028.
The managed regression suite uses in-process models. No PCIe hardware is needed.

## Behavior

- Free a window using the exact object returned by the pool. A duplicate, stale or foreign release throws ArgumentException before the allocator changes. Releasing a window does not revoke existing references for reads or writes.
- PCIe host RAM and BAR writes issue one write per contiguous run of enabled lanes. Disabled lanes receive no writes. A single DWORD with mask 5 and data 0x44332211 over AA AA AA AA now yields 11 AA 33 AA. This does not change the contiguous payload extraction API.
- Each requester uses up to 256 tags on the simulator thread. At exhaustion a new non-posted request fails with InvalidOperationException before dispatch. Posted traffic does not need a free tag. A send exception releases the reservation. Cancellation stops the waiter but cannot recall an accepted request. Its tag stays reserved until a completion arrives. A peer that never replies can exhaust the model. Callers should bound outstanding work.

The exhaustion policy differs from the upstream Python model, which waits for a free tag. Upstream was inspected by source only. No upstream defect was established.

## Verification on Windows, 2026-12-12

Base 3f4e4ad, SDK 11.0.100, xUnit 3.2.2 on .NET 10.0.15, Coverlet 10.1.0.
The four ProtocolIsolationTests failed before the fixes and passed afterward.
They cover stale and fabricated windows, every 4-bit single and 8-bit double DWORD mask on both paths (including defensive zero masks), and both requesters under send failure, 256 outstanding reads, cancellation, exhaustion, reuse, late reply and reverse completion order.
This finite sweep does not establish PCIe conformance.

Locked restore succeeded. Protocols built for net10.0 and net11.0 without warnings or errors.
SharpTestBench.Tests passed 731/731 with no skips in 156.712 seconds under coverage.

| Managed scope | Lines | Branches |
| --- | ---: | ---: |
| SharpTestBench.Protocols including generated code | 9317/11774 | 4305/6488 |
| AddressSpace.cs | 236/345 | 62/146 |
| Pcie/PcieCore.cs | 741/891 | 345/462 |
| MemoryPool | 33/35 | 5/6 |
| PcieTransactions including its async state machines | 26/26 | 22/22 |

Rows overlap. No native, HDL, other managed assemblies or .NET 11 instruction coverage.
Git blob IDs for AddressSpace.cs, PcieCore.cs and ProtocolIsolationTests.cs respectively
are 0769c1d62675f199e358244608e542e802cf04e1, 650c71b998e4cae501e9a81b203e9b1037dc4f46 and 4944b5c589163fd1614b1a2cc1633c2e304ac21c.

Run from the repository root with an existing output directory in $out.

~~~powershell
if (!(Test-Path -LiteralPath $out -PathType Container)) { throw 'Missing output directory' }
dotnet tool restore
dotnet restore tests/SharpTestBench.Tests --locked-mode
dotnet build src/SharpTestBench.Protocols -c Release --no-restore
dotnet run --project tests/SharpTestBench.Tests -c Release --no-restore -- -class SharpTestBench.Tests.ProtocolIsolationTests
$bin = 'tests/SharpTestBench.Tests/bin/Release/net10.0'
if (!(Test-Path -LiteralPath $bin -PathType Container)) { throw 'Missing test build' }
$assembly = Join-Path $bin SharpTestBench.Tests.dll
dotnet tool run coverlet $assembly --target dotnet --targetargs "$assembly" --include '[SharpTestBench.Protocols]*' --format cobertura --output (Join-Path $out coverage.xml)
~~~

## Mutation controls

Stryker.NET 5.0.0 could not discover the xUnit executable tests through VSTest.
Three manual mutations ran separately in a disposable source copy. Restoring
the old address-only guard failed the stale-window test. Enabling a full word
for any nonzero mask failed the lane test. Reducing the scan from 256 to 255
initially survived when reply 17 freed a slot. Changing the released slot to
254 made both requester cases fail because the truncated scan missed that slot
after wrapping. The restored copy passed all four cases. The final test also
asserts dispatch success before indexing the captured request list.
These controls are not a general mutation score. No randomized fuzz campaign ran.

## Traceability

StrictDoc 0.30.4 exported 192 HTML pages from a native Ubuntu 24.04 WSL
Git checkout with the staged code, tests and requirement applied. The new ID
appeared in the requirement and test source pages. Windows and WSL on the
Windows checkout failed at STB-FLG-001 because Git tracks both tests/Native
and tests/native and the working tree exposes just Native. Keep the separate
case-sensitive checkout for export until the directory names are reconciled.

## PCIe completion follow-up (STB-FLG-029)

The host and function split a 1–4 byte I/O operation into two single-DWORD
transactions if it crosses a DWORD boundary. Host routing checks both parts
before the first dispatch. These are independent transactions. A failure on
the second part cannot undo the first. An unsupported non-posted I/O operation
receives an error completion. Posted memory writes keep their previous behavior.

A read cannot succeed with missing data, mismatched DWORD length or a byte
count below the outstanding length. The model still allows multi-packet reads.
Cancellation covers asynchronous dispatch and the reply wait. It does not stop
an accepted operation or release its tag early. A peer that never completes a
request can still exhaust the link. A synchronous blocking peer is outside this
cancellation guarantee.

### Alex Forencich upstream comparison

Compared cocotbext-pcie at 4befa5eb60f12bc7e1050509defbb9afc33a15a9
with cocotbext-axi at 264319c17f0869e4d0efb15ad0e6d74e3bef453c.
The external probes used the actual [region and TLP code](https://github.com/alexforencich/cocotbext-pcie/blob/4befa5eb60f12bc7e1050509defbb9afc33a15a9/cocotbext/pcie/core/region.py)
with an inline scheduler substitute and a controlled peer. Unsupported reads
and writes raised exceptions. Two bytes starting at offset three used masks 8
then 1 for both directions. A successful no-data completion for four bytes
raised Timeout. Source inspection of the device and root complex also showed
unsupported I/O completion paths. The upstream tests did not use an HDL simulator.

A separate exceptional-send case affects upstream [RootComplex](https://github.com/alexforencich/cocotbext-pcie/blob/4befa5eb60f12bc7e1050509defbb9afc33a15a9/cocotbext/pcie/core/rc.py#L267-L302)
and [Function](https://github.com/alexforencich/cocotbext-pcie/blob/4befa5eb60f12bc7e1050509defbb9afc33a15a9/cocotbext/pcie/core/function.py#L510-L545).
Their tag release follows the send and receive loop. Injecting OSError or
asyncio.CancelledError before send acceptance left four of four tags active
and blocked the next allocation for the 100 ms observation window. Returning
None from recv_cpl left zero active. This tests an exception escaping the
method, not cocotb scheduler cancellation semantics. A safe fix must distinguish
failure before dispatch from a request that could still receive a late reply.

The following isolated reproducer uses installed upstream packages. It needs
no simulator. The local run imported the AXI address-space module directly to
avoid loading unused bus adapters. It used the same allocator and operation
methods as below.

~~~python
import asyncio
from types import SimpleNamespace
from cocotbext.pcie.core import RootComplex, Function
from cocotbext.pcie.core.tlp import Tlp, TlpType

async def probe(cls, mode):
    # Initialize only the fields the real tag methods access.
    obj = object.__new__(cls)
    obj.tag_count, obj.current_tag = 4, 0
    obj.tag_active = [False] * 256
    obj.tag_release = asyncio.Event()
    obj.pcie_cap = SimpleNamespace(extended_tag_field_enable=True)

    async def send(req):
        if mode == "error":
            raise OSError("before acceptance")
        if mode == "cancel":
            raise asyncio.CancelledError()

    async def receive(*args):
        return None

    obj.send, obj.recv_cpl = send, receive
    req = Tlp()
    req.fmt_type = TlpType.IO_WRITE
    for _ in range(4):
        try:
            await obj.perform_nonposted_operation(req)
        except (OSError, asyncio.CancelledError):
            pass
    print(cls.__name__, mode, sum(obj.tag_active))
    if mode != "timeout":
        try:
            await asyncio.wait_for(obj.alloc_tag(), 0.1)
        except asyncio.TimeoutError:
            print("next allocation blocked")

async def main():
    for cls in (RootComplex, Function):
        for mode in ("timeout", "error", "cancel"):
            await probe(cls, mode)

asyncio.run(main())
~~~

### Local verification, 2026-12-12

Base e187ee2, PcieCore.cs blob d9cb9d41cc3c9cf69786754e4471c3987be25cca,
ProtocolCompletionTests.cs blob 33146eef3fdcb12ad916cc521d4bed70c6e1719c.
The Windows commands above apply with ProtocolCompletionTests as the class
and an additional -longRunning 60 in the full xUnit target arguments.
SDK 11.0.100, locked restore, clean Release builds for net10.0 and net11.0.
All four new cases failed on the original code, then passed. The suite passed
735/735 with no skips in 306.729 s under Coverlet 10.1.0 (xUnit seed 649577990).

| Scope on .NET 10 | Lines | Branches |
| --- | ---: | ---: |
| SharpTestBench.Protocols | 9449/11815 | 4372/6512 |
| Pcie/PcieCore.cs | 856/932 | 396/502 |

Seed 20261212 exercised all 16 host I/O offset and length pairs, including
six crossing pairs. Other tests included 257 rejected writes, cancellation
with a gated sender, and deliberately malformed empty and short replies.
A separate .NET 11 probe repeated 234 valid round trips (10 I/O and 112
memory in each direction). The crossing read at offset three returned 05 06.
A late reply did not change the canceled result. No native instruction
coverage, code mutation score or open-ended fuzz campaign for this batch.
StrictDoc 0.30.4 generated 193 HTML pages on a native WSL checkout and
the flagship page contained STB-FLG-029.

## Request readiness and tag recovery (STB-FLG-030)

The upstream exceptional-send finding prompted a check of both C# requesters.
On add98b1 each already recovered from 257 thrown sends and 257 canceled
send tasks. The missing distinction was a transport waiting for readiness
before it accepts a packet. A blocked ReceiveHandler may already own the
packet, so canceling the caller alone cannot safely release its tag.

A model that needs to stall before accepting requests can now supply an
asynchronous readiness callback on the **sending** port. The default is
immediate dispatch. For example, after enumeration, with an existing root
port, root complex, mapped memory address and cancellation token:

~~~csharp
var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
port.WaitForRequestReadyAsync = _ => ready.Task;
var read = root.MemReadAsync(address, 4, ct);
ready.TrySetResult();
byte[] data = await read;
~~~

Use the callback for readiness only. Do not enqueue packets or acquire
exclusive resources in it. A shared task can wake several waiting callers.
Canceling one wait cannot cancel that shared task. A canceled waiter never
sends later. A new request checks the token again before allocating a tag.

Root configuration accesses, host and device memory reads, and non-posted
I/O operations all wait before each packet. Posted writes, raw sends,
forwarding and replies bypass readiness. Keep link configuration stable
while waiting. This is not flow-control credit enforcement. After dispatch,
an exception from the sender indicates failed delivery. A receiver that has
accepted a packet must not report a failed send if it can still reply.

The separate upstream Icarus test used cocotb task cancellation before
acceptance. The C# tests use managed peers and cancellation tokens. The
tests compare ownership behavior, not scheduler or HDL timing equivalence.

### Local verification, 2026-12-12

Base add98b1, PcieCore.cs blob 9b20c95c21ed5d0426bc7f5f1b1025a2ffc84ddf,
ProtocolTagRecoveryTests.cs blob 9158cc2f250198f0dd85d529ee5c48232d27e3b6.
The Windows commands above apply with ProtocolTagRecoveryTests as the class
and -longRunning 60 added to the xUnit arguments for coverage.
SDK 11.0.100 locked restore and Release builds for net10.0 and net11.0
succeeded. Windows xUnit 3.2.2 on .NET 10.0.15 passed 738/738 with zero skips
in 156.154 seconds under Coverlet 10.1.0, runner seed 641417190.
StrictDoc 0.30.4 exported 194 HTML pages on native WSL including STB-FLG-030.

| Managed scope | Lines | Branches |
| --- | ---: | ---: |
| SharpTestBench.Protocols | 9462/11828 | 4375/6516 |
| Pcie/PcieCore.cs | 869/945 | 399/506 |

Both sides survived 257 cancellations of a shared closed readiness gate
without dispatch or credit use. After opening a fresh gate, both sides
completed a read. With one canceled accepted read and 255 other live reads,
the next request failed until the abandoned reply arrived. Its tag was
then reused without misdelivering the reply. I/O, configuration and posted
bypass checks ran separately.

Isolated manual mutations replaced wait(ct).WaitAsync(ct) with wait(ct)
and separately suppressed pending.Remove(tag) on send failure. Both host
and function regressions detected each change, by timeout and tag exhaustion
respectively. Baseline and restored snapshots passed all three tests.
These deterministic cases are not a general mutation score, a randomized
fuzz campaign or native instruction coverage.

## AXI-Stream and Ethernet recovery (STB-FLG-031, draft, 2026-12-12)

Once an AXI source offers the first beat, Clear retains the entire remaining
frame, even during backpressure or an inter-beat pause. Queue limits still
include those bytes. Clear cancels TxComplete for discarded frames. Reset
sampled at a transfer edge aborts the open frame, leaving later queued work
intact. On MII, GMII, RGMII and XGMII the source aborts a dequeued frame on
reset and the receiver drops partial data and timing. Supply a separate
completion source for each transmission. Cancellation of a pending AXI byte
read leaves the prefix in the byte buffer for ReadAsync or ReadNowait.
It does not restore the original frame boundaries. Dispose releases waiters
and cancels outstanding transmissions. Call endpoint methods on the simulator
thread. The signal broadcasts state changes and readers recheck availability.

Verification used the Windows working tree based on a9b08fa, SDK 11.0.101
from outside the checkout (the exact 11.0.100 pin was unavailable), .NET
10.0.16, xUnit 3.2.2 and Coverlet 10.1.0. From an existing external artifact
directory with the absolute test project in $proj and output path in $out,
run the following. For integration tests place the resulting Release test
files under a checkout-local build directory so the runner can find the
solution. Set $assembly to the resulting test DLL and $cover to the cached
Coverlet console DLL.

```powershell
if (!(Test-Path -LiteralPath $out -PathType Container)) { throw 'Missing output directory' }
dotnet restore $proj --locked-mode --artifacts-path $out
dotnet build $proj -c Release --no-restore --artifacts-path $out
dotnet $assembly -class SharpTestBench.Tests.ProtocolStreamRecoveryTests
dotnet $cover $assembly --target dotnet --targetargs "$assembly -longRunning 60" --include '[SharpTestBench.Protocols]*' --format cobertura --output (Join-Path $out full.xml)
```

The ten focused cases passed, including 64 variable-length payload and
stall trials per clear variant (System.Random seed 20261212). The separate
local net11 audit probe observed no stuck transfers or false successes in
64 control, 64 clear and 64 replacement trials with the same seed. After
3 and 90 reset ticks the next GMII frame was 72 bytes with valid FCS and
a fresh delimiter timestamp. Both isolated manual mutations were detected
by the final tests. Forcing retain to false failed both clear cases.
Suppressing abort completion cancellation failed all five Ethernet cases.
These are virtual-clock checks, not physical timing validation, exhaustive
fuzzing or a Stryker score. StrictDoc exported 196 HTML files in WSL with
STB-FLG-031 present. The test clock correction after that export changed
no trace paths.

The initial external assembly location caused 11 solution discovery failures.
With the same binaries under build/stream-a9b08fa, 748/748 passed in
539.224 s, zero skips, seed 1041614130, including VeloSim direct tests.
Managed coverage includes whole files, excluding native instructions and HDL.
No separate Verilator or Linux regression was run.

| Scope | Lines | Branches |
| --- | ---: | ---: |
| SharpTestBench.Protocols | 9678/11933 | 4532/6608 |
| AxiStream.cs | 452/485 | 269/348 |
| Ethernet/EthInterfaces.cs | 690/795 | 409/542 |
| StreamSignal.cs | 9/9 | 5/6 |

Tested Git blobs in table order after the assembly row were 99c05045,
b3367c0d and 6188ed72. ProtocolStreamRecoveryTests.cs was 4f8350b1.
