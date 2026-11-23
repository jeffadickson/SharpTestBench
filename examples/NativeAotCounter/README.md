# NativeAOT Direct-Hosted Counter Example

This example compiles a SharpTestBench testbench directly to a native shared library (`NativeAotCounter.so` / `.dylib` / `.dll`) that exports `sharptestbench_initialize` using `[UnmanagedCallersOnly]` and `DirectAotHost`.

Because the testbench itself is compiled with `.NET 11` NativeAOT (`PublishAot=true`, `NativeLib=Shared`), the simulator loads the compiled testbench library directly through GPI bootstrap — **no `hostfxr` or CoreCLR runtime is started inside the simulator process**.

## Build (Linux x64)

```sh
dotnet publish examples/NativeAotCounter/NativeAotCounter.csproj -c Release -r linux-x64 -o build/native-aot-counter
nm -D --defined-only build/native-aot-counter/NativeAotCounter.so | grep sharptestbench_initialize
```

The test assembly still links against `libsharptestbench_host` for the stable C ABI v1 (`cs_v1_*`) simulator shim.
