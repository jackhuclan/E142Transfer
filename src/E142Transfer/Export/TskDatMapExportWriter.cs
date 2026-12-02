using System.Globalization;
using System.Text;
using E142Transfer.Import.Model;

namespace E142Transfer.Export;

/// <summary>
/// TSK（Tokyo Seimitsu）探针台 .DAT 真实写出器，与 <see cref="E142Transfer.Import.Readers.TskDatReader"/> 对称。
///
/// 构造 230 字节头（签名 OP / 产品号 / die 尺寸 / flat 角度 / 行列数 / 晶圆批次号 /
/// 时间戳 / 总·良·不良计数）+ 1 条特殊记录 + Rows×Columns 条 6 字节网格记录。
/// 网格记录 [flag][v][geometry][w][aux][bin]：flag 表达空/良/不良/None，
/// v=|列+51|、w=|79-行|，列侧别在 geometry bit3。
/// 由于 DAT 只有 Pass/Fail/None 三态，其余类别归 None(Marked)，已在显示名标注。
/// </summary>
public sealed class TskDatMapExportWriter : IWaferMapExportWriter
{
    private const int GridOffset = 0xEC;
    private const int RecordSize = 6;
    private const int ReferenceRawColumn = 51;
    private const int ReferenceRawRow = 79;
    private const double DieSizeScale = 100.0;

    public string Key => "TskDat";

    public string DisplayName => "TSK 探针台 DAT（.dat，三态）";

    public string FileExtension => ".dat";

    public string FilterText => "TSK DAT 文件 (*.dat)|*.dat|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var (cols, rows) = ExportGridSupport.EffectiveSize(data);
        if (cols > ushort.MaxValue || rows > ushort.MaxValue)
            throw new NotSupportedException($"TSK DAT 网格 {cols}×{rows} 超出头部 ushort 上限");

        var offset = cols - ReferenceRawColumn;
        if (offset < 1) offset = 4;

        // bin 码（数字）→ 1 字节字节值；空位用 0。
        var distinctBins = data.BinCounts
            .Select(b => b.BinCode)
            .Distinct(StringComparer.Ordinal)
            .Where(code => !string.Equals(code, WaferMapExportData.EmptyBinCode, StringComparison.Ordinal))
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToArray();
        var binByte = new Dictionary<string, byte>(StringComparer.Ordinal);
        for (var i = 0; i < distinctBins.Length; i++)
            binByte[distinctBins[i]] = (byte)Math.Min(255, i + 1);

        var total = 0;
        var pass = 0;
        var fail = 0;
        foreach (var die in data.Dies)
        {
            total++;
            if (die.Class == NeutralBinClass.Pass) pass++;
            else if (die.Class == NeutralBinClass.Fail) fail++;
        }

        var recordCount = rows * cols;
        var buffer = new byte[GridOffset + RecordSize + recordCount * RecordSize];

        WriteAscii(buffer, 0x00, "OP");
        WriteAscii(buffer, 0x14, Truncate(data.DeviceId, 16));
        WriteUInt32(buffer, 0x28, (uint)Math.Round(data.StepSizeX * DieSizeScale));
        WriteUInt32(buffer, 0x2C, (uint)Math.Round(data.StepSizeY * DieSizeScale));
        WriteUInt16(buffer, 0x30, 180);
        WriteUInt16(buffer, 0x34, (ushort)cols);
        WriteUInt16(buffer, 0x36, (ushort)rows);
        WriteAscii(buffer, 0x3C, Truncate(data.SubstrateId, 11));
        WriteAscii(buffer, 0x52, Truncate(data.LotId, 8));
        for (var t = 0; t < 4; t++)
            WriteAscii(buffer, 0x94 + t * 0x0C, Truncate("2026010100", 10));
        WriteUInt16(buffer, 0xD2, (ushort)Math.Min(ushort.MaxValue, total));
        WriteUInt16(buffer, 0xD4, (ushort)Math.Min(ushort.MaxValue, pass));
        WriteUInt16(buffer, 0xD6, (ushort)Math.Min(ushort.MaxValue, fail));

        // 0xE6：1 条特殊记录（全零，Reader 跳过）
        // 网格自 0xEC 起，行优先。
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var index = r * cols + c;
                var o = GridOffset + index * RecordSize;
                var die = data.DieAt(c, r);
                // 与 Reader 解码对称：col1 = (bit3 ? v+offset : offset-v)，col1=c+1
                var col1 = c + 1;
                var rightSide = col1 > offset;
                var v = rightSide ? col1 - offset : offset - col1;
                if (v > byte.MaxValue)
                    throw new NotSupportedException($"TSK DAT 列编码 v={v} 超出 1 字节，网格宽度 {cols} 超出该格式可表达范围");
                buffer[o] = Flag(die?.Class);
                buffer[o + 1] = (byte)v;                                  // v
                buffer[o + 2] = (byte)(rightSide ? 0x08 : 0x00);          // geometry 列侧别
                buffer[o + 3] = (byte)Math.Abs(ReferenceRawRow - r);      // w
                buffer[o + 4] = 0;                                        // aux
                buffer[o + 5] = die is not null && binByte.TryGetValue(die.BinCode, out var b) ? b : (byte)0;
            }
        }

        File.WriteAllBytes(path, buffer);

        static byte Flag(NeutralBinClass? cls) => cls switch
        {
            null => 0x10,
            NeutralBinClass.Fail => 0x80,
            NeutralBinClass.Pass => 0x40,
            _ => 0x00, // Marked / Skip / Reference / Edge / Unknown → None 类
        };
        static string Truncate(string value, int length)
        {
            var text = (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
            return text.Length <= length ? text : text[..length];
        }
        static void WriteAscii(byte[] buf, int offset, string text)
        {
            for (var i = 0; i < text.Length; i++)
                buf[offset + i] = text[i] is >= ' ' and <= '~' ? (byte)text[i] : (byte)' ';
        }
        static void WriteUInt16(byte[] buf, int offset, ushort value)
        {
            buf[offset] = (byte)(value >> 8);
            buf[offset + 1] = (byte)value;
        }
        static void WriteUInt32(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)(value >> 24);
            buf[offset + 1] = (byte)(value >> 16);
            buf[offset + 2] = (byte)(value >> 8);
            buf[offset + 3] = (byte)value;
        }
    }
}
