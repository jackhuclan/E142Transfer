using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WaferMapStudio.Core.Interaction;
using WaferMapStudio.Core.Visuals;

namespace WaferMapStudio.Rendering;

/// <summary>
/// 图例条目的渲染包装：Core 的 <see cref="LegendEntry"/> + 已转换的 Brush。
/// </summary>
public sealed class LegendItemView
{
    public LegendItemView(LegendEntry entry, Brush brush)
    {
        Label = entry.Label;
        Brush = brush;
        CountText = $"({entry.Count})";
    }

    public string Label { get; }
    public Brush Brush { get; }
    public string CountText { get; }
}

/// <summary>
/// 可复用晶圆图渲染控件。
///
/// 独立于 ViewModel：数据入口是 <see cref="Map"/>（Core 视觉模型）+
/// <see cref="Palette"/>（配色）；点选结果通过 <see cref="SelectedDie"/> 依赖属性
/// 双向暴露，宿主 XAML 可直接 <c>SelectedDie="{Binding SelectedDie, Mode=TwoWay}"</c>。
///
/// 渲染策略——整张网格一次性画进一张冻结位图（RenderTargetBitmap），由单个 Image 呈现：
/// 数万格子的图谱不再逐格创建 WPF Shape（此前 3 万格 ≈ 3 万个 Rectangle，布局/命中测试
/// 会把 UI 线程拖到无响应）。die 点选改为按鼠标坐标反算格位，悬停提示动态生成，
/// 选中高亮用单个叠加描边框表示。几何计算在
/// <see cref="ViewportZoom"/>（Core，可单测），本类只负责把结果写进变换。
///
/// 交互：滚轮缩放（以鼠标位置为锚点，1.0 = 适应视口，上限见 <see cref="MaxZoom"/>）、
/// 放大后中键/右键拖动平移、左键点选 die。工具栏（控件自带，不依赖外部主题）：
/// <list type="bullet">
/// <item>放大 / 缩小 —— 作用于当前画布（以视口中心为锚点步进缩放）。</item>
/// <item>矩形 / 圆形 —— 点击即在图谱可视区中心新增一个标注图形（矩形/圆形），
/// 初始尺寸随 <see cref="CellSize"/> 等比缩放，可点选、拖拽、删除。</item>
/// <item>加载图谱 / 导出图谱 —— 触发 <see cref="LoadRequested"/> /
/// <see cref="ExportRequested"/> 路由事件，由宿主处理
/// （控件保持无依赖、可复用；导出格式由 <see cref="ExportFormats"/> 供下拉框绑定）。</item>
/// <item>删除 —— 删除当前选中的标注图形（无选中时禁用）。</item>
/// <item>标尺 —— 切换列/行刻度标尺（<see cref="ShowRuler"/>）的显示与隐藏。</item>
/// </list>
/// </summary>
public partial class WaferMapView : UserControl
{
    private const string AccentHex = "#2563EB";

    /// <summary>缩放上限：再大也难看清单 die，且会把栅格撑到极限，8 倍足够逐格核对。</summary>
    public const double MaxZoom = 8.0;

    /// <summary>工具栏按钮步进缩放倍数（每点一下放大/缩小）。</summary>
    private const double ZoomButtonStep = 1.4;

    private readonly Brush _accentBrush;
    private readonly ViewportZoom _zoom = new(minScale: 1.0, maxScale: MaxZoom);

    private DieVisual? _selectedDie;

    /// <summary>标注图形选中态的填充（半透明强调色）。</summary>
    private static readonly Brush SelectedAnnotationFillBrush = new SolidColorBrush(
        Color.FromArgb(0x40, 0x25, 0x63, 0xEB));

    /// <summary>标注图形默认态的填充（半透明青色，参照参考项目未选中 Cyan 语义）。</summary>
    private static readonly Brush DefaultAnnotationFillBrush = new SolidColorBrush(
        Color.FromArgb(0x28, 0x00, 0xBF, 0xBF));

    /// <summary>平移拖动起点（控件坐标，屏幕像素）；null 表示未在拖动。</summary>
    private Point? _panAnchor;

    /// <summary>当前选中的标注图形（矩形/圆形）；null 表示未选中。</summary>
    private Shape? _selectedAnnotation;

    /// <summary>正在拖拽的标注图形；null 表示未在拖拽。</summary>
    private Shape? _dragAnnotation;

    /// <summary>标注拖拽起点（MapCanvas 内容坐标）；null 表示未在拖拽。</summary>
    private Point? _annotationDragAnchor;

    /// <summary>标注拖拽起始位置（拖拽前图形的 Canvas.Left/Top），供增量移动复用。</summary>
    private Point _annotationDragOrigin;

    /// <summary>最近一次 Rebuild 计算出的网格几何，供标尺/标注换算复用。</summary>
    private GridMetrics _grid;

    /// <summary>
    /// die 图层位图边长上限（像素）：网格像素尺寸超过该值时按比例缩小绘制，
    /// 显示时由 Image 等比拉伸回画布尺寸（视觉不变，仅放大后略糊），防巨型网格内存爆炸。
    /// 4096² × 4B ≈ 67MB 是内存上界，典型图谱（数百格）远小于此。
    /// </summary>
    private const double MaxBitmapEdge = 4096.0;

    /// <summary>选中高亮框的 Tag 标记，与标注图形（AnnotationTag）区分。</summary>
    private const string SelectionOverlayTag = "SelectionOverlay";

    /// <summary>die 图层位图（整张网格一次性渲染，替代逐格 Shape）。</summary>
    private readonly Image _dieImage;

    /// <summary>动态 die 提示：悬停时按坐标反算 die 再更新内容，替代每格常驻 ToolTip。</summary>
    private readonly ToolTip _dieTip;

    /// <summary>选中 die 的高亮描边框（单个叠加元素，替代遍历全部子元素刷描边）。</summary>
    private readonly Rectangle _selectionOverlay;

    public WaferMapView()
    {
        InitializeComponent();
        _accentBrush = FrozenBrush(AccentHex);

        _dieImage = new Image { Cursor = Cursors.Hand, Stretch = Stretch.Fill };
        _dieTip = new ToolTip();
        ToolTipService.SetToolTip(_dieImage, _dieTip);
        _dieImage.ToolTipOpening += OnDieToolTipOpening;

        _selectionOverlay = new Rectangle
        {
            Stroke = _accentBrush,
            StrokeThickness = 2,
            IsHitTestVisible = false,
            Tag = SelectionOverlayTag,
            Visibility = Visibility.Collapsed,
        };

        MouseLeftButtonUp += OnMouseLeftButtonUp;
        MouseWheel += OnMouseWheel;
        PreviewMouseDown += OnPreviewMouseDown;
        MouseMove += OnMouseMove;
        PreviewMouseUp += OnPreviewMouseUp;
        LostMouseCapture += OnLostMouseCapture;
        MapViewbox.SizeChanged += OnViewboxSizeChanged;
    }

    /// <summary>标注图形种类：矩形或圆形。</summary>
    private enum AnnotationShape { Rectangle, Ellipse }

    /// <summary>标注图形的固定初始尺寸（相对单格的比例）：矩形宽 = 10 格，圆直径 = 10 格。</summary>
    private const double AnnotationSizeCells = 10.0;

    // ========== 依赖属性 ==========

    /// <summary>
    /// 基准格宽（设备无关像素）。X 方向直接用它，Y 方向按 die pitch 比例换算
    /// （见 <see cref="GridMetrics"/>），因此同一个值在 55×125 / 238×159 这类
    /// 长宽比悬殊的网格上也能得到一致的物理比例。
    /// </summary>
    public static readonly DependencyProperty CellSizeProperty = DependencyProperty.Register(
        nameof(CellSize), typeof(double), typeof(WaferMapView),
        new PropertyMetadata(16.0, OnRenderInputChanged));

    public static readonly DependencyProperty MapProperty = DependencyProperty.Register(
        nameof(Map), typeof(WaferMapVisual), typeof(WaferMapView),
        new PropertyMetadata(null, OnMapChanged));

    public static readonly DependencyProperty PaletteProperty = DependencyProperty.Register(
        nameof(Palette), typeof(BinColorPalette), typeof(WaferMapView),
        new PropertyMetadata(null, OnRenderInputChanged));

    public static readonly DependencyProperty ShowLegendProperty = DependencyProperty.Register(
        nameof(ShowLegend), typeof(bool), typeof(WaferMapView),
        new PropertyMetadata(true, OnShowLegendChanged));

    public static readonly DependencyProperty SelectedDieProperty = DependencyProperty.Register(
        nameof(SelectedDie), typeof(DieVisual), typeof(WaferMapView),
        new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedDieChanged));

    /// <summary>是否显示列/行刻度标尺。</summary>
    public static readonly DependencyProperty ShowRulerProperty = DependencyProperty.Register(
        nameof(ShowRuler), typeof(bool), typeof(WaferMapView),
        new PropertyMetadata(false, OnShowRulerChanged));

    /// <summary>导出格式下拉框的数据源（与 WaferMapExportFormats.DisplayNames 同源）。</summary>
    public static readonly DependencyProperty ExportFormatsProperty = DependencyProperty.Register(
        nameof(ExportFormats), typeof(IReadOnlyList<string>), typeof(WaferMapView),
        new PropertyMetadata(Array.Empty<string>(), OnExportFormatsChanged));

    /// <summary>当前所选导出格式索引（下拉框双向）。</summary>
    public static readonly DependencyProperty SelectedExportFormatIndexProperty = DependencyProperty.Register(
        nameof(SelectedExportFormatIndex), typeof(int), typeof(WaferMapView),
        new FrameworkPropertyMetadata(0,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedExportFormatIndexChanged));

    /// <summary>翻转类型下拉框的数据源（6 个中文选项，索引与 MapFlipType 枚举一一对应）。</summary>
    public static readonly DependencyProperty FlipTypesProperty = DependencyProperty.Register(
        nameof(FlipTypes), typeof(IReadOnlyList<string>), typeof(WaferMapView),
        new PropertyMetadata(Array.Empty<string>(), OnFlipTypesChanged));

    /// <summary>当前所选翻转类型索引（下拉框双向）。</summary>
    public static readonly DependencyProperty SelectedFlipTypeIndexProperty = DependencyProperty.Register(
        nameof(SelectedFlipTypeIndex), typeof(int), typeof(WaferMapView),
        new FrameworkPropertyMetadata(0,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedFlipTypeIndexChanged));

    public double CellSize
    {
        get => (double)GetValue(CellSizeProperty);
        set => SetValue(CellSizeProperty, value);
    }

    /// <summary>要渲染的晶圆图（完整网格，含 Null 空位）。</summary>
    public WaferMapVisual? Map
    {
        get => (WaferMapVisual?)GetValue(MapProperty);
        set => SetValue(MapProperty, value);
    }

    /// <summary>配色；null 时用默认调色板。</summary>
    public BinColorPalette? Palette
    {
        get => (BinColorPalette?)GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    public bool ShowLegend
    {
        get => (bool)GetValue(ShowLegendProperty);
        set => SetValue(ShowLegendProperty, value);
    }

    /// <summary>当前点选的 die；点击空白处清除。双向绑定到宿主视图模型。</summary>
    public DieVisual? SelectedDie
    {
        get => (DieVisual?)GetValue(SelectedDieProperty);
        set => SetValue(SelectedDieProperty, value);
    }

    /// <summary>是否显示列/行刻度标尺（工具栏「标尺」按钮切换）。</summary>
    public bool ShowRuler
    {
        get => (bool)GetValue(ShowRulerProperty);
        set => SetValue(ShowRulerProperty, value);
    }

    /// <summary>导出格式下拉框数据源。</summary>
    public IReadOnlyList<string> ExportFormats
    {
        get => (IReadOnlyList<string>)GetValue(ExportFormatsProperty);
        set => SetValue(ExportFormatsProperty, value);
    }

    /// <summary>当前所选导出格式索引（与宿主视图模型双向同步）。</summary>
    public int SelectedExportFormatIndex
    {
        get => (int)GetValue(SelectedExportFormatIndexProperty);
        set => SetValue(SelectedExportFormatIndexProperty, value);
    }

    /// <summary>翻转类型下拉框数据源。</summary>
    public IReadOnlyList<string> FlipTypes
    {
        get => (IReadOnlyList<string>)GetValue(FlipTypesProperty);
        set => SetValue(FlipTypesProperty, value);
    }

    /// <summary>当前所选翻转类型索引（与宿主视图模型双向同步）。</summary>
    public int SelectedFlipTypeIndex
    {
        get => (int)GetValue(SelectedFlipTypeIndexProperty);
        set => SetValue(SelectedFlipTypeIndexProperty, value);
    }

    /// <summary>当前缩放倍数（1.0 = 适应视口）。</summary>
    public double Zoom => _zoom.Scale;

    private bool HasMap => Map is { Dies.Count: > 0 };

    // ========== 路由事件（宿主级能力，控件只触发、不实现） ==========

    /// <summary>请求加载图谱：由宿主弹出文件对话框并加载。</summary>
    public static readonly RoutedEvent LoadRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(LoadRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(WaferMapView));

    /// <summary>请求导出图谱：由宿主按 <see cref="SelectedExportFormatIndex"/> 导出当前图谱。</summary>
    public static readonly RoutedEvent ExportRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(ExportRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(WaferMapView));

    /// <summary>
    /// 请求翻转当前图谱：由宿主按 <see cref="SelectedFlipTypeIndex"/> 调用 MapFlipTransformer 翻转，
    /// 并把新视觉模型写回 <see cref="Map"/>。
    /// </summary>
    public static readonly RoutedEvent FlipRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(FlipRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(WaferMapView));

    public event RoutedEventHandler LoadRequested
    {
        add => AddHandler(LoadRequestedEvent, value);
        remove => RemoveHandler(LoadRequestedEvent, value);
    }

    public event RoutedEventHandler ExportRequested
    {
        add => AddHandler(ExportRequestedEvent, value);
        remove => RemoveHandler(ExportRequestedEvent, value);
    }

    public event RoutedEventHandler FlipRequested
    {
        add => AddHandler(FlipRequestedEvent, value);
        remove => RemoveHandler(FlipRequestedEvent, value);
    }

    // ========== DP 回调 ==========

    private static void OnMapChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (WaferMapView)d;
        // 换一份数据就回到适应视口：上一份的缩放/平移对新的网格没有意义
        view.ResetZoom();
        view.ClearAnnotations();
        view.Rebuild();
    }

    private static void OnRenderInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((WaferMapView)d).Rebuild();

    private static void OnShowLegendChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((WaferMapView)d).UpdateLegendVisibility();

    private static void OnShowRulerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (WaferMapView)d;
        view.UpdateRulerVisibility();
        // 标尺 DP 变化（外部绑定或按钮点击）同步按钮选中态，避免二者漂移
        if (view.RulerToolButton.IsChecked != view.ShowRuler)
        {
            view.RulerToolButton.IsChecked = view.ShowRuler;
        }
    }

    private static void OnExportFormatsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((WaferMapView)d).PopulateFormatCombo();

    private static void OnSelectedExportFormatIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (WaferMapView)d;
        // 下拉框 SelectionChanged 与 DP 变化双向同步，避免循环触发
        if (view.FormatCombo is { } combo && combo.SelectedIndex != view.SelectedExportFormatIndex)
        {
            combo.SelectedIndex = view.SelectedExportFormatIndex;
        }
    }

    private static void OnFlipTypesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((WaferMapView)d).PopulateFlipCombo();

    private static void OnSelectedFlipTypeIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (WaferMapView)d;
        // 下拉框 SelectionChanged 与 DP 变化双向同步，避免循环触发
        if (view.FlipCombo is { } combo && combo.SelectedIndex != view.SelectedFlipTypeIndex)
        {
            combo.SelectedIndex = view.SelectedFlipTypeIndex;
        }
    }

    private static void OnSelectedDieChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((WaferMapView)d).HighlightSelected((DieVisual?)e.NewValue);

    private BinColorPalette EffectivePalette => Palette ?? BinColorPalette.FromMap(
        Map ?? new WaferMapVisual
        {
            Format = WaferMap.Import.Abstractions.WaferMapFormat.Unknown,
            SourcePath = string.Empty,
            Columns = 1,
            Rows = 1,
            Dies = [],
            CategoryCounts = new Dictionary<DieCategory, int>(),
        });

    /// <summary>重建画布与图例。地图、配色、格距任一变化都会触发。</summary>
    private void Rebuild()
    {
        // 标注图形与 die 同驻 MapCanvas：重建前先摘除，重建 die 后按原样恢复，
        // 避免 CellSize / Palette 变化（会触发 Rebuild）误清标注
        var annotations = MapCanvas.Children.OfType<Shape>()
            .Where(s => s.Tag is string tag && tag == AnnotationTag)
            .ToList();

        MapCanvas.Children.Clear();
        _selectedDie = null;

        var map = Map;
        if (map is null || map.Dies.Count == 0)
        {
            MapCanvas.Width = 0;
            MapCanvas.Height = 0;
            LegendHost.Visibility = Visibility.Collapsed;
            RebuildRulers(0, 0, 0, 0);
            return;
        }

        // 两轴共用同一套换算：格宽/格高之比 = die 步距之比，晶圆轮廓才不会被压成椭圆
        _grid = GridMetrics.Compute(map.Columns, map.Rows, map.StepSizeX, map.StepSizeY, CellSize);

        MapCanvas.Width = _grid.Width;
        MapCanvas.Height = _grid.Height;
        MapCanvas.ClipToBounds = true;

        var cellW = _grid.CellWidth;
        var cellH = _grid.CellHeight;

        // die 图层：整张网格一次性画进冻结位图，单个 Image 呈现。
        // 大图谱（数万格）不再逐格创建 Rectangle——那是界面加载无响应的根源之一。
        var palette = EffectivePalette;
        MapCanvas.Children.Add(_dieImage);
        RenderDieLayer(map, palette, _grid);

        MarkReferenceDie(map, cellW, cellH);

        // 选中高亮框叠在 die 位图之上；Rebuild 已清空选中态，先隐藏，末尾统一恢复
        _selectionOverlay.Visibility = Visibility.Collapsed;
        MapCanvas.Children.Add(_selectionOverlay);

        RebuildLegend(map, palette);
        UpdateLegendVisibility();
        RebuildRulers(map.Columns, map.Rows, cellW, cellH);

        // 恢复标注图形（叠加在 die 之上，保持原有位置尺寸与选中态）
        foreach (var annotation in annotations)
        {
            MapCanvas.Children.Add(annotation);
        }
        if (_selectedAnnotation is not null && !annotations.Contains(_selectedAnnotation))
        {
            // 选中项被外部清掉（如换 map）时，同步取消选中态
            SelectAnnotation(null);
        }

        if (SelectedDie is not null)
        {
            _selectedDie = SelectedDie;
            HighlightSelected(SelectedDie);
        }
    }

    /// <summary>
    /// 整张网格一次性渲染进一张冻结位图（RenderTargetBitmap），由 <see cref="_dieImage"/> 呈现。
    ///
    /// 视觉保真：落格公式（格位 × 格宽/高 + 对称内缩缝隙）、圆角、Null 空位浅灰、
    /// bin 配色（<see cref="BinColorPalette.ColorOf"/>，缓存去重）与旧版逐格 Rectangle 完全一致。
    ///
    /// 性能：数万格只有一次 DrawingContext 绘制 + 一次位图栅格化（数十毫秒级），
    /// 之后画布上只有 1 个 Image 元素；位图 Freeze 后不再参与布局/命中测试开销。
    /// 网格像素尺寸超过 <see cref="MaxBitmapEdge"/> 时等比缩小位图，Image 拉伸回画布尺寸。
    /// </summary>
    private void RenderDieLayer(WaferMapVisual map, BinColorPalette palette, GridMetrics grid)
    {
        var cellW = grid.CellWidth;
        var cellH = grid.CellHeight;

        // die 间留缝隙便于区分相邻同色格（缝隙对称内缩）；极端窄格下不出现 0/负宽度
        var gapX = Math.Min(1.0, cellW * 0.25);
        var gapY = Math.Min(1.0, cellH * 0.25);
        var rectW = Math.Max(cellW - gapX, 0.1);
        var rectH = Math.Max(cellH - gapY, 0.1);
        var radius = Math.Min(1.5, Math.Min(rectW, rectH) / 3);

        // 巨型网格防内存爆炸：位图边长封顶，超出按比例缩小，显示时由 Image 等比拉伸
        var scale = Math.Min(1.0, MaxBitmapEdge / Math.Max(grid.Width, grid.Height));
        var pixelW = Math.Max(1, (int)Math.Ceiling(grid.Width * scale));
        var pixelH = Math.Max(1, (int)Math.Ceiling(grid.Height * scale));

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (scale < 1.0)
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
            }

            var nullBrush = FrozenBrush(BinColorPalette.CategoryColor(DieCategory.Null).ToHex());
            var brushCache = new Dictionary<string, SolidColorBrush>(StringComparer.Ordinal);

            foreach (var die in map.Dies)
            {
                SolidColorBrush brush;
                if (die.Category == DieCategory.Null)
                {
                    brush = nullBrush;
                }
                else
                {
                    var hex = palette.ColorOf(die).ToHex();
                    if (!brushCache.TryGetValue(hex, out var cached))
                    {
                        cached = FrozenBrush(hex);
                        brushCache[hex] = cached;
                    }

                    brush = cached;
                }

                dc.DrawRoundedRectangle(
                    brush, null,
                    new Rect(die.Col * cellW + gapX / 2, die.Row * cellH + gapY / 2, rectW, rectH),
                    radius, radius);
            }

            if (scale < 1.0)
            {
                dc.Pop();
            }
        }

        var bitmap = new RenderTargetBitmap(pixelW, pixelH, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze(); // 一次性静态图层：冻结后布局/渲染/命中测试零参与，可安全共享

        _dieImage.Source = bitmap;
        _dieImage.Width = grid.Width;
        _dieImage.Height = grid.Height;
    }

    private void MarkReferenceDie(WaferMapVisual map, double cellW, double cellH)
    {
        if (map.ReferenceDie is not { } reference)
        {
            return;
        }

        var rect = new Rectangle
        {
            Width = cellW,
            Height = cellH,
            Fill = Brushes.Transparent,
            Stroke = _accentBrush,
            StrokeThickness = 2,
            StrokeDashArray = [2, 2],
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(rect, reference.Col * cellW);
        Canvas.SetTop(rect, reference.Row * cellH);
        MapCanvas.Children.Add(rect);
    }

    private void RebuildLegend(WaferMapVisual map, BinColorPalette palette)
    {
        var entries = palette.BuildLegend(map)
            .Select(e => new LegendItemView(e, FrozenBrush(e.Color.ToHex())))
            .ToList();
        LegendItems.ItemsSource = entries;
    }

    private void UpdateLegendVisibility() =>
        LegendHost.Visibility = ShowLegend && Map is not null && Map.Dies.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void UpdateRulerVisibility() =>
        RulerHost.Visibility = ShowRuler && HasMap
            ? Visibility.Visible
            : Visibility.Collapsed;

    // ========== 标尺渲染 ==========

    /// <summary>重建列/行刻度标尺（内容坐标，随 MapViewbox 一起缩放平移）。</summary>
    private void RebuildRulers(int columns, int rows, double cellW, double cellH)
    {
        ColumnRuler.Children.Clear();
        RowRuler.Children.Clear();

        if (columns <= 0 || rows <= 0 || cellW <= 0 || cellH <= 0)
        {
            UpdateRulerVisibility();
            return;
        }

        var rulerBrush = FrozenBrush("#64748B");
        var textBrush = FrozenBrush("#64748B");
        const double tick = 4;

        // 列标尺：沿顶部，每个格子一条竖刻度 + 列号
        for (var col = 0; col <= columns; col++)
        {
            var x = col * cellW;
            var line = new Line
            {
                X1 = x, Y1 = 0, X2 = x, Y2 = tick,
                Stroke = rulerBrush, StrokeThickness = 1, IsHitTestVisible = false,
            };
            ColumnRuler.Children.Add(line);

            if (col < columns)
            {
                var label = new TextBlock
                {
                    Text = col.ToString(),
                    FontSize = 9,
                    Foreground = textBrush,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(label, x + cellW / 2 - 4);
                Canvas.SetTop(label, tick + 1);
                ColumnRuler.Children.Add(label);
            }
        }

        // 行标尺：沿左侧，每个格子一条横刻度 + 行号
        for (var row = 0; row <= rows; row++)
        {
            var y = row * cellH;
            var line = new Line
            {
                X1 = 0, Y1 = y, X2 = tick, Y2 = y,
                Stroke = rulerBrush, StrokeThickness = 1, IsHitTestVisible = false,
            };
            RowRuler.Children.Add(line);

            if (row < rows)
            {
                var label = new TextBlock
                {
                    Text = row.ToString(),
                    FontSize = 9,
                    Foreground = textBrush,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(label, tick + 2);
                Canvas.SetTop(label, y + cellH / 2 - 6);
                RowRuler.Children.Add(label);
            }
        }

        UpdateRulerVisibility();
    }

    // ========== 工具栏：缩放 ==========

    private void OnZoomInClicked(object sender, RoutedEventArgs e) => StepZoom(ZoomButtonStep);

    private void OnZoomOutClicked(object sender, RoutedEventArgs e) => StepZoom(1.0 / ZoomButtonStep);

    /// <summary>以视口中心为锚点步进缩放（按钮缩放不依赖鼠标位置）。</summary>
    private void StepZoom(double factor)
    {
        if (!HasMap)
        {
            return;
        }

        // 视口尺寸未就绪（布局尚未完成 / 窗口被最小化到 0）时不做缩放，
        // 否则会以 0 为锚点、0 为视口尺寸去计算偏移，产生错误变换。
        var viewportW = MapViewbox.ActualWidth;
        var viewportH = MapViewbox.ActualHeight;
        if (viewportW <= 0 || viewportH <= 0)
        {
            return;
        }

        var cx = viewportW / 2;
        var cy = viewportH / 2;
        if (_zoom.ZoomTo(_zoom.Scale * factor, cx, cy, viewportW, viewportH))
        {
            ApplyZoom();
        }
    }

    // ========== 工具栏：标注新增（矩形/圆形） ==========

    private void OnAddRectClicked(object sender, RoutedEventArgs e) =>
        AddAnnotation(AnnotationShape.Rectangle);

    private void OnAddEllipseClicked(object sender, RoutedEventArgs e) =>
        AddAnnotation(AnnotationShape.Ellipse);

    /// <summary>在图谱可视区中心新增一个标注图形，并立即选中。</summary>
    private void AddAnnotation(AnnotationShape shape)
    {
        if (!HasMap)
        {
            return;
        }

        var graphic = CreateAnnotationShape(shape);
        // 初始尺寸：宽 = 10 格（圆形用直径），随 CellSize 等比缩放，与参考项目「固定尺寸」语义一致
        var size = Math.Max(AnnotationSizeCells * _grid.CellWidth, 1.0);

        // 初始位置：图谱内容区中心（整体可视区域中心，非网格中心），保证新图形落在可见范围内
        var left = (MapCanvas.Width - size) / 2;
        var top = (MapCanvas.Height - size) / 2;

        Canvas.SetLeft(graphic, left);
        Canvas.SetTop(graphic, top);
        graphic.Width = size;
        graphic.Height = size;
        // 标注图形始终盖在 die 之上（die 选中时 ZIndex=10）
        Panel.SetZIndex(graphic, 20);

        MapCanvas.Children.Add(graphic);
        SelectAnnotation(graphic);
    }

    /// <summary>选中指定标注图形，并同步删除按钮可用态。</summary>
    private void SelectAnnotation(Shape? annotation)
    {
        _selectedAnnotation = annotation;
        DeleteAnnotationButton.IsEnabled = annotation is not null;
        RefreshAnnotationVisuals();
    }

    /// <summary>刷新标注图形的描边样式：选中项加粗高亮，其余恢复默认半透明样式。</summary>
    private void RefreshAnnotationVisuals()
    {
        foreach (var child in MapCanvas.Children.OfType<Shape>().Where(IsAnnotation))
        {
            var selected = ReferenceEquals(child, _selectedAnnotation);
            child.StrokeThickness = selected ? 2.5 : 1.5;
            child.Fill = selected
                ? SelectedAnnotationFillBrush
                : DefaultAnnotationFillBrush;
        }
    }

    /// <summary>清除所有已绘制的标注图形。</summary>
    private void ClearAnnotations()
    {
        // 仅清除标注图形，保留 die（Rebuild 负责 die 重建）
        foreach (var child in MapCanvas.Children.OfType<Shape>().Where(IsAnnotation).ToList())
        {
            MapCanvas.Children.Remove(child);
        }
        SelectAnnotation(null);
    }

    /// <summary>
    /// 创建标注图形（矩形/圆形）。描边青色、虚线，填充半透明；可命中、可选中、可拖拽。
    /// 参照参考项目 XGraphicsCanvas：默认青色描边，选中切换强调色。
    /// </summary>
    private static Shape CreateAnnotationShape(AnnotationShape shape) => shape switch
    {
        AnnotationShape.Rectangle => new Rectangle
        {
            Stroke = FrozenBrush("#00BFBF"),
            StrokeThickness = 1.5,
            StrokeDashArray = [4, 2],
            Fill = DefaultAnnotationFillBrush,
            Cursor = Cursors.Hand,
            Tag = AnnotationTag,
        },
        AnnotationShape.Ellipse => new Ellipse
        {
            Stroke = FrozenBrush("#00BFBF"),
            StrokeThickness = 1.5,
            StrokeDashArray = [4, 2],
            Fill = DefaultAnnotationFillBrush,
            Cursor = Cursors.Hand,
            Tag = AnnotationTag,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    /// <summary>标注图形的 Tag 标记，用于区分 die 与标注图形（后者可选中/拖拽/删除）。</summary>
    private const string AnnotationTag = "Annotation";

    /// <summary>判断一个 Shape 是否为标注图形（而非 die 矩形 / 参考 die 标记）。</summary>
    private static bool IsAnnotation(Shape shape) => shape.Tag is string tag && tag == AnnotationTag;

    // ========== 工具栏：加载 / 格式 / 导出 / 删除 / 标尺 ==========

    private void OnLoadClicked(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(LoadRequestedEvent));

    private void OnExportClicked(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(ExportRequestedEvent));

    private void OnDeleteClicked(object sender, RoutedEventArgs e)
    {
        // 删除当前选中的标注图形；无选中时按钮本就禁用，这里再做防御
        if (_selectedAnnotation is null)
        {
            return;
        }

        MapCanvas.Children.Remove(_selectedAnnotation);
        SelectAnnotation(null);
    }

    private void OnRulerClicked(object sender, RoutedEventArgs e)
    {
        // ToggleButton 的 IsChecked 已自动翻转，据此设置标尺显示状态
        ShowRuler = RulerToolButton.IsChecked == true;
    }

    private void OnFormatSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FormatCombo.SelectedIndex >= 0)
        {
            SelectedExportFormatIndex = FormatCombo.SelectedIndex;
        }
    }

    private void PopulateFormatCombo()
    {
        FormatCombo.ItemsSource = ExportFormats;
        FormatCombo.SelectedIndex = ExportFormats.Count > 0
            ? Math.Clamp(SelectedExportFormatIndex, 0, ExportFormats.Count - 1)
            : -1;
    }

    // ========== 工具栏：翻转 ==========

    /// <summary>「翻转」按钮：触发 FlipRequested，由宿主按所选类型调用 MapFlipTransformer 翻转整图。</summary>
    private void OnFlipClicked(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(FlipRequestedEvent));

    private void OnFlipSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FlipCombo.SelectedIndex >= 0)
        {
            SelectedFlipTypeIndex = FlipCombo.SelectedIndex;
        }
    }

    private void PopulateFlipCombo()
    {
        FlipCombo.ItemsSource = FlipTypes;
        FlipCombo.SelectedIndex = FlipTypes.Count > 0
            ? Math.Clamp(SelectedFlipTypeIndex, 0, FlipTypes.Count - 1)
            : -1;
    }

    // ========== 缩放与平移 ==========

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0 || !HasMap)
        {
            return;
        }

        // 注意：GetPosition(MapViewbox) 返回的是未变换的「内容坐标」，
        // 正是 ViewportZoom 需要的锚点（缩放后该点仍停在鼠标下）
        var anchor = e.GetPosition(MapViewbox);
        if (_zoom.ZoomByWheel(e.Delta, anchor.X, anchor.Y,
                MapViewbox.ActualWidth, MapViewbox.ActualHeight))
        {
            ApplyZoom();
            e.Handled = true;
        }
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 左键命中标注图形 → 选中并进入拖拽（整体移动），不点选 die
        if (e.ChangedButton == MouseButton.Left && HasMap &&
            e.OriginalSource is Shape { Tag: string tag } && tag == AnnotationTag)
        {
            BeginAnnotationDrag(e);
            return;
        }

        // 左键点空白处（非标注图形、非 die 位图图层）→ 取消标注选中
        if (e.ChangedButton == MouseButton.Left && HasMap &&
            e.OriginalSource is not Shape && !ReferenceEquals(e.OriginalSource, _dieImage))
        {
            SelectAnnotation(null);
        }

        if (_panAnchor is not null || !_zoom.IsZoomed || !HasMap)
        {
            return;
        }

        // 左键留给 die 点选，这里只接管中键/右键，避免改变既有选中交互
        if (e.ChangedButton is not (MouseButton.Middle or MouseButton.Right))
        {
            return;
        }

        _panAnchor = e.GetPosition(this);
        Mouse.OverrideCursor = Cursors.SizeAll;
        _ = CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragAnnotation is not null && _annotationDragAnchor is not null)
        {
            ContinueAnnotationDrag(e);
            return;
        }

        if (_panAnchor is not { } anchor)
        {
            return;
        }

        var current = e.GetPosition(this);
        // 增量本身是屏幕像素，直接交给 ViewportZoom 做边界钳制
        if (_zoom.PanBy(current.X - anchor.X, current.Y - anchor.Y,
                MapViewbox.ActualWidth, MapViewbox.ActualHeight))
        {
            ApplyZoom();
        }

        _panAnchor = current;
    }

    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragAnnotation is not null && _annotationDragAnchor is not null)
        {
            EndAnnotationDrag();
            e.Handled = true;
            return;
        }

        if (_panAnchor is null)
        {
            return;
        }

        if (e.ChangedButton is not (MouseButton.Middle or MouseButton.Right))
        {
            return;
        }

        EndPan();
        e.Handled = true;
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragAnnotation is not null)
        {
            EndAnnotationDrag();
        }
        EndPan();
    }

    private void EndPan()
    {
        if (_panAnchor is null)
        {
            return;
        }

        _panAnchor = null;
        Mouse.OverrideCursor = null;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    // ========== 标注图形：点选 / 拖拽 ==========

    /// <summary>开始拖拽标注图形：选中它，记录起点与图形原始位置，捕获鼠标。</summary>
    private void BeginAnnotationDrag(MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not Shape shape)
        {
            return;
        }

        SelectAnnotation(shape);

        _dragAnnotation = shape;
        _annotationDragAnchor = e.GetPosition(MapCanvas);
        _annotationDragOrigin = new Point(Canvas.GetLeft(shape), Canvas.GetTop(shape));
        _ = CaptureMouse();
        e.Handled = true;
    }

    /// <summary>拖拽标注图形：按内容坐标增量整体平移，并钳制在图谱可视区内。</summary>
    private void ContinueAnnotationDrag(MouseEventArgs e)
    {
        if (_dragAnnotation is not { } shape || _annotationDragAnchor is not { } anchor)
        {
            return;
        }

        var current = e.GetPosition(MapCanvas);
        var dx = current.X - anchor.X;
        var dy = current.Y - anchor.Y;

        var left = _annotationDragOrigin.X + dx;
        var top = _annotationDragOrigin.Y + dy;

        // 钳制：不拖出图谱可视区（图形左上角不越过 0，右下角不越过图谱边界）
        var maxLeft = Math.Max(0, MapCanvas.Width - shape.Width);
        var maxTop = Math.Max(0, MapCanvas.Height - shape.Height);
        left = Math.Clamp(left, 0, maxLeft);
        top = Math.Clamp(top, 0, maxTop);

        Canvas.SetLeft(shape, left);
        Canvas.SetTop(shape, top);
    }

    /// <summary>结束标注图形拖拽。</summary>
    private void EndAnnotationDrag()
    {
        _dragAnnotation = null;
        _annotationDragAnchor = null;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    private void OnViewboxSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 窗口变大/变小后原来的平移量可能露出空白边，重新钳制一次
        if (_zoom.Clamp(MapViewbox.ActualWidth, MapViewbox.ActualHeight))
        {
            ApplyZoom();
        }
    }

    private void ApplyZoom()
    {
        ZoomScaleTransform.ScaleX = _zoom.Scale;
        ZoomScaleTransform.ScaleY = _zoom.Scale;
        ZoomPanTransform.X = _zoom.OffsetX;
        ZoomPanTransform.Y = _zoom.OffsetY;
    }

    private void ResetZoom()
    {
        if (_zoom.Reset())
        {
            ApplyZoom();
        }
    }

    // ========== 点选 ==========

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // 标注图形（Tag 为 AnnotationTag 字符串）与 die 互斥：
        // 标注的选中/拖拽已在 Preview 阶段接管，这里只处理 die 点选，且只认位图图层
        if (e.OriginalSource is Shape { Tag: string tag } && tag == AnnotationTag)
        {
            return;
        }

        if (!ReferenceEquals(e.OriginalSource, _dieImage))
        {
            return;
        }

        // 位图图层不再是逐格 Shape，die 由鼠标坐标反算；同一格再次点击 = 取消选中
        var die = DieAt(e);
        if (die is null)
        {
            return;
        }

        // 写入 DP 会触发 HighlightSelected
        SelectedDie = _selectedDie == die ? null : die;
    }

    private void HighlightSelected(DieVisual? die)
    {
        _selectedDie = die;

        // 高亮 = 移动单个叠加描边框到目标格位（不再遍历全部子元素刷描边）
        if (die is null || Map is not { } map || _grid.CellWidth <= 0 || _grid.CellHeight <= 0 ||
            die.Col < 0 || die.Col >= map.Columns || die.Row < 0 || die.Row >= map.Rows)
        {
            _selectionOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        _selectionOverlay.Width = _grid.CellWidth;
        _selectionOverlay.Height = _grid.CellHeight;
        Canvas.SetLeft(_selectionOverlay, die.Col * _grid.CellWidth);
        Canvas.SetTop(_selectionOverlay, die.Row * _grid.CellHeight);
        _selectionOverlay.Visibility = Visibility.Visible;
    }

    private static string BuildTooltip(DieVisual die) =>
        die.Category == DieCategory.Null
            ? $"空位 (C{die.Col}, R{die.Row})"
            : $"C{die.Col}, R{die.Row}  |  Bin {die.BinCode}  |  {die.Category}"
              + (string.IsNullOrEmpty(die.Description) ? string.Empty : $"  |  {die.Description}");

    // ========== die 命中（位图图层的坐标反算） ==========

    /// <summary>按鼠标事件位置反算 die：位图图层不再是逐格 Shape，点选与提示都走坐标换算。</summary>
    private DieVisual? DieAt(MouseEventArgs e)
    {
        if (Map is not { } map)
        {
            return null;
        }

        return DieAtPoint(e.GetPosition(MapCanvas), map);
    }

    /// <summary>
    /// 画布坐标 → die：列 = X / 格宽、行 = Y / 格高（与位图渲染的落格公式一致）。
    /// 越界返回 null；格位行列取上限钳制，避免浮点误差把最右/最下格丢掉。
    /// </summary>
    private DieVisual? DieAtPoint(Point point, WaferMapVisual map)
    {
        if (point.X < 0 || point.Y < 0 ||
            point.X >= MapCanvas.Width || point.Y >= MapCanvas.Height ||
            _grid.CellWidth <= 0 || _grid.CellHeight <= 0)
        {
            return null;
        }

        var col = Math.Min((int)(point.X / _grid.CellWidth), map.Columns - 1);
        var row = Math.Min((int)(point.Y / _grid.CellHeight), map.Rows - 1);
        if (col < 0 || row < 0)
        {
            return null;
        }

        return map.Dies[row * map.Columns + col];
    }

    /// <summary>悬停提示动态生成：Tooltip 打开瞬间按当前鼠标位置反算 die，替代每格常驻字符串。</summary>
    private void OnDieToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (Map is not { } map)
        {
            _dieTip.Content = null;
            return;
        }

        var die = DieAtPoint(Mouse.GetPosition(MapCanvas), map);
        _dieTip.Content = die is null ? null : BuildTooltip(die);
    }

    private static SolidColorBrush FrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
