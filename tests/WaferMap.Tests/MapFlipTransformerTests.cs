using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.MapTransform;
using WaferMap.Models;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// 图谱镜像/翻转（MapFlipTransformer）的单元测试。
///
/// 采用一个 3×2 的非对称网格，让旋转/翻转的结果在行列数上可区分，
/// 逐一断言每个 die 的坐标、参考 die 与网格尺寸，并用"翻转两次回到原图"
/// 验证变换的自洽性。
/// </summary>
public sealed class MapFlipTransformerTests
{
    /// <summary>
    /// 3 列 × 2 行网格，格位按 (X,Y) 打上可读的 bin 码，便于肉眼核对镜像结果：
    /// <code>
    /// (0,0)=A  (1,0)=B  (2,0)=C
    /// (0,1)=D  (1,1)=E  (2,1)=F
    /// </code>
    /// </summary>
    private static NeutralWaferMap BuildSampleMap()
    {
        var map = new NeutralWaferMap
        {
            Format = WaferMapFormat.CsvXyBin,
            SourcePath = "demo.csv",
            SubstrateId = "W01",
            DeviceId = "DEV1",
            LotId = "LOT1",
        };
        map.Layout = new NeutralLayout
        {
            Columns = 3,
            Rows = 2,
            StepSizeX = 1000,
            StepSizeY = 2000,
            OriginLocation = OriginLocation.LowerLeft,
            AxisDirection = AxisDirection.UpRight,
            Orientation = WaferOrientation.Degree0,
        };
        map.AddBin(new NeutralBinDefinition { Code = "A", Class = NeutralBinClass.Pass, Description = "Pass" });
        map.AddBin(new NeutralBinDefinition { Code = "B", Class = NeutralBinClass.Fail, Description = "Fail" });

        map.AddDie(new NeutralDie(0, 0) { BinCode = "A", Class = NeutralBinClass.Pass });
        map.AddDie(new NeutralDie(1, 0) { BinCode = "B", Class = NeutralBinClass.Fail });
        map.AddDie(new NeutralDie(2, 0) { BinCode = "A", Class = NeutralBinClass.Pass });
        map.AddDie(new NeutralDie(0, 1) { BinCode = "A", Class = NeutralBinClass.Pass });
        map.AddDie(new NeutralDie(1, 1) { BinCode = "B", Class = NeutralBinClass.Fail });
        map.AddDie(new NeutralDie(2, 1) { BinCode = "A", Class = NeutralBinClass.Pass });

        map.ReferenceDie = (2, 0);
        map.AddTransfer(new NeutralTransfer(0, 0, 1, 1, "A", "U1",
            SubstrateType.Wafer, "W01", SubstrateType.Strip, "STRIP-1"));
        return map;
    }

    [Fact]
    public void Flip_Normal_ReturnsSameInstance()
    {
        var map = BuildSampleMap();

        var result = MapFlipTransformer.Flip(map, MapFlipType.Normal);

        Assert.Same(map, result);
    }

    [Fact]
    public void Flip_FlipHorizontal_MirrorsColumns()
    {
        var map = BuildSampleMap();

        var result = MapFlipTransformer.Flip(map, MapFlipType.FlipHorizontal);

        Assert.Equal(3, result.Layout.Columns);
        Assert.Equal(2, result.Layout.Rows);
        // A(0,0) → (2,0)；B(1,0) → (1,0)；C(2,0) → (0,0)
        Assert.Equal("A", result.GetDie(2, 0)!.Value.BinCode);
        Assert.Equal("B", result.GetDie(1, 0)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(0, 0)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(2, 1)!.Value.BinCode);
        Assert.Equal((0, 0), result.ReferenceDie);
        Assert.Equal(6, result.Dies.Count);
    }

    [Fact]
    public void Flip_FlipVertical_MirrorsRows()
    {
        var map = BuildSampleMap();

        var result = MapFlipTransformer.Flip(map, MapFlipType.FlipVertical);

        Assert.Equal(3, result.Layout.Columns);
        Assert.Equal(2, result.Layout.Rows);
        // A(0,0) → (0,1)；D(0,1) → (0,0)
        Assert.Equal("A", result.GetDie(0, 1)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(0, 0)!.Value.BinCode);
        Assert.Equal((2, 1), result.ReferenceDie);
    }

    [Fact]
    public void Flip_Rotate90_SwapsGridAndRotatesClockwise()
    {
        var map = BuildSampleMap();

        var result = MapFlipTransformer.Flip(map, MapFlipType.Degrees90);

        // 3×2 → 2×3
        Assert.Equal(2, result.Layout.Columns);
        Assert.Equal(3, result.Layout.Rows);
        // 顺时针 90°：(x,y) → (Rows-1-y, x) = (1-y, x)
        // A(0,0) → (1,0)；B(1,0) → (1,1)；C(2,0) → (1,2)
        // D(0,1) → (0,0)；E(1,1) → (0,1)；F(2,1) → (0,2)
        Assert.Equal("A", result.GetDie(1, 0)!.Value.BinCode);
        Assert.Equal("B", result.GetDie(1, 1)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(1, 2)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(0, 0)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(0, 2)!.Value.BinCode);
        Assert.Equal((1, 2), result.ReferenceDie);
    }

    [Fact]
    public void Flip_Rotate180_IsEquivalentToFlipThenVertical()
    {
        var map = BuildSampleMap();

        var result = MapFlipTransformer.Flip(map, MapFlipType.Degrees180);

        Assert.Equal(3, result.Layout.Columns);
        Assert.Equal(2, result.Layout.Rows);
        // A(0,0) → (2,1)；C(2,0) → (0,1)；F(2,1) → (0,0)
        Assert.Equal("A", result.GetDie(2, 1)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(0, 1)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(0, 0)!.Value.BinCode);
        Assert.Equal((0, 1), result.ReferenceDie);
    }

    [Fact]
    public void Flip_Rotate270_SwapsGridAndRotatesCounterClockwise()
    {
        var map = BuildSampleMap();

        var result = MapFlipTransformer.Flip(map, MapFlipType.Degrees270);

        Assert.Equal(2, result.Layout.Columns);
        Assert.Equal(3, result.Layout.Rows);
        // 顺时针 270°：(x,y) → (y, Columns-1-x) = (y, 2-x)
        // A(0,0) → (0,2)；B(1,0) → (0,1)；C(2,0) → (0,0)
        // D(0,1) → (1,2)；E(1,1) → (1,1)；F(2,1) → (1,0)
        Assert.Equal("A", result.GetDie(0, 2)!.Value.BinCode);
        Assert.Equal("B", result.GetDie(0, 1)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(0, 0)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(1, 2)!.Value.BinCode);
        Assert.Equal("A", result.GetDie(1, 0)!.Value.BinCode);
        Assert.Equal((0, 0), result.ReferenceDie);
    }

    [Theory]
    [InlineData(MapFlipType.FlipHorizontal, 2)]
    [InlineData(MapFlipType.FlipVertical, 2)]
    [InlineData(MapFlipType.Degrees90, 4)]
    [InlineData(MapFlipType.Degrees180, 2)]
    [InlineData(MapFlipType.Degrees270, 4)]
    public void Flip_Repeatedly_RestoresOriginalGrid(MapFlipType type, int times)
    {
        var map = BuildSampleMap();

        var current = map;
        for (var i = 0; i < times; i++)
            current = MapFlipTransformer.Flip(current, type);

        Assert.Equal(map.Layout.Columns, current.Layout.Columns);
        Assert.Equal(map.Layout.Rows, current.Layout.Rows);
        Assert.Equal(map.ReferenceDie, current.ReferenceDie);
        foreach (var (x, y) in map.Dies.Keys)
        {
            var original = map.Dies[(x, y)];
            var restored = current.GetDie(x, y);
            Assert.NotNull(restored);
            Assert.Equal(original.BinCode, restored!.Value.BinCode);
            Assert.Equal(original.Class, restored!.Value.Class);
        }
    }

    [Fact]
    public void Flip_PreservesBinDefinitionsAndMetadata()
    {
        var map = BuildSampleMap();
        map.SetMeta("SLOT", "7");

        var result = MapFlipTransformer.Flip(map, MapFlipType.FlipHorizontal);

        Assert.Equal(2, result.BinDefinitions.Count);
        Assert.Equal("Pass", result.BinDefinitions["A"].Description);
        Assert.Equal("7", result.Metadata["SLOT"]);
        Assert.Equal("DEV1", result.DeviceId);
        Assert.Equal("LOT1", result.LotId);
    }

    [Fact]
    public void Flip_TransformsTransferSourceCoordinates()
    {
        var map = BuildSampleMap();

        var result = MapFlipTransformer.Flip(map, MapFlipType.FlipHorizontal);

        var transfer = Assert.Single(result.Transfers);
        // (0,0) 水平翻转 → (2,0)；目标坐标 TX/TY 不变
        Assert.Equal((2, 0), (transfer.FX, transfer.FY));
        Assert.Equal((1, 1), (transfer.TX, transfer.TY));
    }

    [Fact]
    public void Flip_NullMap_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => MapFlipTransformer.Flip(null!, MapFlipType.Degrees90));
    }

    [Fact]
    public void Flip_InvalidLayout_ThrowsInvalidOperationException()
    {
        var map = new NeutralWaferMap();
        map.Layout = new NeutralLayout { Columns = 0, Rows = 0 };

        Assert.Throws<InvalidOperationException>(() =>
            MapFlipTransformer.Flip(map, MapFlipType.FlipHorizontal));
    }

    [Fact]
    public void Flip_UnknownType_ThrowsArgumentOutOfRangeException()
    {
        var map = BuildSampleMap();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MapFlipTransformer.Flip(map, (MapFlipType)999));
    }

    [Fact]
    public void Flip_DoesNotMutateSourceMap()
    {
        var map = BuildSampleMap();
        var originalDie = map.GetDie(0, 0)!.Value;
        var originalColumns = map.Layout.Columns;
        var originalRows = map.Layout.Rows;

        _ = MapFlipTransformer.Flip(map, MapFlipType.Degrees90);

        // 源 map 的 die 与网格尺寸均未被改动
        Assert.Equal(originalDie, map.GetDie(0, 0)!.Value);
        Assert.Equal(originalColumns, map.Layout.Columns);
        Assert.Equal(originalRows, map.Layout.Rows);
    }
}
