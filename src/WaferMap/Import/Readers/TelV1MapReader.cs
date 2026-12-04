using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;

namespace WaferMap.Import.Readers;

/// <summary>TelV1 图谱结构性错误（长度 / 行数 / 行头 / 记录越界等无法继续解析时抛出）。</summary>
public sealed class TelV1ParseException : Exception
{
    public TelV1ParseException(string message) : base(message) { }
}

/// <summary>
/// 东京电子（TEL）P8 V1 私有二进制图谱读取器（样本：
/// <c>03_TelV1_AnalysisSinf2_AnalysisTelSinfDATFile_v1.RMP</c>）。
///
/// <para>布局（全部整数、无浮点，故不存在单位换算或精度损失）：
/// <c>[u16 LE 行数] + 行数 × ( [u32 LE 起始列 1基][u16 LE 本行 die 数]
/// + die 数 × [4 字节 Parity 位域][u8 dieData] )</c>。</para>
///
/// <para>bin 由 4 字节 Parity 位域按 <see cref="ParityModeBin"/> 解码：data1..data4
/// 中第一颗取值为 2 的幂（1..128）的字节决定 bin（data1→0..7、data2→8..15、
/// data3→16..23、data4→24..31）。产线样本把 data1 写成 <c>1 &lt;&lt; bin</c>，
/// 于是良品(bin=1)→0x02、缺陷(bin=2)→0x04；若误把 data1 直接当 bin 读会整体偏移 1。</para>
///
/// <para>第 5 字节 dieData 的 bit0=1 表示 Fail（与 bin 判定独立）。样本中恰为
/// <c>bin==1 ? 0 : 1</c>；209(0xD1) 在参考实现中表示 Forbidden die。本读取器
/// 以 bin 判级、dieData 原样保存为 die 属性，语义冲突记告警，不静默猜测。</para>
///
/// <para>网格不显式声明列数：Rows=行数，Columns=所有行 die 数的最大值，
/// 起始列基准 minFirstX=最宽行的起始列。三者经
/// <c>Metadata["TelV1GridInferred"]="true"</c> 标记，调用方有权威网格时可覆盖。</para>
/// </summary>
public sealed class TelV1MapReader : IWaferMapReader
{
    /// <summary>文件头长度（字节）：u16 LE 行数。</summary>
    public const int HeaderSize = 2;

    /// <summary>每行固定头长度：u32 LE 起始列 + u16 LE die 数。</summary>
    public const int RowHeaderSize = 6;

    /// <summary>每颗 die 固定长度：4 字节 Parity 位域 + 1 字节 dieData。</summary>
    public const int DieRecordSize = 5;

    /// <summary>Parity 位域在中性模型中的属性列名（u32 LE 十进制字符串）。</summary>
    public const string BinDataAttribute = "TelV1BinData";

    /// <summary>dieData 字节在中性模型中的属性列名（u8 十进制字符串）。</summary>
    public const string DieDataAttribute = "TelV1DieData";

    private const int MaxGridDimension = 65535;
    private const byte ForbiddenDieData = 209;

    private readonly byte _passBin;
    private readonly byte _failBin;

    /// <param name="passBin">视为 Pass 的 bin 码；默认 1（样本口径）。</param>
    /// <param name="failBin">视为 Fail 的 bin 码；默认 2（样本口径）。</param>
    public TelV1MapReader(byte passBin = 1, byte failBin = 2)
    {
        _passBin = passBin;
        _failBin = failBin;
    }

    public WaferMapFormat Format => WaferMapFormat.TelV1;

    public IReadOnlyList<string> SupportedExtensions => [".rmp", ".dat"];

    /// <summary>
    /// 无 magic，靠结构自洽识别：行数合理 + 逐行头可完整走完 + 4 字节位域呈 2 的幂模式。
    /// 与 TelV0（ASCII magic）和 TSK DAT（"OP" 头）在内容上互不重叠。
    /// </summary>
    public double DetectConfidence(in FormatProbe probe)
    {
        var head = probe.Head.Span;
        if (head.Length < HeaderSize + RowHeaderSize) return 0;

        var rowCount = BinaryPrimitives.ReadUInt16LittleEndian(head[..HeaderSize]);
        if (rowCount is < 1 or > MaxGridDimension) return 0;

        var score = 0.30;
        var offset = HeaderSize;
        var walkedRows = 0;
        var parityHits = 0;
        var paritySeen = 0;

        for (var r = 0; r < rowCount; r++)
        {
            if (head.Length - offset < RowHeaderSize) break;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(offset + 4, 2));
            if (count > MaxGridDimension) break;

            var dieStart = offset + RowHeaderSize;
            var next = (long)dieStart + (long)count * DieRecordSize;
            if (next > head.Length + DieRecordSize) break; // 允许文件头快照在行尾截断

            walkedRows++;
            // 只抽样校验头快照内完整可见的 die 记录。
            for (var i = 0; i < count; i++)
            {
                var rec = dieStart + i * DieRecordSize;
                if (rec + 4 > head.Length) break;
                paritySeen++;
                if (IsParityPowerOfTwo(BinaryPrimitives.ReadUInt32LittleEndian(head.Slice(rec, 4))))
                    parityHits++;
            }
            offset = (int)next;
        }

        if (walkedRows == 0) return 0;
        score += 0.30;
        if (paritySeen > 0 && parityHits == paritySeen) score += 0.25;
        else if (parityHits > 0) score += 0.12;

        var ext = probe.Extension?.ToLowerInvariant();
        if (ext is ".rmp") score += 0.10;
        else if (ext is ".dat") score += 0.05;

        // 头较小、仅能 Partial 走完时留 0.05 余量；完整走完给满分。
        if (offset == head.Length) score += 0.05;
        return Math.Min(1.0, score);
    }

    public NeutralWaferMap Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path)) throw new FileNotFoundException("TelV1 图谱文件不存在", path);
        return Parse(File.ReadAllBytes(path), path);
    }

    /// <summary>从内存字节解析，供测试与上游流场景使用。</summary>
    public NeutralWaferMap Parse(ReadOnlyMemory<byte> data, string sourcePath = "")
    {
        var span = data.Span;
        if (span.Length < HeaderSize + RowHeaderSize)
            throw new TelV1ParseException(
                $"TelV1 文件长度 {span.Length} 不足最小长度 {HeaderSize + RowHeaderSize}");

        var rowCount = BinaryPrimitives.ReadUInt16LittleEndian(span[..HeaderSize]);
        if (rowCount == 0)
            throw new TelV1ParseException("TelV1 行数声明为 0（文件头 u16 LE 必须 > 0）");

        // 第一遍：走完所有行头，校验结构并推断网格。避免边解析边发现越界留下半截数据。
        var rows = new List<(int StartColumn, int Count, int DieOffset)>(rowCount);
        var offset = HeaderSize;
        for (var r = 0; r < rowCount; r++)
        {
            if (span.Length - offset < RowHeaderSize)
                throw new TelV1ParseException(
                    $"第 {r + 1}/{rowCount} 行剩余 {span.Length - offset} 字节，不足 {RowHeaderSize} 字节行头");

            var startColumn = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(offset, 4));
            var count = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(offset + 4, 2));

            if (startColumn is < 1 or > MaxGridDimension)
                throw new TelV1ParseException(
                    $"第 {r + 1} 行起始列 {startColumn} 超出 1..{MaxGridDimension}");
            if ((long)startColumn + count - 1 > MaxGridDimension)
                throw new TelV1ParseException(
                    $"第 {r + 1} 行列范围 {startColumn}..{startColumn + count - 1} 超过 {MaxGridDimension}");

            var dieOffset = offset + RowHeaderSize;
            if (span.Length - dieOffset < (long)count * DieRecordSize)
                throw new TelV1ParseException(
                    $"第 {r + 1} 行声明 {count} 颗 die，实际仅剩 {span.Length - dieOffset} 字节" +
                    $"（需 {count * DieRecordSize} 字节）");

            rows.Add(((int)startColumn, count, dieOffset));
            offset = dieOffset + count * DieRecordSize;
        }

        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        if (columns <= 0)
            throw new TelV1ParseException("TelV1 所有行 die 数均为 0，无有效图谱数据");

        // 起始列基准取"最宽的那一行"，与参考实现 minFirstX 口径一致；
        // 极端情况下首列大于 255 时按参考实现的 +256 回绕规则处理。
        var widest = rows.First(r => r.Count == columns);
        var minFirstX = widest.StartColumn;
        var map = new NeutralWaferMap
        {
            Format = WaferMapFormat.TelV1,
            SourcePath = sourcePath,
            Layout = new NeutralLayout { Columns = columns, Rows = rows.Count },
        };

        map.SetMeta("TelV1RowCount", rowCount.ToString(CultureInfo.InvariantCulture));
        map.SetMeta("TelV1MinFirstX", minFirstX.ToString(CultureInfo.InvariantCulture));
        map.SetMeta("TelV1GridInferred", "true");
        map.SetDieAttributeColumns([BinDataAttribute, DieDataAttribute]);

        if (offset < span.Length)
            map.AddIssue("TELV1_TRAILING_BYTES",
                $"行记录区尾部剩余 {span.Length - offset} 字节，未纳入解析");

        var seenCells = new HashSet<(int X, int Y)>();
        for (var r = 0; r < rows.Count; r++)
        {
            var (startColumn, count, dieOffset) = rows[r];
            var firstX = startColumn;
            if (firstX < minFirstX) firstX += 256; // 参考实现的 1 字节回绕

            for (var i = 0; i < count; i++)
            {
                var rec = dieOffset + i * DieRecordSize;
                var binData = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(rec, 4));
                var dieData = span[rec + 4];
                var x = firstX - minFirstX + i;
                var y = r;

                if (x < 0 || x >= columns)
                    throw new TelV1ParseException(
                        $"第 {r + 1} 行第 {i + 1} 颗 die 换算坐标 X={x} 超出网格 0..{columns - 1}");
                if (!seenCells.Add((x, y)))
                    throw new TelV1ParseException($"坐标 ({x},{y}) 由多条记录重复写入");

                var bin = DecodeBin(binData);
                var binCode = bin.ToString(CultureInfo.InvariantCulture);
                var binClass = bin == _passBin ? NeutralBinClass.Pass
                    : bin == _failBin ? NeutralBinClass.Fail
                    : NeutralBinClass.Unknown;
                map.AddDie(new NeutralDie(x, y) { BinCode = binCode, Class = binClass });
                map.SetDieAttributes(x, y,
                [
                    binData.ToString(CultureInfo.InvariantCulture),
                    dieData.ToString(CultureInfo.InvariantCulture),
                ]);
                EnsureBinDefinition(map, binCode, binClass);

                if (!IsParityPowerOfTwo(binData))
                    map.AddIssue("TELV1_UNKNOWN_PARITY",
                        $"坐标 ({x},{y}) 的 Parity 位域 0x{binData:X8} 无 2 的幂模式，已按 bin 0 处理");
                if (bin != _passBin && bin != _failBin)
                    map.AddIssue("TELV1_UNKNOWN_BIN",
                        $"坐标 ({x},{y}) 的 bin {bin} 不在 Pass/Fail 映射内，已按 Unknown 保留");
                if (dieData == ForbiddenDieData)
                    map.AddIssue("TELV1_FORBIDDEN_DIE",
                        $"坐标 ({x},{y}) 的 dieData={dieData}（参考实现中的 Forbidden die），" +
                        "已原样保留属性，请按厂内配方复核类别");
                else if (((dieData & 1) == 0) != (binClass == NeutralBinClass.Pass))
                    map.AddIssue("TELV1_FLAG_CLASS_MISMATCH",
                        $"坐标 ({x},{y}) 的 dieData bit0 与 bin {bin} 的判定不一致，已以 bin 为准");
            }
        }

        return map;
    }

    /// <summary>
    /// 参考实现 ParityModeBin：data1..data4 中第一颗 2 的幂字节决定 bin 区段。
    /// 无匹配时参考实现返回 0，这里保持同口径并以告警提示。
    /// </summary>
    public static int DecodeBin(uint binData)
    {
        var bytes = new[] { (byte)binData, (byte)(binData >> 8), (byte)(binData >> 16), (byte)(binData >> 24) };
        for (var i = 0; i < bytes.Length; i++)
        {
            var v = bytes[i];
            if (v == 0) continue;
            if ((v & (v - 1)) != 0) continue; // 非 2 的幂
            return i * 8 + BitOperations.Log2((uint)v);
        }
        return 0;
    }

    /// <summary>把 bin 码编码为 Parity 位域（1 &lt;&lt; bin），供写出侧复用。</summary>
    public static uint EncodeBinData(int bin) =>
        bin is >= 0 and <= 31 ? 1u << bin : 0u;

    private static bool IsParityPowerOfTwo(uint v)
    {
        if (v == 0) return false;
        var bytes = new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) };
        foreach (var b in bytes)
            if (b != 0 && (b & (b - 1)) == 0) return true;
        return false;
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
