using System.Buffers.Binary;
using System.Text;

namespace WaferMap.Tests;

/// <summary>
/// 构造 Amkor EG 字节流的最小工具。默认产物与真实样本
/// <c>10_AmkorEg_AnalyseEg.eg</c> 逐字节同构（10×12 / 96 die / 87 良 9 败），
/// 使单测不依赖仓库外的绝对路径，同时覆盖样本的全部字段布局。
/// </summary>
internal static class EgTestSupport
{
    private static readonly int[] Starts = [4, 3, 2, 1, 1, 1, 1, 2, 3, 4];
    private static readonly int[] Widths = [6, 8, 10, 12, 12, 12, 12, 10, 8, 6];
    private static readonly int[][] Defects = [[], [2], [5, 6], [], [3, 8], [2], [6], [4], [2], []];

    /// <summary>与真实 EG 样本逐字节一致的字节流。</summary>
    public static byte[] Sample()
    {
        var header = new byte[0x76];
        header[0] = (byte)'E';
        header[1] = (byte)'G';
        Encoding.ASCII.GetBytes("WAFER-EG-01").CopyTo(header, 0x06);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x44, 2), 40);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x4A, 2), 40);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x4E, 2), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x52, 2), 12);
        header[0x5A] = 87;

        var buf = new List<byte>(header);
        for (var row = 1; row <= Starts.Length; row++)
        {
            var fails = Defects[row - 1].ToHashSet();
            AppendRecord(buf, Starts[row - 1], row, Widths[row - 1],
                offset => (byte)(fails.Contains(offset) ? 2 : 1),
                omitTail: row == Starts.Length);
        }
        return buf.ToArray();
    }

    /// <summary>只含一条自定义记录的头部 + 记录（末条省略尾标记），用于边界/异常分支测试。</summary>
    public static byte[] Minimal(int rows, int columns, int startColumn, int row, params byte[] bins) =>
        BuildMinimal(rows, columns, startColumn, row, omitTail: true, bins);

    /// <summary>同上，但可指定是否省略尾标记；需要在此记录后追加更多记录时必须为 false。</summary>
    public static byte[] Minimal(
        int rows, int columns, int startColumn, int row, bool omitTail, params byte[] bins) =>
        BuildMinimal(rows, columns, startColumn, row, omitTail, bins);

    private static byte[] BuildMinimal(
        int rows, int columns, int startColumn, int row, bool omitTail, byte[] bins)
    {
        var header = new byte[0x76];
        header[0] = (byte)'E';
        header[1] = (byte)'G';
        Encoding.ASCII.GetBytes("WAFER-EG-01").CopyTo(header, 0x06);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x4E, 2), (ushort)rows);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x52, 2), (ushort)columns);

        var buf = new List<byte>(header);
        AppendRecord(buf, startColumn, row, bins.Length, offset => bins[offset], omitTail: omitTail);
        return buf.ToArray();
    }

    /// <summary>追加一条逐行记录；末条可省略 4 字节尾标记（由 omitTail 控制）。</summary>
    public static void AppendRecord(
        List<byte> buf, int startColumn, int row, int count, Func<int, byte> binAt, bool omitTail = false)
    {
        AppendU16Be(buf, startColumn);
        AppendU16Be(buf, row);
        AppendU16Be(buf, count);
        AppendU16Be(buf, 0);
        for (var i = 0; i < count; i++) buf.Add(binAt(i));
        if (!omitTail) AppendU32Be(buf, 0);
    }

    public static void AppendU16Be(List<byte> buf, int value)
    {
        buf.Add((byte)(value >> 8));
        buf.Add((byte)value);
    }

    public static void AppendU32Be(List<byte> buf, uint value)
    {
        buf.Add((byte)(value >> 24));
        buf.Add((byte)(value >> 16));
        buf.Add((byte)(value >> 8));
        buf.Add((byte)value);
    }
}
