using System.Globalization;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Models;

namespace WaferMap.Import.Readers;

/// <summary>
/// 天通 Bump Bonder .wm2 文本图谱读取器。
///
/// 文件是 INI 风格的四段结构：[FileInfo] / [Process] / [Condition] / [BinList]。
/// 网格在 [BinList]：键 000 是列标尺（不是数据），键 001..RowCount 才是数据行，
/// 每行恰好 ColumnCount 个字符，每字符是 [Condition] 里的一个 Category{M}Mark，
/// 或 NonDieMark（空位）。wm2 没有 Pass/Fail 声明、die 间距与显式原点，
/// 因此这三项一律"保留事实 + 告警"，绝不静默补全成良率口径。
///
/// 兼容逆向生成的三种变体（DataClass 均为 wm2）：
/// - TTTXT：无 [BinList] 段标题，网格行用 NNN= 紧跟在 [Condition] 之后；
///   含冒号声明 Total Pass:/Total Fail:/Yield: 与尾部 Bin-N-M:count 汇总；
/// - TXTMax / TXTPro：[BinList] 段存在，但网格行用 NNN&gt; 分隔（而非 NNN=）。
///
/// 解析产物：<see cref="NeutralWaferMap"/> 中每个网格字符为一个 die 节点
/// （<see cref="NeutralDie"/>），CategoryN 定义与 Bin-N-M 汇总作为 die 的
/// 分类/属性写入 <see cref="NeutralWaferMap.BinDefinitions"/>、
/// <see cref="NeutralWaferMap.BinCategories"/> 与 <see cref="NeutralWaferMap.Metadata"/>。
/// </summary>
public sealed class Wm2MapReader : IWaferMapReader
{
    /// <summary>解析问题代码，便于测试与 UI 精确匹配。</summary>
    public static class IssueCodes
    {
        public const string ReadFail = "WM2_READ_FAIL";
        public const string NoBinList = "WM2_NO_BINLIST";
        public const string InvalidDimensions = "WM2_INVALID_DIMENSIONS";
        public const string DataClass = "WM2_DATACLASS";
        public const string DataForm = "WM2_DATAFORM";
        public const string NonDieMark = "WM2_NONDIE_MARK";
        public const string CategoryIncomplete = "WM2_CATEGORY_INCOMPLETE";
        public const string CategoryMark = "WM2_CATEGORY_MARK";
        public const string NoCategories = "WM2_NO_CATEGORIES";
        public const string CategorySemantics = "WM2_CATEGORY_SEMANTICS";
        public const string Orientation = "WM2_ORIENTATION";
        public const string PitchMissing = "WM2_PITCH_MISSING";
        public const string OriginAssumed = "WM2_ORIGIN_ASSUMED";
        public const string UnknownMark = "WM2_UNKNOWN_MARK";
        public const string ColumnMismatch = "WM2_COL_MISMATCH";
        public const string RowMismatch = "WM2_ROW_MISMATCH";
        public const string CategoryCountMismatch = "WM2_CATEGORY_COUNT_MISMATCH";
        public const string BinSummaryMalformed = "WM2_BIN_SUMMARY_MALFORMED";
        public const string DuplicateRow = "WM2_DUPLICATE_ROW";
        public const string NonContiguousRow = "WM2_NONCONTIGUOUS_ROW";
    }

    private static readonly string[] ColonMetaKeys = ["Total Pass", "Total Fail", "Yield"];

    /// <summary>
    /// 类别标记 → 中性类别的厂内覆盖表。wm2 的 CategoryN 只有名字没有良/不良语义，
    /// 默认全部按 Marked（有效但未判定）处理；调用方可按产线配方显式传入映射。
    /// </summary>
    private readonly IReadOnlyDictionary<string, NeutralBinClass>? _categoryClasses;

    public Wm2MapReader(IReadOnlyDictionary<string, NeutralBinClass>? categoryClasses = null)
    {
        _categoryClasses = categoryClasses is null
            ? null
            : new Dictionary<string, NeutralBinClass>(categoryClasses, StringComparer.Ordinal);
    }

    public WaferMapFormat Format => WaferMapFormat.Wm2;

    public IReadOnlyList<string> SupportedExtensions => [".wm2", ".txt"];

    public double DetectConfidence(in FormatProbe probe)
    {
        var text = probe.HeadText;
        if (!text.Contains("[FileInfo]", StringComparison.OrdinalIgnoreCase) ||
            !HasKeyValue(text, "DataClass", "wm2")) return 0;

        // 三处结构特征足以定性；扩展名只是加权，不靠它猜格式。
        // 逆向变体可能没有 [BinList] 段标题，因此改用"是否存在 NNN= / NNN> 网格行"兜底。
        var score = 0.85;
        if (text.Contains("[BinList]", StringComparison.OrdinalIgnoreCase)) score += 0.04;
        if (text.Contains("ColumnCount=", StringComparison.OrdinalIgnoreCase)) score += 0.02;
        if (text.Contains("RowCount=", StringComparison.OrdinalIgnoreCase)) score += 0.02;
        if (text.Contains("NonDieMark=", StringComparison.OrdinalIgnoreCase)) score += 0.02;
        if (HasGridRow(text, '=') || HasGridRow(text, '>')) score += 0.03;
        if (text.Contains("Bin-", StringComparison.OrdinalIgnoreCase)) score += 0.02;
        if (string.Equals(probe.Extension, ".wm2", StringComparison.OrdinalIgnoreCase)) score += 0.02;
        return Math.Min(1.0, score);
    }

    public NeutralWaferMap Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex)
        {
            var failed = new NeutralWaferMap { Format = Format, SourcePath = path };
            failed.AddIssue(IssueCodes.ReadFail, $"文件读取失败：{ex.Message}", isWarning: false);
            return failed;
        }

        var parsed = ParseWm2Text(lines);
        var sections = parsed.Sections;

        var hasGridRows = sections.TryGetValue("BinList", out var binListPairs) && binListPairs.Count > 0;
        if (!hasGridRows)
            throw new FormatException("WM2 文件缺少 [BinList] 段且未找到数字键网格行，不是本格式");

        var rows = ParseInt(Get(sections, "Condition", "RowCount"));
        var columns = ParseInt(Get(sections, "Condition", "ColumnCount"));
        if (rows <= 0 || columns <= 0)
            throw new FormatException($"WM2 网格非法：RowCount={rows}, ColumnCount={columns}");

        var name = Get(sections, "FileInfo", "Name") ?? string.Empty;
        var deviceName = Get(sections, "Condition", "DeviceName") ?? string.Empty;
        var flatRaw = Get(sections, "Condition", "OrientationFlat");
        var (orientation, orientationNote) = ParseOrientation(flatRaw);

        var map = new NeutralWaferMap
        {
            Format = Format,
            SourcePath = path,
            DeviceId = deviceName.Length > 0 ? deviceName : name,
            Layout = new NeutralLayout
            {
                Columns = columns,
                Rows = rows,
                StepSizeX = 0,
                StepSizeY = 0,
                OriginLocation = OriginLocation.UpperLeft,
                AxisDirection = AxisDirection.DownRight,
                Orientation = orientation,
            },
        };
        // wm2 没有晶圆 ID / 批次号；FileInfo.Name 是产品名，不可冒充 SubstrateId。
        map.SubstrateId = string.Empty;
        map.LotId = string.Empty;

        if (!parsed.HasExplicitBinList)
            map.AddIssue(IssueCodes.NoBinList,
                "文件缺少 [BinList] 段标题，已从数字键行（NNN= / NNN>）还原网格数据", isWarning: false);

        foreach (var (key, value) in sections.GetValueOrDefault("FileInfo", []))
            map.SetMeta($"FileInfo.{key}", value);
        foreach (var (key, value) in sections.GetValueOrDefault("Process", []))
            map.SetMeta($"Process.{key}", value);
        foreach (var (key, value) in sections.GetValueOrDefault("Condition", []))
            map.SetMeta($"Condition.{key}", value);

        // 000 是列标尺（Reader 不解析为数据行），原样留存供导出时还原，
        // 避免导出把 "+/|" 刻度抹成纯横线、与客户文件不一致。
        var columnRuler = Get(sections, "BinList", "000");
        if (!string.IsNullOrEmpty(columnRuler)) map.SetMeta("BinList.000", columnRuler);

        // 逆向变体尾部 Bin-N-M:count 汇总：bin 码 → 类别标记的映射与计数，
        // 作为 die 的关联属性原样保留，供良率核对与导出比对。
        foreach (var entry in parsed.BinSummary)
            map.SetMeta($"BinSummary.{entry.Bin}-{entry.Mark}", entry.Count.ToString(CultureInfo.InvariantCulture));

        var malformedSummary = lines
            .Select(raw => raw.Trim().TrimStart('\uFEFF'))
            .Count(line => line.StartsWith("Bin-", StringComparison.OrdinalIgnoreCase) &&
                           !TryParseBinSummary(line, out _));
        if (malformedSummary > 0)
            map.AddIssue(IssueCodes.BinSummaryMalformed,
                $"发现 {malformedSummary} 行无法解析的 Bin 汇总声明，已跳过", false);

        var dataForm = Get(sections, "FileInfo", "DataForm");
        var dataClass = Get(sections, "FileInfo", "DataClass");
        if (dataClass is not null && !string.Equals(dataClass, "wm2", StringComparison.OrdinalIgnoreCase))
            map.AddIssue(IssueCodes.DataClass, $"DataClass='{dataClass}' 非 wm2，仍按 wm2 结构尝试读取", false);
        if (dataForm is not null && !string.Equals(dataForm, "TEXT", StringComparison.OrdinalIgnoreCase))
            map.AddIssue(IssueCodes.DataForm, $"DataForm='{dataForm}' 非 TEXT，BinList 字符网格可能无法正确解码", false);

        // ---------- 1. 类别表：标记 → bin 定义 ----------
        var nonDieMark = Get(sections, "Condition", "NonDieMark") ?? ".";
        if (nonDieMark.Length == 0) nonDieMark = ".";
        if (nonDieMark.Length != 1)
        {
            map.AddIssue(IssueCodes.NonDieMark, $"NonDieMark='{nonDieMark}' 不是单字符，已取首字符 '{nonDieMark[0]}' 判空位");
            nonDieMark = nonDieMark[..1];
        }

        var categories = new Dictionary<string, (string Name, int Declared)>(StringComparer.Ordinal);
        var categoryCount = ParseInt(Get(sections, "Condition", "CategoryCount"));
        for (var i = 1; i <= categoryCount; i++)
        {
            var mark = Get(sections, "Condition", $"Category{i}Mark") ?? string.Empty;
            if (mark.Length == 0)
            {
                map.AddIssue(IssueCodes.CategoryIncomplete, $"Category{i}Mark 缺失，类别 {i} 已跳过");
                continue;
            }
            if (mark.Length != 1)
            {
                map.AddIssue(IssueCodes.CategoryMark, $"Category{i}Mark='{mark}' 不是单字符，无法与网格字符对应，已跳过");
                continue;
            }

            var nameOfCategory = Get(sections, "Condition", $"Category{i}Name") ?? string.Empty;
            var declared = ParseInt(Get(sections, "Condition", $"Category{i}Count"));
            categories[mark] = (nameOfCategory, declared);
            map.AddBin(new NeutralBinDefinition
            {
                Code = mark,
                Description = nameOfCategory,
                Class = ResolveClass(mark),
            });
            // 按 Category1..N 的原始序号入表：名称、标记、顺序都是客户文件事实，
            // 展示与后续导出必须原样使用，禁止重新生成或重排。
            map.AddBinCategory(new NeutralBinCategory(i, nameOfCategory, mark));
        }
        if (categories.Count == 0)
            map.AddIssue(IssueCodes.NoCategories, "[Condition] 没有可用的 Category 定义，网格字符将无法归类", false);

        if (_categoryClasses is null)
            map.AddIssue(IssueCodes.CategorySemantics,
                "Category 名称不含 Pass/Fail 声明，全部按 Marked（有效但未判定）处理、不进入 GoodDies；" +
                "需做良率统计时请按产线配方传入 Wm2MapReader(categoryClasses) 显式映射");
        if (orientationNote is not null)
            map.AddIssue(IssueCodes.Orientation, orientationNote);
        map.AddIssue(IssueCodes.PitchMissing,
            "wm2 不含 die 间距/尺寸，StepSize 与 DieSize 留空；投影或物理幅面计算前须按设备配方补齐");
        map.AddIssue(IssueCodes.OriginAssumed,
            "行号 001 按顶端、列号自左向右解释（UpperLeft / DownRight）：wm2 未显式声明原点与轴向，" +
            "PositionDieX/PositionDieY、FinalDieX/FinalDieY 仅保留到 Metadata，须用已知方位晶圆复核");

        // ---------- 2. BinList：逐字符网格 ----------
        var actualCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var unknownMarks = new HashSet<string>(StringComparer.Ordinal);
        var dataRows = 0;
        var widthMismatch = 0;
        var rowNumbers = new HashSet<int>();
        var duplicateRows = 0;

        // hasGridRows 为 false 时上面已抛异常，此处 binListPairs 必非 null（编译器流分析无法跨 throw 推断）。
        foreach (var (key, payload) in binListPairs!)
        {
            // 键 000 是列标尺（----+----|...），不是数据行。
            if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var rowNo) || rowNo <= 0)
                continue;

            if (!rowNumbers.Add(rowNo)) duplicateRows++;
            dataRows++;
            if (payload.Length != columns) widthMismatch++;

            for (var col = 0; col < payload.Length; col++)
            {
                var mark = payload[col].ToString();
                var binClass = Classify(mark);
                map.AddDie(new NeutralDie(col, rowNo - 1)
                {
                    BinCode = binClass == NeutralBinClass.Null ? string.Empty : mark,
                    Class = binClass,
                });

                if (binClass == NeutralBinClass.Null) continue;
                if (categories.ContainsKey(mark))
                {
                    actualCounts.TryGetValue(mark, out var seen);
                    actualCounts[mark] = seen + 1;
                }
                else
                {
                    unknownMarks.Add(mark);
                }
            }
        }

        NeutralBinClass Classify(string mark)
        {
            if (mark == nonDieMark) return NeutralBinClass.Null;
            if (categories.ContainsKey(mark)) return ResolveClass(mark);

            if (!map.BinDefinitions.ContainsKey(mark))
                map.AddBin(new NeutralBinDefinition
                {
                    Code = mark,
                    Description = "未在 [Condition] 中声明",
                    Class = NeutralBinClass.Unknown,
                });
            return NeutralBinClass.Unknown;
        }

        if (duplicateRows > 0)
            map.AddIssue(IssueCodes.DuplicateRow, $"网格存在 {duplicateRows} 个重复行号，后者覆盖前者", false);
        if (rowNumbers.Count > 0 && (rowNumbers.Min() != 1 || rowNumbers.Max() != rowNumbers.Count))
            map.AddIssue(IssueCodes.NonContiguousRow,
                $"网格行号非连续 1..{rowNumbers.Count}（实际 {rowNumbers.Min()}..{rowNumbers.Max()}），已按实际行号写入", false);
        if (unknownMarks.Count > 0)
            map.AddIssue(IssueCodes.UnknownMark,
                $"网格出现未声明的类别标记 [{string.Join(", ", unknownMarks.OrderBy(m => m, StringComparer.Ordinal))}]，" +
                "已按 Unknown 保留（不可拾取）");
        if (columns > 0 && widthMismatch > 0)
            map.AddIssue(IssueCodes.ColumnMismatch,
                $"{widthMismatch} 行字符数与 ColumnCount={columns} 不一致，已按实际字符写入", false);
        if (rows > 0 && dataRows != rows)
            map.AddIssue(IssueCodes.RowMismatch,
                $"[BinList] 数据行数 {dataRows} 与 RowCount={rows} 不一致，已按实际行写入", false);

        // ---------- 3. 头部声明计数 vs 实际网格计数 ----------
        foreach (var (mark, (categoryName, declared)) in categories)
        {
            if (declared < 0) continue;
            actualCounts.TryGetValue(mark, out var actual);
            if (actual != declared)
                map.AddIssue(IssueCodes.CategoryCountMismatch,
                    $"类别 {categoryName}({mark}) 声明 {declared}，网格实际 {actual}，以网格为准", false);
        }

        return map;
    }

    private NeutralBinClass ResolveClass(string mark) =>
        _categoryClasses is not null && _categoryClasses.TryGetValue(mark, out var cls)
            ? cls
            : NeutralBinClass.Marked;

    private static (WaferOrientation Orientation, string? Note) ParseOrientation(string? raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var angle))
            return (WaferOrientation.Degree0, "OrientationFlat 缺失或非法，按 0° 处理，须确认 notch/flat 基准");

        var normalized = ((angle % 360) + 360) % 360;
        return normalized switch
        {
            0 => (WaferOrientation.Degree0, null),
            90 => (WaferOrientation.Degree90, null),
            180 => (WaferOrientation.Degree180, null),
            270 => (WaferOrientation.Degree270, null),
            _ => (WaferOrientation.Degree0, $"OrientationFlat={angle} 非 90° 整数倍，按 0° 处理，须人工确认"),
        };
    }

    /// <summary>
    /// 按 INI 段收集键值对并保留顺序，供 [BinList] 逐行读取。
    /// 兼容 NNN= 与 NNN&gt; 两种键/值分隔；无 [BinList] 段时从数字键行还原；
    /// 冒号声明（Total Pass:/Yield:）归入 [Condition]，Bin-N-M:count 单独收集。
    /// </summary>
    private static ParsedWm2Text ParseWm2Text(IEnumerable<string> lines)
    {
        var sections = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);
        var binSummary = new List<BinSummaryEntry>();
        List<KeyValuePair<string, string>>? current = null;
        var hasExplicitBinList = false;

        foreach (var raw in lines)
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                var section = line[1..^1].Trim();
                if (section.Equals("BinList", StringComparison.OrdinalIgnoreCase)) hasExplicitBinList = true;
                if (!sections.TryGetValue(section, out current))
                {
                    current = [];
                    sections[section] = current;
                }
                continue;
            }

            // 尾部 Bin-N-M:count 汇总行（不属于任何段）。
            if (TryParseBinSummary(line, out var entry))
            {
                binSummary.Add(entry);
                continue;
            }

            // 冒号声明：Total Pass:/Total Fail:/Yield: —— 归入 [Condition]。
            if (TryParseColonMeta(line, out var colonKey, out var colonValue))
            {
                (current ??= GetOrAdd(sections, "Condition")).Add(new(colonKey, colonValue));
                continue;
            }

            var sep = FindKeyValueSeparator(line);
            if (sep <= 0 || current is null) continue;
            current.Add(new KeyValuePair<string, string>(line[..sep].Trim(), line[(sep + 1)..].Trim()));
        }

        // 无 [BinList] 段标题时（TTTXT 变体），把各段中的纯数字键行迁移出来合成 [BinList]。
        if (!sections.ContainsKey("BinList"))
        {
            var gridRows = new List<KeyValuePair<string, string>>();
            foreach (var pair in sections.ToArray())
            {
                var numeric = pair.Value.Where(kv => IsRowKey(kv.Key)).ToList();
                foreach (var kv in numeric)
                {
                    gridRows.Add(kv);
                    pair.Value.Remove(kv);
                }
            }
            if (gridRows.Count > 0)
            {
                gridRows.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                sections["BinList"] = gridRows;
            }
        }

        return new ParsedWm2Text(sections, binSummary, hasExplicitBinList);
    }

    private static List<KeyValuePair<string, string>> GetOrAdd(
        Dictionary<string, List<KeyValuePair<string, string>>> sections,
        string section)
    {
        if (!sections.TryGetValue(section, out var pairs))
        {
            pairs = [];
            sections[section] = pairs;
        }
        return pairs;
    }

    /// <summary>取第一个 '=' 或 '&gt;' 作为键/值分隔符（NNN= / NNN&gt; 均可）。</summary>
    private static int FindKeyValueSeparator(string line)
    {
        var eq = line.IndexOf('=');
        var gt = line.IndexOf('>');
        if (eq < 0) return gt;
        if (gt < 0) return eq;
        return Math.Min(eq, gt);
    }

    private static bool IsRowKey(string key) =>
        key.Length > 0 && key.All(char.IsAsciiDigit);

    /// <summary>识别 Total Pass:/Total Fail:/Yield: 等冒号声明，只接受白名单键。</summary>
    private static bool TryParseColonMeta(string line, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        var colon = line.IndexOf(':');
        if (colon <= 0) return false;

        var candidate = line[..colon].Trim();
        if (!ColonMetaKeys.Contains(candidate, StringComparer.OrdinalIgnoreCase)) return false;

        key = candidate;
        value = line[(colon + 1)..].Trim();
        return value.Length > 0;
    }

    /// <summary>解析 Bin-N-M:count 汇总行；'-' 本身可以是类别标记（如 Bin-75--:95）。</summary>
    private static bool TryParseBinSummary(string line, out BinSummaryEntry entry)
    {
        entry = default;
        if (!line.StartsWith("Bin-", StringComparison.OrdinalIgnoreCase)) return false;

        var colon = line.IndexOf(':');
        if (colon <= 0) return false;

        var left = line[4..colon];
        // bin 码恒为数字，故第一个 '-' 才是分隔符；类别标记本身可以是 '-'（如 Bin-75--:95）。
        var dash = left.IndexOf('-');
        if (dash <= 0) return false;

        if (!int.TryParse(left[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out var bin)) return false;
        var markPart = left[(dash + 1)..];
        if (markPart.Length != 1) return false;
        if (!int.TryParse(line[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var count)) return false;

        entry = new BinSummaryEntry(bin, markPart[0], count);
        return true;
    }

    /// <summary>探测文本中是否存在 NNN= 或 NNN> 形式的网格数据行。</summary>
    private static bool HasGridRow(string text, char separator) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Any(raw =>
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            return line.Length > 4 && line[..3].All(char.IsAsciiDigit) && line[3] == separator;
        });

    private static string? Get(
        IReadOnlyDictionary<string, List<KeyValuePair<string, string>>> sections,
        string section,
        string key) =>
        sections.TryGetValue(section, out var pairs)
            ? pairs.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value
            : null;

    private static bool HasKeyValue(string text, string key, string value)
    {
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(line[..eq].Trim(), key, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(line[(eq + 1)..].Trim(), value, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static int ParseInt(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : -1;

    private readonly record struct BinSummaryEntry(int Bin, char Mark, int Count);

    private readonly record struct ParsedWm2Text(
        Dictionary<string, List<KeyValuePair<string, string>>> Sections,
        List<BinSummaryEntry> BinSummary,
        bool HasExplicitBinList);
}
