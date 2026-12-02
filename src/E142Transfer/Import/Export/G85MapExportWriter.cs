using System.Globalization;
using System.Text;
using System.Xml.Linq;
using E142Transfer.Import.Model;

namespace E142Transfer.Import.Export;

/// <summary>
/// SEMI G85-1101 真实写出器。
///
/// 产出可被 <see cref="Readers.G85MapReader"/> 读回的 XML：
/// Maps/Map/Device（Rows/Columns/BinType/NullBin/OriginLocation）+ Bin 定义表
/// + Data/Row（空格分隔 bin token）。BinQuality 取自当前 die 类别（None=Marked Bin），
/// BinCount 取自当前图实时统计。每个 bin 分配单字符 token，原始码写入 BinDescription。
/// </summary>
public sealed class G85MapExportWriter : IWaferMapExportWriter
{
    private const string NullBin = ".";

    public string Key => "G85";

    public string DisplayName => "SEMI G85 图谱（.xml）";

    public string FileExtension => ".xml";

    public string FilterText => "G85 XML 文件 (*.xml)|*.xml|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var (cols, rows) = ExportGridSupport.EffectiveSize(data);
        var bins = ExportGridSupport.OrderedBins(data);
        var tokenOf = new Dictionary<(string Code, NeutralBinClass Class), char>();
        for (var i = 0; i < bins.Count; i++)
            tokenOf[(bins[i].BinCode, bins[i].Class)] = ExportGridSupport.SingleCharMark(i);

        var device = new XElement("Device",
            new XAttribute("Rows", rows.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("Columns", cols.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("BinType", "Ascii"),
            new XAttribute("NullBin", NullBin),
            new XAttribute("OriginLocation", "2"),
            new XAttribute("Orientation", "0"),
            new XAttribute("ProductId", data.DeviceId),
            new XAttribute("LotId", data.LotId));

        foreach (var bin in bins)
        {
            device.Add(new XElement("Bin",
                new XAttribute("BinCode", tokenOf[(bin.BinCode, bin.Class)].ToString()),
                new XAttribute("BinCount", bin.Count.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("BinQuality", ExportGridSupport.G85Quality(bin.Class)),
                new XAttribute("BinDescription", bin.Description.Length > 0 ? bin.Description : bin.BinCode)));
        }

        device.Add(new XElement("SupplierData",
            new XAttribute("DUTMS", "10^-6*m=um")));

        var dataNode = new XElement("Data",
            new XAttribute("MapName", "ExportedFromCurrentMap"),
            new XAttribute("Version", "1"));
        for (var r = 0; r < rows; r++)
        {
            var cells = new string[cols];
            for (var c = 0; c < cols; c++)
            {
                var die = data.DieAt(c, r);
                cells[c] = die is null
                    ? NullBin
                    : tokenOf.TryGetValue((die.BinCode, die.Class), out var token) ? token.ToString() : NullBin;
            }
            dataNode.Add(new XElement("Row", new XCData(string.Join(' ', cells))));
        }
        device.Add(dataNode);

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement("Maps",
                new XElement("Map",
                    new XAttribute("FormatRevision", "G85-1101"),
                    new XAttribute("WaferId", data.SubstrateId),
                    device)));
        doc.Save(path, SaveOptions.None);
    }
}
