using System.Globalization;
using E142Transfer.Import.Abstractions;
using E142Transfer.Import.Model;
using E142Transfer.Models;

namespace E142Transfer.Import.Readers;

/// <summary>
/// 天通 Bump Bonder .wm2 文本图谱读取器。
///
/// 文件是 INI 风格的四段结构：[FileInfo] / [Process] / [Condition] / [BinList]。
/// 网格在 [BinList]：键 000 是列标尺（不是数据），键 001..RowCount 才是数据行，
/// 每行恰好 ColumnCount 个字符，每字符是 [Condition] 里的一个 Category{M}Mark，
/// 或 NonDieMark（空位）。wm2 没有 Pass/Fail 声明、die 间距与显式原点，
/// 因此这三项一律"保留事实 + 告警"，绝不静默补全成良率口径。
/// </summary>
public sealed class Wm2MapReader : IWaferMapReader
{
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
            !text.Contains("[BinList]", StringComparison.OrdinalIgnoreCase) ||
            !HasKeyValue(text, "DataClass", "wm2")) return 0;

        // 三处结构特征足以定性；扩展名只是加权，不靠它猜格式。
        var score = 0.90;
        if (text.Contains("ColumnCount=", StringComparison.OrdinalIgnoreCase)) score += 0.03;
        if (text.Contains("RowCount=", StringComparison.OrdinalIgnoreCase)) score += 0.03;
        if (text.Contains("NonDieMark=", StringComparison.OrdinalIgnoreCase)) score += 0.02;
        if (string.Equals(probe.Extension, ".wm2", StringComparison.OrdinalIgnoreCase)) score += 0.02;
        return Math.Min(1.0, score);
    }

    public NeutralWaferMap Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var sections = ParseSections(File.ReadAllLines(path));
        if (!sections.ContainsKey("BinList"))
            throw new FormatException("WM2 文件缺少 [BinList] 段，不是本格式");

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

        var dataForm = Get(sections, "FileInfo", "DataForm");
        var dataClass = Get(sections, "FileInfo", "DataClass");
        if (dataClass is not null && !string.Equals(dataClass, "wm2", StringComparison.OrdinalIgnoreCase))
            map.AddIssue("WM2_DATACLASS", $"DataClass='{dataClass}' 非 wm2，仍按 wm2 结构尝试读取", false);
        if (dataForm is not null && !string.Equals(dataForm, "TEXT", StringComparison.OrdinalIgnoreCase))
            map.AddIssue("WM2_DATAFORM", $"DataForm='{dataForm}' 非 TEXT，BinList 字符网格可能无法正确解码", false);

        // ---------- 1. 类别表：标记 → bin 定义 ----------
        var nonDieMark = Get(sections, "Condition", "NonDieMark") ?? ".";
        if (nonDieMark.Length == 0) nonDieMark = ".";
        if (nonDieMark.Length != 1)
        {
            map.AddIssue("WM2_NONDIE_MARK", $"NonDieMark='{nonDieMark}' 不是单字符，已取首字符 '{nonDieMark[0]}' 判空位");
            nonDieMark = nonDieMark[..1];
        }

        var categories = new Dictionary<string, (string Name, int Declared)>(StringComparer.Ordinal);
        var categoryCount = ParseInt(Get(sections, "Condition", "CategoryCount"));
        for (var i = 1; i <= categoryCount; i++)
        {
            var mark = Get(sections, "Condition", $"Category{i}Mark") ?? string.Empty;
            if (mark.Length == 0)
            {
                map.AddIssue("WM2_CATEGORY_INCOMPLETE", $"Category{i}Mark 缺失，类别 {i} 已跳过");
                continue;
            }
            if (mark.Length != 1)
            {
                map.AddIssue("WM2_CATEGORY_MARK", $"Category{i}Mark='{mark}' 不是单字符，无法与网格字符对应，已跳过");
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
            map.AddIssue("WM2_NO_CATEGORIES", "[Condition] 没有可用的 Category 定义，网格字符将无法归类", false);

        if (_categoryClasses is null)
            map.AddIssue("WM2_CATEGORY_SEMANTICS",
                "Category 名称不含 Pass/Fail 声明，全部按 Marked（有效但未判定）处理、不进入 GoodDies；" +
                "需做良率统计时请按产线配方传入 Wm2MapReader(categoryClasses) 显式映射");
        if (orientationNote is not null)
            map.AddIssue("WM2_ORIENTATION", orientationNote);
        map.AddIssue("WM2_PITCH_MISSING",
            "wm2 不含 die 间距/尺寸，StepSize 与 DieSize 留空；投影或物理幅面计算前须按设备配方补齐");
        map.AddIssue("WM2_ORIGIN_ASSUMED",
            "行号 001 按顶端、列号自左向右解释（UpperLeft / DownRight）：wm2 未显式声明原点与轴向，" +
            "PositionDieX/PositionDieY、FinalDieX/FinalDieY 仅保留到 Metadata，须用已知方位晶圆复核");

        // ---------- 2. BinList：逐字符网格 ----------
        var actualCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var unknownMarks = new HashSet<string>(StringComparer.Ordinal);
        var dataRows = 0;
        var widthMismatch = 0;

        foreach (var (key, payload) in sections["BinList"])
        {
            // 键 000 是列标尺（----+----|...），不是数据行。
            if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var rowNo) || rowNo <= 0)
                continue;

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

        if (unknownMarks.Count > 0)
            map.AddIssue("WM2_UNKNOWN_MARK",
                $"网格出现未声明的类别标记 [{string.Join(", ", unknownMarks.OrderBy(m => m, StringComparer.Ordinal))}]，" +
                "已按 Unknown 保留（不可拾取）");
        if (columns > 0 && widthMismatch > 0)
            map.AddIssue("WM2_COL_MISMATCH",
                $"{widthMismatch} 行字符数与 ColumnCount={columns} 不一致，已按实际字符写入", false);
        if (rows > 0 && dataRows != rows)
            map.AddIssue("WM2_ROW_MISMATCH",
                $"[BinList] 数据行数 {dataRows} 与 RowCount={rows} 不一致，已按实际行写入", false);

        // ---------- 3. 头部声明计数 vs 实际网格计数 ----------
        foreach (var (mark, (categoryName, declared)) in categories)
        {
            if (declared < 0) continue;
            actualCounts.TryGetValue(mark, out var actual);
            if (actual != declared)
                map.AddIssue("WM2_CATEGORY_COUNT_MISMATCH",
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

    /// <summary>按 INI 段收集键值对并保留顺序，供 [BinList] 逐行读取。</summary>
    private static Dictionary<string, List<KeyValuePair<string, string>>> ParseSections(IEnumerable<string> lines)
    {
        var sections = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);
        List<KeyValuePair<string, string>>? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                var section = line[1..^1].Trim();
                if (!sections.TryGetValue(section, out current))
                {
                    current = [];
                    sections[section] = current;
                }
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0 || current is null) continue;
            current.Add(new KeyValuePair<string, string>(
                line[..eq].Trim(), line[(eq + 1)..].Trim()));
        }
        return sections;
    }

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
}
