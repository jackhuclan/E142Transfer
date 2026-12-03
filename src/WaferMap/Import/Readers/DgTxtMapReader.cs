using System.Globalization;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Models;

namespace WaferMap.Import.Readers;

/// <summary>
/// 大圭（DG）纯文本测试图谱读取器。
///
/// 文件结构（自描述文本，无固定键名题头）：
/// <code>
///   &lt;题头区：若干不等长行，其中第 7 行可为 "Good Bin: 1;2;A" 十六进制 OK 码列表&gt;
///   001|1111 2222 3333 001    ← 数据行：行标(可无) + 分隔符 + 逐 die bin 码 + 行尾(可无)
///   002|1111 2222 3333 001
///   ...
///   &lt;题尾区：若干不等长行&gt;
/// </code>
///
/// 解析规则（与既有 TXT 类格式对齐，由行内容自推导，不依赖外部配方）：
/// - 题头/数据/题尾按「最长连续等长行段」切分：数据段是连续等长行的最长一段，之前为题头、之后为题尾；
/// - 行标/行尾/分隔符由数据首行自动识别（如 "001|"、" 2 " 行标、"001" 行尾、'|'/','/空格分隔符）；
/// - 每位 die 的 bin 码宽度（DigitCount，1~3）由「数据行宽 ÷ 列数」推导；
/// - bin 码 → 类别需外部配方映射（binClassMap），文件本身不声明 pass/fail；未映射的 bin 判 Unknown。
///
/// 与 <see cref="Wm2MapReader"/> 约定一致：无映射时不进入 GoodDies，避免把多数类猜成良品。
/// </summary>
public sealed class DgTxtMapReader : IWaferMapReader
{
    /// <summary>解析问题代码，便于测试与 UI 精确匹配。</summary>
    public static class IssueCodes
    {
        public const string ReadFail = "DGTXT_READ_FAIL";
        public const string NoGrid = "DGTXT_NO_GRID";
        public const string NoBinClass = "DGTXT_NO_BIN_CLASS";
        public const string UnknownBin = "DGTXT_UNKNOWN_BIN";
        public const string RowWidth = "DGTXT_ROW_WIDTH";
        public const string RowShort = "DGTXT_ROW_SHORT";
        public const string OkCodesMissing = "DGTXT_OK_CODES_MISSING";
    }

    /// <summary>同类逐行告警的最大条数，超过后聚合为一条汇总告警。</summary>
    private const int MaxPerRowIssues = 20;

    private readonly IReadOnlyDictionary<string, NeutralBinClass>? _binClassMap;
    private readonly int? _digitCount;

    /// <param name="binClassMap">bin 码 → 中性类别映射。不提供时所有 bin 判 Unknown 并告警。</param>
    /// <param name="digitCount">每位 die 的 bin 码宽度（1~3）。默认 null 自动探测；
    /// 无分隔符的多位 bin 码（如 "01010A" 表示 3 个 2 位码）存在歧义，须显式指定。</param>
    public DgTxtMapReader(
        IReadOnlyDictionary<string, NeutralBinClass>? binClassMap = null,
        int? digitCount = null)
    {
        _binClassMap = binClassMap is null
            ? null
            : new Dictionary<string, NeutralBinClass>(binClassMap, StringComparer.Ordinal);
        _digitCount = digitCount is >= 1 and <= 3 ? digitCount : null;
    }

    public WaferMapFormat Format => WaferMapFormat.DgTxt;

    public IReadOnlyList<string> SupportedExtensions => [".txt", ".map"];

    public double DetectConfidence(in FormatProbe probe)
    {
        var lines = SplitLines(probe.HeadText)
            .Where(l => l.Length > 0)
            .ToArray();
        if (lines.Length < 3) return 0;

        // 特征一：题头含 "Good Bin:" 十六进制 OK 码行（大圭 DGtxt 的标志性声明）。
        var hasOkLine = lines.Any(l => l.Contains("Good Bin", StringComparison.OrdinalIgnoreCase));

        // 特征二：存在一段足够长的连续等长行（数据网格），行宽 ≥ 2。
        if (!TryLocateGrid(lines, out _, out var gridLength, out var gridWidth) ||
            gridLength < 2 || gridWidth < 2)
            return 0;

        var score = hasOkLine ? 0.80 : 0.55;
        if (hasOkLine) score += 0.10;
        if (gridLength >= 3) score += 0.05;

        var ext = probe.Extension?.ToLowerInvariant();
        if (ext is ".txt" or ".map") score += 0.02;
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
            SubstrateId = Path.GetFileNameWithoutExtension(path),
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

        // ---------- 1. 题头/数据/题尾切分：最长连续等长行段 ----------
        if (!TryLocateGrid(lines, out var topCount, out var gridLength, out var gridWidth))
        {
            map.AddIssue(IssueCodes.NoGrid, "未找到等长字符网格数据段，不是大圭 DGtxt 图谱格式", isWarning: false);
            return map;
        }

        var gridRows = lines.Skip(topCount).Take(gridLength).ToArray();
        var bottomCount = lines.Length - topCount - gridLength;

        // 题头原样保留到 Metadata（含第 7 行 OK 码声明的上下文）。
        for (var i = 0; i < topCount; i++)
            map.SetMeta($"Header.{i}", lines[i]);
        for (var i = 0; i < bottomCount; i++)
            map.SetMeta($"Footer.{i}", lines[topCount + gridLength + i]);

        // ---------- 2. 行标 / 行尾 / 分隔符 / bin 码宽度 / 列数 自动识别 ----------
        var layout = DetectLayout(gridRows, gridWidth, _digitCount);
        var reColCount = layout.ReColCount;
        var tailColCount = layout.TailColCount;
        var digitCount = layout.DigitCount;
        var splitSymbol = layout.SplitSymbol;
        var colCount = layout.ColCount;
        var binWidth = colCount * digitCount;

        // ---------- 3. OK 码行 → bin 类别（十六进制 OK bin 码，兼容 ';' / ',' 分隔） ----------
        var okCodes = new HashSet<string>(StringComparer.Ordinal);
        if (topCount > 6 && lines.Length > 7)
        {
            var okLine = lines[6];
            if (okLine.Contains("Good Bin", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var token in ParseOkBinCodes(okLine))
                    okCodes.Add(token);
            }
            else
            {
                map.AddIssue(IssueCodes.OkCodesMissing,
                    "题头第 7 行不是 'Good Bin' OK 码声明，OK bin 集按配方映射推断");
            }
        }

        // ---------- 4. 数据网格解码 ----------
        map.Layout = new NeutralLayout
        {
            Columns = colCount,
            Rows = gridLength,
            OriginLocation = OriginLocation.UpperLeft,
            AxisDirection = AxisDirection.DownRight,
        };

        var rowWidthMismatch = 0;
        var rowShortShown = 0;
        var rowShortTotal = 0;

        for (var i = 0; i < gridRows.Length; i++)
        {
            var raw = gridRows[i];
            if (raw.Length < reColCount + tailColCount)
            {
                rowShortTotal++;
                if (rowShortShown < MaxPerRowIssues)
                {
                    rowShortShown++;
                    map.AddIssue(IssueCodes.RowShort,
                        $"第 {topCount + i + 1} 行长度 {raw.Length} 不足行标+行尾 {reColCount + tailColCount}，已跳过");
                }
                continue;
            }

            var body = raw.Substring(reColCount, raw.Length - reColCount - tailColCount);
            if (splitSymbol is not null)
                body = body.Replace(splitSymbol.Value.ToString(), string.Empty, StringComparison.Ordinal);

            if (body.Length != binWidth)
            {
                rowWidthMismatch++;
                if (rowWidthMismatch <= MaxPerRowIssues)
                    map.AddIssue(IssueCodes.RowWidth,
                        $"第 {topCount + i + 1} 行 bin 区长度 {body.Length} ≠ 期望 {binWidth}，已按实际截断/补齐");
            }

            for (var num = 0; num < colCount; num++)
            {
                var tag = num * digitCount + digitCount <= body.Length
                    ? body.Substring(num * digitCount, digitCount)
                    : body.Substring(num * digitCount);

                // 空格与 '.' 视为空位：不携带 bin 码、判 Null（与 IntToChar 负数→'.' 的空位约定一致）。
                if (string.IsNullOrWhiteSpace(tag) || tag == ".")
                {
                    map.AddDie(new NeutralDie(num, i) { BinCode = string.Empty, Class = NeutralBinClass.Null });
                    continue;
                }

                var binClass = Classify(tag);
                map.AddDie(new NeutralDie(num, i) { BinCode = tag, Class = binClass });
            }
        }

        if (rowShortTotal > MaxPerRowIssues)
            map.AddIssue(IssueCodes.RowShort,
                $"另有 {rowShortTotal - MaxPerRowIssues} 行长度不足，已跳过（仅报告前 {MaxPerRowIssues} 行）");

        // ---------- 5. bin 定义表 ----------
        var distinctBins = map.Dies.Values
            .Where(d => d.Class != NeutralBinClass.Null)
            .Select(d => d.BinCode)
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal);

        foreach (var code in distinctBins)
        {
            var cls = ResolveClass(code);
            var inOk = okCodes.Contains(code);
            map.AddBin(new NeutralBinDefinition
            {
                Code = code,
                Description = inOk ? "OK bin（Good Bin 声明）" : string.Empty,
                Class = cls,
            });
        }

        if (_binClassMap is null)
            map.AddIssue(IssueCodes.NoBinClass,
                "文件不含 bin pass/fail 声明，全部 bin 判 Unknown（GoodDies 为空）；" +
                "如需良率统计请通过构造参数注入 bin 类别映射");

        var unknown = map.Dies.Values.Count(d => d.Class == NeutralBinClass.Unknown);
        if (unknown > 0)
            map.AddIssue(IssueCodes.UnknownBin,
                $"{unknown} 颗 die 的 bin 码未在配方映射中，已按 Unknown 保留（不可拾取）");

        return map;
    }

    private NeutralBinClass ResolveClass(string binCode) =>
        _binClassMap is not null && _binClassMap.TryGetValue(binCode, out var cls)
            ? cls
            : NeutralBinClass.Unknown;

    private NeutralBinClass Classify(string binCode) =>
        string.IsNullOrWhiteSpace(binCode) ? NeutralBinClass.Null : ResolveClass(binCode);

    /// <summary>解析题头 OK 码行（十六进制，';' 或 ',' 分隔），返回规范化后的 bin 码集合。</summary>
    private static HashSet<string> ParseOkBinCodes(string line)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var separatorIndex = line.IndexOf(':');
        if (separatorIndex < 0) return result;
        var payload = line[(separatorIndex + 1)..];

        foreach (var token in payload.Split([';', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var item = token.Trim();
            if (item.Length == 0) continue;
            result.Add(item);
        }

        return result;
    }

    /// <summary>
    /// 定位「最长连续等长行段」作为数据网格，返回（题头行数, 网格行数, 网格行宽）。
    /// 题头通常是 Key:Value 形态，数据行是 bin 字符网格——含 ":" 键值对的行
    /// 不计入网格段，避免 "Good Bin: 1;A" 这类与数据行等长的题头被误并入网格。
    /// 找不到足够长的等长段时返回 (0,0,0)。
    /// </summary>
    private static bool TryLocateGrid(
        IReadOnlyList<string> lines,
        out int topCount,
        out int gridLength,
        out int gridWidth)
    {
        topCount = 0;
        gridLength = 0;
        gridWidth = 0;

        var bestStart = 0;
        var bestLen = 0;
        var bestWidth = 0;
        var start = 0;
        var len = 0;
        var width = 0;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var w = line.Length;
            var isHeaderLike = IsHeaderLine(line);

            if (len == 0)
            {
                if (isHeaderLike) { topCount = i + 1; continue; }
                start = i;
                len = 1;
                width = w;
            }
            else if (w == width && !isHeaderLike)
            {
                len++;
            }
            else
            {
                if (len > bestLen) { bestStart = start; bestLen = len; bestWidth = width; }
                if (isHeaderLike)
                {
                    start = 0;
                    len = 0;
                    width = 0;
                }
                else
                {
                    start = i;
                    len = 1;
                    width = w;
                }
            }
        }
        if (len > bestLen) { bestStart = start; bestLen = len; bestWidth = width; }

        if (bestLen < 2 || bestWidth < 2) return false;

        topCount = bestStart;
        gridLength = bestLen;
        gridWidth = bestWidth;
        return true;
    }

    /// <summary>判断是否为题头形态行（Key:Value 或 Key=Value，且值非纯 bin 字符网格）。</summary>
    private static bool IsHeaderLine(string line)
    {
        var colon = line.IndexOf(':');
        var eq = line.IndexOf('=');
        var sep = colon >= 0 && eq >= 0 ? Math.Min(colon, eq)
                : colon >= 0 ? colon
                : eq >= 0 ? eq
                : -1;
        if (sep <= 0) return false;
        var key = line[..sep];
        // 题头键是标识符（字母/空格/数字开头），不是 bin 网格字符
        return key.Any(char.IsLetter);
    }

    /// <summary>
    /// 由数据网格行自动识别行标/行尾/分隔符/bin 码宽度/列数。
    /// 列数以「剥离行标行尾与分隔符后的内容宽度 ÷ bin 码宽度」为准，而非行宽相减。
    /// </summary>
    private static (
        int ReColCount, int TailColCount, int DigitCount, char? SplitSymbol, int ColCount)
        DetectLayout(IReadOnlyList<string> gridRows, int gridWidth, int? explicitDigitCount)
    {
        var first = gridRows[0];

        // 行标：前导 "NNN|"（如 001|）或前导 " 1 "/" 2 " 形态的固定列。
        var reColCount = 0;
        if (first.Length >= 4 && first[3] == '|' && first[..3].All(char.IsDigit))
            reColCount = 4;
        else if (first.Length >= 3 && char.IsDigit(first[2]) && first[0] == ' ' && first[1] == ' ')
            reColCount = 3;

        // 行尾：固定 "NNN"（如 001）。仅在存在行标时才识别（行标/行尾通常成对出现），
        // 避免把纯 bin 码网格末尾的 3 个数字（如 2 位 bin 码 "01010A0101"）误判为行尾。
        var tailColCount = 0;
        if (reColCount > 0 && first.Length >= 3 + reColCount && first[^3..].All(char.IsDigit))
            tailColCount = 3;

        var body = first.Substring(reColCount, first.Length - reColCount - tailColCount);

        // 分隔符：body 中出现 '|' / ',' 则视为分隔符；空格仅在「非空格字符数 ≥ 2 且
        // 空格把内容切成多段」时视为分隔符（避免把单字符空格当 bin 内容）。
        char? split = body.Contains('|') ? '|'
            : body.Contains(',') ? ','
            : null;
        if (split is null && body.Contains(' '))
        {
            var nonSpace = body.Count(c => c != ' ');
            if (nonSpace >= 2 && nonSpace <= body.Length - 1)
                split = ' ';
        }

        var contentWidth = split is null
            ? body.Length
            : body.Replace(split.Value.ToString(), string.Empty, StringComparison.Ordinal).Length;

        // bin 码宽度：优先显式指定；否则自动探测。
        // 自动探测只在「有分隔符」时尝试多位（内容宽度可被 2/3 整除），
        // 无分隔符时按单字符处理，避免把 "01010A" 误切成 2 位码。
        var digitCount = explicitDigitCount ?? 1;
        if (explicitDigitCount is null && split is not null)
        {
            for (var d = 3; d >= 2; d--)
            {
                if (contentWidth % d == 0 && contentWidth / d >= 2) { digitCount = d; break; }
            }
        }

        var colCount = contentWidth / digitCount;
        if (colCount < 1) colCount = 1;

        return (reColCount, tailColCount, digitCount, split, colCount);
    }

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(l => l.TrimEnd())
            .ToArray();
}
