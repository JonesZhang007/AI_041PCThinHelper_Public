using System.Windows;
using System.Windows.Controls;
using PCThinHelper.ViewModels;

namespace PCThinHelper.Controls;

/// <summary>
/// 零依赖 treemap：把 LargeVm 按字节数用 squarify 算法铺成矩形。
/// 点击矩形可下钻（由 ItemTemplate 里的按钮绑定 DrillIntoCommand）。
/// </summary>
public sealed class TreemapControl : ItemsControl
{
    protected override Size MeasureOverride(Size availableSize)
    {
        base.MeasureOverride(availableSize);
        foreach (var container in Containers())
        {
            container.Measure(availableSize);
        }

        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var containers = Containers();
        var values = containers
            .Select(c => c is FrameworkElement element && element.DataContext is LargeVm vm
                ? Math.Max(0d, vm.Bytes)
                : 0d)
            .ToArray();
        var rectangles = Squarify(
            values,
            new Rect(0, 0, NonNegative(finalSize.Width), NonNegative(finalSize.Height)));

        for (var i = 0; i < containers.Count && i < rectangles.Count; i++)
        {
            containers[i].Arrange(rectangles[i]);
        }

        return finalSize;
    }

    private List<UIElement> Containers()
    {
        var result = new List<UIElement>();
        for (var i = 0; i < Items.Count; i++)
        {
            if (ItemContainerGenerator.ContainerFromIndex(i) is UIElement element)
            {
                result.Add(element);
            }
        }

        return result;
    }

    /// <summary>Squarify 布局；供单元测试直接调用。</summary>
    /// <remarks>
    /// 所有 Rect 都经 SafeRect 构造：WPF 的 Rect 对负宽/高会抛 ArgumentException，
    /// 而这里运行在渲染线程的布局回调中，异常会直接终止进程。
    /// 浮点误差（例如 600 * x / x == 600.0000000000001）必须在这里吸收。
    /// </remarks>
    public static IReadOnlyList<Rect> Squarify(IReadOnlyList<double> values, Rect rect)
    {
        var result = new List<Rect>();
        var remaining = values
            .Where(v => v > 0 && double.IsFinite(v))
            .OrderByDescending(v => v)
            .ToList();
        if (remaining.Count == 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            return result;
        }

        var current = SafeRect(rect.X, rect.Y, rect.Width, rect.Height);
        while (remaining.Count > 0)
        {
            var remainingSum = remaining.Sum();
            if (!(remainingSum > 0) || !double.IsFinite(remainingSum))
            {
                break;
            }

            var row = new List<double>();
            while (remaining.Count > 0)
            {
                var candidate = new List<double>(row) { remaining[0] };
                if (row.Count == 0 ||
                    Worst(candidate, ShortSide(current), remainingSum) <= Worst(row, ShortSide(current), remainingSum))
                {
                    row.Add(remaining[0]);
                    remaining.RemoveAt(0);
                }
                else
                {
                    break;
                }
            }

            if (row.Count == 0)
            {
                break;
            }

            var rowSum = row.Sum();
            if (!(rowSum > 0))
            {
                break;
            }

            if (current.Width >= current.Height)
            {
                // 竖条宽度按本行占总剩余面积的比例，而不是直接取短边，
                // 否则最后一行会把剩余区域留空。
                // 最后一行 rowSum == remainingSum，浮点误差可能让比值略大于 1，
                // 必须钳制到剩余宽度，否则 current.Width - stripWidth 会变成负值。
                var stripWidth = Math.Min(current.Width, NonNegative(current.Width * rowSum / remainingSum));
                var y = current.Y;
                foreach (var value in row)
                {
                    var room = NonNegative(current.Y + current.Height - y);
                    var height = Math.Min(room, NonNegative(current.Height * value / rowSum));
                    result.Add(SafeRect(current.X, y, stripWidth, height));
                    y += height;
                }

                current = SafeRect(
                    current.X + stripWidth,
                    current.Y,
                    current.Width - stripWidth,
                    current.Height);
            }
            else
            {
                var stripHeight = Math.Min(current.Height, NonNegative(current.Height * rowSum / remainingSum));
                var x = current.X;
                foreach (var value in row)
                {
                    var room = NonNegative(current.X + current.Width - x);
                    var width = Math.Min(room, NonNegative(current.Width * value / rowSum));
                    result.Add(SafeRect(x, current.Y, width, stripHeight));
                    x += width;
                }

                current = SafeRect(
                    current.X,
                    current.Y + stripHeight,
                    current.Width,
                    current.Height - stripHeight);
            }
        }

        return result;
    }

    /// <summary>把非有限值和负值折成 0，避免 Rect 构造函数抛异常。</summary>
    private static double NonNegative(double value) =>
        double.IsFinite(value) && value > 0 ? value : 0d;

    private static Rect SafeRect(double x, double y, double width, double height) =>
        new(double.IsFinite(x) ? x : 0d, double.IsFinite(y) ? y : 0d, NonNegative(width), NonNegative(height));

    private static double ShortSide(Rect rect) => Math.Min(rect.Width, rect.Height);

    private static double Worst(IReadOnlyList<double> row, double shortSide, double remainingSum)
    {
        if (row.Count == 0 || shortSide <= 0 || remainingSum <= 0)
        {
            return double.MaxValue;
        }

        var sum = row.Sum();
        var scale = shortSide * shortSide / remainingSum;
        var areas = row.Select(v => v * scale).ToArray();
        var min = areas.Min();
        var max = areas.Max();
        if (min <= 0 || sum <= 0)
        {
            return double.MaxValue;
        }

        return Math.Max(shortSide * shortSide * max / (sum * sum), sum * sum / (shortSide * shortSide * min));
    }
}
