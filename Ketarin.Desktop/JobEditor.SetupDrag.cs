using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private int activeSetupDragIndex = -1;
    private double setupDragRowHeight;
    private double setupDragGrabOffset;
    private Point setupDragPointer;
    private DispatcherTimer? setupDragScrollTimer;
    private sealed record DragVisual(Transform Original, double Opacity, int ZIndex, TranslateTransform Translation)
    {
        internal double Target { get; set; }
    }
    private readonly Dictionary<ListBoxItem, DragVisual> setupDragVisuals = new();

    private static T? FindSetupVisual<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) return typed;
            if (FindSetupVisual<T>(child) is { } found) return found;
        }
        return null;
    }

    private Rect SetupDragViewport(ScrollViewer scroll)
    {
        var presenter = FindSetupVisual<ScrollContentPresenter>(scroll);
        return presenter is null ? Rect.Empty :
            new Rect(presenter.TranslatePoint(new Point(), SetupList), new Size(presenter.ActualWidth, presenter.ActualHeight));
    }

    private double SetupDragScrollDelta(Point pointer, ScrollViewer scroll)
    {
        var viewport = SetupDragViewport(scroll);
        if (viewport.IsEmpty || !viewport.Contains(pointer)) return 0;
        var edge = Math.Min(56, viewport.Height / 3);
        if (edge <= 0) return 0;
        var fromTop = pointer.Y - viewport.Top;
        var fromBottom = viewport.Bottom - pointer.Y;
        if (fromTop < edge && scroll.VerticalOffset > 0)
            return -(6 + 24 * (1 - fromTop / edge));
        if (fromBottom < edge && scroll.VerticalOffset < scroll.ScrollableHeight)
            return 6 + 24 * (1 - fromBottom / edge);
        return 0;
    }

    private void StopSetupDragScroll() => setupDragScrollTimer?.Stop();

    private void UpdateSetupDragScroll(Point pointer)
    {
        setupDragPointer = pointer;
        if (activeSetupDragIndex < 0 || FindSetupVisual<ScrollViewer>(SetupList) is not { } scroll ||
            SetupDragScrollDelta(pointer, scroll) == 0)
        {
            StopSetupDragScroll();
            return;
        }
        if (setupDragScrollTimer is null)
        {
            setupDragScrollTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(35) };
            setupDragScrollTimer.Tick += (_, _) => ScrollSetupDrag();
        }
        setupDragScrollTimer.Start();
    }

    private void ScrollSetupDrag()
    {
        if (activeSetupDragIndex < 0 || FindSetupVisual<ScrollViewer>(SetupList) is not { } scroll)
        {
            StopSetupDragScroll();
            return;
        }
        var delta = SetupDragScrollDelta(setupDragPointer, scroll);
        if (delta == 0) { StopSetupDragScroll(); return; }
        // Restore transforms before virtualization realizes or recycles rows at the new offset.
        ClearSetupDragPreview();
        scroll.ScrollToVerticalOffset(Math.Clamp(scroll.VerticalOffset + delta, 0, scroll.ScrollableHeight));
        SetupList.UpdateLayout();
        var target = SetupDragTarget(setupDragPointer);
        if (target >= 0) PreviewSetupDrag(setupDragPointer, target, animateNeighbors: false);
    }

    private IEnumerable<(int Index, ListBoxItem Item, double Top)> SetupDragRows()
    {
        for (var i = 0; i < SetupList.Items.Count; i++)
            if (SetupList.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem item)
                yield return (i, item, item.TranslatePoint(new Point(), SetupList).Y
                    - (setupDragVisuals.TryGetValue(item, out var visual) ? visual.Translation.Y : 0));
    }

    private int SetupDragTarget(Point pointer)
    {
        if (pointer.X < 0 || pointer.X >= SetupList.ActualWidth || pointer.Y < 0 ||
            pointer.Y >= SetupList.ActualHeight) return -1;
        if (FindSetupVisual<ScrollViewer>(SetupList) is { } scroll && !SetupDragViewport(scroll).Contains(pointer))
            return -1;
        var rows = SetupDragRows().ToArray();
        foreach (var row in rows)
            if (pointer.Y >= row.Top && pointer.Y < row.Top + row.Item.ActualHeight)
                return row.Index;
        if (rows.LastOrDefault() is { Item: not null } last && last.Index == SetupList.Items.Count - 1 &&
            pointer.Y >= last.Top + last.Item.ActualHeight) return last.Index;
        return -1;
    }

    private DragVisual DragVisualFor(ListBoxItem item)
    {
        if (setupDragVisuals.TryGetValue(item, out var state)) return state;
        state = new DragVisual(item.RenderTransform, item.Opacity, Panel.GetZIndex(item), new TranslateTransform());
        setupDragVisuals.Add(item, state);
        item.RenderTransform = state.Translation;
        return state;
    }

    private void PreviewSetupDrag(Point pointer, int target, bool animateNeighbors = true)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var rows = SetupDragRows().ToArray();
        if (setupDragRowHeight <= 0) return;
        foreach (var row in rows)
        {
            var item = row.Item;
            var offset = row.Index == activeSetupDragIndex
                ? pointer.Y - row.Top - setupDragGrabOffset
                : activeSetupDragIndex < row.Index && row.Index <= target ? -setupDragRowHeight
                : target <= row.Index && row.Index < activeSetupDragIndex ? setupDragRowHeight : 0;
            if (offset == 0 && !setupDragVisuals.ContainsKey(item) && row.Index != activeSetupDragIndex) continue;
            var visual = DragVisualFor(item);
            if (row.Index == activeSetupDragIndex)
            {
                item.Opacity = .78;
                Panel.SetZIndex(item, 10);
                visual.Translation.Y = offset;
                visual.Target = offset;
            }
            else if (!animateNeighbors)
            {
                visual.Translation.Y = offset;
                visual.Target = offset;
            }
            else if (Math.Abs(visual.Target - offset) > .1)
            {
                var animation = new DoubleAnimation(visual.Translation.Y, offset, TimeSpan.FromMilliseconds(120))
                { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
                visual.Translation.BeginAnimation(TranslateTransform.YProperty, animation);
                visual.Target = offset;
            }
        }
    }

    private void ClearSetupDragPreview()
    {
        foreach (var (item, visual) in setupDragVisuals)
        {
            visual.Translation.BeginAnimation(TranslateTransform.YProperty, null);
            item.RenderTransform = visual.Original;
            item.Opacity = visual.Opacity;
            Panel.SetZIndex(item, visual.ZIndex);
        }
        setupDragVisuals.Clear();
    }

    private bool IsOwnSetupDrag(DragEventArgs e) => activeSetupDragIndex >= 0 &&
        e.Data.GetDataPresent(SetupDragFormat) && e.Data.GetData(SetupDragFormat) is int index &&
        index == activeSetupDragIndex;

    private void SetupDragOver(object sender, DragEventArgs e)
    {
        var pointer = e.GetPosition(SetupList);
        var ownDrag = IsOwnSetupDrag(e);
        var target = ownDrag ? SetupDragTarget(pointer) : -1;
        if (ownDrag) UpdateSetupDragScroll(pointer);
        else StopSetupDragScroll();
        e.Effects = target >= 0 ? DragDropEffects.Move : DragDropEffects.None;
        if (target >= 0) PreviewSetupDrag(pointer, target);
        else ClearSetupDragPreview();
        e.Handled = true;
    }

    private void SetupDragLeave(object sender, DragEventArgs e)
    {
        var pointer = e.GetPosition(SetupList);
        if (pointer.X < 0 || pointer.X >= SetupList.ActualWidth || pointer.Y < 0 || pointer.Y >= SetupList.ActualHeight)
        {
            StopSetupDragScroll();
            ClearSetupDragPreview();
        }
    }

    private void SetupDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var source = activeSetupDragIndex;
        var target = IsOwnSetupDrag(e) ? SetupDragTarget(e.GetPosition(SetupList)) : -1;
        StopSetupDragScroll();
        ClearSetupDragPreview();
        if (source >= 0 && source < SetupSteps.Length && target >= 0 && target != source)
        {
            MoveSetup(source, target - source);
            SetupList.ScrollIntoView(SetupList.SelectedItem);
        }
    }
}
