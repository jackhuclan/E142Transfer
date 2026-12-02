using System.Globalization;
using System.Text;
using System.Xml.Linq;
using E142Transfer.Import.Model;
using E142Transfer.Models;

namespace E142Transfer.Export;

/// <summary>
/// SEMI E142 真实写出器。
///
/// 产出可被 <see cref="E142Transfer.Import.Readers.E142MapReader"/> 读回的 MapData XML：
/// Layouts/Dimension + Substrates + SubstrateMap/Overlay/BinCodeMap，
/// BinCodeMap 以 Ascii/TwoDArray 逐行字符写网格，NullBin 表示空位，
/// BinDefinition 的 BinQuality 取自当前 die 类别、BinCount 取自当前图实时统计。
/// 每个 bin 分配单字符 token（Ascii BinCodeMap 的固有限制），原始码写入 BinDescription。
/// </summary>
public sealed class E142MapExportWriter : IWaferMapExportWriter
{
    private const char NullBin = '.';

    public string Key => "E142";

    public string DisplayName => "SEMI E142 图谱（.xml）";

    public string FileExtension => ".xml";

    public string FilterText => "E142 XML 文件 (*.xml)|*.xml|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var (cols, rows) = ExportGridSupport.EffectiveSize(data);
        var bins = ExportGridSupport.OrderedBins(data);
        var tokenOf = new Dictionary<(string Code, NeutralBinClass Class), char>();
        for (var i = 0; i < bins.Count; i++)
            tokenOf[(bins[i].BinCode, bins[i].Class)] = ExportGridSupport.SingleCharMark(i);

        XNamespace ns = E142Constants.DefaultNamespace;
        var layout = new XElement(ns + "Layout",
            new XAttribute("LayoutId", "EXPORT"),
            new XAttribute("DefaultUnits", "mm"),
            new XElement(ns + "Dimension",
                new XAttribute("X", cols.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("Y", rows.ToString(CultureInfo.InvariantCulture))));
        if (data.StepSizeX > 0 || data.StepSizeY > 0)
        {
            layout.Add(new XElement(ns + "StepSize",
                new XAttribute("X", data.StepSizeX.ToString("R", CultureInfo.InvariantCulture)),
                new XAttribute("Y", data.StepSizeY.ToString("R", CultureInfo.InvariantCulture))));
        }
        if (!string.IsNullOrWhiteSpace(data.DeviceId))
            layout.Add(new XElement(ns + "ProductId", data.DeviceId));

        var binCodes = new XElement(ns + "BinCodeMap",
            new XAttribute("NullBin", NullBin.ToString()),
            new XAttribute("BinType", "Ascii"),
            new XAttribute("MapType", "TwoDArray"));
        var defs = new XElement(ns + "BinDefinitions");
        foreach (var bin in bins)
        {
            defs.Add(new XElement(ns + "BinDefinition",
                new XAttribute("BinCode", tokenOf[(bin.BinCode, bin.Class)].ToString()),
                new XAttribute("BinDescription", bin.Description.Length > 0 ? bin.Description : bin.BinCode),
                new XAttribute("BinQuality", ExportGridSupport.E142Quality(bin.Class)),
                new XAttribute("BinCount", bin.Count.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("Pick", bin.Class == NeutralBinClass.Pass ? "1" : "0")));
        }
        binCodes.Add(defs);

        for (var r = 0; r < rows; r++)
        {
            var cells = new char[cols];
            for (var c = 0; c < cols; c++)
            {
                var die = data.DieAt(c, r);
                cells[c] = die is null
                    ? NullBin
                    : tokenOf.TryGetValue((die.BinCode, die.Class), out var token) ? token : NullBin;
            }
            binCodes.Add(new XElement(ns + "BinCode", new string(cells)));
        }

        var overlays = new XElement(ns + "Overlay",
            new XAttribute("MapName", "ExportedFromCurrentMap"),
            new XAttribute("MapVersion", "1"),
            binCodes);
        var substrateMap = new XElement(ns + "SubstrateMap",
            new XAttribute("SubstrateType", "Wafer"),
            new XAttribute("SubstrateId", data.SubstrateId),
            new XAttribute("LayoutSpecifier", "EXPORT"),
            new XAttribute("SubstrateSide", "TopSide"),
            new XAttribute("Orientation", "0"),
            new XAttribute("OriginLocation", "UpperLeft"),
            new XAttribute("AxisDirection", "DownRight"),
            overlays);

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(ns + "MapData",
                new XElement(ns + "Layouts", layout),
                new XElement(ns + "LotId", data.LotId),
                new XElement(ns + "Substrates",
                    new XElement(ns + "Substrate",
                        new XAttribute("SubstrateType", "Wafer"),
                        new XAttribute("SubstrateId", data.SubstrateId),
                        new XElement(ns + "GoodDevices",
                            data.GoodDies.ToString(CultureInfo.InvariantCulture)))),
                new XElement(ns + "SubstrateMaps", substrateMap)));
        doc.Save(path, SaveOptions.None);
    }
}
