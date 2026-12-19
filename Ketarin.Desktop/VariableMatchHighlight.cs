using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Globalization;

namespace Ketarin.Desktop;

internal sealed class VariableMatchHighlight : Adorner
{
    private static readonly Brush Marker = MakeBrush(Color.FromArgb(232, 28, 63, 233));
    private static readonly Brush Value = MakeBrush(Color.FromArgb(232, 224, 32, 52));
    private readonly TextBox page;
    private (int Start, int Length, Brush Brush)[] ranges = [];

    internal VariableMatchHighlight(TextBox page) : base(page)
    {
        this.page = page;
        IsHitTestVisible = false;
        page.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
        page.SizeChanged += (_, _) => InvalidateVisual();
    }

    internal void Mark(int start, int length, int prefix, int suffix)
    {
        ranges = [(start - prefix, prefix, Marker), (start, length, Value), (start + length, suffix, Marker)];
        InvalidateVisual();
    }

    internal void Clear()
    {
        ranges = [];
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (ranges.Length == 0 || page.LineCount <= 0)
            return;
        var first = page.GetFirstVisibleLineIndex();
        var last = page.GetLastVisibleLineIndex();
        if (first < 0 || last < first)
            return;
        var text = page.Text;
        drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, page.ActualWidth, page.ActualHeight)));
        for (var line = first; line <= last; line++)
        {
            var lineStart = page.GetCharacterIndexFromLineIndex(line);
            var lineEnd = Math.Min(text.Length, lineStart + page.GetLineLength(line));
            while (lineEnd > lineStart && text[lineEnd - 1] is '\r' or '\n')
                lineEnd--;
            foreach (var (start, length, brush) in ranges)
            {
                var from = Math.Max(start, lineStart);
                var to = Math.Min(start + length, lineEnd);
                if (from >= to || to > text.Length)
                    continue;
                var leading = page.GetRectFromCharacterIndex(from);
                var trailing = page.GetRectFromCharacterIndex(to - 1, trailingEdge: true);
                if (leading.IsEmpty || trailing.IsEmpty || Math.Abs(leading.Y - trailing.Y) >= 1)
                    continue;
                var bounds = new Rect(Math.Min(leading.X, trailing.X), leading.Y,
                    Math.Abs(trailing.X - leading.X), leading.Height);
                drawingContext.DrawRectangle(brush, null, bounds);
                DrawForeground(drawingContext, text, from, to, bounds);
            }
        }
        drawingContext.Pop();
    }

    private void DrawForeground(DrawingContext drawingContext, string text, int from, int to, Rect bounds)
    {
        var typeface = new Typeface(page.FontFamily, page.FontStyle, page.FontWeight, page.FontStretch);
        var dpi = VisualTreeHelper.GetDpi(page).PixelsPerDip;
        drawingContext.PushClip(new RectangleGeometry(bounds));
        for (var start = from; start < to;)
        {
            while (start < to && char.IsControl(text[start]))
                start++;
            var end = start;
            while (end < to && !char.IsControl(text[end]))
                end++;
            if (end == start)
                break;
            var position = page.GetRectFromCharacterIndex(start);
            if (!position.IsEmpty)
            {
                var formatted = new FormattedText(text[start..end], CultureInfo.CurrentUICulture, page.FlowDirection,
                    typeface, page.FontSize, page.Foreground, dpi);
                drawingContext.DrawText(formatted, position.TopLeft);
            }
            start = end;
        }
        drawingContext.Pop();
    }

    private static Brush MakeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
