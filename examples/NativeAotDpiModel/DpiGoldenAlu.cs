using System.Runtime.InteropServices;

namespace NativeAotDpiModel;

/// <summary>
/// Example C# golden model compiled to a zero-runtime-dependency NativeAOT shared library
/// callable directly from SystemVerilog via <c>import "DPI-C"</c>.
/// </summary>
public static class DpiGoldenAlu
{
    [UnmanagedCallersOnly(EntryPoint = "stb_dpi_alu_eval")]
    public static uint Eval(uint op, uint a, uint b) => (op & 3U) switch
    {
        0U => unchecked(a + b),
        1U => unchecked(a - b),
        2U => a & b,
        _ => a ^ b
    };

    [UnmanagedCallersOnly(EntryPoint = "stb_dpi_crc32_step")]
    public static uint Crc32Step(uint crc, byte data)
    {
        uint c = crc ^ data;
        for (int i = 0; i < 8; i++)
            c = (c & 1U) != 0 ? (0xEDB88320U ^ (c >> 1)) : (c >> 1);
        return c;
    }
}
