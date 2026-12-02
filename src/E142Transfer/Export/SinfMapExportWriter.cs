using System.Globalization;
using System.Text;
using E142Transfer.Import.Model;

namespace E142Transfer.Export;

/// <summary>
/// SINF（Simplified Integrator Nested Format）真实写出器。
///
/// 产出可被 <see cref="E142Transfer.Import.Readers.SinfMapReader"/> 读回的标准文本：
/// DEVICE/LOT/WAFER/FNLOC/ROWCT/COLCT/BCEQU/REFPX/REFPY/DIECT/XDIES/YDIES/COMMENT
/// + 逐行 RowData token 网格。良品 bin 通过 BCEQU 声明（Reader 据此判 Pass）；
/// 空位用 __。每个 bin 分配唯一 hex token（从 0x10 起，避开默认 01），
/// 并在 # 注释行写入 token→(bin,类别) 映射，便于人工核对。
/// </summary>
public sealed class SinfMapExportWriter : IWaferMapExportWriter
{
    private const string NullToken = "__";
    private const int FirstToken = 0x10;

    public string Key => "Sinf";

    public string DisplayName => "SINF 图谱（.sinf）";

    public string FileExtension => ".sinf";

    public string FilterText => "SINF 文件 (*.sinf)|*.sinf|全部文件 (*.*)|*.*";

    public void Write(WaferMapExportData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var (cols, rows) = ExportGridSupport.EffectiveSize(data);
        var bins = ExportGridSupport.OrderedBins(data);

        // bin → SINF token。每个 (码,类别) 组合唯一，避免不同 bin 归并。
        var tokenOf = new Dictionary<(string Code, NeutralBinClass Class), string>();
        var passTokens = new List<string>();
        var next = FirstToken;
        foreach (var bin in bins)
        {
            var token = next.ToString("X2", CultureInfo.InvariantCulture);
            next++;
            tokenOf[(bin.BinCode, bin.Class)] = token;
            if (bin.Class == NeutralBinClass.Pass) passTokens.Add(token);
        }

        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine($"DEVICE:{data.DeviceId}");
        writer.WriteLine($"LOT:{data.LotId}");
        writer.WriteLine($"WAFER:{data.SubstrateId}");
        writer.WriteLine("FNLOC:down");
        writer.WriteLine($"ROWCT:{rows.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"COLCT:{cols.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"BCEQU:{string.Join(' ', passTokens)}");
        var (refX, refY) = data.ReferenceDie ?? (-1, -1);
        writer.WriteLine($"REFPX:{(refX + 1).ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"REFPY:{(refY + 1).ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine("DUTMS:");
        writer.WriteLine($"DIECT:{data.TotalDies.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"XDIES:{data.StepSizeX.ToString("R", CultureInfo.InvariantCulture)}");
        writer.WriteLine($"YDIES:{data.StepSizeY.ToString("R", CultureInfo.InvariantCulture)}");
        writer.WriteLine("COMMENT:0");

        // 映射注释：# 开头行被 SINF Reader 忽略，仅用于人工核对与追溯。
        writer.WriteLine("# 由当前图谱导出；token→bin/类别/数量（数量取自当前图实时统计）");
        foreach (var bin in bins)
        {
            var token = tokenOf[(bin.BinCode, bin.Class)];
            writer.WriteLine($"# {token}={bin.BinCode}/{bin.Class}/{bin.Count.ToString(CultureInfo.InvariantCulture)}");
        }

        for (var r = 0; r < rows; r++)
        {
            var cells = new string[cols];
            for (var c = 0; c < cols; c++)
            {
                var die = data.DieAt(c, r);
                cells[c] = die is null
                    ? NullToken
                    : tokenOf.TryGetValue((die.BinCode, die.Class), out var token) ? token : NullToken;
            }
            writer.WriteLine("RowData:" + string.Join(' ', cells));
        }
    }
}
