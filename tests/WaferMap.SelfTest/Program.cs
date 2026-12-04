using System.Xml.Linq;
using WaferMap;
using WaferMap.Models;

Console.WriteLine("=== E142 TransferMap 骨架自检 ===\n");

// ---------- 1. 构造一颗 wafer 上的 die 及下游去向 ----------
var waferFrame = new MapFrame
{
    SubstrateType = SubstrateType.Wafer,
    SubstrateId = "WAFER-001",
    LayoutSpecifier = "WaferMap/LAYOUT",
    OriginLocation = OriginLocation.LowerLeft,
    AxisDirection = AxisDirection.UpRight,
    Orientation = WaferOrientation.Degree0,
};

var dies = new List<DieResult>
{
    new() { X = 12, Y = 8, BinCode = "P", ElClass = "OK", PlClass = "OK", AoiClass = "OK" },
    new() { X = 13, Y = 8, BinCode = "F", ElClass = "NG", PlClass = "OK", AoiClass = "OK" },
    new() { X = 14, Y = 8, BinCode = "P", ElClass = "OK", PlClass = "OK", AoiClass = "NG" },
    new() { X = 99, Y = 99, BinCode = ".", IsDie = false }, // NullBin 空位，应被跳过
};

dies[0].Transfers.Add(new TransferRef(SubstrateType.Strip, "STRIP-A", 3, 1, "U-0301")
{
    StackLayer = 0,
    LotId = "LOT-2401",
    Slot = 7,
});
dies[2].Transfers.Add(new TransferRef(SubstrateType.Strip, "STRIP-A", 3, 2, "U-0302")
{
    StackLayer = 0,
});
// 3D 堆叠：同一封装位第二层，来自另一颗 die
dies[1].Transfers.Add(new TransferRef(SubstrateType.Strip, "STRIP-A", 3, 1, "U-0301")
{
    StackLayer = 1,
});

// ---------- 2. 生成 TransferMap 并写出完整 E142 文档 ----------
var projector = new DieTransferProjector(waferFrame);
var transferMap = projector.BuildTransferMap(dies);
Console.WriteLine($"生成 <T> 记录数: {transferMap.Entries.Count}（期望 3，NullBin 已跳过）");

var layout = new E142Layout
{
    LayoutId = "LAYOUT",
    Columns = 320,
    Rows = 309,
    StepSizeX = 0.63,
    StepSizeY = 0.64,
    ProductId = "TESTDEVICE_00",
};
var writer = new E142TransferMapWriter();
var targetFrame = new MapFrame
{
    SubstrateType = SubstrateType.Strip,
    SubstrateId = "STRIP-A",
    LayoutSpecifier = "StripMap/LAYOUT",
};
var doc = writer.Build(transferMap, targetFrame, layout);
var outPath = Path.Combine(AppContext.BaseDirectory, "sample-transfer.e142.xml");
E142TransferMapWriter.Save(doc, outPath);
Console.WriteLine($"写出: {outPath}");

// ---------- 3. 解析回来，验证闭环 ----------
var parser = new E142TransferMapParser();
var parsed = parser.ParseFile(outPath);
Console.WriteLine($"解析 Namespace: {parsed.NamespaceUri}");
Console.WriteLine($"解析 TransferMap 数: {parsed.TransferMaps.Count}");

var parsedTm = parsed.TransferMaps[0].TransferMap;
Console.WriteLine($"解析 <T> 记录数: {parsedTm.Entries.Count}");
Console.WriteLine($"FromSubstrate: {E142EnumParser.ToE142(parsedTm.FromSubstrateType)} {parsedTm.FromSubstrateId}");

var expected = new[]
{
    (12, 8, 3, 1),
    (13, 8, 3, 1),
    (14, 8, 3, 2),
};
for (var i = 0; i < expected.Length; i++)
{
    var e = parsedTm.Entries[i];
    var ok = e.FX == expected[i].Item1 && e.FY == expected[i].Item2
          && e.TX == expected[i].Item3 && e.TY == expected[i].Item4;
    Console.WriteLine($"  T{i}: {e} -> {(ok ? "OK" : "FAIL")}");
    if (!ok) throw new InvalidOperationException("解析结果与写入不一致");
}

// ---------- 4. 反查索引：由成品位号查回晶圆坐标 ----------
var reverse = DieTransferProjector.BuildReverseIndex(parsed);
var back = reverse[("TransferMap", 3, 1)];
Console.WriteLine($"\n反查 STRIP-A(3,1) 的源 die 数: {back.Count}（期望 2，3D 堆叠）");
foreach (var src in back) Console.WriteLine($"  {src}");
if (back.Count != 2) throw new InvalidOperationException("3D 堆叠反查数量不对");

// ---------- 5. 坐标归一化：默认 LowerLeft / UpRight ----------
var p = CoordinateNormalizer.ToLogical(0, 0, 10, 10,
    OriginLocation.LowerLeft, AxisDirection.UpRight);
Console.WriteLine($"\nLowerLeft/UpRight (0,0) -> 逻辑 (Col={p.Col}, Row={p.Row})（期望 0,9）");
if (p.Col != 0 || p.Row != 9) throw new InvalidOperationException("坐标归一化错误");

var roundTrip = CoordinateNormalizer.ToFile(p.Col, p.Row, 10, 10,
    OriginLocation.LowerLeft, AxisDirection.UpRight);
Console.WriteLine($"逻辑 ({p.Col},{p.Row}) -> 文件 ({roundTrip.X},{roundTrip.Y})（期望 0,0）");
if (roundTrip.X != 0 || roundTrip.Y != 0) throw new InvalidOperationException("坐标往返不一致");

// ---------- 6. 解析一份带 BinCodeMap + TransferMap 的真实结构样例 ----------
const string sampleXml = """
<?xml version="1.0" encoding="UTF-8"?>
<MapData xmlns="urn:semi-org:xsd.E142-1.V1005.SubstrateMap">
  <Layouts>
    <Layout LayoutId="LAYOUT" DefaultUnits="mm">
      <Dimension X="320" Y="309" />
      <StepSize X="0.63" Y="0.64" />
    </Layout>
  </Layouts>
  <Substrates>
    <Substrate SubstrateType="Wafer" SubstrateId="WAFER-X">
      <GoodDevices>68000</GoodDevices>
    </Substrate>
  </Substrates>
  <SubstrateMaps>
    <SubstrateMap SubstrateType="Strip" SubstrateId="STRIP-X"
                  LayoutSpecifier="StripMap/LAYOUT" OriginLocation="UpperRight" AxisDirection="DownLeft">
      <Overlay MapName="SortGrade" MapVersion="1">
        <BinCodeMap BinType="Ascii" NullBin="." MapType="2DArray">
          <BinDefinitions>
            <BinDefinition BinCode="P" BinDescription="PASS" BinQuality="Pass" Pick="true" />
            <BinDefinition BinCode="F" BinDescription="OPEN" BinQuality="Fail" BinCount="12" />
          </BinDefinitions>
          <BinCode>PPFFPP</BinCode>
        </BinCodeMap>
      </Overlay>
      <Overlay MapName="TransferMap" MapVersion="1">
        <TransferMap FromSubstrateType="Wafer" FromSubstrateId="WAFER-X">
          <T FX="10" FY="20" TX="1" TY="1" FID="P" TID="U-0101" />
          <T FX="11" FY="20" TX="1" TY="2" FID="F" TID="U-0102" />
        </TransferMap>
      </Overlay>
    </SubstrateMap>
  </SubstrateMaps>
</MapData>
""";
var parsed2 = parser.Parse(sampleXml);
var frame2 = parsed2.TransferMaps[0].Frame;
Console.WriteLine($"\n样例 SubstrateMap 坐标: {E142EnumParser.ToE142(frame2.OriginLocation)} / {E142EnumParser.ToE142(frame2.AxisDirection)}");
if (frame2.OriginLocation != OriginLocation.UpperRight ||
    frame2.AxisDirection != AxisDirection.DownLeft)
    throw new InvalidOperationException("坐标默认值解析错误");

var binTable = parsed2.BinTables[0].Definitions;
Console.WriteLine($"BinCode 定义数: {binTable.Count}, P.IsPass={binTable["P"].IsPass}, F.Count={binTable["F"].Count}");
if (!binTable["P"].IsPass || binTable["F"].Count != 12)
    throw new InvalidOperationException("BinCode 定义解析错误");

// ---------- 7. 追加 overlay 到已有文档 ----------
var extra = new E142TransferMap
{
    MapName = "TransferMap2",
    FromSubstrateType = SubstrateType.Wafer,
    FromSubstrateId = "WAFER-Y",
};
extra.Entries.Add(new TransferEntry { FX = 5, FY = 5, TX = 9, TY = 9 });
var doc2 = XDocument.Parse(sampleXml);
writer.AppendToDocument(doc2, "STRIP-X", extra);
var parsed3 = parser.Parse(doc2.ToString());
Console.WriteLine($"追加后 TransferMap 数: {parsed3.TransferMaps.Count}（期望 2）");
if (parsed3.TransferMaps.Count != 2) throw new InvalidOperationException("追加 overlay 失败");

ImportChecks.Run();
ExportChecks.Run();

// 可选端到端验收：dotnet run --project tests/WaferMap.SelfTest -- <样本.stdf> [样本.eg] [样本-telv0.dat]
// 不传路径时跳过，CI 与本地默认自检不依赖仓库外的绝对路径。
if (args.Length > 0 && File.Exists(args[0]))
{
    Console.WriteLine($"\n=== 真实 STDF 样本验收：{args[0]} ===");
    var real = new WaferMap.Import.Readers.StfMapReader().Read(args[0]);
    Console.WriteLine($"  网格 {real.Layout.Columns}×{real.Layout.Rows} · die {real.Dies.Count} · " +
                      $"良品 {real.GoodDies.Count()} · 不良 {real.Dies.Values.Count(d => d.Class == WaferMap.Import.Model.NeutralBinClass.Fail)}");
    Console.WriteLine($"  LOT={real.LotId} · DEVICE={real.DeviceId} · WAFER={real.SubstrateId} · " +
                      $"PRR 布局={real.Metadata.GetValueOrDefault("PrrLayout", "")}");
    if (real.Layout.Columns != 12 || real.Layout.Rows != 10 || real.Dies.Count != 96 ||
        real.GoodDies.Count() != 87)
        throw new InvalidOperationException("真实 STDF 样本解析结果与 10×12 / 96 die / 87 良品不一致");
    Console.WriteLine("  OK  真实样本解析通过（10×12 / 96 die / 87 良 / 9 不良）");
}

if (args.Length > 1 && File.Exists(args[1]))
{
    Console.WriteLine($"\n=== 真实 EG 样本验收：{args[1]} ===");
    var egPath = args[1];
    var importer = new WaferMap.Import.WaferMapImporter();
    var egOutcome = importer.Import(egPath);
    var eg = egOutcome.Map;
    Console.WriteLine($"  识别格式={egOutcome.Format} · 网格 {eg.Layout.Columns}×{eg.Layout.Rows} · " +
                      $"die {eg.Dies.Count} · 良品 {eg.GoodDies.Count()} · " +
                      $"不良 {eg.Dies.Values.Count(d => d.Class == WaferMap.Import.Model.NeutralBinClass.Fail)}");
    if (egOutcome.Format != WaferMap.Import.Abstractions.WaferMapFormat.Eg ||
        eg.Layout.Columns != 12 || eg.Layout.Rows != 10 || eg.Dies.Count != 96 ||
        eg.GoodDies.Count() != 87)
        throw new InvalidOperationException("真实 EG 样本解析结果与 10×12 / 96 die / 87 良品不一致");

    // round-trip：导入 → 导出 → 再导入，die 与类别必须一致
    var rtPath = Path.Combine(Path.GetTempPath(), "wafermap-eg-roundtrip-" + Guid.NewGuid().ToString("N") + ".eg");
    try
    {
        WaferMap.Export.EgMapExportWriter.WriteNeutral(eg, rtPath);
        var again = importer.ImportMap(rtPath);
        if (again.Dies.Count != eg.Dies.Count || again.GoodDies.Count() != eg.GoodDies.Count())
            throw new InvalidOperationException("EG round-trip 后 die / 良品数不一致");
        Console.WriteLine("  OK  真实样本解析 + 导出去→再导入闭环通过（10×12 / 96 die / 87 良 / 9 不良）");
    }
    finally
    {
        try { File.Delete(rtPath); } catch (IOException) { }
    }
}

if (args.Length > 2 && File.Exists(args[2]))
{
    Console.WriteLine($"\n=== 真实 TelV0 样本验收：{args[2]} ===");
    var telV0Path = args[2];
    var importer = new WaferMap.Import.WaferMapImporter();
    var telOutcome = importer.Import(telV0Path);
    var tel = telOutcome.Map;
    Console.WriteLine($"  识别格式={telOutcome.Format} · 网格 {tel.Layout.Columns}×{tel.Layout.Rows} · " +
                      $"die {tel.Dies.Count} · 良品 {tel.GoodDies.Count()} · " +
                      $"不良 {tel.Dies.Values.Count(d => d.Class == WaferMap.Import.Model.NeutralBinClass.Fail)}");
    if (telOutcome.Format != WaferMap.Import.Abstractions.WaferMapFormat.TelV0 ||
        tel.Layout.Columns != 12 || tel.Layout.Rows != 10 || tel.Dies.Count != 96 ||
        tel.GoodDies.Count() != 87)
        throw new InvalidOperationException("真实 TelV0 样本解析结果与 10×12 / 96 die / 87 良品不一致");

    // round-trip：导入 → 导出 → 再导入，die 与类别必须一致；头部与 flag 逐字节保真。
    var rtPath = Path.Combine(Path.GetTempPath(), "wafermap-telv0-roundtrip-" + Guid.NewGuid().ToString("N") + ".dat");
    try
    {
        WaferMap.Export.TelV0MapExportWriter.WriteNeutral(tel, rtPath);
        if (!File.ReadAllBytes(telV0Path).SequenceEqual(File.ReadAllBytes(rtPath)))
            throw new InvalidOperationException("TelV0 导出结果与真实样本不是逐字节一致");
        var again = importer.ImportMap(rtPath);
        if (again.Dies.Count != tel.Dies.Count || again.GoodDies.Count() != tel.GoodDies.Count())
            throw new InvalidOperationException("TelV0 round-trip 后 die / 良品数不一致");
        Console.WriteLine("  OK  真实样本解析 + 导出逐字节一致 + 再导入闭环通过（10×12 / 96 die / 87 良 / 9 不良）");
    }
    finally
    {
        try { File.Delete(rtPath); } catch (IOException) { }
    }
}

if (args.Length > 3 && File.Exists(args[3]))
{
    Console.WriteLine($"\n=== 真实 TelV1 (RMP) 样本验收：{args[3]} ===");
    var telV1Path = args[3];
    var importer = new WaferMap.Import.WaferMapImporter();
    var telV1Outcome = importer.Import(telV1Path);
    var telV1 = telV1Outcome.Map;
    Console.WriteLine($"  识别格式={telV1Outcome.Format} · 网格 {telV1.Layout.Columns}×{telV1.Layout.Rows} · " +
                      $"die {telV1.Dies.Count} · 良品 {telV1.GoodDies.Count()} · " +
                      $"不良 {telV1.Dies.Values.Count(d => d.Class == WaferMap.Import.Model.NeutralBinClass.Fail)}");
    if (telV1Outcome.Format != WaferMap.Import.Abstractions.WaferMapFormat.TelV1 ||
        telV1.Layout.Columns != 12 || telV1.Layout.Rows != 10 || telV1.Dies.Count != 96 ||
        telV1.GoodDies.Count() != 87)
        throw new InvalidOperationException("真实 TelV1 样本解析结果与 10×12 / 96 die / 87 良品不一致");

    // round-trip：导入 → 导出 → 再导入，逐字节一致且 die / 类别闭环。
    var rtPath = Path.Combine(Path.GetTempPath(),
        "wafermap-telv1-roundtrip-" + Guid.NewGuid().ToString("N") + ".rmp");
    try
    {
        WaferMap.Export.TelV1MapExportWriter.WriteNeutral(telV1, rtPath);
        if (!File.ReadAllBytes(telV1Path).SequenceEqual(File.ReadAllBytes(rtPath)))
            throw new InvalidOperationException("TelV1 导出结果与真实样本不是逐字节一致");
        var again = importer.ImportMap(rtPath);
        if (again.Dies.Count != telV1.Dies.Count || again.GoodDies.Count() != telV1.GoodDies.Count())
            throw new InvalidOperationException("TelV1 round-trip 后 die / 良品数不一致");
        Console.WriteLine("  OK  真实样本解析 + 导出逐字节一致 + 再导入闭环通过（10×12 / 96 die / 87 良 / 9 不良）");
    }
    finally
    {
        try { File.Delete(rtPath); } catch (IOException) { }
    }
}

if (args.Length > 4 && File.Exists(args[4]))
{
    Console.WriteLine($"\n=== 真实 E142 样本验收：{args[4]} ===");
    var e142Path = args[4];
    var importer = new WaferMap.Import.WaferMapImporter();
    var e142Outcome = importer.Import(e142Path);
    var e142Map = e142Outcome.Map;
    Console.WriteLine($"  识别格式={e142Outcome.Format} · 网格 {e142Map.Layout.Columns}×{e142Map.Layout.Rows} · " +
                      $"die {e142Map.Dies.Count} · 良品 {e142Map.GoodDies.Count()} · " +
                      $"不良 {e142Map.Dies.Values.Count(d => d.Class == WaferMap.Import.Model.NeutralBinClass.Fail)} · " +
                      $"die尺寸 {e142Map.DieSizeX}x{e142Map.DieSizeY} µm");
    foreach (var issue in e142Map.Issues.Take(5)) Console.WriteLine($"  Issue: [{issue.Code}] {issue.Message}");
    // 矽芯微 ESD051：W1/M1 主图 393×953，GoodDevices=259663，非空 die 294,517
    if (e142Outcome.Format != WaferMap.Import.Abstractions.WaferMapFormat.E142 ||
        e142Map.Layout.Columns != 393 || e142Map.Layout.Rows != 953 ||
        e142Map.Dies.Count != 294517 || e142Map.GoodDies.Count() != 259663)
        throw new InvalidOperationException("真实 E142 样本解析结果与 393×953 / 294517 die / 259663 良品不一致");
    Console.WriteLine("  OK  真实 E142 样本解析通过（393×953 / 294517 die / 259663 良品）");
}

Console.WriteLine("\n=== 全部自检通过 ===");
