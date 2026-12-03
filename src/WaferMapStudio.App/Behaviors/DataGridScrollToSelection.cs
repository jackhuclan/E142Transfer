using System.Windows;
using System.Windows.Controls;

namespace WaferMapStudio.App.Behaviors;

/// <summary>
/// 附加行为：当 DataGrid 的 SelectedItem 变化时，自动把该行滚动到可视区域。
/// 用于「图谱点选 die → 明细表定位到对应行」。放在 App 层（依赖 WPF），
/// 不污染可单测、无 WPF 依赖的 ViewModel / Core 层。
/// </summary>
public static class DataGridScrollToSelection
{
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached(
            "Enabled",
            typeof(bool),
            typeof(DataGridScrollToSelection),
            new PropertyMetadata(false, OnEnabledChanged));

    public static void SetEnabled(DependencyObject element, bool value) =>
        element.SetValue(EnabledProperty, value);

    public static bool GetEnabled(DependencyObject element) =>
        (bool)element.GetValue(EnabledProperty);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
        {
            return;
        }

        if (e.NewValue is true)
        {
            grid.SelectionChanged += OnSelectionChanged;
            grid.Unloaded += OnUnloaded;
        }
        else
        {
            grid.SelectionChanged -= OnSelectionChanged;
            grid.Unloaded -= OnUnloaded;
        }
    }

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not DataGrid grid || grid.SelectedItem is null)
        {
            return;
        }

        // ScrollIntoView 对虚拟化列表安全：只物化目标行，不会触碰行虚拟化开关。
        grid.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (grid.SelectedItem is not null)
            {
                grid.ScrollIntoView(grid.SelectedItem);
            }
        }));
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid)
        {
            return;
        }

        grid.SelectionChanged -= OnSelectionChanged;
        grid.Unloaded -= OnUnloaded;
    }
}
