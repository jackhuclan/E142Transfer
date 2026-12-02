using System.Text;
using E142Transfer.Import.Export;
using E142Transfer.Import.Model;
using E142Transfer.Import.Readers;
using WaferMapStudio.Core.Visuals;
using Xunit;
using Xunit.Abstractions;

namespace WaferMapStudio.Core.Tests;

/// <summary>
/// WM2 分类保真：Category1..N 的名称、标记与顺序是客户文件事实，
/// 导入 → 展示 → 导出全链路必须原样使用；只有 CategoryNCount 允许按当前图重算。
/// </summary>
public sealed class Wm2CategoryFidelityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ITestOutputHelper _output;

    public Wm2CategoryFidelityTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), $"wm2-fidelity-{Guid.NewGuid():N}");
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

    private static readonly (string Name, string Mark, int Count)[] Categories =
    [
        ("Cat1", "A", 0),
        ("Cat2", "B", 0),
        ("Cat3", "C", 999), // 声明值故意错：导出必须按当前图重算
        ("Cat4", "D", 999),
        ("Cat5", "E", 0),
    ];

    // 8 列 × 3 行：C=6、D=4，A/B/E 未出现但分类声明仍在。
    private static readonly string[] Grid = ["..CCDD..", ".CCCCDD.", "........"];

    [Fact]
    public void Import_SavesCategoryOrdinalNameAndMarkInFileOrder()
    {
        var path = CreateWm2("customer.wm2", Categories, Grid);

        var map = new Wm2MapReader().Read(path);

        Assert.Equal(
            new[] { (1, "Cat1", "A"), (2, "Cat2", "B"), (3, "Cat3", "C"),
                    (4, "Cat4", "D"), (5, "Cat5", "E") },
            map.BinCategories.Select(c => (c.Ordinal, c.Name, c.Mark)));
        Assert.Equal("Cat3", map.Metadata["Condition.Category3Name"]);
        Assert.Equal("C", map.Metadata["Condition.Category3Mark"]);
    }

    [Fact]
    public void VisualAndExportData_InheritDeclaredCategoriesInOriginalOrder()
    {
        var map = new Wm2MapReader().Read(CreateWm2("customer.wm2", Categories, Grid));

        var visual = WaferMapVisualMapper.Map(map);
        Assert.Equal(new[] { "A", "B", "C", "D", "E" }, visual.BinCategories.Select(c => c.Mark));

        var data = WaferMapExportDataFactory.FromVisual(visual);
        Assert.Equal(new[] { "Cat1", "Cat2", "Cat3", "Cat4", "Cat5" },
            data.BinCategories.Select(c => c.Name));
        // BinCounts 按声明顺序排：只有 C / D 在网格中出现。
        Assert.Equal(new[] { "C", "D" }, data.BinCounts.Select(b => b.BinCode));
    }

    [Fact]
    public void Export_WritesSavedCategoriesAndRecomputesOnlyCounts()
    {
        var path = CreateWm2("customer.wm2", Categories, Grid);
        var map = new Wm2MapReader().Read(path);
        var data = WaferMapExportDataFactory.FromVisual(WaferMapVisualMapper.Map(map));
        var outPath = Path.Combine(_tempDir, "export.wm2");

        new Wm2MapExportWriter().Write(data, outPath);

        var lines = File.ReadAllLines(outPath);
        string Val(string key) => lines.First(
            l => l.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..];

        var expectedC = map.Dies.Values.Count(d => d.IsDie && d.BinCode == "C");
        var expectedD = map.Dies.Values.Count(d => d.IsDie && d.BinCode == "D");

        Assert.Equal("5", Val("CategoryCount"));
        // 000 列标尺必须与源文件逐字符一致（----+----| 刻度不得被抹平）。
        Assert.Equal("000=----+---", lines.First(l => l.StartsWith("000=")));
        for (var i = 0; i < Categories.Length; i++)
        {
            Assert.Equal(Categories[i].Name, Val($"Category{i + 1}Name"));
            Assert.Equal(Categories[i].Mark, Val($"Category{i + 1}Mark"));
        }
        Assert.Equal("0", Val("Category1Count"));
        Assert.Equal("0", Val("Category2Count"));
        Assert.Equal(expectedC.ToString(), Val("Category3Count"));
        Assert.Equal(expectedD.ToString(), Val("Category4Count"));
        Assert.Equal("0", Val("Category5Count"));
        Assert.NotEqual("999", Val("Category3Count")); // 导入声明值绝不被沿用

        // 导出文件必须能被自身 Reader 读回，且分类定义与网格字符保持一致。
        var reread = new Wm2MapReader().Read(outPath);
        Assert.Equal(new[] { "Cat1", "Cat2", "Cat3", "Cat4", "Cat5" },
            reread.BinCategories.Select(c => c.Name));
        Assert.Equal(new[] { "A", "B", "C", "D", "E" },
            reread.BinCategories.Select(c => c.Mark));
        Assert.Equal(expectedC + expectedD, reread.Dies.Values.Count(d => d.IsDie));
        Assert.All(reread.Dies.Values.Where(d => d.IsDie),
            d => Assert.Contains(d.BinCode, new[] { "C", "D" }));
    }

    [Fact]
    public void Export_DoesNotAlphabeticallyReorderNonAlphabeticMarks()
    {
        // Mark 顺序 Z→A→M 故意非字母序：旧逻辑会重排为 A/B/C 并改名，这里必须保持原样。
        var categories = new[] { ("Zulu", "Z", 0), ("Alpha", "A", 0), ("Mike", "M", 0) };
        var grid = new[] { "ZZAAMM..", "MMZZAA.." };
        var map = new Wm2MapReader().Read(CreateWm2("marks.wm2", categories, grid));
        var data = WaferMapExportDataFactory.FromVisual(WaferMapVisualMapper.Map(map));
        var outPath = Path.Combine(_tempDir, "marks-export.wm2");

        new Wm2MapExportWriter().Write(data, outPath);

        var lines = File.ReadAllLines(outPath);
        string Val(string key) => lines.First(
            l => l.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..];
        Assert.Equal(new[] { "Z", "A", "M" }, Enumerable.Range(1, 3)
            .Select(i => Val($"Category{i}Mark")));
        Assert.Equal(new[] { "Zulu", "Alpha", "Mike" }, Enumerable.Range(1, 3)
            .Select(i => Val($"Category{i}Name")));

        var reread = new Wm2MapReader().Read(outPath);
        Assert.All(reread.Dies.Values.Where(d => d.IsDie),
            d => Assert.Contains(d.BinCode, new[] { "Z", "A", "M" }));
    }

    [Fact]
    public void Export_GridChangeUpdatesCountsWithoutTouchingCategoryDefinitions()
    {
        var map = new Wm2MapReader().Read(CreateWm2("customer.wm2", Categories, Grid));
        var visual = WaferMapVisualMapper.Map(map);

        // 当前图改动：把 (2,0) 的一颗 C 改成 D。
        var changedDies = visual.Dies
            .Select(d => d.BinCode == "C" && d.Col == 2 && d.Row == 0
                ? d with { BinCode = "D", Description = "Cat4" }
                : d)
            .ToArray();
        var changedVisual = new WaferMapVisual
        {
            Format = visual.Format,
            SourcePath = visual.SourcePath,
            Columns = visual.Columns,
            Rows = visual.Rows,
            Dies = changedDies,
            CategoryCounts = visual.CategoryCounts,
            BinCategories = visual.BinCategories,
        };
        var data = WaferMapExportDataFactory.FromVisual(changedVisual);
        var outPath = Path.Combine(_tempDir, "changed.wm2");

        new Wm2MapExportWriter().Write(data, outPath);

        var lines = File.ReadAllLines(outPath);
        string Val(string key) => lines.First(
            l => l.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..];
        Assert.Equal("Cat1", Val("Category1Name"));
        Assert.Equal("A", Val("Category1Mark"));
        Assert.Equal("Cat3", Val("Category3Name"));
        Assert.Equal("C", Val("Category3Mark"));
        Assert.Equal("Cat4", Val("Category4Name"));
        Assert.Equal("D", Val("Category4Mark"));
        Assert.Equal("5", Val("CategoryCount"));
        Assert.Equal("5", Val("Category3Count")); // 原 6 → 5
        Assert.Equal("5", Val("Category4Count")); // 原 4 → 5
    }

    [Fact]
    public void RealCustomerSample_RoundTripsWhenPresent()
    {
        // 现场文件不在 CI 环境时跳过；本地存在则真实校验客户原始分类定义。
        const string real = @"E:\wafer-ws\天通\客户原图谱.wm2";
        if (!File.Exists(real)) return;

        var map = new Wm2MapReader().Read(real);
        Assert.Equal(new[] { "Cat1", "Cat2", "Cat3", "Cat4", "Cat5" },
            map.BinCategories.Select(c => c.Name));
        Assert.Equal(new[] { "A", "B", "C", "D", "E" },
            map.BinCategories.Select(c => c.Mark));
        _output.WriteLine("真实样例分类: " + string.Join(", ",
            map.BinCategories.Select(c => $"{c.Ordinal}:{c.Name}/{c.Mark}")));

        var data = WaferMapExportDataFactory.FromVisual(WaferMapVisualMapper.Map(map));
        var outPath = Path.Combine(_tempDir, "real-export.wm2");
        new Wm2MapExportWriter().Write(data, outPath);

        var lines = File.ReadAllLines(outPath);
        string Val(string key) => lines.First(
            l => l.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..];
        var sourceRuler = File.ReadAllLines(real).First(l => l.StartsWith("000="));
        var exportedRuler = lines.First(l => l.StartsWith("000="));
        _output.WriteLine($"000 标尺: 源长度={sourceRuler.Length}, 导出长度={exportedRuler.Length}, 逐字符一致={sourceRuler == exportedRuler}");
        Assert.Equal(sourceRuler, exportedRuler);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal($"Cat{i + 1}", Val($"Category{i + 1}Name"));
            Assert.Equal(((char)('A' + i)).ToString(), Val($"Category{i + 1}Mark"));
        }
        var actualC = map.Dies.Values.Count(d => d.IsDie && d.BinCode == "C");
        var actualD = map.Dies.Values.Count(d => d.IsDie && d.BinCode == "D");
        _output.WriteLine($"真实样例当前图重算计数: Cat3(C)={actualC}, Cat4(D)={actualD}");
        Assert.Equal(actualC.ToString(), Val("Category3Count"));
        Assert.Equal(actualD.ToString(), Val("Category4Count"));
    }

    private string CreateWm2(
        string fileName,
        (string Name, string Mark, int Count)[] categories,
        string[] grid)
    {
        var path = Path.Combine(_tempDir, fileName);
        var sb = new StringBuilder();
        sb.AppendLine("[FileInfo]");
        sb.AppendLine("Name=CA26BB");
        sb.AppendLine("Machine=BumpBonder");
        sb.AppendLine("Model=SBB-5200");
        sb.AppendLine("DataClass=wm2");
        sb.AppendLine("DataForm=TEXT");
        sb.AppendLine("DataVer=1.0");
        sb.AppendLine();
        sb.AppendLine("[Process]");
        sb.AppendLine("ProcessName=Bump Bond");
        sb.AppendLine("MachineName=306312");
        sb.AppendLine("FinalDieX=2");
        sb.AppendLine("FinalDieY=1");
        sb.AppendLine();
        sb.AppendLine("[Condition]");
        sb.AppendLine("DeviceName=");
        sb.AppendLine($"ColumnCount={grid[0].Length}");
        sb.AppendLine($"RowCount={grid.Length}");
        sb.AppendLine("OrientationFlat=180");
        sb.AppendLine("PositionDieX=0");
        sb.AppendLine("PositionDieY=0");
        sb.AppendLine("NonDieMark=.");
        sb.AppendLine($"CategoryCount={categories.Length}");
        for (var i = 0; i < categories.Length; i++)
        {
            sb.AppendLine($"Category{i + 1}Name={categories[i].Name}");
            sb.AppendLine($"Category{i + 1}Mark={categories[i].Mark}");
            sb.AppendLine($"Category{i + 1}Count={categories[i].Count}");
        }
        sb.AppendLine();
        sb.AppendLine("[BinList]");
        // 与客户文件同款列标尺：每 5 列 '+'、每 10 列 '|'。
        var ruler = new string(Enumerable.Range(1, grid[0].Length)
            .Select(i => i % 10 == 0 ? '|' : i % 5 == 0 ? '+' : '-')
            .ToArray());
        sb.AppendLine($"000={ruler}");
        for (var i = 0; i < grid.Length; i++)
            sb.AppendLine($"{(i + 1):D3}={grid[i]}");
        File.WriteAllText(path, sb.ToString());
        return path;
    }
}
