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
