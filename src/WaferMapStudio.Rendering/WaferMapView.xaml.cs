using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
/// 交互：滚轮缩放（以鼠标位置为锚点，1.0 = 适应视口，上限见 <see cref="MaxZoom"/>）、
/// 放大后中键/右键拖动平移、左键点选 die。几何计算在
/// <see cref="ViewportZoom"/>（Core，可单测），本类只负责把结果写进变换。
///
/// 工具栏（控件自带，不依赖外部主题）：
/// <list type="bullet">
/// <item>放大 / 缩小 —— 作用于当前画布（以视口中心为锚点步进缩放）。</item>
/// <item>矩形 / 圆形 —— 切换标注绘制模式，在图上拖拽绘制半透明描边标注图形。</item>
/// <item>加载图谱 / 导出图谱 / 删除 —— 触发 <see cref="LoadRequested"/> /
/// <see cref="ExportRequested"/> / <see cref="DeleteRequested"/> 路由事件，由宿主处理
/// （控件保持无依赖、可复用；导出格式由 <see cref="ExportFormats"/> 供下拉框绑定）。</item>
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

    /// <summary>平移拖动起点（控件坐标，屏幕像素）；null 表示未在拖动。</summary>
    private Point? _panAnchor;

    /// <summary>当前标注绘制模式；null 表示不在绘制模式。</summary>
    private AnnotationShape? _activeShape;

    /// <summary>标注拖拽起点（MapCanvas 内容坐标）；null 表示未在拖拽。</summary>
    private Point? _annotationAnchor;

    /// <summary>拖拽中的标注预览图形（未松手前实时跟随）。</summary>
    private Shape? _annotationPreview;

    /// <summary>最近一次 Rebuild 计算出的网格几何，供标尺/标注换算复用。</summary>
    private GridMetrics _grid;

    public WaferMapView()
    {
        InitializeComponent();
        _accentBrush = FrozenBrush(AccentHex);

        MouseLeftButtonUp += OnMouseLeftButtonUp;
        MouseWheel += OnMouseWheel;
        PreviewMouseDown += OnPreviewMouseDown;
        MouseMove += OnMouseMove;
        PreviewMouseUp += OnPreviewMouseUp;
        LostMouseCapture += OnLostMouseCapture;
        MapViewbox.SizeChanged += OnViewboxSizeChanged;
    }

    /// <summary>标注绘制模式：矩形或圆形，null 表示不绘制。</summary>
    private enum AnnotationShape { Rectangle, Ellipse }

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

    /// <summary>请求删除当前图谱：由宿主移除当前图谱。</summary>
    public static readonly RoutedEvent DeleteRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(DeleteRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(WaferMapView));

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

    public event RoutedEventHandler DeleteRequested
    {
        add => AddHandler(DeleteRequestedEvent, value);
        remove => RemoveHandler(DeleteRequestedEvent, value);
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
        // die 间留缝隙便于区分相邻同色格（缝隙对称内缩）；极端窄格下不出现 0/负宽度
        var gapX = Math.Min(1.0, cellW * 0.25);
        var gapY = Math.Min(1.0, cellH * 0.25);
        var rectW = Math.Max(cellW - gapX, 0.1);
        var rectH = Math.Max(cellH - gapY, 0.1);
        var radius = Math.Min(1.5, Math.Min(rectW, rectH) / 3);

        var palette = EffectivePalette;
        var nullBrush = FrozenBrush(BinColorPalette.CategoryColor(DieCategory.Null).ToHex());

        foreach (var die in map.Dies)
        {
            var rect = new Rectangle
            {
                Width = rectW,
                Height = rectH,
                RadiusX = radius,
                RadiusY = radius,
                Fill = die.Category == DieCategory.Null
                    ? nullBrush
                    : FrozenBrush(palette.ColorOf(die).ToHex()),
                StrokeThickness = 0,
                Tag = die,
                Cursor = Cursors.Hand,
                ToolTip = BuildTooltip(die),
            };

            Canvas.SetLeft(rect, die.Col * cellW + gapX / 2);
            Canvas.SetTop(rect, die.Row * cellH + gapY / 2);
            MapCanvas.Children.Add(rect);
        }

        MarkReferenceDie(map, cellW, cellH);
        RebuildLegend(map, palette);
        UpdateLegendVisibility();
        RebuildRulers(map.Columns, map.Rows, cellW, cellH);

        if (SelectedDie is not null)
        {
            _selectedDie = SelectedDie;
            HighlightSelected(SelectedDie);
        }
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

    // ========== 工具栏：标注绘制（矩形/圆形） ==========

    private void OnRectToolClicked(object sender, RoutedEventArgs e)
    {
        // ToggleButton 的 IsChecked 已由点击自动翻转，据此决定进入/退出矩形绘制模式
        _activeShape = RectToolButton.IsChecked == true ? AnnotationShape.Rectangle : null;
        SyncShapeButtons();
    }

    private void OnEllipseToolClicked(object sender, RoutedEventArgs e)
    {
        _activeShape = EllipseToolButton.IsChecked == true ? AnnotationShape.Ellipse : null;
        SyncShapeButtons();
    }

    /// <summary>同步矩形/圆形按钮的选中态（保证互斥：只能有一个绘制模式处于激活）。</summary>
    private void SyncShapeButtons()
    {
        RectToolButton.IsChecked = _activeShape == AnnotationShape.Rectangle;
        EllipseToolButton.IsChecked = _activeShape == AnnotationShape.Ellipse;
    }

    /// <summary>清除所有已绘制的标注图形。</summary>
    private void ClearAnnotations()
    {
        AnnotationLayer.Children.Clear();
        _annotationPreview = null;
    }

    private void OnAnnotationMouseDown(MouseButtonEventArgs e)
    {
        if (_activeShape is null || !HasMap)
        {
            return;
        }

        _annotationAnchor = e.GetPosition(MapCanvas);
        _annotationPreview = null;
        _ = CaptureMouse();
        e.Handled = true;
    }

    private void OnAnnotationMouseMove(MouseEventArgs e)
    {
        if (_activeShape is null || _annotationAnchor is not { } anchor || !HasMap)
        {
            return;
        }

        var current = e.GetPosition(MapCanvas);
        var left = Math.Min(anchor.X, current.X);
        var top = Math.Min(anchor.Y, current.Y);
        var width = Math.Abs(current.X - anchor.X);
        var height = Math.Abs(current.Y - anchor.Y);

        // 实时更新预览图形：复用同一个 Shape，避免拖拽过程反复增删元素
        if (_annotationPreview is null)
        {
            _annotationPreview = CreateAnnotationShape(_activeShape.Value);
            AnnotationLayer.Children.Add(_annotationPreview);
        }

        Canvas.SetLeft(_annotationPreview, left);
        Canvas.SetTop(_annotationPreview, top);
        _annotationPreview.Width = width;
        _annotationPreview.Height = height;
    }

    private void OnAnnotationMouseUp(MouseButtonEventArgs e)
    {
        if (_annotationAnchor is null)
        {
            return;
        }

        _annotationAnchor = null;
        _annotationPreview = null;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
        e.Handled = true;
    }

    private static Shape CreateAnnotationShape(AnnotationShape shape) => shape switch
    {
        AnnotationShape.Rectangle => new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)),
            StrokeThickness = 1.5,
            StrokeDashArray = [4, 2],
            Fill = new SolidColorBrush(Color.FromArgb(0x28, 0x25, 0x63, 0xEB)),
            IsHitTestVisible = false,
        },
        AnnotationShape.Ellipse => new Ellipse
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)),
            StrokeThickness = 1.5,
            StrokeDashArray = [4, 2],
            Fill = new SolidColorBrush(Color.FromArgb(0x28, 0x25, 0x63, 0xEB)),
            IsHitTestVisible = false,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    // ========== 工具栏：加载 / 格式 / 导出 / 删除 / 标尺 ==========

    private void OnLoadClicked(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(LoadRequestedEvent));

    private void OnExportClicked(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(ExportRequestedEvent));

    private void OnDeleteClicked(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(DeleteRequestedEvent));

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
        // 标注绘制模式优先：矩形/圆形模式下左键拖拽画标注，不点选 die
        if (_activeShape is not null && e.ChangedButton == MouseButton.Left && HasMap)
        {
            OnAnnotationMouseDown(e);
            return;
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
        if (_activeShape is not null && _annotationAnchor is not null)
        {
            OnAnnotationMouseMove(e);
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
        if (_annotationAnchor is not null)
        {
            OnAnnotationMouseUp(e);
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
        if (_annotationAnchor is not null)
        {
            _annotationAnchor = null;
            _annotationPreview = null;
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
        // 标注模式下不点选 die
        if (_activeShape is not null)
        {
            return;
        }

        if (e.OriginalSource is not Shape { Tag: DieVisual die })
        {
            return;
        }

        // 同一格再次点击 = 取消选中；写入 DP 会触发 HighlightSelected
        SelectedDie = _selectedDie == die ? null : die;
    }

    private void HighlightSelected(DieVisual? die)
    {
        _selectedDie = die;

        foreach (var child in MapCanvas.Children.OfType<Rectangle>())
        {
            if (child.IsHitTestVisible && child.StrokeThickness > 0)
            {
                child.Stroke = null;
            }
        }

        if (die is null)
        {
            return;
        }

        var target = MapCanvas.Children
            .OfType<Rectangle>()
            .FirstOrDefault(r => ReferenceEquals(r.Tag, die));
        if (target is null)
        {
            return;
        }

        target.Stroke = _accentBrush;
        target.StrokeThickness = 2;
        Panel.SetZIndex(target, 10);
        target.BringIntoView();
    }

    private static string BuildTooltip(DieVisual die) =>
        die.Category == DieCategory.Null
            ? $"空位 (C{die.Col}, R{die.Row})"
            : $"C{die.Col}, R{die.Row}  |  Bin {die.BinCode}  |  {die.Category}"
              + (string.IsNullOrEmpty(die.Description) ? string.Empty : $"  |  {die.Description}");

    private static SolidColorBrush FrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
