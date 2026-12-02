using E142Transfer.Import;
using E142Transfer.Import.Abstractions;
using E142Transfer.Import.Export;
using E142Transfer.Import.Model;
using WaferMapStudio.Core.Visuals;
using Xunit;

namespace WaferMapStudio.Core.Tests;

/// <summary>导出统计映射器：只认当前视觉图谱里的 die，增删改后立即同步。</summary>
public sealed class WaferMapExportDataFactoryTests
{
    private static WaferMapVisual Visual(List<DieVisual> dies) => new()
    {
        Format = WaferMapFormat.CsvXyBin,
        SourcePath = "current.csv",
        Columns = 4,
        Rows = 1,
        Dies = dies,
        CategoryCounts = new Dictionary<DieCategory, int>(), // 故意留空：导出不得依赖它
    };

    [Fact]
    public void FromVisual_CountsOnlyRealDiesFromCurrentGrid()
    {
        var grid = new List<DieVisual>
        {
            new(0, 0, "A", DieCategory.Pass, "Good"),
            new(1, 0, "A", DieCategory.Pass, "Good"),
            new(2, 0, "B", DieCategory.Fail, "Bad"),
            new(3, 0, "", DieCategory.Null, null), // 空位不是 bin
        };

        var data = WaferMapExportDataFactory.FromVisual(Visual(grid));

        Assert.Equal(3, data.Dies.Count);
        Assert.Equal(3, data.TotalDies);
        Assert.Equal(2, data.GoodDies);
        Assert.Equal(2, data.BinCounts.Count);
        Assert.Contains(data.BinCounts, b => b.BinCode == "A" && b.Class == NeutralBinClass.Pass && b.Count == 2);
        Assert.Contains(data.BinCounts, b => b.BinCode == "B" && b.Class == NeutralBinClass.Fail && b.Count == 1);
    }

    [Fact]
    public void FromVisual_ReflectsAddedRemovedAndChangedDies()
    {
        var grid = new List<DieVisual>
        {
            new(0, 0, "A", DieCategory.Pass, "A"),
            new(1, 0, "A", DieCategory.Pass, "A"),
            new(2, 0, "B", DieCategory.Fail, "B"),
        };
        var before = WaferMapExportDataFactory.FromVisual(Visual(grid));
        Assert.Equal(2, before.BinCounts.Single(b => b.BinCode == "A").Count);

        grid.RemoveAt(1);                                  // 删除一颗 A
        grid[0] = grid[0] with { BinCode = "C" };           // 剩下的 A 改成 C
        grid.Add(new DieVisual(3, 0, "D", DieCategory.Pass, "D")); // 新增 D

        var after = WaferMapExportDataFactory.FromVisual(Visual(grid));
        Assert.DoesNotContain(after.BinCounts, b => b.BinCode == "A");
        Assert.Contains(after.BinCounts, b => b.BinCode == "C" && b.Count == 1);
        Assert.Contains(after.BinCounts, b => b.BinCode == "D" && b.Count == 1);
        Assert.Equal(3, after.TotalDies);
    }

    [Fact]
    public void FromVisual_SameBinWithChangedClassStaysSeparateRows()
    {
        var grid = new List<DieVisual>
        {
            new(0, 0, "A", DieCategory.Pass, "A"),
            new(1, 0, "A", DieCategory.Fail, "A"), // 同 bin 被改成不同类别
        };

        var data = WaferMapExportDataFactory.FromVisual(Visual(grid));

        Assert.Equal(2, data.BinCounts.Count);
        Assert.Contains(data.BinCounts, b => b.Class == NeutralBinClass.Pass && b.Count == 1);
        Assert.Contains(data.BinCounts, b => b.Class == NeutralBinClass.Fail && b.Count == 1);
    }

    [Fact]
    public void FromVisual_EmptyGridProducesEmptyData()
    {
        var data = WaferMapExportDataFactory.FromVisual(Visual([]));

        Assert.True(data.IsEmpty);
        Assert.Empty(data.BinCounts);
        Assert.Null(data.Yield);
    }

    [Fact]
    public void FromVisual_MissingBinOrUnknownClassIsKept()
    {
        var grid = new List<DieVisual>
        {
            new(0, 0, "", DieCategory.Pass, null),       // 缺 bin 码
            new(1, 0, "X", DieCategory.Unknown, null),   // 未知类别
        };

        var data = WaferMapExportDataFactory.FromVisual(Visual(grid));

        Assert.True(data.HasUnknown);
        Assert.Equal(2, data.UnknownDies);
        Assert.Contains(data.BinCounts, b => b.BinCode == WaferMapExportData.EmptyBinCode);
        Assert.Contains(data.BinCounts, b => b.BinCode == "X" && b.Class == NeutralBinClass.Unknown);
    }
}
