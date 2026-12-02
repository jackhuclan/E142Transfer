using System.Globalization;
using System.Text;
using E142Transfer.Import.Model;

namespace E142Transfer.Export;

/// <summary>
/// KLARF（KLA Result File）真实写出器。
///
/// KLARF 本质是缺陷清单而非 die bin 图：<see cref="E142Transfer.Import.Readers.KlarfMapReader"/> 把
/// SampleDieMap 的格位判为 Pass、出现在 DefectList 的 die 判为 Fail。因此本写出器
/// 将当前有效 die 全部写入 SampleDieMap，把非 Pass 的 die 各写一条缺陷记录；
/// 读回后 die 总数与非 Pass 数均与当前图一致。
/// 注意：KLARF 只能表达 Pass/Fail 二值，Marked/Skip/Reference/Edge 等类别会被
/// 归入 Fail——这是格式本身的表达能力上限，已在显示名中标注。
/// </summary>
public sealed class KlarfMapExportWriter : IWaferMapExportWriter
{
    public string Key => "Klarf";

    public string DisplayName => "KLARF 缺陷清单（.klarf，仅 Pass/Fail）";

    public string FileExtension => ".klarf";

    public string FilterText => "KLARF 文件 (*.klarf)|*.klarf|KDF 文件 (*.kdf)|*.kdf|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var pitchX = data.StepSizeX > 0 ? data.StepSizeX : 100;
        var pitchY = data.StepSizeY > 0 ? data.StepSizeY : 100;
        var dieCells = data.Dies
            .OrderBy(d => d.Y).ThenBy(d => d.X)
            .ToArray();

        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("FileVersion \"1.0\";");
        writer.WriteLine("InspectionStationID \"WaferMapStudio\" \"Export\" \"1\";");
        writer.WriteLine($"DeviceID \"{Esc(data.DeviceId)}\";");
        writer.WriteLine($"LotID \"{Esc(data.LotId)}\";");
        writer.WriteLine($"WaferID \"{Esc(data.SubstrateId)}\";");
        writer.WriteLine($"SampleType \"WAFER\";");
        writer.WriteLine("SampleOrientationMarkType \"Notch\";");
        writer.WriteLine("OrientationMarkLocation \"Bottom\";");
        writer.WriteLine($"DiePitch {F(pitchX)} {F(pitchY)};");
        writer.WriteLine("DieOrigin 0 0;");
        writer.WriteLine("ClassLookup 1;");
        writer.WriteLine("0 \"ExportedNonPass\";");

        writer.WriteLine($"SampleDieMap {dieCells.Length.ToString(CultureInfo.InvariantCulture)};");
        foreach (var die in dieCells)
            writer.WriteLine($"{die.X.ToString(CultureInfo.InvariantCulture)} {die.Y.ToString(CultureInfo.InvariantCulture)};");

        // 非 Pass 的 die → 缺陷记录（读者据此判为 Fail）。
        var nonPass = dieCells.Where(d => d.Class != NeutralBinClass.Pass).ToArray();
        writer.WriteLine("DefectRecordSpec 7 DEFECTID X Y XREL YREL XINDEX YINDEX;");
        writer.WriteLine("TiffFileName \"exported.tif\";");
        var id = 1;
        foreach (var die in nonPass)
        {
            writer.WriteLine("DefectList;");
            var x = die.X * pitchX + pitchX / 2;
            var y = die.Y * pitchY + pitchY / 2;
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{id} {F(x)} {F(y)} {F(pitchX / 2)} {F(pitchY / 2)} {die.X} {die.Y};"));
            id++;
        }

        static string F(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        static string Esc(string value) => value.Replace('"', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }
}
