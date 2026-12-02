using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Export;
using WaferMap.Import.Model;
using WaferMapStudio.Core.Visuals;
using WaferMapStudio.ViewModel;
using WaferMapStudio.ViewModel.Services;
using Xunit;

namespace WaferMapStudio.ViewModel.Tests;

/// <summary>
/// 导出一致性：统计只从「当前图中展示的 die」现算，不取导入快照/缓存/配置；
/// 格式可选，空图/无 bin/未知类别/失败均有明确反馈。
/// </summary>
public sealed class WaferMapExportTests : IDisposable
{
    private readonly string _tempDir;

    public WaferMapExportTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wms-export-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // 清理失败不影响测试结论
        }
    }

    [Fact]
    public void ExportFormats_ExposesAllRegisteredWriters()
    {
        var browser = new WaferMapBrowserViewModel(new ExportDialog(null));

        // 全部 7 种已支持图谱格式 + 统计报告，均为真实写出器
        Assert.Equal(WaferMapExportFormats.All.Count, browser.ExportFormats.Count);
        Assert.True(browser.ExportFormats.Count >= 8);
        foreach (var key in new[] { "E142", "G85", "Sinf", "Wm2", "CsvXyBin", "Klarf", "TskDat" })
            Assert.NotNull(WaferMapExportFormats.ByKey(key));
    }

    [Fact]
    public void Export_BinSummary_CountsMatchCurrentVisualNotImportSnapshot()
    {
        // 中性模型里故意放错误的 bin 声明与网格：导出不得使用它们
        var (doc, _) = CreateDocument(
            new DieVisual(0, 0, "A", DieCategory.Pass, "Good A"),
            new DieVisual(1, 0, "A", DieCategory.Pass, "Good A"),
            new DieVisual(2, 0, "B", DieCategory.Fail, "Reject B"),
            new DieVisual(3, 0, "C", DieCategory.Marked, "Mark C"),
            new DieVisual(4, 0, "", DieCategory.Unknown, null),
            new DieVisual(5, 0, "", DieCategory.Null, null)); // 空位不参与统计
        var path = Path.Combine(_tempDir, "summary.csv");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(path))
        {
            SelectedDocument = doc,
            SelectedExportFormatIndex = Index("BinSummaryCsv"), // 统计报告
        };

        browser.ExportCommand.Execute(null);

        var text = File.ReadAllText(path);
        Assert.Contains("A,Pass,2,Good A", text);
        Assert.Contains("B,Fail,1,Reject B", text);
        Assert.Contains("C,Marked,1,Mark C", text);
        Assert.Contains($"{WaferMapExportData.EmptyBinCode},Unknown,1,", text);
        Assert.Contains("total_dies,5", text); // 6 格中 1 个 Null 空位被排除
        Assert.Contains("good_dies,2", text);
        Assert.Contains("unknown_dies,1", text);
        Assert.Contains("class_Pass,2", text);
        Assert.DoesNotContain("OLD", text); // 导入快照里的伪 bin 不得出现
        Assert.DoesNotContain("999", text); // 快照里的伪网格不得出现

        Assert.Contains("有效 die 5", browser.CurrentBinSummary);
        Assert.Contains("bin 4 种", browser.CurrentBinSummary);
        Assert.Contains("已导出", browser.ExportStatusText);
        Assert.Contains("未知类别", string.Join(" ", browser.Logs.Select(l => l.Message)));
    }

    [Fact]
    public void Export_DetailCsv_ReflectsModifiedRemovedAndAddedBins()
    {
        var (doc, grid) = CreateDocument(
            new DieVisual(0, 0, "A", DieCategory.Pass, "A"),
            new DieVisual(1, 0, "A", DieCategory.Pass, "A"),
            new DieVisual(2, 0, "B", DieCategory.Fail, "B"));
        var path = Path.Combine(_tempDir, "detail.csv");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(path))
        {
            SelectedDocument = doc,
            SelectedExportFormatIndex = Index("CsvXyBin"), // CSV/XYBin 明细
        };

        // 图被改动：删一颗 A、剩下的 A 改成 D、新增一颗 E
        grid.RemoveAt(1);
        grid[0] = grid[0] with { BinCode = "D" };
        grid.Add(new DieVisual(3, 0, "E", DieCategory.Pass, "E"));

        browser.ExportCommand.Execute(null);

        var lines = File.ReadAllLines(path);
        Assert.Equal("x,y,bin,class", lines[0]);
        Assert.Equal(3, lines.Length - 1); // 当前 3 颗 die
        Assert.DoesNotContain(lines, l => l.Contains(",A,", StringComparison.Ordinal));
        Assert.Contains(lines, l => l == "0,0,D,Pass");
        Assert.Contains(lines, l => l == "2,0,B,Fail");
        Assert.Contains(lines, l => l == "3,0,E,Pass");
        Assert.Contains("有效 die 3", browser.ExportStatusText);
    }

    [Fact]
    public void Export_EmptyMap_ReportsZeroAndWarning()
    {
        var (doc, _) = CreateDocument(new DieVisual(0, 0, "", DieCategory.Null, null));
        var path = Path.Combine(_tempDir, "empty.csv");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(path))
        {
            SelectedDocument = doc,
            SelectedExportFormatIndex = Index("BinSummaryCsv"),
        };

        browser.ExportCommand.Execute(null);

        var text = File.ReadAllText(path);
        Assert.Contains("total_dies,0", text);
        Assert.Contains("yield,—", text);
        Assert.Contains("当前图谱为空", browser.ExportStatusText);
        Assert.Contains(browser.Logs, l => l.Level == "WARN" && l.Message.Contains("图谱为空"));
    }

    [Fact]
    public void Export_NoDocument_ShowsErrorAndDoesNotExport()
    {
        var path = Path.Combine(_tempDir, "should-not-exist.csv");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(path));

        browser.ExportCommand.Execute(null);

        Assert.False(File.Exists(path));
        Assert.Contains("尚未加载图谱", browser.ExportStatusText);
        Assert.Contains(browser.Logs, l => l.Level == "ERROR");
    }

    [Fact]
    public void Export_NoFormatSelected_ShowsErrorAndDoesNotExport()
    {
        var (doc, _) = CreateDocument(new DieVisual(0, 0, "A", DieCategory.Pass, "A"));
        var path = Path.Combine(_tempDir, "no-format.csv");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(path))
        {
            SelectedDocument = doc,
            SelectedExportFormatIndex = -1, // 工具栏 FormatCombo 未选中任何格式
        };

        browser.ExportCommand.Execute(null);

        Assert.False(File.Exists(path));
        Assert.Contains("尚未选择导出格式", browser.ExportStatusText);
        Assert.Contains(browser.Logs, l => l.Level == "ERROR" && l.Message.Contains("尚未选择导出格式"));
    }

    [Fact]
    public void Export_IndexOutOfRange_ShowsErrorAndDoesNotExport()
    {
        var (doc, _) = CreateDocument(new DieVisual(0, 0, "A", DieCategory.Pass, "A"));
        var path = Path.Combine(_tempDir, "out-of-range.csv");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(path))
        {
            SelectedDocument = doc,
            SelectedExportFormatIndex = 999, // 越界索引，ByIndex 返回 null
        };

        browser.ExportCommand.Execute(null);

        Assert.False(File.Exists(path));
        Assert.Contains("无效或不受支持", browser.ExportStatusText);
        Assert.Contains(browser.Logs, l => l.Level == "ERROR" && l.Message.Contains("无效或不受支持"));
    }

    [Fact]
    public void Export_WriteFailure_ReportsErrorWithoutCrashing()
    {
        var (doc, _) = CreateDocument(new DieVisual(0, 0, "A", DieCategory.Pass, "A"));
        // 指向不存在的目录：StreamWriter 抛 DirectoryNotFoundException
        var path = Path.Combine(_tempDir, "missing-dir", "export.csv");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(path))
        {
            SelectedDocument = doc,
        };

        var exception = Record.Exception(() => browser.ExportCommand.Execute(null));

        Assert.Null(exception);
        Assert.Contains("导出失败", browser.ExportStatusText);
        Assert.Contains(browser.Logs, l => l.Level == "ERROR" && l.Message.Contains("导出失败"));
    }

    [Fact]
    public void Export_Cancel_KeepsStatusAndWritesNothing()
    {
        var (doc, _) = CreateDocument(new DieVisual(0, 0, "A", DieCategory.Pass, "A"));
        var path = Path.Combine(_tempDir, "cancel.csv");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(null))
        {
            SelectedDocument = doc,
        };

        browser.ExportCommand.Execute(null);

        Assert.False(File.Exists(path));
        Assert.StartsWith("就绪", browser.ExportStatusText);
    }

    // ---------------------------------------------------------------- 格式严格匹配

    [Theory]
    [InlineData("Sinf", ".sinf")]
    [InlineData("Wm2", ".wm2")]
    [InlineData("CsvXyBin", ".csv")]
    [InlineData("E142", ".xml")]
    [InlineData("G85", ".xml")]
    [InlineData("Klarf", ".klarf")]
    [InlineData("TskDat", ".dat")]
    public void Export_ExtensionStrictlyFollowsSelectedFormat(string key, string expectedExt)
    {
        // 假对话框故意返回一个"错误后缀"的路径，验证导出会强制改成所选格式的后缀
        var wrongPath = Path.Combine(_tempDir, "user-typed-name.txt");
        var (doc, _) = CreateDocument(
            new DieVisual(0, 0, "A", DieCategory.Pass, "A"),
            new DieVisual(1, 0, "B", DieCategory.Fail, "B"));
        var browser = new WaferMapBrowserViewModel(new ExportDialog(wrongPath))
        {
            SelectedDocument = doc,
            SelectedExportFormatIndex = Index(key),
        };

        browser.ExportCommand.Execute(null);

        var expected = Path.ChangeExtension(wrongPath, expectedExt);
        Assert.True(File.Exists(expected), $"{key} 应写出 {expectedExt} 文件");
        Assert.False(File.Exists(wrongPath), "不得保留用户输入的错误后缀");
        Assert.Contains("已导出", browser.ExportStatusText);
    }

    [Theory]
    [InlineData("Sinf")]
    [InlineData("Wm2")]
    [InlineData("CsvXyBin")]
    [InlineData("E142")]
    [InlineData("G85")]
    [InlineData("Klarf")]
    [InlineData("TskDat")]
    public void Export_ContentMatchesFormatAndIsReadableByItsReader(string key)
    {
        // 当前图：2×2 网格，A=Pass×2、B=Fail×1，1 个空位
        var (doc, _) = CreateDocument(
            new DieVisual(0, 0, "A", DieCategory.Pass, "Good A"),
            new DieVisual(1, 0, "A", DieCategory.Pass, "Good A"),
            new DieVisual(0, 1, "B", DieCategory.Fail, "Reject B"));
        var writer = WaferMapExportFormats.ByKey(key)!;
        var path = Path.Combine(_tempDir, $"roundtrip-{key}{writer.FileExtension}");
        var browser = new WaferMapBrowserViewModel(new ExportDialog(path))
        {
            SelectedDocument = doc,
            SelectedExportFormatIndex = Index(key),
        };

        browser.ExportCommand.Execute(null);

        Assert.True(File.Exists(path), $"{key} 未产出文件");
        var probe = new FormatProbe(Path.GetExtension(path), ReadHead(path));
        var reader = ReadersFor(key);
        // 内容必须能被"本格式"的 Reader 以非 0 置信度识别
        Assert.True(reader.DetectConfidence(probe) > 0,
            $"{key} 导出的内容不能被自身 Reader 识别——不是真实 {key} 内容");
        var map = reader.Read(path);
        var realDies = map.Dies.Values.Count(d => d.Class != NeutralBinClass.Null);
        Assert.True(realDies == 3, $"{key} 读回的有效 die 数应为 3，实际 {realDies}");
    }

    private static byte[] ReadHead(string path)
    {
        using var fs = File.OpenRead(path);
        var head = new byte[Math.Min(2048, fs.Length)];
        fs.ReadExactly(head);
        return head;
    }

    private static IWaferMapReader ReadersFor(string key) => key switch
    {
        "Sinf" => new WaferMap.Import.Readers.SinfMapReader(),
        "Wm2" => new WaferMap.Import.Readers.Wm2MapReader(),
        "CsvXyBin" => new WaferMap.Import.Readers.XyBinCsvReader(),
        "E142" => new WaferMap.Import.Readers.E142MapReader(),
        "G85" => new WaferMap.Import.Readers.G85MapReader(),
        "Klarf" => new WaferMap.Import.Readers.KlarfMapReader(),
        "TskDat" => new WaferMap.Import.Readers.TskDatReader(),
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    // ---------------------------------------------------------------- helpers

    private static int Index(string key)
    {
        var writer = WaferMapExportFormats.ByKey(key)
            ?? throw new ArgumentOutOfRangeException(nameof(key));
        for (var i = 0; i < WaferMapExportFormats.All.Count; i++)
            if (ReferenceEquals(WaferMapExportFormats.All[i], writer)) return i;
        throw new ArgumentOutOfRangeException(nameof(key));
    }

    private static (WaferMapDocumentViewModel Doc, List<DieVisual> Grid) CreateDocument(
        params DieVisual[] dies)
    {
        var grid = dies.ToList();
        var visual = new WaferMapVisual
        {
            Format = WaferMapFormat.CsvXyBin,
            SourcePath = Path.Combine(Path.GetTempPath(), "export-demo.csv"),
            Columns = 8,
            Rows = 2,
            StepSizeX = 100,
            StepSizeY = 100,
            Dies = grid,
            // 视觉类别计数故意留空：导出不得依赖导入时的统计
            CategoryCounts = new Dictionary<DieCategory, int>(),
        };

        var map = new NeutralWaferMap
        {
            Format = WaferMapFormat.CsvXyBin,
            SourcePath = visual.SourcePath,
            Layout = new NeutralLayout { Columns = 999, Rows = 999 }, // 伪快照
        };
        map.AddBin(new NeutralBinDefinition { Code = "OLD", Class = NeutralBinClass.Fail });
        var outcome = new ImportOutcome(WaferMapFormat.CsvXyBin, new StubReader(), map);

        return (WaferMapDocumentViewModel.Create(
            outcome, visual, BinColorPalette.FromMap(visual)), grid);
    }

    private sealed class ExportDialog(string? savePath) : IFileDialogService
    {
        public string? PickWaferMapFile() => null;

        public string? PickExportFile(string title, string filter, string defaultExtension) => savePath;
    }

    private sealed class StubReader : IWaferMapReader
    {
        public WaferMapFormat Format => WaferMapFormat.CsvXyBin;
        public IReadOnlyList<string> SupportedExtensions => [".csv"];
        public double DetectConfidence(in FormatProbe probe) => 0;
        public NeutralWaferMap Read(string path) => throw new NotSupportedException();
    }
}
