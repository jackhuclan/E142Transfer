using System.Xml.Linq;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Models;

namespace WaferMap.Import.Readers;

/// <summary>
/// SEMI E142 读取器：复用现有 E142TransferMapParser 解析 Layout / BinCode / TransferMap，
/// 并补上 2DArray / Array / Coordinate 三种 bin 阵列的读取（原工程只解析结构、未解析 bin 数据）。
/// 解析仍按 LocalName 匹配，兼容各厂命名空间版本差异。
///
/// 层级布局处理（如矽芯微 ESD051：W1 → F1..F72 → R1..R9 → D1，die 网格挂 M1）：
/// 1. 按 SubstrateMap/@LayoutSpecifier 的末段解析出真正承载 bin 网格的布局（"W1/M1" → M1）；
/// 2. 多张 SubstrateMap（晶圆图 + Reticle 场图）并存时只导入目标图，其余记 Issue 跳过；
/// 3. BinDefinition 缺 BinQuality 时，先按描述启发式归类，再用 &lt;GoodDevices&gt; 对账推断 Pass。
/// </summary>
public sealed class E142MapReader : IWaferMapReader
{
    public WaferMapFormat Format => WaferMapFormat.E142;

    public IReadOnlyList<string> SupportedExtensions => [".xml", ".e142", ".x142", ".txt"];

    public double DetectConfidence(in FormatProbe probe)
    {
        var text = probe.HeadText;
        var hasRoot = text.Contains("MapData", StringComparison.OrdinalIgnoreCase);
        var hasMarker = text.Contains("SubstrateMap", StringComparison.OrdinalIgnoreCase)
                     || text.Contains("semi-org", StringComparison.OrdinalIgnoreCase)
                     || text.Contains("E142", StringComparison.OrdinalIgnoreCase);
        if (!hasRoot || !hasMarker) return 0;

        var score = 0.95;
        var ext = probe.Extension?.ToLowerInvariant();
        if (ext is ".xml" or ".e142" or ".x142") score = Math.Min(1.0, score + 0.05);
        return score;
    }

    public NeutralWaferMap Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var doc = XDocument.Load(path);
        var parsed = new E142TransferMapParser().Parse(doc);

        // ---- 选择目标 SubstrateMap 及其承载布局 ----
        var (frame, layout) = SelectTargetMap(parsed);

        var map = new NeutralWaferMap
        {
            Format = Format,
            SourcePath = path,
            LotId = parsed.LotId ?? string.Empty,
            SubstrateId = frame.SubstrateId,
            SubstrateType = frame.SubstrateType,
            Layout = new NeutralLayout
            {
                Columns = layout.Columns,
                Rows = layout.Rows,
                StepSizeX = layout.StepSizeX,
                StepSizeY = layout.StepSizeY,
                OriginLocation = frame.OriginLocation,
                AxisDirection = frame.AxisDirection,
                Orientation = frame.Orientation,
            },
        };

        // die 物理尺寸：DeviceSize 按 DefaultUnits 换算成 µm（G85/SINF 口径）
        if (layout.DeviceSizeX is { } dsx && layout.DeviceSizeY is { } dsy)
        {
            var factor = ToMicrometerFactor(layout.DefaultUnits);
            if (factor is { } f)
            {
                map.DieSizeX = dsx * f;
                map.DieSizeY = dsy * f;
            }
        }

        // bin 定义：仅取目标 SubstrateMap 的表；缺 BinQuality 时按描述启发式归类
        var targetTable = parsed.BinTables
            .FirstOrDefault(t => SameFrame(t.Frame, frame)).Definitions
            ?? parsed.BinTables.FirstOrDefault().Definitions
            ?? new Dictionary<string, BinDefinition>(StringComparer.Ordinal);
        foreach (var (code, def) in targetTable)
        {
            var cls = def.Quality != BinQuality.Unknown
                ? NeutralBinDefinition.FromQuality(def.Quality)
                : InferFromDescription(def.Description);
            map.AddBin(new NeutralBinDefinition
            {
                Code = code,
                Description = def.Description,
                Class = cls,
            });
        }

        foreach (var (targetFrame, tm) in parsed.TransferMaps)
        foreach (var t in tm.Entries)
        {
            if (!t.HasCoordinates) continue;
            map.AddTransfer(new NeutralTransfer(
                t.FX!.Value, t.FY!.Value, t.TX!.Value, t.TY!.Value,
                t.FID, t.TID,
                tm.FromSubstrateType, tm.FromSubstrateId,
                targetFrame.SubstrateType, targetFrame.SubstrateId));
        }

        ReadBinArrays(doc, map, layout, frame, parsed);

        // GoodDevices 对账：与声明良品数唯一吻合的 bin 即 Pass（矽芯微等厂商省略 BinQuality 时的兜底）
        ReconcileGoodDevices(map, parsed);

        if (!map.Layout.IsValid)
            map.AddIssue("E142_NO_LAYOUT", "文件缺少有效 Layout/Dimension，无法建立 die 网格", isWarning: false);

        return map;
    }

    // ---------- 目标 SubstrateMap / Layout 选择 ----------

    /// <summary>
    /// 选择要导入的 SubstrateMap：优先 Wafer 类型；同类型下取解析出的布局网格最大者。
    /// 返回其 MapFrame 与按 LayoutSpecifier 解析出的布局。
    /// </summary>
    private static (MapFrame Frame, E142Layout Layout) SelectTargetMap(E142DocumentModel parsed)
    {
        MapFrame? bestFrame = null;
        E142Layout? bestLayout = null;
        var bestScore = -1L;

        foreach (var (f, _) in parsed.BinTables)
        {
            var layout = ResolveLayout(parsed.Layouts, f.LayoutSpecifier);
            var score = (long)layout.Columns * layout.Rows;

            var preferWafer = f.SubstrateType == SubstrateType.Wafer &&
                              (bestFrame is null || bestFrame.SubstrateType != SubstrateType.Wafer);
            if (score > bestScore || preferWafer)
            {
                bestFrame = f;
                bestLayout = layout;
                bestScore = score;
            }
        }

        if (bestFrame is not null && bestLayout is not null)
            return (bestFrame, bestLayout);

        // 无 BinCodeMap 时退回结构信息
        var fallbackFrame = parsed.Substrates.FirstOrDefault() ?? new MapFrame();
        return (fallbackFrame, ResolveLayout(parsed.Layouts, fallbackFrame.LayoutSpecifier));
    }

    /// <summary>
    /// 按 LayoutSpecifier 解析承载 bin 网格的布局："W1/M1" → 末段 M1。
    /// 找不到时回退为网格最大的布局；完全无布局时返回空布局。
    /// </summary>
    private static E142Layout ResolveLayout(IReadOnlyList<E142Layout> layouts, string? layoutSpecifier)
    {
        var id = layoutSpecifier?
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();
        if (!string.IsNullOrEmpty(id))
        {
            var hit = layouts.FirstOrDefault(l =>
                string.Equals(l.LayoutId, id, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }

        return layouts.OrderByDescending(l => (long)l.Columns * l.Rows).FirstOrDefault()
               ?? new E142Layout();
    }

    private static bool SameFrame(MapFrame a, MapFrame b) =>
        string.Equals(a.SubstrateId, b.SubstrateId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.LayoutSpecifier, b.LayoutSpecifier, StringComparison.Ordinal);

    // ---------- bin 阵列读取 ----------

    /// <summary>仅读取目标 SubstrateMap 的 Overlay/BinCodeMap；其余 SubstrateMap 记 Issue 跳过。</summary>
    private static void ReadBinArrays(
        XDocument doc, NeutralWaferMap map, E142Layout layout,
        MapFrame targetFrame, E142DocumentModel parsed)
    {
        var root = doc.Root;
        if (root is null) return;

        var mapsNode = FindChild(root, "SubstrateMaps");
        var smNodes = mapsNode is null ? [] : Children(mapsNode, "SubstrateMap").ToList();
        if (smNodes.Count == 0) return;

        var targetNode = smNodes.FirstOrDefault(n => SameFrame(
            new MapFrame
            {
                SubstrateId = Attr(n, "SubstrateId")?.Trim() ?? string.Empty,
                LayoutSpecifier = Attr(n, "LayoutSpecifier")?.Trim() ?? string.Empty,
            },
            targetFrame)) ?? smNodes[0];

        // 未导入的附属图（如 Reticle 场图）记录告警，避免静默丢数据
        var skipped = smNodes.Where(n => !ReferenceEquals(n, targetNode))
            .Select(n => Attr(n, "LayoutSpecifier") ?? Attr(n, "SubstrateId") ?? "?")
            .ToList();
        if (skipped.Count > 0)
            map.AddIssue("E142_EXTRA_MAPS_SKIPPED",
                $"文件含 {smNodes.Count} 张 SubstrateMap，已导入 {targetFrame.SubstrateId}/{targetFrame.LayoutSpecifier}，" +
                $"跳过：{string.Join(", ", skipped)}");

        foreach (var bcm in Descendants(targetNode, "BinCodeMap"))
        {
            var nullBin = Attr(bcm, "NullBin");
            var binType = E142EnumParser.ParseBinType(Attr(bcm, "BinType"));
            var mapType = E142EnumParser.ParseMapType(Attr(bcm, "MapType"));

            switch (mapType)
            {
                case E142MapType.TwoDArray:
                case E142MapType.Array:
                    ReadFlatArray(bcm, map, layout, nullBin, binType, mapType);
                    break;

                case E142MapType.Coordinate:
                    ReadCoordinateArray(bcm, map, nullBin);
                    break;

                case E142MapType.RowColumn:
                default:
                    map.AddIssue("E142_MAPTYPE_UNSUPPORTED",
                        $"MapType={E142EnumParser.ToE142(mapType)} 的 bin 阵列尚未解析，仅结构与 TransferMap 已读取");
                    break;
            }
        }
    }

    private static void ReadFlatArray(
        XElement bcm, NeutralWaferMap map, E142Layout layout,
        string? nullBin, BinType binType, E142MapType mapType)
    {
        // 每个 <BinCode> 元素承载一行（2DArray 规范）；严禁跨元素拼接后按换行切分——
        // 元素值内部不含换行，拼接会把整个圆图压成一行。
        var lines = Children(bcm, "BinCode")
            .Select(e => e.Value.Trim())
            .Where(l => l.Length > 0)
            .ToArray();
        if (lines.Length == 0) return;

        // Array 型：单个长字符串按列宽切分
        if (mapType == E142MapType.Array && layout.Columns > 0)
            lines = Chunk(string.Concat(lines), layout.Columns);

        // 行列数与声明 Dimension 对账，异常时告警而非静默产出畸变网格
        if (layout.Rows > 0 && lines.Length != layout.Rows)
            map.AddIssue("E142_ROW_COUNT_MISMATCH",
                $"BinCode 行数 {lines.Length} 与 Layout {layout.LayoutId} Dimension Y={layout.Rows} 不符");
        if (layout.Columns > 0)
        {
            var bad = lines.Select((l, i) => (l, i)).FirstOrDefault(t => t.l.Length != layout.Columns);
            if (bad.l is not null)
                map.AddIssue("E142_COLUMN_COUNT_MISMATCH",
                    $"BinCode 第 {bad.i} 行长度 {bad.l.Length} 与 Layout {layout.LayoutId} Dimension X={layout.Columns} 不符");
        }

        for (var row = 0; row < lines.Length; row++)
        {
            var tokens = binType == BinType.Ascii
                ? lines[row].Select(ch => ch.ToString()).ToArray()
                : lines[row].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            for (var col = 0; col < tokens.Length; col++)
            {
                var code = tokens[col];
                if (nullBin is not null && string.Equals(code, nullBin, StringComparison.OrdinalIgnoreCase))
                    continue;

                var cls = ResolveClass(map, code);
                EnsureBin(map, code, cls);
                map.AddDie(new NeutralDie(col, row) { BinCode = code, Class = cls });
            }
        }
    }

    private static void ReadCoordinateArray(XElement bcm, NeutralWaferMap map, string? nullBin)
    {
        foreach (var node in Descendants(bcm, "Bin"))
        {
            if (!int.TryParse(Attr(node, "X"), out var x) || !int.TryParse(Attr(node, "Y"), out var y))
                continue;
            var code = Attr(node, "BinCode") ?? string.Empty;
            if (nullBin is not null && string.Equals(code, nullBin, StringComparison.OrdinalIgnoreCase))
                continue;
            var cls = ResolveClass(map, code);
            EnsureBin(map, code, cls);
            map.AddDie(new NeutralDie(x, y) { BinCode = code, Class = cls });
        }
    }

    // ---------- bin 语义兜底 ----------

    /// <summary>BinDefinition 缺 BinQuality 时的描述启发式（仅识别常见词，不臆测）。</summary>
    private static NeutralBinClass InferFromDescription(string description)
    {
        var d = description.Trim().ToUpperInvariant();
        if (d.Contains("PASS") || d.Contains("GOOD")) return NeutralBinClass.Pass;
        if (d.Contains("EDGE")) return NeutralBinClass.Edge;
        if (d.Contains("FAIL") || d.Contains("BAD") || d.Contains("VOID")) return NeutralBinClass.Fail;
        if (d.Contains("REFERENCE") || d.Contains("REF")) return NeutralBinClass.Reference;
        if (d.Contains("SKIP")) return NeutralBinClass.Skip;
        if (d.Contains("NULL") || d.Contains("EMPTY")) return NeutralBinClass.Null;
        return NeutralBinClass.Unknown;
    }

    /// <summary>
    /// GoodDevices 对账：统计各 bin 的实际 die 数，与 &lt;GoodDevices&gt; 唯一吻合者推断为 Pass。
    /// 只把 Unknown 升级为 Pass，绝不覆盖文件里已声明的类别；对不上或有歧义则不动。
    /// </summary>
    private static void ReconcileGoodDevices(NeutralWaferMap map, E142DocumentModel parsed)
    {
        var goodDevices = parsed.Substrates.FirstOrDefault(s => s.GoodDevices.HasValue)?.GoodDevices;
        if (goodDevices is not { } target || target <= 0 || map.Dies.Count == 0) return;

        var counts = map.Dies.Values.GroupBy(d => d.BinCode)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var matches = counts.Where(kv => kv.Value == target).Select(kv => kv.Key).ToList();
        if (matches.Count != 1) return;

        var code = matches[0];
        var def = map.BinDefinitions.GetValueOrDefault(code);
        if (def is { Class: not NeutralBinClass.Unknown and not NeutralBinClass.Pass }) return;

        map.AddBin(new NeutralBinDefinition
        {
            Code = code,
            Description = def?.Description ?? string.Empty,
            Class = NeutralBinClass.Pass,
        });

        foreach (var (pos, die) in map.Dies.Where(kv => kv.Value.BinCode == code).ToList())
            map.AddDie(die with { Class = NeutralBinClass.Pass });
    }

    // ---------- XML 辅助：按 LocalName 匹配，忽略命名空间版本差异 ----------

    private static NeutralBinClass ResolveClass(NeutralWaferMap map, string code) =>
        map.BinDefinitions.TryGetValue(code, out var def) ? def.Class : NeutralBinClass.Unknown;

    private static void EnsureBin(NeutralWaferMap map, string code, NeutralBinClass cls)
    {
        if (!map.BinDefinitions.ContainsKey(code))
            map.AddBin(new NeutralBinDefinition { Code = code, Class = cls, Description = cls.ToString() });
    }

    /// <summary>DefaultUnits → µm 换算系数；未知单位返回 null（不换算）。</summary>
    private static double? ToMicrometerFactor(string? units) => units?.Trim().ToLowerInvariant() switch
    {
        "mm" => 1000.0,
        "um" or "µm" or "micron" or "microns" => 1.0,
        _ => null,
    };

    private static string[] Chunk(string text, int width)
    {
        var result = new List<string>();
        for (var i = 0; i < text.Length; i += width)
            result.Add(text.Substring(i, Math.Min(width, text.Length - i)));
        return [.. result];
    }

    private static IEnumerable<XElement> Descendants(XElement parent, string localName) =>
        parent.Descendants().Where(e => e.Name.LocalName == localName);

    private static IEnumerable<XElement> Children(XElement parent, string localName) =>
        parent.Elements().Where(e => e.Name.LocalName == localName);

    private static XElement? FindChild(XElement parent, string localName) =>
        Children(parent, localName).FirstOrDefault();

    private static string? Attr(XElement? element, string localName) =>
        element?.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;
}
