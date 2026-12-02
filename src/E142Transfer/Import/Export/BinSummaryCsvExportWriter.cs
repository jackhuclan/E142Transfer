using System.Globalization;
using System.Text;

namespace E142Transfer.Import.Export;

/// <summary>
/// 按 bin 码汇总当前图谱的统计 CSV：每个不同 bin 一行数量 + 汇总区。
/// 所有数字来自 <see cref="WaferMapExportData"/> 的实时统计，不引用导入声明数量。
/// </summary>
public sealed class BinSummaryCsvExportWriter : IWaferMapExportWriter
{
    public string Key => "BinSummaryCsv";

    public string DisplayName => "Bin 统计 CSV（bin / 类别 / 数量）";

    public string FileExtension => ".csv";

    public string FilterText => "CSV 文件 (*.csv)|*.csv|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("bin,class,count,description");
        foreach (var bin in data.BinCounts
                     .OrderByDescending(b => b.Count)
                     .ThenBy(b => b.BinCode, StringComparer.Ordinal))
        {
            writer.WriteLine(string.Join(",",
                CsvExportText.Field(bin.BinCode),
                CsvExportText.Field(bin.Class.ToString()),
                bin.Count.ToString(CultureInfo.InvariantCulture),
                CsvExportText.Field(bin.Description)));
        }

        writer.WriteLine();
        writer.WriteLine("# 汇总（由当前图谱实时统计）");
        writer.WriteLine($"source,{CsvExportText.Field(Path.GetFileName(data.SourcePath))}");
        writer.WriteLine($"grid,{data.Columns.ToString(CultureInfo.InvariantCulture)}x{data.Rows.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"total_dies,{data.TotalDies.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"good_dies,{data.GoodDies.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"unknown_dies,{data.UnknownDies.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"yield,{CsvExportText.Field(data.Yield is { } y ? $"{y:F2}%" : "—")}");
        foreach (var kv in data.ClassCounts().OrderBy(kv => kv.Key))
        {
            writer.WriteLine($"class_{kv.Key},{kv.Value.ToString(CultureInfo.InvariantCulture)}");
        }
    }
}
