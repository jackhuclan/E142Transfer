using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;

namespace WaferMap.Import.Readers;

/// <summary>EG 图谱结构性错误（magic / 版本 / 网格 / 记录越界等无法继续解析时抛出）。</summary>
public sealed class EgParseException : Exception
{
    public EgParseException(string message) : base(message) { }
}

/// <summary>
/// Amkor 自定义二进制 EG 图谱读取器（样本：<c>10_AmkorEg_AnalyseEg.eg</c>）。
///
/// <para>注意：这不是网上流传的 EG2001/SECS 格式（那种以 <c>01 02</c> 开头），
/// 而是 Amkor 探针台导出的定长头 + 逐行变长记录的私有二进制布局。
/// 格式本身没有公开规范，本实现基于真实样本逆向，未确证的头部字段一律原样保存在
/// <see cref="NeutralWaferMap.Metadata"/>，不猜测语义、不丢信息。</para>
///
/// <para>字节序是混合的：头部标量字段为小端 u16，记录区字段为大端 u16，
/// 文件末尾 4 字节尾标记同样为大端 u32。解析时严格按偏移读取，不做字节序猜测。</para>
///
/// <para>记录布局（每条一行）：
/// <c>[u16 BE 起始列(1基)][u16 BE 行号(1基)][u16 BE die 数][u16 BE 标志=0]
/// [die 数 × bin 字节][u32 BE 尾标记=0]</c>；
/// 最后一条记录允许省略尾标记（样本即如此）。同一行允许多条记录，便于表达非连续段。</para>
///
/// <para>bin 码默认 1=Pass、2=Fail，其余数值原样保留为 bin 码但类别记为 Unknown，
/// 不猜成良品或不良；类别映射可在构造时覆盖以适配其他厂内配方。</para>
/// </summary>
public sealed class EgMapReader : IWaferMapReader
{
    /// <summary>文件头长度（字节），也是记录区起始偏移。</summary>
    public const int HeaderSize = 0x76;

    public const string ExpectedVersion = "WAFER-EG-01";

    private const int VersionOffset = 0x06;
    private const int VersionFieldLength = 12;
    private const int FieldAOffset = 0x44;
    private const int FieldBOffset = 0x4A;
    private const int RowsOffset = 0x4E;
    private const int ColumnsOffset = 0x52;
    private const int Field5AOffset = 0x5A;
    private const int RecordHeaderSize = 8;
    private const int TerminatorSize = 4;

    private readonly byte _passBin;
    private readonly byte _failBin;

    /// <param name="passBin">视为 Pass 的 bin 码；默认 1（样本口径）。</param>
    /// <param name="failBin">视为 Fail 的 bin 码；默认 2（样本口径）。</param>
    public EgMapReader(byte passBin = 1, byte failBin = 2)
    {
        _passBin = passBin;
        _failBin = failBin;
    }

    public WaferMapFormat Format => WaferMapFormat.Eg;

    public IReadOnlyList<string> SupportedExtensions => [".eg"];

    /// <summary>
    /// 头部 magic 与版本串足够独特；扩展名只作加权，避免把错误命名的文件误判为 EG。
    /// </summary>
    public double DetectConfidence(in FormatProbe probe)
    {
        var head = probe.Head.Span;
        if (head.Length < 2 || head[0] != (byte)'E' || head[1] != (byte)'G') return 0;

        var score = 0.60;
        if (head.Length >= VersionOffset + ExpectedVersion.Length &&
            Encoding.ASCII.GetString(head.Slice(VersionOffset, ExpectedVersion.Length)) == ExpectedVersion)
            score += 0.30;
        if (string.Equals(probe.Extension, ".eg", StringComparison.OrdinalIgnoreCase))
            score += 0.10;

        return Math.Min(1.0, score);
    }

    public NeutralWaferMap Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path)) throw new FileNotFoundException("EG 图谱文件不存在", path);
        return Parse(File.ReadAllBytes(path), path);
    }

    /// <summary>从内存字节解析，供测试与上游流场景使用。</summary>
    public NeutralWaferMap Parse(ReadOnlyMemory<byte> data, string sourcePath = "")
    {
        var span = data.Span;
        if (span.Length < HeaderSize)
            throw new EgParseException($"EG 文件长度 {span.Length} 不足头部最小长度 {HeaderSize}");
        if (span[0] != (byte)'E' || span[1] != (byte)'G')
            throw new EgParseException("EG magic 不匹配（前两字节应为 ASCII 'EG'）");

        var version = ReadAsciiZ(span.Slice(VersionOffset, VersionFieldLength));
        if (!string.Equals(version, ExpectedVersion, StringComparison.Ordinal))
            throw new EgParseException($"EG 版本 '{version}' 不受支持（期望 '{ExpectedVersion}'）");

        // 头部标量：小端 u16。u16 天然上限 65535，这里仍显式检查 0 值。
        var rows = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(RowsOffset, 2));
        var columns = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(ColumnsOffset, 2));
        if (rows == 0 || columns == 0)
            throw new EgParseException($"EG 网格非法：Rows={rows}, Columns={columns}（必须 > 0）");

        var map = new NeutralWaferMap
        {
            Format = WaferMapFormat.Eg,
            SourcePath = sourcePath,
            Layout = new NeutralLayout { Columns = columns, Rows = rows },
        };

        // 头部未确证字段原样保存：既不误解为物理尺寸，也不在导出时丢失。
        map.SetMeta("EgVersion", version);
        map.SetMeta("EgFieldA", ReadU16Le(span, FieldAOffset).ToString(CultureInfo.InvariantCulture));
        map.SetMeta("EgFieldB", ReadU16Le(span, FieldBOffset).ToString(CultureInfo.InvariantCulture));
        map.SetMeta("EgField5A", span[Field5AOffset].ToString(CultureInfo.InvariantCulture));
        map.SetMeta("EgRawHeader", Convert.ToHexString(span.Slice(0, HeaderSize)));

        var seenCells = new HashSet<(int X, int Y)>();
        var offset = HeaderSize;
        var recordIndex = 0;

        while (offset < span.Length)
        {
            var remaining = span.Length - offset;
            if (remaining < RecordHeaderSize)
            {
                map.AddIssue("EG_TRAILING_BYTES",
                    $"记录区尾部剩余 {remaining} 字节，不足一条完整记录头，已忽略");
                break;
            }

            recordIndex++;
            var startColumn = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(offset, 2));
            var row = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(offset + 2, 2));
            var count = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(offset + 4, 2));
            var flags = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(offset + 6, 2));
            offset += RecordHeaderSize;

            if (count > columns)
                throw new EgParseException(
                    $"第 {recordIndex} 条记录声明 {count} 颗 die，超过列数 {columns}");
            if (startColumn < 1 || startColumn + count - 1 > columns)
                throw new EgParseException(
                    $"第 {recordIndex} 条记录列范围 {startColumn}..{startColumn + count - 1} 超出 1..{columns}");
            if (row < 1 || row > rows)
                throw new EgParseException(
                    $"第 {recordIndex} 条记录行号 {row} 超出 1..{rows}");
            if (span.Length - offset < count)
                throw new EgParseException(
                    $"第 {recordIndex} 条记录（行 {row}）声明 {count} 颗 die，实际仅剩 {span.Length - offset} 字节");
            if (flags != 0)
                map.AddIssue("EG_NONZERO_FLAGS",
                    $"第 {recordIndex} 条记录（行 {row}）标志字段为 {flags}（期望 0）");

            for (var i = 0; i < count; i++)
            {
                var bin = span[offset + i];
                var x = startColumn - 1 + i;
                var y = row - 1;
                if (!seenCells.Add((x, y)))
                    throw new EgParseException($"坐标 ({x},{y}) 由第 {recordIndex} 条记录重复写入");

                var binCode = bin.ToString(CultureInfo.InvariantCulture);
                var binClass = bin == _passBin ? NeutralBinClass.Pass
                    : bin == _failBin ? NeutralBinClass.Fail
                    : NeutralBinClass.Unknown;
                map.AddDie(new NeutralDie(x, y) { BinCode = binCode, Class = binClass });
                EnsureBinDefinition(map, binCode, binClass);

                if (bin != _passBin && bin != _failBin)
                    map.AddIssue("EG_UNKNOWN_BIN",
                        $"坐标 ({x},{y}) 的 bin {bin} 不在 Pass/Fail 映射内，已按 Unknown 保留");
            }
            offset += count;

            if (span.Length - offset == 0) break; // 末条记录可省略尾标记（样本即如此）

            if (span.Length - offset < TerminatorSize)
            {
                map.AddIssue("EG_SHORT_TERMINATOR",
                    $"第 {recordIndex} 条记录（行 {row}）剩余 {span.Length - offset} 字节，不足 4 字节尾标记");
                break;
            }

            var terminator = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(offset, TerminatorSize));
            if (terminator != 0)
                map.AddIssue("EG_NONZERO_TERMINATOR",
                    $"第 {recordIndex} 条记录（行 {row}）尾标记为 0x{terminator:X8}（期望 0）");
            offset += TerminatorSize;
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

    private static ushort ReadU16Le(ReadOnlySpan<byte> span, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(offset, 2));

    private static string ReadAsciiZ(ReadOnlySpan<byte> span)
    {
        var end = span.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end >= 0 ? span[..end] : span);
    }
}
