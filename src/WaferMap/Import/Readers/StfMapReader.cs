using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Models;
using WaferMap.Stf;

namespace WaferMap.Import.Readers;

/// <summary>
/// SEMI STDF V4（Standard Test Data Format）晶圆图读取器。
///
/// STDF 不是"一张网格图"，而是一条逐 die 的测试记录流：本读取器只取构图所需的
/// FAR / MIR / WIR / PIR / PRR / MRR，其余记录（PTR / FTR / HBR / SBR 等）跳过。
///
/// 记录头固定 4 字节：<c>[REC_LEN:U16 LE][REC_TYP:U1][REC_SUB:U1]</c>，REC_LEN 不含头。
/// 字段一律小端；C*n 为"1 字节长度 + n 字节 ASCII"。
///
/// PRR 有两种落盘布局，均支持（靠结构校验区分，不靠扩展名猜）：
/// 1. <b>既有布局（Legacy）</b>：本仓库样本与 Analysis_STDFDATFile 消费的布局。
///    PART_ID(C*n) → PART_FLG(B1) → NUM_TEST(U2) → HARD_BIN(U2) → SOFT_BIN(U2)
///    → X_COORD(I2) → Y_COORD(I2) → TEST_T(U4) → PART_TXT(C*n) → 尾字节。
///    注意 HARD_BIN/SOFT_BIN 在样本里是 U2（规范为 U1），PART_FLG 紧跟 PART_ID。
/// 2. <b>规范布局（StandardV4）</b>：PART_ID(C*n) → REQUEST_ID(U2) → PART_FLG(B1)
///    → NUM_TEST(U2) → RUN_START_T(U4) → TEST_T(U4) → X_COORD(I2) → Y_COORD(I2)
///    → HARD_BIN(U1) → SOFT_BIN(U1) → PART_TXT(C*n) → FAIL_BIN(B1)。
///
/// 坐标：原始坐标按 <see cref="StfCoordinateConvention"/> 解释并整体平移到 0 基，
/// 因此负坐标与"从 100 起编"的程序都能落进同一套中性网格。STDF PRR 只列已测 die，
/// 不表达空位，本读取器不合成 Null die（与既有 STDF 入口一致）。
/// </summary>
public sealed class StfMapReader : IWaferMapReader
{
    private const byte FarTyp = 0, FarSub = 10;
    private const byte MirTyp = 1, MirSub = 10;
    private const byte WirTyp = 2, WirSub = 10;
    private const byte PirTyp = 5, PirSub = 10;
    private const byte PrrTyp = 5, PrrSub = 20;
    private const byte MrrTyp = 1, MrrSub = 20;

    private const int HeaderSize = 4;
    private const byte PartFlagFail = 0x08;
    /// <summary>PRR 坐标的合理性上限：超出即视为布局判读错误，不静默接受。</summary>
    private const int MaxCoordinate = 100_000;
    private const int MirFixedSize = 15;
    private const int WirFixedSize = 6;

    private readonly StfCoordinateConvention _convention;
    private readonly HashSet<int> _passBins;

    /// <param name="convention">X_COORD/Y_COORD 的轴约定；默认与既有 STDF 入口一致（行在前）。</param>
    /// <param name="passBins">
    /// 未置 PART_FLG bit3 时视为 Pass 的 HARD_BIN 集合；默认仅 {1}。
    /// 厂内良品 bin 不是 1 时必须显式传入，避免把多数类误当良品。
    /// </param>
    public StfMapReader(
        StfCoordinateConvention convention = StfCoordinateConvention.RowFirst,
        IEnumerable<int>? passBins = null)
    {
        _convention = convention;
        _passBins = passBins is null ? [1] : passBins.ToHashSet();
    }

    public WaferMapFormat Format => WaferMapFormat.Stf;

    public IReadOnlyList<string> SupportedExtensions => [".stdf", ".stf"];

    public double DetectConfidence(in FormatProbe probe)
    {
        var head = probe.Head.Span;
        if (head.Length < HeaderSize + 2) return 0;

        // FAR 是 STDF 唯一强制首记录，且 (TYP=0,SUB=10,LEN=2) 组合足够独特。
        var len = BinaryPrimitives.ReadUInt16LittleEndian(head);
        if (len != 2 || head[2] != FarTyp || head[3] != FarSub) return 0;

        var score = 0.50;
        var hasMir = false;
        var hasWir = false;
        var prrCount = 0;
        var offset = HeaderSize + len;
        while (TryNext(head, ref offset, out var typ, out var sub, out _))
        {
            if (typ == MirTyp && sub == MirSub) hasMir = true;
            else if (typ == WirTyp && sub == WirSub) hasWir = true;
            else if (typ == PrrTyp && sub == PrrSub) prrCount++;
        }

        if (hasMir) score += 0.20;
        if (hasWir) score += 0.05;
        if (prrCount > 0) score += 0.20;
        // FAR 之后一条构图记录都没有：只给低于阈值的分，不让截断文件冒充完整图谱。
        if (!hasMir && prrCount == 0) return 0.20;

        var ext = probe.Extension;
        if (string.Equals(ext, ".stdf", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".stf", StringComparison.OrdinalIgnoreCase))
            score += 0.05;

        return Math.Min(1.0, score);
    }

    public NeutralWaferMap Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path)) throw new FileNotFoundException("STDF 文件不存在", path);

        var data = File.ReadAllBytes(path);
        return Parse(data, path);
    }

    /// <summary>从内存字节解析，供测试与上游流场景使用。</summary>
    public NeutralWaferMap Parse(ReadOnlyMemory<byte> data, string sourcePath = "")
    {
        var span = data.Span;
        if (span.Length < HeaderSize + 2)
            throw new StfParseException($"STDF 长度 {span.Length} 不足 FAR 记录最小长度");

        var farLen = BinaryPrimitives.ReadUInt16LittleEndian(span);
        if (farLen != 2 || span[2] != FarTyp || span[3] != FarSub)
            throw new StfParseException("缺少 FAR(TYP=0,SUB=10,LEN=2) 首记录，不是合法的 STDF 文件");

        var map = new NeutralWaferMap
        {
            Format = Format,
            SourcePath = sourcePath,
            SubstrateType = SubstrateType.Wafer,
        };

        map.SetMeta("FarMff", span[HeaderSize].ToString(CultureInfo.InvariantCulture));
        map.SetMeta("FarVersion", span[HeaderSize + 1].ToString(CultureInfo.InvariantCulture));
        if (span[HeaderSize + 1] != 4)
            map.AddIssue("STDF_FAR_VERSION",
                $"FAR VERS={span[HeaderSize + 1]}（预期 4），按 STDF V4 字段顺序解析，须确认文件版本");

        // 先收集原始 PRR，再统一求坐标范围并平移到 0 基：
        // 这样负坐标或"从 100 起编"的程序都不会被硬编码的 -1 平移错位。
        var rawPrrs = new List<PrrFields>();
        var layoutUsed = new HashSet<string>(StringComparer.Ordinal);
        var duplicateCount = 0;
        var invalidPrrCount = 0;
        var truncated = false;

        var offset = HeaderSize + farLen;
        while (TryNext(span, ref offset, out var typ, out var sub, out var body))
        {
            if (typ == MirTyp && sub == MirSub) ParseMir(map, body);
            else if (typ == WirTyp && sub == WirSub) ParseWir(map, body);
            else if (typ == PirTyp && sub == PirSub) ParsePir(map, body);
            else if (typ == MrrTyp && sub == MrrSub) ParseMrr(map, body);
            else if (typ == PrrTyp && sub == PrrSub)
            {
                if (TryParsePrr(body, out var fields))
                {
                    rawPrrs.Add(fields);
                    layoutUsed.Add(fields.Layout);
                }
                else invalidPrrCount++;
            }
            // PTR/FTR/HBR/SBR/WCR 等记录不参与构图，按 REC_LEN 跳过即可。
        }

        if (offset < span.Length)
        {
            truncated = true;
            map.AddIssue("STDF_TRUNCATED",
                $"记录在 0x{offset:X} 处中断：剩余 {span.Length - offset} 字节不足一条完整记录，" +
                "已按已读到的 PRR 构图，尾部 die 可能缺失");
        }

        map.SetMeta("PrrLayout", string.Join(",", layoutUsed.OrderBy(x => x, StringComparer.Ordinal)));
        map.SetMeta("PrrCount", rawPrrs.Count.ToString(CultureInfo.InvariantCulture));

        if (rawPrrs.Count == 0)
        {
            map.AddIssue("STDF_NO_PRR", "文件中没有可解析的 PRR 记录，无法构图", isWarning: false);
            return map;
        }

        var minRawX = rawPrrs.Min(p => p.X);
        var maxRawX = rawPrrs.Max(p => p.X);
        var minRawY = rawPrrs.Min(p => p.Y);
        var maxRawY = rawPrrs.Max(p => p.Y);

        var columns = _convention == StfCoordinateConvention.RowFirst
            ? maxRawY - minRawY + 1
            : maxRawX - minRawX + 1;
        var rows = _convention == StfCoordinateConvention.RowFirst
            ? maxRawX - minRawX + 1
            : maxRawY - minRawY + 1;
        if (rows > 100_000 || columns > 100_000)
        {
            map.AddIssue("STDF_GRID_TOO_LARGE",
                $"PRR 坐标跨度 {columns}×{rows} 超出合理网格上限，已放弃构图", isWarning: false);
            return map;
        }

        map.Layout = new NeutralLayout
        {
            Columns = columns,
            Rows = rows,
        };

        // 显式说明未从 STDF 得到的信息，避免下游把默认值当事实。
        map.AddIssue("STDF_NO_PITCH",
            "STDF PRR 不携带 die 间距与晶圆尺寸，StepSizeX/Y 保持 0；" +
            "导出 SINF/G85/KLARF 等要求 pitch 的格式前须从配方补齐");
        map.AddIssue("STDF_ORIGIN_ASSUMED",
            "STDF 无 OriginLocation/AxisDirection/Flat 字段，中性模型取默认值；" +
            "上机比对前须用已知方位的晶圆复核");

        var occupied = new HashSet<(int X, int Y)>();
        var hardBins = new HashSet<int>();
        foreach (var prr in rawPrrs)
        {
            var (col, row) = _convention == StfCoordinateConvention.RowFirst
                ? (prr.Y - minRawY, prr.X - minRawX)
                : (prr.X - minRawX, prr.Y - minRawY);

            var cell = (col, row);
            if (!occupied.Add(cell))
            {
                duplicateCount++;
                continue;
            }

            var cls = (prr.Flags & PartFlagFail) != 0
                ? NeutralBinClass.Fail
                : _passBins.Contains(prr.HardBin)
                    ? NeutralBinClass.Pass
                    : NeutralBinClass.Unknown;

            if (cls == NeutralBinClass.Unknown)
                hardBins.Add(prr.HardBin);

            map.AddDie(new NeutralDie(col, row)
            {
                BinCode = prr.HardBin.ToString(CultureInfo.InvariantCulture),
                Class = cls,
            });
            map.AddBin(new NeutralBinDefinition
            {
                Code = prr.HardBin.ToString(CultureInfo.InvariantCulture),
                Description = $"HARD_BIN {prr.HardBin} / SOFT_BIN {prr.SoftBin}" +
                              ((prr.Flags & PartFlagFail) != 0 ? " (PART_FLG FAIL)" : string.Empty),
                Class = cls,
            });
        }

        if (duplicateCount > 0)
            map.AddIssue("STDF_DUPLICATE_COORD",
                $"{duplicateCount} 条 PRR 落在同一格位，已保留首条；" +
                "通常是重复测试或多 site 同坐标输出，须确认是否应舍弃 site 维度");
        if (invalidPrrCount > 0)
            map.AddIssue("STDF_INVALID_PRR",
                $"{invalidPrrCount} 条 PRR 字段布局无法判读或坐标非法，已跳过");
        if (hardBins.Count > 0)
            map.AddIssue("STDF_UNKNOWN_HARD_BIN",
                $"HARD_BIN {string.Join(",", hardBins.Order())} 未置 FAIL 位且不在 PassBins 中，" +
                "按 Unknown 保留（不猜成良品）");
        if (!truncated && rawPrrs.Count < (long)rows * columns)
            map.AddIssue("STDF_NO_EMPTY_DIES",
                $"PRR 共 {rawPrrs.Count} 条，网格 {columns}×{rows} 中缺位不补 Null；" +
                "STDF 只表达已测 die，空位需由晶圆外形或配方另行提供");

        return map;
    }

    // ---------- MIR / WIR / PIR / MRR ----------

    private static void ParseMir(NeutralWaferMap map, ReadOnlySpan<byte> body)
    {
        if (body.Length < MirFixedSize)
        {
            map.AddIssue("STDF_MIR_SHORT", $"MIR 仅 {body.Length} 字节（预期 ≥ {MirFixedSize}），头部字段未解析");
            return;
        }

        map.SetMeta("MirSetupT", ReadU32(body, 0).ToString(CultureInfo.InvariantCulture));
        map.SetMeta("MirStartT", ReadU32(body, 4).ToString(CultureInfo.InvariantCulture));
        map.SetMeta("MirStatNum", body[8].ToString(CultureInfo.InvariantCulture));

        // 固定段之后的 C*n 序列：按 STDF MIR 次序命名前 8 个，其余保留为 Mir.CnN。
        string[] names =
        [
            "Mir.LotId", "Mir.PartType", "Mir.JobId", "Mir.JobRev",
            "Mir.SblotId", "Mir.OperatorId", "Mir.ProcId", "Mir.ProcRev",
        ];
        var cursor = MirFixedSize;
        var index = 0;
        while (cursor < body.Length)
        {
            var n = body[cursor++];
            if (cursor + n > body.Length)
            {
                map.AddIssue("STDF_MIR_STRING_TRUNCATED", "MIR 尾部 C*n 长度越界，后续字段未解析");
                break;
            }
            var text = Ascii(body.Slice(cursor, n));
            cursor += n;
            var key = index < names.Length ? names[index] : $"Mir.Cn{index + 1}";
            map.SetMeta(key, text);

            // 既有 STDF 入口不读 MIR；这里把最常用三项提升到中性模型，便于导出回填。
            if (index == 0 && text.Length > 0) map.LotId = text;
            if (index == 1 && text.Length > 0) map.DeviceId = text;
            if (index == 2 && text.Length > 0) map.SetMeta("JobId", text);
            index++;
        }
    }

    private static void ParseWir(NeutralWaferMap map, ReadOnlySpan<byte> body)
    {
        if (body.Length < WirFixedSize)
        {
            map.AddIssue("STDF_WIR_SHORT", $"WIR 仅 {body.Length} 字节（预期 ≥ {WirFixedSize}），晶圆 ID 未解析");
            return;
        }

        map.SetMeta("Wir.HeaderNum", body[0].ToString(CultureInfo.InvariantCulture));
        map.SetMeta("Wir.SiteNum", body[1].ToString(CultureInfo.InvariantCulture));
        map.SetMeta("Wir.StartT", ReadU32(body, 2).ToString(CultureInfo.InvariantCulture));

        var cursor = WirFixedSize;
        if (cursor < body.Length)
        {
            var n = body[cursor++];
            if (cursor + n <= body.Length)
            {
                map.SubstrateId = Ascii(body.Slice(cursor, n));
                map.SetMeta("Wir.WaferId", map.SubstrateId);
            }
            else map.AddIssue("STDF_WIR_STRING_TRUNCATED", "WIR 的 WAFER_ID(C*n) 长度越界，已忽略");
        }
    }

    private static void ParsePir(NeutralWaferMap map, ReadOnlySpan<byte> body)
    {
        if (body.Length < 2) return;
        map.SetMeta("Pir.HeaderNum", body[0].ToString(CultureInfo.InvariantCulture));
        map.SetMeta("Pir.SiteNum", body[1].ToString(CultureInfo.InvariantCulture));
    }

    private static void ParseMrr(NeutralWaferMap map, ReadOnlySpan<byte> body)
    {
        if (body.Length < 4) return;
        map.SetMeta("Mrr.FinishT", ReadU32(body, 0).ToString(CultureInfo.InvariantCulture));
    }

    // ---------- PRR 双布局判读 ----------

    private static bool TryParsePrr(ReadOnlySpan<byte> body, out PrrFields fields)
    {
        if (TryParseLegacyPrr(body, out fields)) return true;
        if (TryParseStandardPrr(body, out fields)) return true;
        fields = default;
        return false;
    }

    /// <summary>既有（样本）布局：PART_ID → PART_FLG → NUM_TEST → HARD_BIN(U2) → …</summary>
    private static bool TryParseLegacyPrr(ReadOnlySpan<byte> body, out PrrFields fields)
    {
        fields = default;
        var cursor = CnCursor(body, 0);
        if (cursor < 0 || cursor + 16 > body.Length) return false;

        var hardBin = ReadU16(body, cursor + 3);
        var softBin = ReadU16(body, cursor + 5);
        var x = ReadI16(body, cursor + 7);
        var y = ReadI16(body, cursor + 9);
        if (!ValidBins(hardBin, softBin) || !ValidCoords(x, y)) return false;

        var txtCursor = cursor + 15;
        if (txtCursor >= body.Length) return false;
        var n = body[txtCursor++];
        if (txtCursor + n > body.Length || !IsPrintable(body.Slice(txtCursor, n))) return false;

        // 结构必须恰好用完整条记录（样本尾部还有 1 字节 PART_FIX 占位）。
        var consumed = txtCursor + n;
        if (consumed != body.Length && consumed + 1 != body.Length) return false;

        fields = new PrrFields(hardBin, softBin, x, y, body[cursor],
            Ascii(body.Slice(txtCursor, n)), "Legacy");
        return true;
    }

    /// <summary>STDF V4 规范布局：PART_ID → REQUEST_ID(U2) → PART_FLG(B1) → …</summary>
    private static bool TryParseStandardPrr(ReadOnlySpan<byte> body, out PrrFields fields)
    {
        fields = default;
        var cursor = CnCursor(body, 0);
        if (cursor < 0 || cursor + 20 > body.Length) return false;

        var flags = body[cursor + 2];
        var x = ReadI16(body, cursor + 13);
        var y = ReadI16(body, cursor + 15);
        var hardBin = body[cursor + 17];
        var softBin = body[cursor + 18];
        if (!ValidBins(hardBin, softBin) || !ValidCoords(x, y)) return false;

        var txtCursor = cursor + 19;
        var n = body[txtCursor++];
        if (txtCursor + n > body.Length || !IsPrintable(body.Slice(txtCursor, n))) return false;

        var consumed = txtCursor + n;
        if (consumed != body.Length && consumed + 1 != body.Length) return false;

        fields = new PrrFields(hardBin, softBin, x, y, flags,
            Ascii(body.Slice(txtCursor, n)), "StandardV4");
        return true;
    }

    /// <summary>C*n 之后的光标位置；长度越界返回 -1。</summary>
    private static int CnCursor(ReadOnlySpan<byte> body, int start)
    {
        if (start >= body.Length) return -1;
        var next = start + 1 + body[start];
        return next <= body.Length ? next : -1;
    }

    private static bool ValidBins(int hardBin, int softBin) =>
        hardBin is >= 0 and <= ushort.MaxValue && softBin is >= 0 and <= ushort.MaxValue;

    private static bool ValidCoords(int x, int y) =>
        x != 0 && y != 0 && Math.Abs(x) <= MaxCoordinate && Math.Abs(y) <= MaxCoordinate;

    private static bool IsPrintable(ReadOnlySpan<byte> span)
    {
        foreach (var b in span)
            if (b is < 0x20 or > 0x7E) return false;
        return true;
    }

    private static string Ascii(ReadOnlySpan<byte> span)
    {
        var chars = new char[span.Length];
        for (var i = 0; i < span.Length; i++)
            chars[i] = span[i] is >= 0x20 and <= 0x7E ? (char)span[i] : ' ';
        return new string(chars).Trim();
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));

    private static short ReadI16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset, 2));

    private static uint ReadU32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));

    /// <summary>读下一条记录；长度非法或越界时返回 false，调用方据此报告截断。</summary>
    private static bool TryNext(
        ReadOnlySpan<byte> data, ref int offset,
        out byte typ, out byte sub, out ReadOnlySpan<byte> body)
    {
        typ = 0;
        sub = 0;
        body = default;
        if (offset + HeaderSize > data.Length) return false;
        var len = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
        if (len == 0 || offset + HeaderSize + len > data.Length) return false;
        typ = data[offset + 2];
        sub = data[offset + 3];
        body = data.Slice(offset + HeaderSize, len);
        offset += HeaderSize + len;
        return true;
    }

    private readonly record struct PrrFields(
        int HardBin, int SoftBin, int X, int Y, byte Flags, string PartText, string Layout);
}

/// <summary>STDF 结构性错误（不是文件头、或字段布局不可解析）。</summary>
public sealed class StfParseException : Exception
{
    public StfParseException(string message) : base(message) { }
    public StfParseException(string message, Exception inner) : base(message, inner) { }
}
