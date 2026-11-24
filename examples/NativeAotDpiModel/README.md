# NativeAOT SystemVerilog DPI-C Golden Model

Compiles C# reference models (`DpiGoldenAlu.Eval`, `DpiGoldenAlu.Crc32Step`) into a
self-contained native shared library with **zero `hostfxr` / CoreCLR dependencies**
callable directly from SystemVerilog `import "DPI-C"` on Verilator, VeloSim, VCS, Questa, or Xcelium.

## Publish

```sh
dotnet publish examples/NativeAotDpiModel/NativeAotDpiModel.csproj -c Release -r linux-x64 -o build/dpi-model
```

## SystemVerilog Usage

```systemverilog
import "DPI-C" function int unsigned stb_dpi_alu_eval(input int unsigned op, input int unsigned a, input int unsigned b);
import "DPI-C" function int unsigned stb_dpi_crc32_step(input int unsigned crc, input byte unsigned data);
```
