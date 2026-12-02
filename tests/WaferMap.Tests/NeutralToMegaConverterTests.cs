using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Mega;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// 中性模型 → Mega 图谱结构（WaferMapInfo）转换的单元测试。
/// 重点验证坐标轴互换 + 1 基、bin 类别 → DieType 映射、MapInfo 字段与参考 die 换算。
/// </summary>
public sealed class NeutralToMegaConverterTests
{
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
        };
        map.AddBin(new NeutralBinDefinition { Code = "A", Class = NeutralBinClass.Pass, Description = "Pass" });
        map.AddBin(new NeutralBinDefinition { Code = "B", Class = NeutralBinClass.Fail, Description = "Fail" });

        map.AddDie(new NeutralDie(0, 0) { BinCode = "A", Class = NeutralBinClass.Pass });
        map.AddDie(new NeutralDie(1, 0) { BinCode = "B", Class = NeutralBinClass.Fail });
        map.AddDie(new NeutralDie(2, 0) { BinCode = "A", Class = NeutralBinClass.Pass });
        map.AddDie(new NeutralDie(0, 1) { BinCode = "A", Class = NeutralBinClass.Pass });
        map.AddDie(new NeutralDie(1, 1) { BinCode = "B", Class = NeutralBinClass.Fail });
        map.AddDie(new NeutralDie(2, 1) { BinCode = "", Class = NeutralBinClass.Null });

        map.ReferenceDie = (2, 0);
        map.SetMeta("DUTMS", "10^-6*m");
        return map;
    }

    [Fact]
    public void ToWaferMapInfo_MapsGridDimensionsAndPitch()
    {
        var info = NeutralToMegaConverter.ToWaferMapInfo(BuildSampleMap());

        Assert.Equal(3, info.MapInfo.ColCount);
        Assert.Equal(2, info.MapInfo.RowCount);
        Assert.Equal(1000, info.MapInfo.XDIES);
        Assert.Equal(2000, info.MapInfo.YDIES);
        Assert.Equal(6, info.MapInfo.TotalDice);
        Assert.Equal(MapFileType.CSV, info.MapType);
    }

    [Fact]
    public void ToWaferMapInfo_MapsHeaderFields()
    {
        var info = NeutralToMegaConverter.ToWaferMapInfo(BuildSampleMap());

        Assert.Equal("DEV1", info.MapInfo.Device);
        Assert.Equal("LOT1", info.MapInfo.Lot);
        Assert.Equal("W01", info.MapInfo.Wafer);
        Assert.Equal("10^-6*m", info.MapInfo.DUTMS);
        Assert.Equal("demo.csv", info.MapInfo.Path);
    }

    [Fact]
    public void ToWaferMapInfo_SwapsAxesAndConvertsToOneBased()
    {
        var info = NeutralToMegaConverter.ToWaferMapInfo(BuildSampleMap());

        // 中性 (X=列, Y=行, 0 基) → Mega (Coordinate.X=行, Coordinate.Y=列, 1 基)
        // 中性 (0,0) → (1,1)；中性 (2,1) → (2,3)
        var die00 = info.DieList.Single(d => d.Coordinate is { X: 1, Y: 1 });
        Assert.Equal("A", die00.DieCode);
        Assert.Equal(DieType.GoodDie, die00.DieType);

        var die21 = info.DieList.Single(d => d.Coordinate is { X: 2, Y: 3 });
        Assert.Equal(DieType.BlankDie, die21.DieType);
        Assert.Equal(string.Empty, die21.DieCode);
    }

    [Fact]
    public void ToWaferMapInfo_MapsReferenceDieWithAxisSwap()
    {
        var info = NeutralToMegaConverter.ToWaferMapInfo(BuildSampleMap());

        // 中性 ReferenceDie (X=2, Y=0) → Mega (ReferenceDieX=行=1, ReferenceDieY=列=3)
        Assert.Equal(1, info.MapInfo.ReferenceDieX);
        Assert.Equal(3, info.MapInfo.ReferenceDieY);
    }

    [Fact]
    public void ToDieType_MapsEveryNeutralBinClass()
    {
        Assert.Equal(DieType.GoodDie, NeutralToMegaConverter.ToDieType(NeutralBinClass.Pass));
        Assert.Equal(DieType.DefectDie, NeutralToMegaConverter.ToDieType(NeutralBinClass.Fail));
        Assert.Equal(DieType.BlankDie, NeutralToMegaConverter.ToDieType(NeutralBinClass.Null));
        Assert.Equal(DieType.BlankDie, NeutralToMegaConverter.ToDieType(NeutralBinClass.Edge));
        Assert.Equal(DieType.ForBiddenDie, NeutralToMegaConverter.ToDieType(NeutralBinClass.Skip));
        Assert.Equal(DieType.ReferenceDie, NeutralToMegaConverter.ToDieType(NeutralBinClass.Reference));
        Assert.Equal(DieType.OriginalDie, NeutralToMegaConverter.ToDieType(NeutralBinClass.Marked));
        Assert.Equal(DieType.ExceptionDie, NeutralToMegaConverter.ToDieType(NeutralBinClass.Unknown));
    }

    [Fact]
    public void ToDieLevel_FollowsReferenceEncoding()
    {
        Assert.Equal(0, NeutralToMegaConverter.ToDieLevel(NeutralBinClass.Pass));
        Assert.Equal(-2, NeutralToMegaConverter.ToDieLevel(NeutralBinClass.Null));
        Assert.Equal(-1, NeutralToMegaConverter.ToDieLevel(NeutralBinClass.Skip));
        Assert.Equal(1, NeutralToMegaConverter.ToDieLevel(NeutralBinClass.Fail));
    }

    [Fact]
    public void ToWaferMapInfo_BuildsCategoriesFromBinDefinitionsAndCounts()
    {
        var info = NeutralToMegaConverter.ToWaferMapInfo(BuildSampleMap());

        // 声明 A(Pass)×3、B(Fail)×2；空 bin 未声明，追加到末尾
        Assert.Equal(3, info.Categories.Count);
        var a = info.Categories.Single(c => c.BinCode == "A");
        var b = info.Categories.Single(c => c.BinCode == "B");
        Assert.Equal(3, a.Count);
        Assert.Equal("Pass", a.CategoryName);
        Assert.Equal(2, b.Count);
        // 空 bin 追加到末尾（Index 最大）
        Assert.Contains(info.Categories, c => c.BinCode == string.Empty && c.Count == 1);
    }

    [Fact]
    public void MapFormat_MapsKnownFormats()
    {
        Assert.Equal(MapFileType.Tsk, NeutralToMegaConverter.MapFormat(WaferMapFormat.TskDat));
        Assert.Equal(MapFileType.Tel, NeutralToMegaConverter.MapFormat(WaferMapFormat.Tel));
        Assert.Equal(MapFileType.STDF, NeutralToMegaConverter.MapFormat(WaferMapFormat.Stf));
        Assert.Equal(MapFileType.SemiG85, NeutralToMegaConverter.MapFormat(WaferMapFormat.G85));
        Assert.Equal(MapFileType.CSV, NeutralToMegaConverter.MapFormat(WaferMapFormat.CsvXyBin));
        Assert.Equal(MapFileType.Klarf, NeutralToMegaConverter.MapFormat(WaferMapFormat.Klarf));
        Assert.Equal(MapFileType.MegaTXT, NeutralToMegaConverter.MapFormat(WaferMapFormat.Sinf));
        Assert.Equal(MapFileType.Tsk, NeutralToMegaConverter.MapFormat(WaferMapFormat.Unknown));
    }

    [Fact]
    public void ToWaferMapInfo_NullMap_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => NeutralToMegaConverter.ToWaferMapInfo(null!));
    }
}
