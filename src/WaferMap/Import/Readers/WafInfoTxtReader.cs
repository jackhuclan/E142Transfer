using System.Globalization;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Models;

namespace WaferMap.Import.Readers;

/// <summary>
/// Wafer Information TXT 图谱读取器。
///
/// 文件结构（纯文本，源文件使用 CR-only 换行，解析时兼容 CR/LF/CRLF）：
/// <code>
/// ============ Wafer Information() ===========
/// DEVICE:PRRBD000011DHCFEAEBSB2
/// LOT NO:P5120064
/// WAFER NO:P5120064-15
/// Flat Dir:Bottom
/// ROWCT:73
/// COLCT:207
/// Step pitch X:
/// Step pitch Y:
/// ARRAY X:
/// ARRAY Y:
/// XDIES:695
/// YDIES:1880
/// GDPW:10924
/// PASS DIE:9758
/// FAIL DIE:1166
/// YIELD:89.33 %
/// Wafer Size:6
/// Bin1:9758
/// Bin2:1166
/// （若干空行）
/// . . . 等长字符网格 . . .      ← 每行等宽；数字 = bin 码，'.' = 空位
/// </code>
///
/// 解析规则：
/// - 题头为 Key:Value 形态；网格行是只含数字与 '.' 的行，按此切分题头与数据；
/// - 网格实际尺寸可能比 ROWCT/COLCT 声明大一圈（外圈空位边框），剥离全空边框后
///   再与声明尺寸校验；仍不符时报 ERROR 但不中断，按实际网格继续解析；
/// - bin 语义（Pass/Fail）文件不直接声明，按「计数对账」推断：
///   BinN 计数与 PASS DIE 唯一相等 → Pass；与 FAIL DIE 唯一相等 → Fail；
///   对不上或多义（计数相同/多个候选）判 Unknown 并告警——宁可漏判不误判；
/// - '.' 为空位判 Null；XDIES/YDIES 为 die 物理尺寸（µm），同步填入 StepSize。
/// </summary>
public sealed class WafInfoTxtReader : IWaferMapReader
{
    /// <summary>解析问题代码，便于测试与 UI 精确匹配。</summary>
    public static class IssueCodes
    {
        public const string ReadFail = "WAFINFO_READ_FAIL";
        public const string NoGrid = "WAFINFO_NO_GRID";
        public const string MissingKey = "WAFINFO_MISSING_KEY";
        public const string BadKeyValue = "WAFINFO_BAD_KEY_VALUE";
        public const string DimMismatch = "WAFINFO_DIM_MISMATCH";
        public const string RowWidth = "WAFINFO_ROW_WIDTH";
        public const string BorderTrimmed = "WAFINFO_BORDER_TRIMMED";
        public const string NoBins = "WAFINFO_NO_BINS";
        public const string BinClassAmbiguous = "WAFINFO_BIN_CLASS_AMBIGUOUS";
        public const string BinCountMismatch = "WAFINFO_BIN_COUNT_MISMATCH";
        public const string CountMismatch = "WAFINFO_COUNT_MISMATCH";
    }

    /// <summary>网格行允许的字符集：数字 bin 码与空位 '.'。</summary>
    private const string GridCharset = "0123456789.";
    private const char EmptyMark = '.';

    public WaferMapFormat Format => WaferMapFormat.WafInfoTxt;

    public IReadOnlyList<string> SupportedExtensions => [".txt"];

    public double DetectConfidence(in FormatProbe probe)
    {
        var head = probe.HeadText;

        // 特征一：标志性题头行 "Wafer Information"，是本格式最强的判别依据。
        var hasMarker = head.Contains("Wafer Information", StringComparison.OrdinalIgnoreCase);

        // 特征二：声明键 ROWCT / COLCT（行数/列数），本格式特有写法（无空格紧贴冒号）。
        var hasRowColKeys = head.Contains("ROWCT:", StringComparison.Ordinal)
            && head.Contains("COLCT:", StringComparison.Ordinal);

        if (!hasMarker && !hasRowColKeys) return 0;

        var score = hasMarker ? 0.70 : 0.50;
        if (hasRowColKeys) score += 0.15;
        if (head.Contains("PASS DIE", StringComparison.OrdinalIgnoreCase)) score += 0.05;
        if (head.Contains("GDPW", StringComparison.OrdinalIgnoreCase)) score += 0.05;

        var ext = probe.Extension?.ToLowerInvariant();
        if (ext is ".txt") score += 0.02;
        return Math.Min(1.0, score);
    }

    public NeutralWaferMap Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var map = new NeutralWaferMap
        {
            Format = Format,
            SourcePath = path,
            SubstrateType = SubstrateType.Wafer,
        };

        string[] lines;
        try
        {
            lines = SplitLines(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            map.AddIssue(IssueCodes.ReadFail, $"文件读取失败：{ex.Message}", isWarning: false);
            return map;
        }

        // ---------- 1. 题头 / 网格切分：网格行 = 只含数字与 '.' 的非空行 ----------
        var gridRows = lines.Where(IsGridLine).ToArray();
        if (gridRows.Length == 0)
        {
            map.AddIssue(IssueCodes.NoGrid,
                "未找到字符网格数据段（只含数字与 '.' 的行），不是 Wafer Information TXT 图谱格式",
                isWarning: false);
            return map;
        }

        // ---------- 2. 题头键值解析 ----------
        var header = ParseHeader(lines, map);

        var rowsDeclared = GetInt(header, "ROWCT");
        var colsDeclared = GetInt(header, "COLCT");
        if (rowsDeclared is null || colsDeclared is null)
        {
            map.AddIssue(IssueCodes.MissingKey,
                $"题头缺少{(rowsDeclared is null ? " ROWCT" : string.Empty)}" +
                $"{(rowsDeclared is null && colsDeclared is null ? " /" : string.Empty)}" +
                $"{(colsDeclared is null ? " COLCT" : string.Empty)} 声明，无法校验网格尺寸");
        }

        // ---------- 3. 元数据填充 ----------
        map.DeviceId = header.GetValueOrDefault("DEVICE", string.Empty);
        map.LotId = header.GetValueOrDefault("LOT NO", string.Empty);
        map.SubstrateId = header.GetValueOrDefault("WAFER NO", string.Empty);
        if (map.SubstrateId.Length == 0)
            map.SubstrateId = Path.GetFileNameWithoutExtension(path);

        foreach (var (key, value) in header)
            map.SetMeta(key, value);

        // XDIES / YDIES 是 die 物理尺寸（µm），与 SINF 同名键语义一致。
        var dieSizeX = GetDouble(header, "XDIES");
        var dieSizeY = GetDouble(header, "YDIES");
        if (dieSizeX is { } dx && dx > 0) map.DieSizeX = dx;
        if (dieSizeY is { } dy && dy > 0) map.DieSizeY = dy;

        var passDeclared = GetInt(header, "PASS DIE");
        var failDeclared = GetInt(header, "FAIL DIE");
        var gdpw = GetInt(header, "GDPW");

        // ---------- 4. 网格尺寸校验与空位边框剥离 ----------
        var width = gridRows.Max(l => l.Length);
        if (gridRows.Any(l => l.Length != width))
        {
            var bad = gridRows.Count(l => l.Length != width);
            map.AddIssue(IssueCodes.RowWidth,
                $"{bad} 行网格宽度与最长行 {width} 不一致，缺失字符按空位 '.' 处理");
        }

        var trimmed = TrimNullBorder(gridRows, width, out var borderCells);
        if (borderCells > 0)
            map.AddIssue(IssueCodes.BorderTrimmed,
                $"网格外圈剥离了 {borderCells} 个空位边框格（常见于源文件比声明阵列大一圈）");

        var gridHeight = trimmed.Length;
        var gridWidth = trimmed.Length > 0 ? trimmed[0].Length : 0;

        if (rowsDeclared is { } r && colsDeclared is { } c && (gridHeight != r || gridWidth != c))
        {
            map.AddIssue(IssueCodes.DimMismatch,
                $"网格尺寸 {gridHeight} 行 × {gridWidth} 列与题头声明 ROWCT:{r} / COLCT:{c} 不符，" +
                "已按实际网格解析，请核对文件是否完整",
                isWarning: false);
        }

        // ---------- 5. bin 语义推断（计数对账） ----------
        var binCounts = header.Where(kv => kv.Key.StartsWith("Bin", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(kv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            .Select(kv => (Code: kv.Key[3..], Count: int.Parse(kv.Value, CultureInfo.InvariantCulture)))
            .OrderBy(b => b.Code, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (binCounts.Length == 0)
        {
            map.AddIssue(IssueCodes.NoBins,
                "题头未声明任何 BinN 计数，所有 bin 判 Unknown（GoodDies 为空）");
        }

        var classOf = InferBinClasses(binCounts, passDeclared, failDeclared, map);

        // ---------- 6. 网格解码 ----------
        map.Layout = new NeutralLayout
        {
            Columns = gridWidth,
            Rows = gridHeight,
            StepSizeX = map.DieSizeX,
            StepSizeY = map.DieSizeY,
            OriginLocation = OriginLocation.UpperLeft,
            AxisDirection = AxisDirection.DownRight,
        };

        var counted = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var row = 0; row < gridHeight; row++)
        {
            var line = trimmed[row];
            for (var col = 0; col < gridWidth; col++)
            {
                var ch = col < line.Length ? line[col] : EmptyMark;
                if (ch == EmptyMark)
                {
                    map.AddDie(new NeutralDie(col, row) { BinCode = string.Empty, Class = NeutralBinClass.Null });
                    continue;
                }

                var code = ch.ToString();
                counted.TryGetValue(code, out var seen);
                counted[code] = seen + 1;

                map.AddDie(new NeutralDie(col, row) { BinCode = code, Class = classOf.GetValueOrDefault(code, NeutralBinClass.Unknown) });
            }
        }

        // ---------- 7. bin 定义表与计数对账 ----------
        var codes = counted.Keys.Concat(binCounts.Select(b => b.Code))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal);

        foreach (var code in codes)
        {
            map.AddBin(new NeutralBinDefinition
            {
                Code = code,
                Description = classOf.TryGetValue(code, out var cls) && cls == NeutralBinClass.Pass
                    ? "OK bin（计数与 PASS DIE 对账）"
                    : string.Empty,
                Class = classOf.GetValueOrDefault(code, NeutralBinClass.Unknown),
            });
        }

        foreach (var bin in binCounts)
        {
            counted.TryGetValue(bin.Code, out var actual);
            if (actual != bin.Count)
                map.AddIssue(IssueCodes.BinCountMismatch,
                    $"Bin{bin.Code} 题头声明 {bin.Count} 颗，网格实际统计 {actual} 颗，请核对文件完整性");
        }

        var passActual = counted.Where(kv => classOf.GetValueOrDefault(kv.Key) == NeutralBinClass.Pass)
            .Sum(kv => kv.Value);
        var failActual = counted.Where(kv => classOf.GetValueOrDefault(kv.Key) == NeutralBinClass.Fail)
            .Sum(kv => kv.Value);

        if (passDeclared is { } p && p != passActual)
            map.AddIssue(IssueCodes.CountMismatch,
                $"题头 PASS DIE {p} 与网格统计的 Pass die {passActual} 不一致");

        if (failDeclared is { } f && f != failActual)
            map.AddIssue(IssueCodes.CountMismatch,
                $"题头 FAIL DIE {f} 与网格统计的 Fail die {failActual} 不一致");

        if (gdpw is { } g && g != passActual + failActual)
            map.AddIssue(IssueCodes.CountMismatch,
                $"题头 GDPW {g} 与 PASS+FAIL（{passActual}+{failActual}={passActual + failActual}）不一致，" +
                "需确认 GDPW 口径是否含边缘/标记 die");

        return map;
    }

    /// <summary>判断是否为网格数据行：非空且只含数字与 '.'。</summary>
    private static bool IsGridLine(string line) =>
        line.Length > 0 && line.All(GridCharset.Contains);

    /// <summary>解析题头 Key:Value（键去首尾空格，值原样保留；重复键保留首次出现）。</summary>
    private static Dictionary<string, string> ParseHeader(string[] lines, NeutralWaferMap map)
    {
        var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            if (IsGridLine(line)) continue;
            var sep = line.IndexOf(':');
            if (sep <= 0) continue;
            var key = line[..sep].Trim();
            if (key.Length == 0 || !key.Any(char.IsLetter)) continue;
            var value = line[(sep + 1)..].Trim();
            if (!header.TryAdd(key, value))
                map.AddIssue(IssueCodes.BadKeyValue, $"题头键 {key} 重复出现，保留首次取值：{header[key]}");
        }
        return header;
    }

    /// <summary>
    /// 剥离网格四周的全空位边框（行/列），返回剥离后的网格。
    /// 源文件常见「网格比声明阵列大一圈」的写法：外圈整环 '.' 只用于撑出物理位置。
    /// </summary>
    private static string[] TrimNullBorder(string[] grid, int width, out long borderCells)
    {
        borderCells = 0;
        var top = 0;
        var bottom = grid.Length;
        while (bottom - top > 1 && grid[top].All(c => c == EmptyMark) && grid[bottom - 1].All(c => c == EmptyMark))
        {
            top++;
            bottom--;
            borderCells += 2 * width;
        }

        var left = 0;
        var right = width;
        while (right - left > 1
            && grid.Skip(top).Take(bottom - top).All(l => (left < l.Length ? l[left] : EmptyMark) == EmptyMark)
            && grid.Skip(top).Take(bottom - top).All(l => (right - 1 < l.Length ? l[right - 1] : EmptyMark) == EmptyMark))
        {
            left++;
            right--;
            borderCells += 2 * (bottom - top);
        }

        if (borderCells == 0)
            return grid;

        var result = new List<string>(bottom - top);
        for (var i = top; i < bottom; i++)
        {
            var line = grid[i];
            result.Add(right <= line.Length ? line[left..right] : line[Math.Min(left, line.Length)..]);
        }
        return [.. result];
    }

    /// <summary>
    /// 计数对账推断 bin 类别：与 PASS DIE 唯一相等 → Pass；与 FAIL DIE 唯一相等 → Fail；
    /// 无声明、对不上、同一 bin 同时匹配两种声明（如 PASS/FAIL 计数相同）→ Unknown 并告警。
    /// </summary>
    private static Dictionary<string, NeutralBinClass> InferBinClasses(
        (string Code, int Count)[] binCounts,
        int? passDeclared,
        int? failDeclared,
        NeutralWaferMap map)
    {
        var result = new Dictionary<string, NeutralBinClass>(StringComparer.Ordinal);

        void Assign(int? declared, NeutralBinClass cls, string label)
        {
            if (declared is not { } count || count <= 0) return;
            var matches = binCounts.Where(b => b.Count == count).ToArray();
            if (matches.Length != 1) return;

            var code = matches[0].Code;
            if (result.TryGetValue(code, out var existing) && existing != cls)
            {
                // 同一 bin 既唯一匹配 PASS 又唯一匹配 FAIL（典型：PASS DIE == FAIL DIE），
                // 无法裁决，判 Unknown 并单独告警。
                result[code] = NeutralBinClass.Unknown;
                map.AddIssue(IssueCodes.BinClassAmbiguous,
                    $"Bin{code} 同时唯一匹配 PASS DIE 与 FAIL DIE（计数都为 {count}），" +
                    "无法判定良/不良，已按 Unknown 保留");
                return;
            }

            result[code] = cls;
        }

        Assign(passDeclared, NeutralBinClass.Pass, "PASS DIE");
        Assign(failDeclared, NeutralBinClass.Fail, "FAIL DIE");

        // Pass/Fail 声明缺失或对不上时补一条汇总告警，保证日志里有可行动的提示。
        if (binCounts.Length > 0 && result.Count == 0)
        {
            map.AddIssue(IssueCodes.BinClassAmbiguous,
                "所有 bin 都无法与 PASS DIE / FAIL DIE 计数对账，均按 Unknown 保留（不可拾取）；" +
                "请核对题头计数或改用配方映射");
        }

        return result;
    }

    private static int? GetInt(Dictionary<string, string> header, string key) =>
        header.TryGetValue(key, out var raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static double? GetDouble(Dictionary<string, string> header, string key) =>
        header.TryGetValue(key, out var raw)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(l => l.TrimEnd())
            .ToArray();
}
