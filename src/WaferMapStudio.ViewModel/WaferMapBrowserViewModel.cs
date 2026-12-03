using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaferMap.Import;
using WaferMap.Export;
using WaferMap.MapTransform;
using WaferMapStudio.Core.Visuals;
using WaferMapStudio.ViewModel.Services;

namespace WaferMapStudio.ViewModel;

/// <summary>
/// 晶圆图浏览器视图模型：负责「打开文件 → 解析 → 生成文档 → 多文档切换」的编排，
/// 以及全局错误日志。解析细节全部委托 WaferMap 的导入门面，本层不做格式判断。
/// </summary>
public sealed partial class WaferMapBrowserViewModel : ObservableObject
{
    private readonly IFileDialogService _fileDialog;

    public WaferMapBrowserViewModel(IFileDialogService fileDialog)
    {
        _fileDialog = fileDialog;
    }

    /// <summary>已加载的文档列表（多文件并存，切换时无需重新解析）。</summary>
    public ObservableCollection<WaferMapDocumentViewModel> Documents { get; } = [];

    /// <summary>全局日志（打开/切换/解析错误/告警）。</summary>
    public ObservableCollection<LogEntryViewModel> Logs { get; } = [];

    [ObservableProperty]
    private WaferMapDocumentViewModel? _selectedDocument;

    [ObservableProperty]
    private string _statusText = "就绪";

    [ObservableProperty]
    private DieVisual? _selectedDie;

    /// <summary>正在解析文件：加载期间状态栏显示「解析中…」，并阻止并发加载。</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>
    /// 图谱点选的 die 在明细表中对应的行（跨层桥接：图谱用 DieVisual，表格用 DieRowViewModel）。
    /// DataGrid.SelectedItem 双向绑定此属性，实现「点图定位到行 / 点行高亮到图」的联动。
    /// 按 Col+Row 在当前文档 DieRows 中查找；取消点选或切换文档时为 null。
    /// </summary>
    public DieRowViewModel? SelectedDieRow
    {
        get
        {
            if (SelectedDie is not { } die || SelectedDocument is not { } doc)
            {
                return null;
            }

            foreach (var row in doc.DieRows)
            {
                if (row.Col == die.Col && row.Row == die.Row)
                {
                    return row;
                }
            }

            return null;
        }
        set
        {
            // 表格 → 图谱方向：由行反查视觉 die，避免 DataGrid 选中态与图谱高亮脱节。
            if (value is null || SelectedDocument is not { } doc)
            {
                SelectedDie = null;
                return;
            }

            foreach (var die in doc.Visual.Dies)
            {
                if (die.Col == value.Col && die.Row == value.Row)
                {
                    SelectedDie = die;
                    return;
                }
            }
        }
    }

    partial void OnSelectedDieChanged(DieVisual? value)
    {
        // 摘要与联动行都是 SelectedDie 的派生值：点选/取消/换文档后一起刷新。
        OnPropertyChanged(nameof(SelectedDieSummary));
        OnPropertyChanged(nameof(SelectedDieRow));
    }

    /// <summary>
    /// 选中 die 的完整摘要（两行）：第一行是格位与判定，第二行是物理信息。
    ///
    /// 之前「选中 die」栏直接绑定 <see cref="DieVisual"/>，走的是 record 的 ToString()
    /// （形如 "DieVisual { Col = 12, Row = 34, ... }"），再被 TextTrimming 截断，
    /// 于是显示既不友好也不完整——这里改为显式拼装全部字段。
    /// </summary>
    public string SelectedDieSummary
    {
        get
        {
            if (SelectedDie is not { } die)
            {
                return "未选中（在图上点击 die）";
            }

            var bin = die.BinCode.Length == 0 ? "—" : die.BinCode;
            var first = $"C{die.Col} · R{die.Row} · Bin {bin} · {die.Category}";
            // 有些读取器把说明合成成 "bin 21"（与 Bin 段重复），这里不再重复拼一遍
            if (!string.IsNullOrEmpty(die.Description)
                && !IsRedundantDescription(die.Description, bin))
            {
                first += $" · {die.Description}";
            }

            var visual = SelectedDocument?.Visual;
            if (visual is not { StepSizeX: > 0, StepSizeY: > 0 } withPitch)
            {
                return first;
            }

            var second = $"中心 X {(die.Col + 0.5) * withPitch.StepSizeX:N0}"
                + $" · Y {(die.Row + 0.5) * withPitch.StepSizeY:N0} µm（相对网格原点）";
            var third = $"die {DieRowViewModel.FormatMicron(withPitch.StepSizeX)}"
                + $" × {DieRowViewModel.FormatMicron(withPitch.StepSizeY)} µm（宽 × 高）";
            return $"{first}\n{second}\n{third}";
        }
    }

    /// <summary>说明字段只是 Bin 码的回声（如 "21" 或 "bin 21"）时视为无附加信息。</summary>
    private static bool IsRedundantDescription(string description, string bin) =>
        string.Equals(description, bin, StringComparison.OrdinalIgnoreCase)
        || string.Equals(description, $"bin {bin}", StringComparison.OrdinalIgnoreCase);

    partial void OnSelectedDocumentChanged(WaferMapDocumentViewModel? value)
    {
        // 切换文档时清空点选，避免残留上一份文件的 die 引用
        SelectedDie = null;
        StatusText = value is null
            ? "就绪"
            : $"{value.FileName} · {value.FormatName} · {value.Grid} · 良率 {value.YieldText}";
        ExportStatusText = "就绪：选择导出格式后点击「导出当前图谱」。";
        OnPropertyChanged(nameof(CurrentBinSummary));
        OnPropertyChanged(nameof(SelectedDieRow));
        if (value is not null)
        {
            AddLog("INFO", $"切换到 {value.FileName}（{value.FormatName}，{value.DieCount} die，告警 {value.Issues.Count} 条）");
        }
    }

    // ---------------------------------------------------------------- 导出

    /// <summary>系统支持的导出格式（与注册表同源，界面下拉框按此顺序呈现）。</summary>
    public IReadOnlyList<string> ExportFormats => WaferMapExportFormats.DisplayNames;

    /// <summary>
    /// 翻转类型下拉框选项，索引与 <see cref="MapFlipType"/> 枚举值一一对应
    /// （Normal / Degrees90 / Degrees180 / Degrees270 / FlipHorizontal / FlipVertical）。
    /// </summary>
    public static IReadOnlyList<string> FlipTypes { get; } =
    [
        "无反转",
        "90° 旋转",
        "180° 旋转",
        "270° 旋转",
        "水平翻转",
        "垂直翻转",
    ];

    [ObservableProperty]
    private int selectedFlipTypeIndex;

    [ObservableProperty]
    private int selectedExportFormatIndex;

    [ObservableProperty]
    private string _exportStatusText = "就绪：选择导出格式后点击「导出当前图谱」。";

    /// <summary>
    /// 当前图中 bin 统计摘要。每次读取都从 <see cref="WaferMapDocumentViewModel.Visual"/>
    /// 现算，不缓存——图中新增/删除/筛选/改过的 bin 都会立即反映。
    /// </summary>
    public string CurrentBinSummary => SelectedDocument is { } doc
        ? WaferMapExportDataFactory.FromVisual(doc.Visual).Summary()
        : "未加载图谱";

    /// <summary>
    /// 按工具栏「图谱格式」下拉框当前选中的格式导出当前图谱。
    /// 格式严格取自 <see cref="SelectedExportFormatIndex"/>（与 FormatCombo 双向绑定），
    /// 不再弹出二次格式选择窗口，保证导出结果与界面所选格式一致；
    /// 未选择 / 越界 / 不受支持的格式给出明确提示，不生成任何文件。
    /// 统计一律从当前展示的 die 重新累计，空图/无 bin/未知类别提示但不阻断，
    /// 失败只记日志不崩溃。
    /// </summary>
    [RelayCommand]
    private void Export()
    {
        if (SelectedDocument is not { } doc)
        {
            ExportStatusText = "导出失败：尚未加载图谱。";
            AddLog("ERROR", "导出失败：尚未加载图谱");
            return;
        }

        // 格式唯一来源 = 工具栏 FormatCombo 当前选中项（SelectedExportFormatIndex）。
        var index = SelectedExportFormatIndex;
        if (index < 0)
        {
            ExportStatusText = "导出失败：尚未选择导出格式（请在工具栏「图谱格式」下拉框选择）。";
            AddLog("ERROR", ExportStatusText);
            return;
        }

        var writer = WaferMapExportFormats.ByIndex(index);
        if (writer is null)
        {
            ExportStatusText = $"导出失败：所选导出格式无效或不受支持（索引 {index}）。";
            AddLog("ERROR", ExportStatusText);
            return;
        }

        try
        {
            var path = _fileDialog.PickExportFile("导出当前图谱", writer.FilterText, writer.FileExtension);
            if (string.IsNullOrWhiteSpace(path))
            {
                return; // 用户取消，不改状态
            }

            // 关键：扩展名严格跟随所选格式，不接受用户输入的其它后缀（"不要仅改后缀"的反面约束）。
            // 选 SINF 必为 .sinf、选 WM2 必为 .wm2，避免"内容是 SINF 却叫 .txt"。
            path = Path.ChangeExtension(path, writer.FileExtension);

            // 关键：只从当前图中展示的 die 生成快照，绝不取导入快照/缓存/配置。
            var data = WaferMapExportDataFactory.FromVisual(doc.Visual);
            writer.Write(data, path);

            var notes = new List<string>();
            if (data.IsEmpty)
            {
                notes.Add("当前图谱为空，已导出 0 颗 die 的统计");
            }
            if (data.HasUnknown)
            {
                notes.Add($"含 {data.UnknownDies} 颗未知类别/无 bin 的 die（已原样保留）");
            }

            ExportStatusText = $"已导出 {writer.DisplayName}：{data.Summary()}"
                + (notes.Count > 0 ? "；" + string.Join("；", notes) : string.Empty);
            AddLog("INFO", $"导出 {writer.DisplayName} → {Path.GetFileName(path)}；{data.Summary()}");
            foreach (var note in notes)
            {
                AddLog("WARN", note);
            }

            OnPropertyChanged(nameof(CurrentBinSummary));
        }
        catch (Exception ex)
        {
            // 与 LoadFile 同理：任何写盘异常都要有明确反馈，不允许静默失败。
            ExportStatusText = $"导出失败：{ex.Message}";
            AddLog("ERROR", $"导出失败（{writer.DisplayName}）：{ex.Message}");
        }
    }

    /// <summary>
    /// 删除当前加载的图谱（图谱视图工具栏「删除」按钮入口）。
    /// 从文档列表移除并清空选中；无当前图谱时给出提示不阻断。
    /// </summary>
    [RelayCommand]
    private void Delete()
    {
        if (SelectedDocument is not { } doc)
        {
            AddLog("WARN", "删除失败：尚未加载图谱");
            StatusText = "就绪";
            return;
        }

        var fileName = doc.FileName;
        Documents.Remove(doc);
        SelectedDocument = null;
        SelectedDie = null;
        StatusText = "就绪";
        ExportStatusText = "就绪：选择导出格式后点击「导出当前图谱」。";
        AddLog("INFO", $"已删除图谱 {fileName}");
    }

    /// <summary>
    /// 翻转当前图谱（图谱视图工具栏「翻转」按钮入口）。
    /// 按 <see cref="SelectedFlipTypeIndex"/> 对应的 <see cref="MapFlipType"/>，
    /// 对当前文档的中性模型调用 <see cref="MapFlipTransformer.Flip"/> 得到新中性模型，
    /// 再经 <see cref="WaferMapVisualMapper.Map"/> 生成新视觉模型，原位替换当前文档并刷新。
    /// 「无反转」原样返回；无当前图谱时给出提示不阻断。
    /// </summary>
    [RelayCommand]
    private void Flip()
    {
        if (SelectedDocument is not { } doc)
        {
            AddLog("WARN", "翻转失败：尚未加载图谱");
            return;
        }

        var index = SelectedFlipTypeIndex;
        if (index < 0 || index >= FlipTypes.Count)
        {
            AddLog("ERROR", $"翻转失败：所选翻转类型无效（索引 {index}）。");
            return;
        }

        var flipType = (MapFlipType)index;
        try
        {
            // 关键：从中性模型翻转（MapFlipTransformer 的输入契约），而非从视觉模型拼装，
            // 保证 die 坐标、参考 die、Transfer 追溯、bin 定义等一并正确镜像/旋转。
            var flippedMap = MapFlipTransformer.Flip(doc.Outcome.Map, flipType);
            var flippedVisual = WaferMapVisualMapper.Map(flippedMap);

            // 原位替换当前文档的视觉模型，保持 Outcome（含原始中性模型）不变，
            // 便于「无反转」或再次翻转时始终以原始图谱为基准。
            var newDoc = WaferMapDocumentViewModel.Create(doc.Outcome, flippedVisual, doc.Palette);
            var idx = Documents.IndexOf(doc);
            if (idx >= 0)
            {
                Documents[idx] = newDoc;
            }

            SelectedDocument = newDoc;
            AddLog("INFO", $"已翻转图谱 {doc.FileName}（{FlipTypes[index]}）");
        }
        catch (Exception ex)
        {
            AddLog("ERROR", $"翻转失败（{FlipTypes[index]}）：{ex.Message}");
        }
    }

    /// <summary>弹出文件对话框并加载（工具栏「打开」按钮入口）。AsyncRelayCommand 运行期间不接受重复执行。</summary>
    [RelayCommand]
    private async Task OpenFile()
    {
        var path = _fileDialog.PickWaferMapFile();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await LoadFileAsync(path);
    }

    /// <summary>
    /// 同步加载入口（测试与工具脚本用）：内部直接等待异步流程。
    /// UI 线程请勿调用本方法——大图谱的解析会阻塞调用线程，应走
    /// <see cref="OpenFileCommand"/> 或 <see cref="LoadFileAsync"/>。
    /// </summary>
    public void LoadFile(string path) => LoadFileAsync(path).GetAwaiter().GetResult();

    /// <summary>
    /// 加载指定文件（异步）。解析与视觉模型/DieRows 构建全部在后台线程执行，
    /// 期间状态栏显示「解析中…」、UI 保持可响应——数万 die 的图谱不再把界面拖到无响应。
    /// 失败只记日志不抛异常——查看器不能因为一份坏文件崩溃，
    /// 也不该静默吞掉：错误必须出现在日志区。
    /// </summary>
    public async Task LoadFileAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            AddLog("ERROR", $"文件不存在：{path}");
            StatusText = "加载失败";
            return;
        }

        if (IsLoading)
        {
            return; // 上一次解析尚未完成，忽略并发请求
        }

        IsLoading = true;
        StatusText = $"解析中… {Path.GetFileName(path)}";
        try
        {
            // 重活全部下放后台线程：文件解析（单遍扫描）+ 完整网格视觉模型 + 3 万行明细构建。
            // 两个阶段分别计时——解析慢说明是读取器问题，建模慢说明是模型/明细构建问题。
            var (imported, document, importMs, buildMs) = await Task.Run(() =>
            {
                var importWatch = Stopwatch.StartNew();
                var imported = new WaferMapImporter().Import(path);
                importWatch.Stop();

                var buildWatch = Stopwatch.StartNew();
                var document = WaferMapDocumentViewModel.Create(imported);
                buildWatch.Stop();

                return (imported, document,
                    importWatch.Elapsed.TotalMilliseconds, buildWatch.Elapsed.TotalMilliseconds);
            });

            var elapsedMs = importMs + buildMs;
            ReuseOrAdd(document);
            SelectedDocument = document;
            AddLog("INFO", $"已加载 {document.FileName}：{document.FormatName}，"
                + $"{document.Grid}，有效 die {document.DieCount}，良品 {document.GoodDieCount}；"
                + $"耗时 解析 {importMs:N0} ms + 建模/明细 {buildMs:N0} ms = {elapsedMs:N0} ms");

            foreach (var issue in imported.Map.Issues)
            {
                AddLog(issue.IsWarning ? "WARN" : "ERROR", $"{document.FileName}: [{issue.Code}] {issue.Message}");
            }
        }
        catch (Exception ex)
        {
            // 查看器面对任何坏文件/解析异常都不能崩溃，也不允许静默失败：
            // 一律记错误日志 + 置「加载失败」状态。此前 catch 只覆盖若干类型，
            // 一旦 Reader 抛出 XmlException / KeyNotFoundException / IndexOutOfRange
            // 等未列出的异常，会向上传播——SelectedDocument 不更新、图谱区空白，
            // 且日志区没有任何提示，正是「加载后空白」的根因。
            AddLog("ERROR", $"解析失败：{Path.GetFileName(path)} · {ex.Message}");
            StatusText = "加载失败";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void AddLog(string level, string message) =>
        Logs.Add(new LogEntryViewModel(level, message));

    /// <summary>
    /// 同一文件再次打开时原位替换，而不是追加第二条：
    /// 「已加载」下拉里出现两个同名项，会让人以为显示内容和当前数据对不上。
    /// </summary>
    private void ReuseOrAdd(WaferMapDocumentViewModel document)
    {
        var index = IndexOfLoaded(document.SourcePath);
        if (index >= 0)
        {
            Documents[index] = document;
            return;
        }

        Documents.Add(document);
    }

    /// <summary>按完整路径查已加载项（Windows 路径不区分大小写）；路径缺失时一律视为新项。</summary>
    private int IndexOfLoaded(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return -1;
        }

        for (var i = 0; i < Documents.Count; i++)
        {
            if (string.Equals(Documents[i].SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
