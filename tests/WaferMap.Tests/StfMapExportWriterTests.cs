using System.Buffers.Binary;
using WaferMap.Export;
using WaferMap.Import;
using WaferMap.Import.Abstractions;
using WaferMap.Import.Model;
using WaferMap.Import.Readers;
using WaferMap.Models;
using WaferMap.Stf;
using Xunit;

namespace WaferMap.Tests;

/// <summary>
/// STDF V4 写出器测试：格式注册、记录链结构、导出→读回闭环、
/// 坐标约定、非法 bin/坐标/重复格位的边界校验，以及失败时不留半成品文件。
/// </summary>
public sealed class StfMapExportWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "WaferMap-StfWriter-" + Guid.NewGuid().ToString("N"));

    public StfMapExportWriterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Path_(string name) => Path.Combine(_dir, name);

    private static WaferMapExportData Data() => new()
    {
        SourcePath = "current.csv",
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

    // ---------- 注册表 ----------

    [Fact]
    public void Registry_ShouldExposeStfWriterWithMatchingExtension()
    {
        var writer = WaferMapExportFormats.ByKey("Stf");

        Assert.NotNull(writer);
        Assert.Equal(".stdf", writer.FileExtension);
        Assert.Same(writer, WaferMapExportFormats.ByWaferMapFormat(WaferMapFormat.Stf));
        Assert.Contains(writer, WaferMapExportFormats.All);
    }

    // ---------- 结构与往返 ----------

    [Fact]
    public void Write_ShouldEmitExpectedRecordChain()
    {
        var path = Path_("chain.stdf");
        new StfMapExportWriter().Write(Data(), path);

        var records = ReadRecords(File.ReadAllBytes(path));

        Assert.Equal((0, 10), records[0].Id);  // FAR
        Assert.Equal((1, 10), records[1].Id);  // MIR
        Assert.Equal((2, 10), records[2].Id);  // WIR
        Assert.Equal((5, 10), records[3].Id);  // PIR
        Assert.Equal(8, records.Count);
        Assert.All(records.Skip(4).Take(3), r => Assert.Equal((5, 20), r.Id)); // 3× PRR
        Assert.Equal((1, 20), records[^1].Id); // MRR

        // FAR 必须是 MFF=0 / VERS=4（规范值，与样本的 MFF=2 不同但可读）。
        Assert.Equal(new byte[] { 0x00, 0x04 }, records[0].Body);
        Assert.Equal("LOT-STDF-0001",
            ReadCnStrings(records[1].Body[15..])[0]);
        Assert.Equal("WAFER-STDF-01",
            ReadCnStrings(records[2].Body[6..])[^1]);
    }

    [Fact]
    public void Write_AndReadBack_ShouldKeepCoordinatesBinsAndClasses()
    {
        var path = Path_("round.stdf");
        new StfMapExportWriter().Write(Data(), path);

        var map = new StfMapReader().Read(path);

        Assert.Equal(WaferMapFormat.Stf, map.Format);
        Assert.Equal(3, map.Layout.Columns);
        Assert.Equal(2, map.Layout.Rows);
        Assert.Equal(3, map.Dies.Count);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(0, 0)?.Class);
        Assert.Equal("1", map.GetDie(0, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Fail, map.GetDie(1, 0)?.Class);
        Assert.Equal("2", map.GetDie(1, 0)?.BinCode);
        Assert.Equal(NeutralBinClass.Pass, map.GetDie(2, 1)?.Class);
        Assert.Equal(2, map.GoodDies.Count());
    }

    [Fact]
    public void Write_WithColumnFirst_ShouldRoundTripWithMatchingReader()
    {
        var path = Path_("column-first.stdf");
        new StfMapExportWriter(StfCoordinateConvention.ColumnFirst).Write(Data(), path);

        var defaultRead = new StfMapReader().Read(path);
        var matchingRead = new StfMapReader(StfCoordinateConvention.ColumnFirst).Read(path);

        Assert.Equal(2, defaultRead.Layout.Columns);
        Assert.Equal(3, defaultRead.Layout.Rows);
        Assert.Equal(3, matchingRead.Layout.Columns);
        Assert.Equal(2, matchingRead.Layout.Rows);
        Assert.Equal(NeutralBinClass.Fail, matchingRead.GetDie(1, 0)?.Class);
    }

    [Fact]
    public void WriteNeutral_ShouldExportImportedMapDirectly()
    {
        var source = new StfMapReader().Read(WriteSource());
        var path = Path_("neutral.stdf");

        StfMapExportWriter.WriteNeutral(source, path);
        var map = new StfMapReader().Read(path);

        Assert.Equal(source.Dies.Count, map.Dies.Count);
        Assert.Equal(source.Layout.Columns, map.Layout.Columns);
        Assert.Equal(source.Layout.Rows, map.Layout.Rows);
        Assert.Equal(source.SubstrateId, map.SubstrateId);
    }

    private string WriteSource()
    {
        var path = Path_("source.stdf");
        File.WriteAllBytes(path, StfTestSupport.Sample());
        return path;
    }

    [Fact]
    public void WriteNeutral_FromSampleLayout_ShouldEmitByteIdenticalPrrRecords()
    {
        var original = StfTestSupport.Sample();
        var map = new StfMapReader().Read(WriteSource(original));
        var path = Path_("sample-roundtrip.stdf");

        StfMapExportWriter.WriteNeutral(map, path);

        var expected = ReadRecords(original).Where(r => r.Id == (5, 20)).Select(r => r.Body).ToArray();
        var actual = ReadRecords(File.ReadAllBytes(path)).Where(r => r.Id == (5, 20)).Select(r => r.Body).ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], actual[i]);
    }

    private string WriteSource(byte[] bytes)
    {
        var path = Path_("bytes-source.stdf");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Write_EmptyMap_ShouldProduceReadableFileWithoutPrr()
    {
        var path = Path_("empty.stdf");
        var empty = new WaferMapExportData
        {
            SourcePath = "empty",
            SubstrateId = "",
            DeviceId = "",
            Columns = 1,
            Rows = 1,
            Dies = [],
            BinCounts = [],
        };

        new StfMapExportWriter().Write(empty, path);

        var map = new StfMapReader().Read(path);
        Assert.Empty(map.Dies);
        Assert.Contains(map.Issues, i => i.Code == "STDF_NO_PRR");
    }

    // ---------- 边界校验 ----------

    [Fact]
    public void Write_NonNumericBinCode_ShouldThrowAndNotCreateFile()
    {
        var path = Path_("bad-bin.stdf");
        var data = new WaferMapExportData
        {
            SourcePath = "x", SubstrateId = "", DeviceId = "", Columns = 1, Rows = 1,
            Dies = [new ExportDie(0, 0, "A", NeutralBinClass.Pass, "")],
            BinCounts = [new ExportBinCount("A", NeutralBinClass.Pass, 1, "")],
        };

        var ex = Assert.Throws<NotSupportedException>(() => new StfMapExportWriter().Write(data, path));

        Assert.Contains("HARD_BIN", ex.Message);
        Assert.Contains("[A]", ex.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Write_OutOfRangeBinCode_ShouldThrow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x", SubstrateId = "", DeviceId = "", Columns = 1, Rows = 1,
            Dies = [new ExportDie(0, 0, "65536", NeutralBinClass.Pass, "")],
            BinCounts = [new ExportBinCount("65536", NeutralBinClass.Pass, 1, "")],
        };

        Assert.Throws<NotSupportedException>(() =>
            new StfMapExportWriter().Write(data, Path_("overflow.stdf")));
    }

    [Fact]
    public void Write_OutOfRangeCoordinates_ShouldThrow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x", SubstrateId = "", DeviceId = "", Columns = 2, Rows = 1,
            Dies = [new ExportDie(2, 0, "1", NeutralBinClass.Pass, "")],
            BinCounts = [new ExportBinCount("1", NeutralBinClass.Pass, 1, "")],
        };

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new StfMapExportWriter().Write(data, Path_("oob.stdf")));
        Assert.Contains("超出网格", ex.Message);
    }

    [Fact]
    public void Write_DuplicateCoordinates_ShouldThrow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x", SubstrateId = "", DeviceId = "", Columns = 2, Rows = 1,
            Dies =
            [
                new ExportDie(0, 0, "1", NeutralBinClass.Pass, ""),
                new ExportDie(0, 0, "2", NeutralBinClass.Fail, ""),
            ],
            BinCounts = [],
        };

        Assert.Throws<ArgumentException>(() =>
            new StfMapExportWriter().Write(data, Path_("dup.stdf")));
    }

    [Fact]
    public void Write_InvalidGrid_ShouldThrow()
    {
        var data = new WaferMapExportData
        {
            SourcePath = "x", SubstrateId = "", DeviceId = "", Columns = 0, Rows = 0,
            Dies = [], BinCounts = [],
        };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new StfMapExportWriter().Write(data, Path_("grid.stdf")));
    }

    // ---------- 记录解析辅助 ----------

    private readonly record struct Rec((byte Type, byte Sub) Id, byte[] Body);

    private static List<Rec> ReadRecords(byte[] bytes)
    {
        var records = new List<Rec>();
        var offset = 0;
        while (offset + 4 <= bytes.Length)
        {
            var len = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
            var typ = bytes[offset + 2];
            var sub = bytes[offset + 3];
            Assert.True(offset + 4 + len <= bytes.Length, "记录长度越界");
            records.Add(new Rec((typ, sub), bytes[(offset + 4)..(offset + 4 + len)]));
            offset += 4 + len;
        }
        Assert.Equal(bytes.Length, offset);
        return records;
    }

    private static List<string> ReadCnStrings(byte[] body)
    {
        var result = new List<string>();
        var offset = 0;
        while (offset < body.Length)
        {
            var n = body[offset++];
            if (offset + n > body.Length) break;
            result.Add(System.Text.Encoding.ASCII.GetString(body, offset, n));
            offset += n;
        }
        return result;
    }
}
