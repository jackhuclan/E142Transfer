using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using WaferMapStudio.Core.Visuals;

namespace WaferMapStudio.Rendering.Graphics;

/// <summary>
/// 标注图形的单一自绘层：对齐参考项目 GraphicsView.Controls.XGraphicsCanvas 的可复用设计。
///
/// 与参考一致的设计点：
/// <list type="bullet">
/// <item>单一自绘：继承 FrameworkElement，OnRender 用 DrawingContext 逐图元绘制，
/// 不再为每个标注建一个 Shape 元素（无视觉树、无逐元素命中/布局开销）。</item>
/// <item>坐标映射：绘制坐标即画布内容坐标，缩放由宿主 Viewbox.RenderTransform 完成；
/// <see cref="ViewScale"/> 变化时按换算保持线宽/手柄屏幕尺寸恒定。</item>
/// <item>事件交互：暴露 TryBeginDrag/ContinueDrag/EndDrag/HitTest/ClearSelection 命令式 API，
/// 宿主负责把鼠标位置换算成内容坐标后调用；命中倒序遍历（Z 序，后绘制的在上）。</item>
/// <item>刷新机制：Items 集合变化、图元属性变化、ViewScale 变化都只走 InvalidateVisual()。</item>
/// <item>资源释放：Items 换集合或图元增删时精确订阅/退订 PropertyChanged，
/// <see cref="_tracked"/> 防重复订阅，避免图元被画布持有导致泄漏。</item>
/// </list>
///
/// 与参考的差异：图元模型是 Core 的 <see cref="MapAnnotation"/>（INotifyPropertyChanged，
/// 无 WPF 依赖），绘制/命中逻辑集中在本画布而非图元自身——保持现有 Core/Rendering 分层约定。
/// </summary>
public sealed class AnnotationCanvas : FrameworkElement
{
    /// <summary>默认描边（青色，参考项目未选中图元语义）。</summary>
    private static readonly Brush DefaultStroke = AnnotationDrawContext.FreezeBrush(
        new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0xBF, 0xBF)));

    /// <summary>选中描边（强调蓝）。</summary>
    private static readonly Brush SelectedStroke = AnnotationDrawContext.FreezeBrush(
        new SolidColorBrush(Color.FromArgb(0xFF, 0x25, 0x63, 0xEB)));

    /// <summary>未选中填充（半透明青）。</summary>
    private static readonly Brush DefaultFill = AnnotationDrawContext.FreezeBrush(
        new SolidColorBrush(Color.FromArgb(0x28, 0x00, 0xBF, 0xBF)));

    /// <summary>选中填充（半透明蓝）。</summary>
    private static readonly Brush SelectedFill = AnnotationDrawContext.FreezeBrush(
        new SolidColorBrush(Color.FromArgb(0x40, 0x25, 0x63, 0xEB)));

    private ObservableCollection<MapAnnotation>? _items;
    private double _viewScale = 1.0;

    private MapAnnotation? _dragItem;
    private int _dragHandle = AnnotationGeometry.NoHandle;
    private AnnotationPoint _dragLastWorld;

    /// <summary>已订阅 PropertyChanged 的图元集合，防重复订阅、便于精确退订。</summary>
    private readonly HashSet<MapAnnotation> _tracked = [];

    public AnnotationCanvas()
    {
        // 适配差异：参考项目画的是像素级图像，设 Aliased/NearestNeighbor 保边缘锐利；
        // 本画布画的是矢量标注（圆角/斜线），保留默认抗锯齿更自然。
        ClipToBounds = false;
    }

    /// <summary>当前视图缩放比，用于线宽/手柄屏幕尺寸恒定；变化即请求重绘。</summary>
    public double ViewScale
    {
        get => _viewScale;
        set
        {
            // epsilon 比较，避免抖动重复刷新（对齐参考实现）
            if (Math.Abs(_viewScale - value) < 0.0000001)
            {
                return;
            }

            _viewScale = value;
            InvalidateVisual();
        }
    }

    /// <summary>
    /// 标注图元集合。setter 先退订旧集合与全部旧图元，再订阅新集合与全部新图元。
    /// </summary>
    public ObservableCollection<MapAnnotation>? Items
    {
        get => _items;
        set
        {
            if (ReferenceEquals(_items, value))
            {
                return;
            }

            if (_items is not null)
            {
                _items.CollectionChanged -= OnItemsChanged;
                UnsubscribeAll();
            }

            _items = value;
            if (_items is not null)
            {
                _items.CollectionChanged += OnItemsChanged;
                foreach (var item in _items)
                {
                    Subscribe(item);
                }
            }

            // 换集合时拖拽状态失效
            EndDrag();
            InvalidateVisual();
        }
    }

    /// <summary>是否正在拖动某个图元。</summary>
    public bool IsDragging => _dragItem is not null;

    /// <summary>当前选中图元（null 表示无选中），供宿主同步删除按钮等状态。</summary>
    public MapAnnotation? SelectedItem { get; private set; }

    /// <summary>选中项变化（null 表示取消选择）。</summary>
    public event Action<MapAnnotation?>? SelectionChanged;

    // ========== 订阅 / 退订（资源释放） ==========

    private void Subscribe(MapAnnotation? item)
    {
        if (item is null)
        {
            return;
        }

        if (_tracked.Add(item))
        {
            item.PropertyChanged += OnItemPropertyChanged;
        }
    }

    private void Unsubscribe(MapAnnotation? item)
    {
        if (item is null)
        {
            return;
        }

        if (_tracked.Remove(item))
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
    }

    private void UnsubscribeAll()
    {
        foreach (var item in _tracked)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }

        _tracked.Clear();
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        InvalidateVisual();

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (e.NewItems is not null)
                {
                    foreach (MapAnnotation item in e.NewItems)
                    {
                        Subscribe(item);
                    }
                }

                break;
            case NotifyCollectionChangedAction.Remove:
                if (e.OldItems is not null)
                {
                    foreach (MapAnnotation item in e.OldItems)
                    {
                        Unsubscribe(item);
                        if (ReferenceEquals(item, _dragItem))
                        {
                            EndDrag();
                        }
                    }
                }

                break;
            case NotifyCollectionChangedAction.Replace:
                if (e.OldItems is not null)
                {
                    foreach (MapAnnotation item in e.OldItems)
                    {
                        Unsubscribe(item);
                    }
                }

                if (e.NewItems is not null)
                {
                    foreach (MapAnnotation item in e.NewItems)
                    {
                        Subscribe(item);
                    }
                }

                break;
            case NotifyCollectionChangedAction.Reset:
                EndDrag();
                UnsubscribeAll();
                if (_items is not null)
                {
                    foreach (var item in _items)
                    {
                        Subscribe(item);
                    }
                }

                break;
        }

        InvalidateVisual();
    }

    // ========== 绘制流程 ==========

    private AnnotationDrawContext CreateContext() => AnnotationDrawContext.ForScale(_viewScale);

    protected override Size MeasureOverride(Size availableSize)
    {
        // 参考实现：无限尺寸回退为 0，避免自绘层把宿主撑大
        var w = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var h = double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height;
        return new Size(w, h);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var items = _items;
        if (items is null || items.Count == 0)
        {
            return;
        }

        var ctx = CreateContext();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item is not null)
            {
                DrawItem(dc, ctx, item);
            }
        }
    }

    private void DrawItem(DrawingContext dc, AnnotationDrawContext ctx, MapAnnotation item)
    {
        var pen = AnnotationDrawContext.CreatePen(
            item.IsSelected ? SelectedStroke : DefaultStroke, ctx,
            deviceThickness: item.IsSelected ? 2.5 : 1.5, dashed: true);
        var fill = item.IsSelected ? SelectedFill : DefaultFill;
        var rect = new Rect(item.X, item.Y, item.Size, item.Size);

        if (item.ShapeKind == AnnotationShapeKind.Rectangle)
        {
            dc.DrawRectangle(fill, pen, rect);
        }
        else
        {
            var radius = item.Size / 2;
            dc.DrawEllipse(fill, pen, new Point(item.X + radius, item.Y + radius), radius, radius);
        }

        // 选中态画四角手柄（屏幕尺寸恒定）
        if (!item.IsSelected)
        {
            return;
        }

        var half = ctx.Length(AnnotationGeometry.HandleScreenSize) / 2;
        for (var handle = 1; handle <= AnnotationGeometry.HandleCount; handle++)
        {
            var center = AnnotationGeometry.HandleCenter(item, handle);
            dc.DrawRectangle(SelectedStroke, null,
                new Rect(center.X - half, center.Y - half, half * 2, half * 2));
        }
    }

    // ========== 命中 / 拖动 ==========

    /// <summary>把宿主传入的内容坐标点转换为几何点。</summary>
    private static AnnotationPoint ToWorld(Point content) => new(content.X, content.Y);

    /// <summary>
    /// 命中测试（倒序遍历，Z 序：后绘制的在上）。返回命中图元与句柄；
    /// handle=-1 表示未命中。
    /// </summary>
    public (MapAnnotation? Item, int Handle) HitTest(Point content)
    {
        var items = _items;
        if (items is null || items.Count == 0)
        {
            return (null, AnnotationGeometry.NoHandle);
        }

        var ctx = CreateContext();
        var world = ToWorld(content);
        var handleSize = ctx.Length(AnnotationGeometry.HandleScreenSize);
        var tolerance = ctx.Length(AnnotationGeometry.HitTolerancePixels);

        for (var i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (item is null)
            {
                continue;
            }

            var handle = AnnotationGeometry.HitTest(item, world, handleSize, tolerance);
            if (handle >= 0)
            {
                return (item, handle);
            }
        }

        return (null, AnnotationGeometry.NoHandle);
    }

    /// <summary>
    /// 尝试从内容坐标处开始拖动。命中即选中并返回 true；未命中返回 false（交回宿主处理平移）。
    /// </summary>
    public bool TryBeginDrag(Point content)
    {
        var (item, handle) = HitTest(content);
        if (item is null)
        {
            SelectItem(null);
            return false;
        }

        SelectItem(item);
        _dragItem = item;
        _dragHandle = handle;
        _dragLastWorld = ToWorld(content);
        InvalidateVisual();
        return true;
    }

    /// <summary>拖动到新的内容坐标：handle=0 整体移动，handle&gt;0 手柄缩放。</summary>
    public void ContinueDrag(Point content)
    {
        var item = _dragItem;
        if (item is null || _items is null)
        {
            return;
        }

        var to = ToWorld(content);
        if (_dragHandle == AnnotationGeometry.BodyHandle)
        {
            var (x, y) = AnnotationGeometry.MoveBy(
                item, _dragLastWorld, to, ActualWidth, ActualHeight);
            item.X = x;
            item.Y = y;
        }
        else
        {
            var (x, y, size) = AnnotationGeometry.Resize(
                item, _dragHandle, _dragLastWorld, to, ActualWidth, ActualHeight);
            item.X = x;
            item.Y = y;
            item.Size = size;
        }

        _dragLastWorld = to;
        InvalidateVisual();
    }

    /// <summary>结束拖动。</summary>
    public void EndDrag()
    {
        if (_dragItem is null)
        {
            return;
        }

        _dragItem = null;
        _dragHandle = AnnotationGeometry.NoHandle;
        InvalidateVisual();
    }

    /// <summary>取消选择。</summary>
    public void ClearSelection() => SelectItem(null);

    /// <summary>选中指定图元（宿主在工具栏新增标注后调用）。</summary>
    public void Select(MapAnnotation? item) => SelectItem(item);

    private void SelectItem(MapAnnotation? item)
    {
        SelectedItem = item;
        var items = _items;
        if (items is not null)
        {
            foreach (var other in items)
            {
                if (other is null || ReferenceEquals(other, item))
                {
                    continue;
                }

                if (other.IsSelected)
                {
                    other.IsSelected = false;
                }
            }
        }

        if (item is not null && !item.IsSelected)
        {
            item.IsSelected = true;
        }

        InvalidateVisual();
        SelectionChanged?.Invoke(item);
    }
}
