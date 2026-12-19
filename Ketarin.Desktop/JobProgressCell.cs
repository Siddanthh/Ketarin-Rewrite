using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ketarin.Desktop;

public sealed class JobProgressCell : FrameworkElement
{
    private static Brush Solid(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static readonly Brush DownloadFill = Solid("#286DB5");
    private static readonly Brush WorkFill = Solid("#7661AF");
    private static readonly Brush VerifyFill = Solid("#A77C28");
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(JobProgressCell),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(JobProgressCell),
        new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(JobProgressCell),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(JobProgressCell),
        new FrameworkPropertyMetadata(DownloadFill, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(nameof(Active), typeof(bool), typeof(JobProgressCell),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, AnimationChanged));
    public static readonly DependencyProperty IndeterminateProperty = DependencyProperty.Register(nameof(Indeterminate), typeof(bool), typeof(JobProgressCell),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, AnimationChanged));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }
    public bool Indeterminate { get => (bool)GetValue(IndeterminateProperty); set => SetValue(IndeterminateProperty, value); }

    private static readonly Brush Track = Solid("#272727");
    private static readonly Typeface LabelTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private RectangleGeometry? trackGeometry;
    private FormattedText? labelText;
    private (string Label, double Width, double Dpi, bool Active, CultureInfo Culture) labelKey;
    private readonly Stopwatch clock = new();
    private readonly DispatcherTimer timer;
    private DispatcherTimer? tooltipTimer;

    public JobProgressCell()
    {
        timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => { timer.Stop(); clock.Stop(); tooltipTimer?.Stop(); };
        IsVisibleChanged += (_, _) => { UpdateAnimation(); if (!IsVisible) tooltipTimer?.Stop(); };
        DataContextChanged += (_, _) => tooltipTimer?.Stop();
    }

    protected override void OnToolTipOpening(System.Windows.Controls.ToolTipEventArgs e)
    {
        base.OnToolTipOpening(e);
        if (e.Handled || !Active || DataContext is not JobRow row) return;
        row.RefreshProgressTooltip();
        if (tooltipTimer is null)
        {
            tooltipTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            tooltipTimer.Tick += (_, _) =>
            {
                if (!IsLoaded || !IsVisible || !Active || DataContext is not JobRow current)
                    tooltipTimer.Stop();
                else current.RefreshProgressTooltip();
            };
        }
        tooltipTimer.Start();
    }

    protected override void OnToolTipClosing(System.Windows.Controls.ToolTipEventArgs e)
    {
        tooltipTimer?.Stop();
        base.OnToolTipClosing(e);
    }

    internal void ReportStage(string text, bool verifying = false)
    {
        Active = true;
        Indeterminate = true;
        Value = 0;
        Label = text;
        Fill = verifying ? VerifyFill : WorkFill;
    }

    internal void ReportDownload(long received, long? total)
    {
        Active = true;
        Fill = DownloadFill;
        Maximum = total is > 0 ? total.Value : 100;
        Value = received;
        Indeterminate = total is not > 0;
        Label = total is > 0
            ? $"{JobRow.FormatSize(received)} / {JobRow.FormatSize(total.Value)} - {Math.Clamp((int)(received * 100d / total.Value), 0, 100)}%"
            : $"{JobRow.FormatSize(received)} received";
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ProgressPeer(this);

    private sealed class ProgressPeer(JobProgressCell owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
    {
        protected override string GetClassNameCore() => nameof(JobProgressCell);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ProgressBar;
        protected override string GetNameCore() => base.GetNameCore() is { Length: > 0 } name ? name : owner.Label;
        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.RangeValue && !owner.Indeterminate ? this : base.GetPattern(patternInterface);
        public bool IsReadOnly => true;
        public double Minimum => 0;
        public double Maximum => double.IsFinite(owner.Maximum) ? Math.Max(0, owner.Maximum) : 0;
        public double Value => double.IsFinite(owner.Value) ? Math.Clamp(owner.Value, 0, Maximum) : 0;
        public double SmallChange => double.NaN;
        public double LargeChange => double.NaN;
        public void SetValue(double value) => throw new InvalidOperationException("Progress is read-only.");
    }

    private static void AnimationChanged(DependencyObject target, DependencyPropertyChangedEventArgs e) =>
        ((JobProgressCell)target).UpdateAnimation();

    private void UpdateAnimation()
    {
        if (IsLoaded && IsVisible && Active && Indeterminate)
        {
            if (!timer.IsEnabled) { clock.Restart(); timer.Start(); }
        }
        else { timer.Stop(); clock.Stop(); }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0 || !Active && string.IsNullOrEmpty(Label)) return;
        var bounds = new Rect(0, 0, width, height);
        if (trackGeometry is null || trackGeometry.Rect != bounds)
        {
            trackGeometry = new RectangleGeometry(bounds, 3, 3);
            trackGeometry.Freeze();
        }
        var rounded = trackGeometry;
        if (Active) drawing.DrawGeometry(Track, null, rounded);
        drawing.PushClip(rounded);
        if (Active)
        {
            if (Indeterminate)
            {
                var segment = width * .30;
                var x = (clock.Elapsed.TotalSeconds % 1.5 / 1.5) * (width + segment) - segment;
                drawing.DrawRectangle(Fill, null, new Rect(x, 0, segment, height));
            }
            else
                drawing.DrawRectangle(Fill, null, new Rect(0, 0, width * (double.IsFinite(Value) && double.IsFinite(Maximum) && Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) : 0), height));
        }
        if (!string.IsNullOrEmpty(Label))
        {
            var key = (Label, width, VisualTreeHelper.GetDpi(this).PixelsPerDip, Active, CultureInfo.CurrentUICulture);
            if (labelText is null || labelKey != key)
            {
                labelText = new FormattedText(Label, key.Item5, FlowDirection.LeftToRight, LabelTypeface,
                    11, Active ? Brushes.White : Brushes.Goldenrod, key.Item3)
                    { MaxTextWidth = Math.Max(1, width - 4), Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
                labelKey = key;
            }
            drawing.DrawText(labelText, new Point(2, Math.Max(0, (height - labelText.Height) / 2)));
        }
        drawing.Pop();
    }
}
