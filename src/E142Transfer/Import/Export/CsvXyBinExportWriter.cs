using System.Globalization;
using System.Text;

namespace E142Transfer.Import.Export;

/// <summary>把当前图谱的 die 明细写成 x,y,bin,class CSV，保持可再导入的交换格式。</summary>
public sealed class CsvXyBinExportWriter : IWaferMapExportWriter
{
    public string Key => "CsvXyBin";

    public string DisplayName => "CSV / XYBin 明细（x,y,bin,class）";

    public string FileExtension => ".csv";

    public string FilterText => "CSV 文件 (*.csv)|*.csv|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("x,y,bin,class");
        foreach (var die in data.Dies.OrderBy(d => d.Y).ThenBy(d => d.X))
        {
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{die.X},{die.Y},{CsvExportText.Field(die.BinCode)},{die.Class}"));
        }
    }
}
