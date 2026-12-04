using System.Text;

namespace WaferMap.Tests;

/// <summary>
/// 构造 STDF V4 字节流的最小工具。默认产物与仓库样本
/// 23_STDF_Analysis_STDFDATFile.stdf 的 10×12 / 96 die / 87 良 9 败完全同构，
/// 使单测不依赖仓库外的绝对路径，同时仍覆盖真实样本的每一种字段布局。
/// </summary>
internal static class StfTestSupport
{
    private static readonly int[] Starts = [4, 3, 2, 1, 1, 1, 1, 2, 3, 4];
    private static readonly int[] Widths = [6, 8, 10, 12, 12, 12, 12, 10, 8, 6];
    private static readonly int[][] Defects = [[], [2], [5, 6], [], [3, 8], [2], [6], [4], [2], []];

    /// <summary>与仓库 STDF 样本同构的字节流（未压缩，含 FAR/MIR/WIR/PIR/96 PRR/MRR）。</summary>
    public static byte[] Sample()
    {
        var buf = new List<byte>();
        AppendRecord(buf, 0, 10, [0x02, 0x04]); // FAR：样本 MFF=2, VERS=4

        var mir = new List<byte>();
        AppendU32(mir, 0);
        AppendU32(mir, 0);
        mir.Add(1);
        mir.Add((byte)'P');
        mir.Add((byte)' ');
        mir.Add((byte)' ');
        AppendU16(mir, 0);
        mir.Add((byte)' ');
        string[] fields =
        [
            "LOT-STDF-0001", "DEMO-STDF-01", "AOI-NODE", "AOI", "DEMO", "1", "1",
            "AI", "CBB", "1.0", "P1", "25",
        ];
        foreach (var field in fields) AppendCn(mir, field);
        for (var i = fields.Length; i < 32; i++) AppendCn(mir, string.Empty);
        AppendRecord(buf, 1, 10, mir.ToArray());

        var wir = new List<byte> { 0x01, 0xFF };
        AppendU32(wir, 0);
        AppendCn(wir, "WAFER-STDF-01");
        AppendRecord(buf, 2, 10, wir.ToArray());

        AppendRecord(buf, 5, 10, [0x01, 0x01]); // PIR

        for (var row = 1; row <= Starts.Length; row++)
        {
            var fails = Defects[row - 1].ToHashSet();
            for (var offset = 0; offset < Widths[row - 1]; offset++)
            {
                var col = Starts[row - 1] + offset;
                var fail = fails.Contains(offset);
                AppendRecord(buf, 5, 20, LegacyPrr(row, col, fail ? 2 : 1, fail));
            }
        }

        AppendRecord(buf, 1, 20, [0x00, 0x00, 0x00, 0x00, 0x20]); // MRR
        return buf.ToArray();
    }

    /// <summary>既有样本布局的 PRR：PART_ID → PART_FLG → … → HARD_BIN(U2) → PART_TXT。</summary>
    public static byte[] LegacyPrr(int row, int col, int hardBin, bool fail) => Build(
        b =>
        {
            AppendCn(b, "\u0001");           // PART_ID 占位
            b.Add(fail ? (byte)0x08 : (byte)0x00);
            AppendU16(b, 0);                 // NUM_TEST
            AppendU16(b, hardBin);           // HARD_BIN
            AppendU16(b, hardBin);           // SOFT_BIN
            AppendU16(b, row);               // X_COORD（行）
            AppendU16(b, col);               // Y_COORD（列）
            AppendU32(b, 0);                 // TEST_T
            AppendCn(b, $"{row}-{col}");     // PART_TXT
            b.Add(0x00);                     // 尾字节
        });

    /// <summary>STDF V4 规范布局的 PRR：PART_ID → REQUEST_ID → PART_FLG → … → HARD_BIN(U1)。</summary>
    public static byte[] StandardPrr(int row, int col, int hardBin, bool fail) => Build(
        b =>
        {
            AppendCn(b, "DIE-1");
            AppendU16(b, 0);                 // REQUEST_ID
            b.Add(fail ? (byte)0x08 : (byte)0x00);
            AppendU16(b, 1);                 // NUM_TEST
            AppendU32(b, 0);                 // RUN_START_T
            AppendU32(b, 0);                 // TEST_T
            AppendU16(b, row);
            AppendU16(b, col);
            b.Add((byte)hardBin);            // HARD_BIN（U1）
            b.Add((byte)hardBin);            // SOFT_BIN
            AppendCn(b, $"{row}-{col}");
            b.Add(0x00);                     // FAIL_BIN
        });

    /// <summary>仅 FAR + 指定 PRR + MRR，用于布局判读与异常分支测试。</summary>
    public static byte[] MinimalWithPrr(params byte[][] prrs)
    {
        var buf = new List<byte>();
        AppendRecord(buf, 0, 10, [0x00, 0x04]);
        foreach (var prr in prrs) AppendRecord(buf, 5, 20, prr);
        AppendRecord(buf, 1, 20, [0x00, 0x00, 0x00, 0x00, 0x20]);
        return buf.ToArray();
    }

    public static void AppendRecord(List<byte> buf, byte typ, byte sub, byte[] body)
    {
        buf.Add((byte)body.Length);
        buf.Add((byte)(body.Length >> 8));
        buf.Add(typ);
        buf.Add(sub);
        buf.AddRange(body);
    }

    public static void AppendU16(List<byte> b, int value)
    {
        b.Add((byte)value);
        b.Add((byte)(value >> 8));
    }

    public static void AppendU32(List<byte> b, uint value)
    {
        b.Add((byte)value);
        b.Add((byte)(value >> 8));
        b.Add((byte)(value >> 16));
        b.Add((byte)(value >> 24));
    }

    public static void AppendCn(List<byte> b, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        b.Add((byte)bytes.Length);
        b.AddRange(bytes);
    }

    private static byte[] Build(Action<List<byte>> bodyWriter)
    {
        var body = new List<byte>();
        bodyWriter(body);
        return body.ToArray();
    }
}
