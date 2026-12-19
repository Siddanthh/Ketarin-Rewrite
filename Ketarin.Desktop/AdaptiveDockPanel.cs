using System.Windows;
using System.Windows.Controls;

namespace Ketarin.Desktop;

// Keep dense horizontal rows at normal widths; put the leading label or
// toolbar on its own line when the available space gets too small.
public sealed class AdaptiveDockPanel : DockPanel
{
    public double CompactWidth { get; set; } = 520;
    public Dock WideDock { get; set; } = Dock.Left;
    public bool ReflowSecondChild { get; set; }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Children.Count > 0 && Children[0] is FrameworkElement leading)
        {
            var compact = constraint.Width < CompactWidth;
            var dock = compact ? Dock.Top : WideDock;
            if (GetDock(leading) != dock)
                SetDock(leading, dock);
            if (ReflowSecondChild && Children.Count > 1 && Children[1] is FrameworkElement second)
            {
                var secondDock = constraint.Width < 390 ? Dock.Top : Dock.Right;
                if (GetDock(second) != secondDock) SetDock(second, secondDock);
            }
            if (leading is Label label)
            {
                var alignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
                if (label.HorizontalAlignment != alignment) label.HorizontalAlignment = alignment;
            }
        }
        return base.MeasureOverride(constraint);
    }
}

// On short windows, scroll the variable fields instead of consuming the entire preview.
public sealed class VariableEditorPanel : DockPanel
{
    protected override Size MeasureOverride(Size constraint)
    {
        if (Children.Count >= 3 && Children[1] is ScrollViewer fields && double.IsFinite(constraint.Height))
        {
            Children[0].Measure(new Size(constraint.Width, double.PositiveInfinity));
            var maximum = Math.Clamp(constraint.Height - Children[0].DesiredSize.Height - 85, 48, 190);
            if (Math.Abs(fields.MaxHeight - maximum) > 0.5) fields.MaxHeight = maximum;
        }
        return base.MeasureOverride(constraint);
    }
}
