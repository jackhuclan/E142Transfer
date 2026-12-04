using System.Buffers.Binary;
using WaferMap.Import.Readers;

namespace WaferMap.Tests;

/// <summary>
/// 构造 TEL P8 V1（RMP）字节流的最小工具。默认产物与真实样本
/// <c>03_TelV1_AnalysisSinf2_AnalysisTelSinfDATFile_v1.RMP</c> 逐字节同构
/// （10×12 / 96 die / 87 良 9 败），使单测不依赖仓库外的绝对路径。
/// </summary>
internal static class TelV1TestSupport
{
    private static readonly int[] Starts = [4, 3, 2, 1, 1, 1, 1, 2, 3, 4];
    private static readonly int[] Widths = [6, 8, 10, 12, 12, 12, 12, 10, 8, 6];
    private static readonly int[][] Defects = [[], [2], [5, 6], [], [3, 8], [2], [6], [4], [2], []];

    /// <summary>与真实 TelV1 样本逐字节一致的字节流（542 字节）。</summary>
    public static byte[] Sample()
    {
        var buf = new List<byte>(542);
        AppendU16Le(buf, Starts.Length);
        for (var row = 0; row < Starts.Length; row++)
        {
            var fails = Defects[row].ToHashSet();
            AppendRow(buf, Starts[row],
                Enumerable.Range(0, Widths[row])
                    .Select(i => (Bin: fails.Contains(i) ? 2 : 1,
                        DieData: (byte)(fails.Contains(i) ? 1 : 0)))
                    .ToArray());
        }
        return buf.ToArray();
    }

    /// <summary>最小文件：仅一行，可逐颗指定 (bin, dieData)。</summary>
    public static byte[] Minimal(int startColumn, params (int Bin, byte DieData)[] dies)
    {
        var buf = new List<byte>();
        AppendU16Le(buf, 1);
        AppendRow(buf, startColumn, dies);
        return buf.ToArray();
    }

    /// <summary>追加一行：起始列 u32 LE + die 数 u16 LE + N × (1&lt;&lt;bin 的 u32 LE + dieData)。</summary>
    public static void AppendRow(List<byte> buf, int startColumn, params (int Bin, byte DieData)[] dies)
    {
        AppendU32Le(buf, (uint)startColumn);
        AppendU16Le(buf, dies.Length);
        foreach (var (bin, dieData) in dies)
        {
            AppendU32Le(buf, TelV1MapReader.EncodeBinData(bin));
            buf.Add(dieData);
        }
    }

    public static void AppendU16Le(List<byte> buf, int value)
    {
        buf.Add((byte)value);
        buf.Add((byte)(value >> 8));
    }

    public static void AppendU32Le(List<byte> buf, uint value)
    {
        buf.Add((byte)value);
        buf.Add((byte)(value >> 8));
        buf.Add((byte)(value >> 16));
        buf.Add((byte)(value >> 24));
    }

    /// <summary>仅用于构造异常样本：直接覆盖指定偏移的字节。</summary>
    public static byte[] WithPatchedBytes(byte[] source, params (int Offset, byte Value)[] patches)
    {
        var copy = source.ToArray();
        foreach (var (offset, value) in patches) copy[offset] = value;
        return copy;
    }

    public static void WriteRawU32Le(byte[] target, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(target.AsSpan(offset, 4), value);
}
