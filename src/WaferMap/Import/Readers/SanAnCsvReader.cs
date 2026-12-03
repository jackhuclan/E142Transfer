using System.Globalization;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Models;

namespace WaferMap.Import.Readers;

/// <summary>
/// 湖北三安 CSV 测试图谱读取器（节点 + 属性格式）。
///
/// 文件结构（参考样本 26A09C401-07.csv）：
/// <code>
///   FileID,,,,,,,,,…            ← 元数据区：每行 Key,Value + 大量空列
///   TestTime,2026-11-24 20:40,…
///   …（FileName / Operator / … / TransferTime）
///                               ← 一个空行
///   TEST,BIN,BIN CODE,(A,B,C)*N,…,PosX,PosY,POLAR   ← 表头
///   1,202,,0,0,0,…,-211,274,6   ← 数据行：一行一个 die 节点
/// </code>
///
/// 图谱语义：
/// - 节点 = 每个 die（PosX/PosY 为整数阵列坐标，可为负，统一平移到 0 基准）；
/// - 属性 = TEST 序号、BIN CODE、POLAR、A/B/C 量测列（重复列名自动编号为 A1..A16）；
/// - 边 = 本格式不含边数据，解析时输出 <see cref="IssueCodes.NoEdges"/> 告警。
///
/// 兼容性：分隔符（, ; \t 自动探测）、UTF-8 / UTF-8 BOM、空值（BIN 为空的 die 记为 Null）。
///
/// 错误约定：缺必需列 / 无表头 / 零条 die 记录 → 非致命错误（写入 map.Issues 后返回空图，
/// 与其他 Reader 一致不抛异常）；坏坐标 / 行截断 / 重复 TEST / 重复坐标 → 逐条告警（超 20 条聚合）。
/// </summary>
public sealed class SanAnCsvReader : IWaferMapReader
{
    /// <summary>解析问题代码，便于测试与 UI 精确匹配。</summary>
    public static class IssueCodes
    {
        public const string NoHeader = "SANAN_NO_HEADER";
        public const string MissingColumn = "SANAN_MISSING_COLUMN";
        public const string Empty = "SANAN_EMPTY";
        public const string ReadFail = "SANAN_READ_FAIL";
        public const string BadCoord = "SANAN_BAD_COORD";
        public const string RowTruncated = "SANAN_ROW_TRUNCATED";
        public const string DuplicateTest = "SANAN_DUP_TEST";
        public const string DuplicatePos = "SANAN_DUP_POS";
        public const string CoordShift = "SANAN_COORD_SHIFT";
        public const string NoEdges = "SANAN_NO_EDGES";
        public const string NoBinClass = "SANAN_NO_BIN_CLASS";
    }

    /// <summary>同类逐行告警的最大条数，超过后聚合为一条汇总告警。</summary>
    public const int MaxPerRowIssues = 20;

    private static readonly HashSet<string> MetadataKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "FileID", "TestTime", "FileName", "Operator", "Specification",
        "WorkID", "ProductName", "DeviceNumber", "TransferTime",
    };

    private readonly bool _captureMeasurements;
    private readonly IReadOnlyDictionary<string, NeutralBinClass>? _binClassMap;

    /// <param name="captureMeasurements">
    /// 是否保留 A/B/C 量测列为 die 属性。大文件（25 万 die × 48 列）全量保留内存可观，
    /// 只关心 bin 分布时可关闭；TEST / BIN CODE / POLAR 始终保留。
    /// </param>
    /// <param name="binClassMap">bin 码 → 中性类别映射（如 {"202": Pass, "32": Fail}）。
    /// 不提供时所有 bin 判为 Unknown 并输出告警——文件本身不含 pass/fail 声明。</param>
    public SanAnCsvReader(
        bool captureMeasurements = true,
        IReadOnlyDictionary<string, NeutralBinClass>? binClassMap = null)
    {
        _captureMeasurements = captureMeasurements;
        _binClassMap = binClassMap;
    }

    public WaferMapFormat Format => WaferMapFormat.SanAnCsv;

    public IReadOnlyList<string> SupportedExtensions => [".csv", ".txt"];

    public double DetectConfidence(in FormatProbe probe)
    {
        var lines = probe.HeadText.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0)
            .ToArray();

        var score = 0.0;
        var metadataHits = 0;
        foreach (var line in lines)
        {
            var tokens = SplitLine(line, DetectDelimiter(line));
            if (tokens.Count == 0) continue;

            var normalized = tokens.Select(Norm).ToArray();
            if (normalized[0] == "TEST" &&
                normalized.Contains("BIN") &&
                normalized.Contains("POSX") &&
                normalized.Contains("POSY"))
            {
                score = Math.Max(score, 0.97);
                break; // 表头即最强证据
            }

            if (normalized[0].Length > 0 && MetadataKeys.Contains(normalized[0]))
                metadataHits++;
        }

        // 只有元数据区、表头被截断在嗅探窗口之外：弱证据，避免误抢其他 CSV
        if (score == 0 && metadataHits >= 2) score = 0.60;

        var ext = probe.Extension?.ToLowerInvariant();
        if (ext is ".csv" or ".txt" && score > 0)
            score = Math.Min(1.0, score + 0.02);
        return score;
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

        // File.ReadAllLines 默认 UTF-8 且带 BOM 探测，兼容无 BOM / 带 BOM 两种编码
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex)
        {
            map.AddIssue(IssueCodes.ReadFail, $"文件读取失败：{ex.Message}", isWarning: false);
            return map;
        }

        // ---------- 1. 定位表头行 ----------
        var headerIndex = -1;
        var delimiter = ',';
        for (var i = 0; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var d = DetectDelimiter(lines[i]);
            var normalized = SplitLine(lines[i], d).Select(Norm).ToArray();
            // 只按首列 TEST 定位；缺 POSX/POSY 的情况交由下方 MissingColumn 给出更精确的错误
            if (normalized.Length >= 2 && normalized[0] == "TEST")
            {
                headerIndex = i;
                delimiter = d;
                break;
            }
        }

        if (headerIndex < 0)
        {
            map.AddIssue(IssueCodes.NoHeader,
                "未找到 TEST…PosX,PosY 表头行，不是湖北三安 CSV 图谱格式", isWarning: false);
            return map;
        }

        // ---------- 2. 元数据区（表头之前的 Key,Value 行） ----------
        for (var i = 0; i < headerIndex; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = SplitLine(line, DetectDelimiter(line));
            var key = parts.Count > 0 ? parts[0].Trim() : string.Empty;
            if (key.Length == 0) continue;
            var value = parts.Count > 1 ? parts[1].Trim() : string.Empty;
            map.SetMeta(key, value);
        }

        if (map.Metadata.TryGetValue("FileName", out var fileName) && fileName.Length > 0)
            map.SubstrateId = fileName;
        if (map.Metadata.TryGetValue("DeviceNumber", out var device) && device.Length > 0)
            map.DeviceId = device;
        else if (map.Metadata.TryGetValue("ProductName", out var product) && product.Length > 0)
            map.DeviceId = product;

        // ---------- 3. 表头解析：列名去重 + 逻辑列定位（表头映射） ----------
        var headerTokens = SplitLine(lines[headerIndex], delimiter)
            .Select(t => t.Trim())
            .ToArray();

        // 重复列名（A,B,C × N）自动编号：A1,B1,C1,…,A16,B16,C16
        var occurrence = new Dictionary<string, int>(StringComparer.Ordinal);
        var columnNames = new string[headerTokens.Length];
        for (var j = 0; j < headerTokens.Length; j++)
        {
            var token = headerTokens[j];
            var count = token.Length == 0 ? 1 : occurrence.TryGetValue(token, out var c) ? c : 0;
            occurrence[token] = count + 1;
        }
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var j = 0; j < headerTokens.Length; j++)
        {
            var token = headerTokens[j];
            if (token.Length == 0 || occurrence[token] <= 1)
            {
                columnNames[j] = token;
                continue;
            }
            var n = seen.TryGetValue(token, out var s) ? s : 0;
            seen[token] = n + 1;
            columnNames[j] = $"{token}{n + 1}";
        }

        var normalizedHeader = headerTokens.Select(Norm).ToArray();
        var binIdx = IndexOfColumn(normalizedHeader, "BIN");
        var posXIdx = IndexOfColumn(normalizedHeader, "POSX", "X");
        var posYIdx = IndexOfColumn(normalizedHeader, "POSY", "Y");
        var testIdx = IndexOfColumn(normalizedHeader, "TEST");
        var binCodeIdx = IndexOfColumn(normalizedHeader, "BINCODE");
        var polarIdx = IndexOfColumn(normalizedHeader, "POLAR");

        var missing = new List<string>();
        if (binIdx < 0) missing.Add("BIN");
        if (posXIdx < 0) missing.Add("PosX");
        if (posYIdx < 0) missing.Add("PosY");
        if (missing.Count > 0)
        {
            map.AddIssue(IssueCodes.MissingColumn,
                $"表头缺少必需列：{string.Join("、", missing)}（TEST / BIN CODE / POLAR 为可选列）",
                isWarning: false);
            return map;
        }

        // 属性列 = 除 BIN / PosX / PosY 外的全部列（关闭量测开关时仅留 TEST / BIN CODE / POLAR）
        var isMeasurementColumn = new bool[headerTokens.Length];
        for (var j = 0; j < headerTokens.Length; j++)
            isMeasurementColumn[j] = j != binIdx && j != posXIdx && j != posYIdx &&
                                      j != testIdx && j != binCodeIdx && j != polarIdx;

        var attrIndexes = new List<int>();
        for (var j = 0; j < headerTokens.Length; j++)
        {
            if (j == binIdx || j == posXIdx || j == posYIdx) continue;
            if (isMeasurementColumn[j] && !_captureMeasurements) continue;
            attrIndexes.Add(j);
        }

        var attrNames = attrIndexes.Select(j => columnNames[j]).ToList();
        var hasAttributes = attrNames.Count > 0;
        if (hasAttributes) map.SetDieAttributeColumns(attrNames);

        // ---------- 4. 数据行：节点 + 属性 ----------
        var records = new List<(int X, int Y, string Bin, NeutralBinClass Class, string[]? Attrs)>();
        var interned = new Dictionary<string, string>(StringComparer.Ordinal);
        var testSeen = new Dictionary<int, int>();
        var posSeen = new Dictionary<(int X, int Y), int>();
        var requiredMax = Math.Max(binIdx, Math.Max(posXIdx, posYIdx));
        var badCoordShown = 0;
        var truncatedShown = 0;
        var badCoordTotal = 0;
        var truncatedTotal = 0;

        for (var i = headerIndex + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;

            var parts = SplitLine(line, delimiter);
            if (parts.All(string.IsNullOrWhiteSpace)) continue;

            var lineNo = i + 1;
            if (parts.Count <= requiredMax)
            {
                truncatedTotal++;
                if (truncatedShown < MaxPerRowIssues)
                {
                    truncatedShown++;
                    map.AddIssue(IssueCodes.RowTruncated,
                        $"第 {lineNo} 行字段数 {parts.Count} 少于表头必需列，已跳过");
                }
                continue;
            }

            if (!TryNumber(parts[posXIdx], out var x) || !TryNumber(parts[posYIdx], out var y))
            {
                badCoordTotal++;
                if (badCoordShown < MaxPerRowIssues)
                {
                    badCoordShown++;
                    map.AddIssue(IssueCodes.BadCoord,
                        $"第 {lineNo} 行 PosX/PosY 无法解析为数字（\"{parts[posXIdx]}\",\"{parts[posYIdx]}\"），已跳过");
                }
                continue;
            }

            var dieX = (int)Math.Round(x);
            var dieY = (int)Math.Round(y);

            if (posSeen.TryGetValue((dieX, dieY), out var firstLine))
                map.AddIssue(IssueCodes.DuplicatePos,
                    $"第 {lineNo} 行坐标 ({dieX},{dieY}) 与第 {firstLine} 行重复，后者覆盖前者");
            else
                posSeen[(dieX, dieY)] = lineNo;

            if (testIdx >= 0 &&
                TryNumber(parts[testIdx], out var testNo) &&
                !testSeen.TryAdd((int)testNo, lineNo))
                map.AddIssue(IssueCodes.DuplicateTest,
                    $"第 {lineNo} 行 TEST 序号 {(int)testNo} 与第 {testSeen[(int)testNo]} 行重复");

            var bin = parts[binIdx].Trim();
            var binCode = binCodeIdx >= 0 ? parts[binCodeIdx].Trim() : string.Empty;

            string[]? attrs = null;
            if (hasAttributes)
            {
                attrs = new string[attrIndexes.Count];
                for (var k = 0; k < attrIndexes.Count; k++)
                {
                    var j = attrIndexes[k];
                    var value = j < parts.Count ? parts[j].Trim() : string.Empty;
                    attrs[k] = interned.TryGetValue(value, out var shared)
                        ? shared
                        : interned[value] = value; // 值去重：25 万行全 0 / 有限极性时大幅省内存
                }
            }

            records.Add((dieX, dieY, bin, Classify(bin), attrs));
        }

        if (truncatedTotal > MaxPerRowIssues)
            map.AddIssue(IssueCodes.RowTruncated, $"另有 {truncatedTotal - MaxPerRowIssues} 行字段数不足，已跳过（仅报告前 {MaxPerRowIssues} 行）");
        if (badCoordTotal > MaxPerRowIssues)
            map.AddIssue(IssueCodes.BadCoord, $"另有 {badCoordTotal - MaxPerRowIssues} 行坐标无法解析，已跳过（仅报告前 {MaxPerRowIssues} 行）");

        if (records.Count == 0)
        {
            map.AddIssue(IssueCodes.Empty, "表头之后未解析到任何 die 记录", isWarning: false);
            return map;
        }

        // ---------- 5. bin 定义表 ----------
        var binDescription = new Dictionary<string, string>(StringComparer.Ordinal);
        if (binCodeIdx >= 0)
        {
            for (var i = headerIndex + 1; i < lines.Length && binDescription.Count == 0; i++)
            {
                var parts = SplitLine(lines[i], delimiter);
                if (parts.Count <= requiredMax) continue;
                var bin = parts[binIdx].Trim();
                var code = binCodeIdx < parts.Count ? parts[binCodeIdx].Trim() : string.Empty;
                if (bin.Length > 0 && code.Length > 0) binDescription[bin] = code;
            }
        }

        foreach (var bin in records.Where(r => r.Bin.Length > 0).Select(r => r.Bin).Distinct())
        {
            map.AddBin(new NeutralBinDefinition
            {
                Code = bin,
                Class = _binClassMap is not null && _binClassMap.TryGetValue(bin, out var cls)
                    ? cls
                    : NeutralBinClass.Unknown,
                Description = binDescription.TryGetValue(bin, out var d) ? d : string.Empty,
            });
        }

        if (_binClassMap is null && map.BinDefinitions.Count > 0)
            map.AddIssue(IssueCodes.NoBinClass,
                "文件不含 bin pass/fail 声明，全部 bin 判为 Unknown（GoodDies 为空）；" +
                "如需良率统计请通过构造参数注入 bin 类别映射");

        // ---------- 6. 写入中性模型（负坐标平移到 0 基准） ----------
        var minX = records.Min(r => r.X);
        var minY = records.Min(r => r.Y);
        foreach (var r in records)
        {
            var nx = r.X - minX;
            var ny = r.Y - minY;
            map.AddDie(new NeutralDie(nx, ny) { BinCode = r.Bin, Class = r.Class });
            if (r.Attrs is not null) map.SetDieAttributes(nx, ny, r.Attrs);
        }

        if (minX < 0 || minY < 0)
            map.AddIssue(IssueCodes.CoordShift,
                $"原始 PosX/PosY 含负值（晶圆中心原点），已平移到 0 基准：offset=({minX},{minY})");

        map.Layout = new NeutralLayout
        {
            Columns = records.Max(r => r.X) - minX + 1,
            Rows = records.Max(r => r.Y) - minY + 1,
            OriginLocation = OriginLocation.LowerLeft,
            AxisDirection = AxisDirection.UpRight,
        };

        map.AddIssue(IssueCodes.NoEdges,
            "三安 CSV 为节点-属性图谱（节点=die，属性=TEST/BIN CODE/POLAR/量测值），不含边数据");

        return map;
    }

    private NeutralBinClass Classify(string bin)
    {
        if (bin.Length == 0) return NeutralBinClass.Null;
        if (_binClassMap is not null && _binClassMap.TryGetValue(bin, out var cls)) return cls;
        return NeutralBinClass.Unknown;
    }

    private static int IndexOfColumn(string[] normalizedHeader, params string[] aliases)
    {
        foreach (var alias in aliases)
        {
            var idx = Array.IndexOf(normalizedHeader, alias);
            if (idx >= 0) return idx;
        }
        return -1;
    }

    /// <summary>按分隔符拆行，保留原始值（元数据值含空格，如 "2026-11-24 20:40"）。</summary>
    private static List<string> SplitLine(string line, char delimiter) =>
        [.. line.Split(delimiter)];

    /// <summary>按出现次数探测分隔符（, ; \t），默认逗号。</summary>
    private static char DetectDelimiter(string line)
    {
        var comma = 0;
        var semicolon = 0;
        var tab = 0;
        foreach (var c in line)
        {
            switch (c)
            {
                case ',': comma++; break;
                case ';': semicolon++; break;
                case '\t': tab++; break;
            }
        }
        return semicolon > comma && semicolon > tab ? ';'
             : tab > comma ? '\t'
             : ',';
    }

    private static string Norm(string s) =>
        new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    private static bool TryNumber(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
