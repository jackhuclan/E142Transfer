using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;

namespace WaferMap.Import.Readers;

/// <summary>TelV0 图谱结构性错误（magic / 头布局 / 记录越界等无法继续解析时抛出）。</summary>
public sealed class TelV0ParseException : Exception
{
    public TelV0ParseException(string message) : base(message) { }
}

/// <summary>
/// 东京电子（TEL）P8 V0 私有二进制图谱读取器（样本：
/// <c>02_TelV0_AnalysisSinf1_AnalysisTelSinfDATFile_v0.DAT</c>）。
///
/// <para>布局基于真实样本逆向：定长头 66 字节（ASCII <c>TEL-P8-V0-DEMO</c> +
/// 空格填充 + 单个换行）+ 逐行变长记录。每条记录为
/// <c>[u32 LE 起始列(1基)][u8 die 数][die 数 × (u8 bin, u8 flag)]</c>。</para>
///
/// <para>格式<strong>没有显式行号，也没有显式网格尺寸</strong>：行号取记录序号
/// （第 1 条记录即第 1 行），行数取记录条数，列数取所有记录
/// <c>起始列 + die 数 - 1</c> 的最大值。这两项均为推断值，通过
/// <c>Metadata["TelV0GridInferred"]="true"</c> 标记，调用方若有权威网格可覆盖。</para>
///
/// <para>每颗 die 的第二字节（flag）语义未确证——样本中恰好为
/// <c>bin==1 ? 0 : 1</c>，看似良/不良标志。按"不猜测"原则原样保存在
/// die 属性 <see cref="FlagAttribute"/>，导出时回写，不参与类别判定。</para>
///
/// <para>bin 码默认 1=Pass、2=Fail，可在构造时覆盖；其余数值原样保留为 bin 码但
/// 类别记为 Unknown，并记 <c>TELV0_UNKNOWN_BIN</c> 告警，不猜成良品或不良。</para>
/// </summary>
public sealed class TelV0MapReader : IWaferMapReader
{
    /// <summary>头部长度（字节），也是记录区起始偏移：0x42 = 66。</summary>
    public const int HeaderSize = 0x42;

    /// <summary>文件头 ASCII 标识（14 字节）。</summary>
    public const string Magic = "TEL-P8-V0-DEMO";

    /// <summary>每颗 die 的附加标志字节在中性模型中的属性列名。</summary>
    public const string FlagAttribute = "TelV0Flag";

    private const int MagicLength = 14;
    private const int NewlineOffset = 0x3D;
    private const int RecordHeaderSize = 5; // u32 LE 起始列 + u8 die 数
    private const int DieRecordSize = 2;    // u8 bin + u8 flag
    private const int MaxGridDimension = 65535;

    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes(Magic);

    private readonly byte _passBin;
    private readonly byte _failBin;

    /// <param name="passBin">视为 Pass 的 bin 码；默认 1（样本口径）。</param>
    /// <param name="failBin">视为 Fail 的 bin 码；默认 2（样本口径）。</param>
    public TelV0MapReader(byte passBin = 1, byte failBin = 2)
    {
        _passBin = passBin;
        _failBin = failBin;
    }

    public WaferMapFormat Format => WaferMapFormat.TelV0;

    public IReadOnlyList<string> SupportedExtensions => [".dat"];

    /// <summary>
    /// Magic 是 14 字节独特 ASCII 串，足以单独定性；换行位置与首条记录自洽性用于加固；
    /// 扩展名 .dat 只作小幅加权（TSK DAT 同为 .dat，但 magic "OP" 不同，不会误判）。
    /// </summary>
    public double DetectConfidence(in FormatProbe probe)
    {
        var head = probe.Head.Span;
        if (head.Length < HeaderSize + RecordHeaderSize) return 0;
        if (!head[..MagicLength].SequenceEqual(MagicBytes)) return 0;

        var score = 0.75;
        if (head[NewlineOffset] == 0x0A) score += 0.05;

        var startColumn = BinaryPrimitives.ReadUInt32LittleEndian(head.Slice(HeaderSize, 4));
        var count = head[HeaderSize + 4];
        var dieEnd = HeaderSize + RecordHeaderSize + (long)count * DieRecordSize;
        if (startColumn is >= 1 and <= MaxGridDimension &&
            (long)startColumn + count - 1 <= MaxGridDimension && dieEnd <= head.Length)
            score += 0.15;

        if (string.Equals(probe.Extension, ".dat", StringComparison.OrdinalIgnoreCase))
            score += 0.05;

        return Math.Min(1.0, score);
    }

    public NeutralWaferMap Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path)) throw new FileNotFoundException("TelV0 图谱文件不存在", path);
        return Parse(File.ReadAllBytes(path), path);
    }

    /// <summary>从内存字节解析，供测试与上游流场景使用。</summary>
    public NeutralWaferMap Parse(ReadOnlyMemory<byte> data, string sourcePath = "")
    {
        var span = data.Span;
        if (span.Length < HeaderSize + RecordHeaderSize)
            throw new TelV0ParseException(
                $"TelV0 文件长度 {span.Length} 不足最小长度 {HeaderSize + RecordHeaderSize}");
        if (!span[..MagicLength].SequenceEqual(MagicBytes))
            throw new TelV0ParseException($"TelV0 magic 不匹配（前 {MagicLength} 字节应为 ASCII '{Magic}'）");
        if (span[NewlineOffset] != 0x0A)
            throw new TelV0ParseException(
                $"TelV0 头部偏移 0x{NewlineOffset:X2} 应为换行 0x0A，实际 0x{span[NewlineOffset]:X2}");

        // 第一遍：扫描记录头，推断网格并校验结构，避免边解析边发现列数越界。
        var records = new List<(int StartColumn, int Count, int DieOffset)>();
        var offset = HeaderSize;
        var trailingBytes = 0;
        while (offset < span.Length)
        {
            if (span.Length - offset < RecordHeaderSize)
            {
                trailingBytes = span.Length - offset;
                break;
            }

            var rowIndex = records.Count + 1;
            var startColumnRaw = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(offset, 4));
            var count = span[offset + 4];

            if (startColumnRaw is < 1 or > MaxGridDimension)
                throw new TelV0ParseException(
                    $"第 {rowIndex} 条记录起始列 {startColumnRaw} 超出 1..{MaxGridDimension}");
            if ((long)startColumnRaw + count - 1 > MaxGridDimension)
                throw new TelV0ParseException(
                    $"第 {rowIndex} 条记录列范围 {startColumnRaw}..{startColumnRaw + count - 1} 超过 {MaxGridDimension}");

            var dieOffset = offset + RecordHeaderSize;
            if (span.Length - dieOffset < (long)count * DieRecordSize)
                throw new TelV0ParseException(
                    $"第 {rowIndex} 条记录声明 {count} 颗 die，实际仅剩 {span.Length - dieOffset} 字节" +
                    $"（需 {count * DieRecordSize} 字节）");
            if (records.Count >= MaxGridDimension)
                throw new TelV0ParseException($"记录条数超过 {MaxGridDimension}");

            records.Add(((int)startColumnRaw, count, dieOffset));
            offset = dieOffset + count * DieRecordSize;
        }

        if (records.Count == 0)
            throw new TelV0ParseException("TelV0 文件不含任何记录");

        var columns = Math.Max(1, records.Max(r => r.StartColumn + r.Count - 1));
        var rows = records.Count;

        var map = new NeutralWaferMap
        {
            Format = WaferMapFormat.TelV0,
            SourcePath = sourcePath,
            Layout = new NeutralLayout { Columns = columns, Rows = rows },
        };

        // 头部未确证字段整体保留：导出时原样回写，round-trip 逐字节一致。
        map.SetMeta("TelV0Magic", Magic);
        map.SetMeta("TelV0RawHeader", Convert.ToHexString(span.Slice(0, HeaderSize)));
        map.SetMeta("TelV0GridInferred", "true");
        map.SetDieAttributeColumns([FlagAttribute]);

        if (trailingBytes > 0)
            map.AddIssue("TELV0_TRAILING_BYTES",
                $"记录区尾部剩余 {trailingBytes} 字节，不足一条完整记录头（{RecordHeaderSize} 字节），已忽略");

        // 第二遍：落 die。行号 = 记录序号（1 基 → 0 基）。
        var seenCells = new HashSet<(int X, int Y)>();
        for (var r = 0; r < records.Count; r++)
        {
            var (startColumn, count, dieOffset) = records[r];
            for (var i = 0; i < count; i++)
            {
                var bin = span[dieOffset + i * DieRecordSize];
                var flag = span[dieOffset + i * DieRecordSize + 1];
                var x = startColumn - 1 + i;
                var y = r;

                if (!seenCells.Add((x, y)))
                    throw new TelV0ParseException($"坐标 ({x},{y}) 由第 {r + 1} 条记录重复写入");

                var binCode = bin.ToString(CultureInfo.InvariantCulture);
                var binClass = bin == _passBin ? NeutralBinClass.Pass
                    : bin == _failBin ? NeutralBinClass.Fail
                    : NeutralBinClass.Unknown;
                map.AddDie(new NeutralDie(x, y) { BinCode = binCode, Class = binClass });
                map.SetDieAttributes(x, y, [flag.ToString(CultureInfo.InvariantCulture)]);
                EnsureBinDefinition(map, binCode, binClass);

                if (bin != _passBin && bin != _failBin)
                    map.AddIssue("TELV0_UNKNOWN_BIN",
                        $"坐标 ({x},{y}) 的 bin {bin} 不在 Pass/Fail 映射内，已按 Unknown 保留");
            }
        }

        return map;
    }

    private static void EnsureBinDefinition(NeutralWaferMap map, string code, NeutralBinClass binClass)
    {
        if (!map.BinDefinitions.ContainsKey(code))
            map.AddBin(new NeutralBinDefinition
            {
                Code = code,
                Class = binClass,
                Description = binClass.ToString(),
            });
    }
}
