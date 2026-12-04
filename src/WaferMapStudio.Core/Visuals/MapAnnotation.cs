using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WaferMapStudio.Core.Visuals;

/// <summary>
/// 标注图形的可变数据项：内容坐标（画布像素）+ 边长 + 形状 + 选中态。
///
/// 对齐参考项目 XGraphicsCanvas 的图元模型：图元自身实现 <see cref="INotifyPropertyChanged"/>，
/// Changed() 由Setter统一触发；自绘画布订阅每个图元的 PropertyChanged，
/// 任一属性变化即 InvalidateVisual()——去掉 XAML 绑定后这是唯一的重绘驱动源。
///
/// 坐标约定：X/Y 为图形左上角在 MapCanvas 内容坐标系中的位置，Size 为边长（正方形），
/// 缩放/平移由宿主 Viewbox 的 RenderTransform 完成，与本模型无关。
/// </summary>
public sealed class MapAnnotation : INotifyPropertyChanged
{
    private double _x;
    private double _y;
    private double _size;
    private bool _isSelected;

    public MapAnnotation(int id, AnnotationShapeKind shapeKind, double x, double y, double size)
    {
        if (size <= 0 || !double.IsFinite(size))
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "标注边长必须是有限正数。");
        }

        Id = id;
        ShapeKind = shapeKind;
        _x = x;
        _y = y;
        _size = size;
    }

    /// <summary>稳定标识，供画布按 id 去重订阅/退订。</summary>
    public int Id { get; }

    public AnnotationShapeKind ShapeKind { get; }

    public double X
    {
        get => _x;
        set => Set(ref _x, value);
    }

    public double Y
    {
        get => _y;
        set => Set(ref _y, value);
    }

    public double Size
    {
        get => _size;
        set
        {
            if (value <= 0 || !double.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "标注边长必须是有限正数。");
            }

            Set(ref _size, value);
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>显式通知（对应参考图元的 Changed()）；空属性名表示整体变化。</summary>
    public void Changed() => OnPropertyChanged(string.Empty);

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(propertyName ?? string.Empty);
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
