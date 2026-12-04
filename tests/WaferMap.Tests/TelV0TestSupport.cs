using System.Buffers.Binary;
using System.Text;
using WaferMap.Import.Readers;

namespace WaferMap.Tests;

/// <summary>
/// 构造 TEL P8 V0 字节流的最小工具。默认产物与真实样本
/// <c>02_TelV0_AnalysisSinf1_AnalysisTelSinfDATFile_v0.DAT</c> 逐字节同构
/// （10×12 / 96 die / 87 良 9 败），且与 EG 样本是同一片晶圆。
/// 使单测不依赖仓库外的绝对路径，同时覆盖样本的全部字段布局。
/// </summary>
internal static class TelV0TestSupport
{
    private static readonly int[] Starts = [4, 3, 2, 1, 1, 1, 1, 2, 3, 4];
    private static readonly int[] Widths = [6, 8, 10, 12, 12, 12, 12, 10, 8, 6];
    private static readonly int[][] Defects = [[], [2], [5, 6], [], [3, 8], [2], [6], [4], [2], []];

    /// <summary>与真实 TelV0 样本逐字节一致的字节流（308 字节）。</summary>
    public static byte[] Sample()
    {
        var buf = new List<byte>(Header());
        for (var row = 0; row < Starts.Length; row++)
        {
            var fails = Defects[row].ToHashSet();
            AppendBins(buf, Starts[row],
                Enumerable.Range(0, Widths[row])
                    .Select(i => (byte)(fails.Contains(i) ? 2 : 1)).ToArray());
        }
        return buf.ToArray();
    }

    /// <summary>66 字节干净头：magic + 空格填充 + 0x3D 换行 + 尾随空格。</summary>
    public static byte[] Header()
    {
        var header = new byte[TelV0MapReader.HeaderSize];
        Array.Fill(header, (byte)' ');
        Encoding.ASCII.GetBytes(TelV0MapReader.Magic).CopyTo(header, 0);
        header[0x3D] = 0x0A;
        return header;
    }

    /// <summary>只含一条记录的头 + 记录，用于边界/异常分支测试。</summary>
    public static byte[] Minimal(int startColumn, params byte[] bins)
    {
        var buf = new List<byte>(Header());
        AppendBins(buf, startColumn, bins);
        return buf.ToArray();
    }

    /// <summary>追加一条记录：die 的 flag 按样本口径 bin==1 ? 0 : 1 自动生成。</summary>
    public static void AppendBins(List<byte> buf, int startColumn, params byte[] bins) =>
        AppendRecord(buf, startColumn, bins.Length,
            i => (bins[i], (byte)(bins[i] == 1 ? 0 : 1)));

    /// <summary>追加一条记录，可逐颗指定 (bin, flag)。</summary>
    public static void AppendRecord(
        List<byte> buf, int startColumn, int count, Func<int, (byte Bin, byte Flag)> dieAt)
    {
        AppendU32Le(buf, startColumn);
        buf.Add((byte)count);
        for (var i = 0; i < count; i++)
        {
            var (bin, flag) = dieAt(i);
            buf.Add(bin);
            buf.Add(flag);
        }
    }

    private static void AppendU32Le(List<byte> buf, int value)
    {
        buf.Add((byte)value);
        buf.Add((byte)(value >> 8));
        buf.Add((byte)(value >> 16));
        buf.Add((byte)(value >> 24));
    }
}
