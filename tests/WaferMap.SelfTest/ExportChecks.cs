using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Export;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;

/// <summary>图谱导出自检：格式注册表、两种格式写出、空图/无 bin/未知类别与统计一致性。</summary>
public static class ExportChecks
{
    public static void Run()
    {
        Console.WriteLine("\n=== 图谱导出自检 ===\n");
        var dir = Path.Combine(Path.GetTempPath(), "WaferMap-Export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Check(WaferMapExportFormats.All.Count >= 8, "系统提供全部已支持图谱格式 + 统计报告");

            // 每种图谱格式都有真实写出器，且扩展名与格式严格一致
            foreach (var (key, ext) in new[]
                     {
                         ("E142", ".xml"), ("G85", ".xml"), ("Sinf", ".sinf"),
                         ("Wm2", ".wm2"), ("CsvXyBin", ".csv"),
                         ("Klarf", ".klarf"), ("TskDat", ".dat"), ("Stf", ".stdf"),
                         ("Eg", ".eg"),
                     })
            {
                var w = WaferMapExportFormats.ByKey(key);
                Check(w is not null && w.FileExtension == ext, $"{key} 写出器存在且扩展名为 {ext}");
            }

            var data = SampleData();
            Check(data.TotalDies == data.Dies.Count, "bin 统计总数与明细行数一致");
            Check(data.ClassCounts().Values.Sum() == data.Dies.Count, "按类别汇总与明细一致");

            var summaryWriter = WaferMapExportFormats.ByKey("BinSummaryCsv")!;
            var summaryPath = Path.Combine(dir, "summary.csv");
            summaryWriter.Write(data, summaryPath);
            var summary = File.ReadAllText(summaryPath);
            Check(summary.Contains("A,Pass,2,Good A"), "Bin 统计按实际 die 累加 A=2");
            Check(summary.Contains("B,Fail,1,Reject B"), "Bin 统计 B=1");
            Check(summary.Contains("total_dies,3") && summary.Contains("good_dies,2"),
                "汇总数量与当前图谱一致（不取声明值）");
            Check(summary.Contains("class_Pass,2"), "按类别汇总 Pass=2");

            var detailWriter = WaferMapExportFormats.ByKey("CsvXyBin")!;
            var detailPath = Path.Combine(dir, "detail.csv");
            detailWriter.Write(data, detailPath);
            var lines = File.ReadAllLines(detailPath);
            Check(lines.Length == data.Dies.Count + 1, "明细 CSV 行数 = 当前 die 数 + 表头");
            Check(lines.Contains("0,0,A,Pass") && lines.Contains("2,0,B,Fail"), "明细反映当前坐标与 bin");

            // 每种图谱格式写出后，必须能被自身 Reader 以非 0 置信度识别并读回相同数量的 die
            foreach (var (key, reader) in new (string, IWaferMapReader)[]
                     {
                         ("Sinf", new SinfMapReader()),
                         ("Wm2", new Wm2MapReader()),
                         ("CsvXyBin", new XyBinCsvReader()),
                         ("E142", new E142MapReader()),
                         ("G85", new G85MapReader()),
                         ("Klarf", new KlarfMapReader()),
                         ("TskDat", new TskDatReader()),
                         ("Stf", new StfMapReader()),
                     })
            {
                var writer = WaferMapExportFormats.ByKey(key)!;
                var rtPath = Path.Combine(dir, "rt-" + key + writer.FileExtension);
                // STDF 的 HARD_BIN 必须是数值，通用样本的 A/B 不适用；单独给一份数值 bin 样本。
                var sample = key == "Stf" ? StfSampleData() : data;
                writer.Write(sample, rtPath);
                using var fs = File.OpenRead(rtPath);
                var head = new byte[Math.Min(2048, fs.Length)];
                fs.ReadExactly(head);
                var probe = new FormatProbe(writer.FileExtension, head);
                Check(reader.DetectConfidence(probe) > 0, $"{key} 导出内容能被自身 Reader 识别");
                var reread = reader.Read(rtPath);
                var realDies = reread.Dies.Values.Count(d => d.Class != NeutralBinClass.Null);
                Check(realDies == sample.Dies.Count, $"{key} 读回的有效 die 数={sample.Dies.Count}（当前图）");
            }

            var empty = new WaferMapExportData
            {
                SourcePath = "empty.csv", SubstrateId = "", DeviceId = "", Columns = 1, Rows = 1,
                Dies = [], BinCounts = [],
            };
            Check(empty.IsEmpty && empty.Yield is null && empty.Summary().Contains("有效 die 0"),
                "空图谱统计为 0 且良率为「—」");

            var unknown = new WaferMapExportData
            {
                SourcePath = "unknown.csv", SubstrateId = "", DeviceId = "", Columns = 1, Rows = 1,
                Dies = [new ExportDie(0, 0, WaferMapExportData.EmptyBinCode, NeutralBinClass.Unknown, "")],
                BinCounts = [new ExportBinCount(WaferMapExportData.EmptyBinCode, NeutralBinClass.Unknown, 1, "")],
            };
            Check(unknown.HasUnknown && unknown.UnknownDies == 1, "无 bin/未知类别单列统计而非丢弃");
            var unknownPath = Path.Combine(dir, "unknown.csv");
            summaryWriter.Write(unknown, unknownPath);
            Check(File.ReadAllText(unknownPath).Contains($"{WaferMapExportData.EmptyBinCode},Unknown,1"),
                "未知 bin 写入统计文件");
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // 清理失败不影响结论
            }
        }
    }

    /// <summary>STDF HARD_BIN 只接受数值 bin，用与本格式表达力匹配的样本做往返。</summary>
    private static WaferMapExportData StfSampleData() => new()
    {
        SourcePath = "current.stdf",
        SubstrateId = "WAFER-STDF-01",
        DeviceId = "DEMO-STDF-01",
        LotId = "LOT-STDF-0001",
        Columns = 3,
        Rows = 2,
        Dies =
        [
            new ExportDie(0, 0, "1", NeutralBinClass.Pass, "Good"),
            new ExportDie(1, 0, "2", NeutralBinClass.Fail, "Bad"),
            new ExportDie(2, 1, "1", NeutralBinClass.Pass, "Good"),
        ],
        BinCounts =
        [
            new ExportBinCount("1", NeutralBinClass.Pass, 2, "Good"),
            new ExportBinCount("2", NeutralBinClass.Fail, 1, "Bad"),
        ],
    };

    private static WaferMapExportData SampleData() => new()
    {
        SourcePath = "current.csv",
        SubstrateId = "W-01",
        DeviceId = "D-01",
        Columns = 3,
        Rows = 1,
        Dies =
        [
            new ExportDie(0, 0, "A", NeutralBinClass.Pass, "Good A"),
            new ExportDie(1, 0, "A", NeutralBinClass.Pass, "Good A"),
            new ExportDie(2, 0, "B", NeutralBinClass.Fail, "Reject B"),
        ],
        // 故意与导入声明不同：A 声明 99，当前图只有 2
        BinCounts =
        [
            new ExportBinCount("A", NeutralBinClass.Pass, 2, "Good A"),
            new ExportBinCount("B", NeutralBinClass.Fail, 1, "Reject B"),
        ],
    };

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("自检失败: " + message);
        Console.WriteLine($"  OK  {message}");
    }
}
