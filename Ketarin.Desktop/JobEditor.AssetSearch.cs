using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private readonly HashSet<ComboBox> filteringAssetNames = new();
    private readonly Dictionary<ComboBox, (string Name, ComboBoxItem? Container)> pendingAssetChoices = new();

    private void EnableAssetCaretEditing(ComboBox box)
    {
        // Editable ComboBox selects all text when its inner TextBox first gets
        // focus. Make an ordinary mouse click position the caret instead.
        box.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(AssetNameMouseDown), handledEventsToo: true);
        box.DropDownOpened += (_, _) => ClearAssetPreview(box);
        box.DropDownClosed += (_, _) => ClearAssetPreview(box);
        box.SelectionChanged += (_, _) => ClearAssetPreview(box);
        // Popup content has its own visual tree; also handle input routed there.
        box.PreviewMouseDown += (_, e) =>
        {
            if (!box.IsDropDownOpen || e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
            e.Handled = true;
            if (ContextNavigation.IsAvailable(this))
                StepAssetPreview(box, e.ChangedButton == MouseButton.XButton1 ? -1 : 1);
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (!box.IsDropDownOpen) return;
            if (e.Key is Key.BrowserBack or Key.BrowserForward)
            {
                e.Handled = true;
                if (ContextNavigation.IsAvailable(this))
                    StepAssetPreview(box, e.Key == Key.BrowserBack ? -1 : 1);
            }
            else if (e.Key == Key.Enter && CommitAssetPreview(box))
                e.Handled = true;
            else if (e.Key is Key.Up or Key.Down or Key.Escape or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                ClearAssetPreview(box);
        };
    }

    private static void AssetNameMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ComboBox box || e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None
            || box.Template.FindName("PART_EditableTextBox", box) is not TextBox input
            || e.OriginalSource is not DependencyObject origin
            || !(ReferenceEquals(input, origin) || input.IsAncestorOf(origin)))
            return;
        // Once focused, leave native text selection, dragging and double-click
        // behaviour alone. If focus has already selected everything and the
        // ComboBox consumed this click, still place the caret.
        if (input.IsKeyboardFocused && !(e.Handled && input.SelectionLength == input.Text.Length))
            return;
        input.Focus();
        PlaceAssetCaret(input, e.GetPosition(input));
        // Allow the text box to handle the actual mouse press/drag normally.
    }

    private static void PlaceAssetCaret(TextBox input, Point point)
    {
        var index = input.GetCharacterIndexFromPoint(point, snapToText: true);
        if (index < 0)
            index = input.Text.Length;
        else if (index < input.Text.Length)
        {
            var leading = input.GetRectFromCharacterIndex(index, trailingEdge: false);
            var trailing = input.GetRectFromCharacterIndex(index, trailingEdge: true);
            if (!leading.IsEmpty && !trailing.IsEmpty &&
                (leading.X <= trailing.X ? point.X >= (leading.X + trailing.X) / 2
                    : point.X <= (leading.X + trailing.X) / 2))
                index++;
        }
        input.Select(Math.Clamp(index, 0, input.Text.Length), 0);
    }

    private void AssetNameTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not ComboBox box || e.OriginalSource is not TextBox input ||
            !input.IsKeyboardFocused || filteringAssetNames.Contains(box) || box.ItemsSource is null || !box.IsDropDownOpen)
            return;
        ClearAssetPreview(box);
        // Let the editable ComboBox finish synchronizing its Text and selection first.
        var text = input.Text;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!input.IsKeyboardFocused || input.Text != text || box.ItemsSource is null || !box.IsDropDownOpen ||
                Equals(box.SelectedItem, text))
                return;
            // Never reopen the ComboBox when the user is editing a saved
            // filename. Opening the editable popup selects the entire text.
            FilterAssetNames(box, text, input);
        });
    }

    private void AssetNameDropDownOpened(object sender, EventArgs e)
    {
        if (sender is ComboBox box && box.ItemsSource is not null)
            FilterAssetNames(box, "", box.Template.FindName("PART_EditableTextBox", box) as TextBox);
    }

    private void FilterAssetNames(ComboBox box, string query, TextBox? input)
    {
        if (box.ItemsSource is null || !filteringAssetNames.Add(box)) return;
        ClearAssetPreview(box);
        try
        {
            var text = box.Text;
            var caret = input?.SelectionStart ?? text.Length;
            var selectionLength = input?.SelectionLength ?? 0;
            var view = CollectionViewSource.GetDefaultView(box.ItemsSource);
            if (!view.CanFilter) return;
            var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            view.Filter = terms.Length == 0 ? null : value => value is string name &&
                terms.All(term => name.Contains(term, StringComparison.OrdinalIgnoreCase));
            if (box.Text != text) box.Text = text;
            if (input is not null)
            {
                if (input.Text != text) input.Text = text;
                input.Select(Math.Min(caret, text.Length), Math.Min(selectionLength, Math.Max(0, text.Length - caret)));
            }
        }
        finally { filteringAssetNames.Remove(box); }
    }

    private bool TryNavigateAssetDropdown(int direction)
    {
        foreach (var box in new[] { GitHubAsset, GitHubArtifactName, SourceForgePattern })
        {
            if (!box.IsDropDownOpen) continue;
            StepAssetPreview(box, direction);
            return true; // Never change tabs at the end of a popup list.
        }
        return false;
    }

    private bool StepAssetPreview(ComboBox box, int direction)
    {
        if (!box.IsDropDownOpen || box.Items.Count == 0) return false;
        var index = pendingAssetChoices.TryGetValue(box, out var pending)
            ? box.Items.IndexOf(pending.Name) : box.Items.IndexOf(box.Text);
        index = index < 0 ? (direction > 0 ? 0 : box.Items.Count - 1) : index + direction;
        if (index < 0 || index >= box.Items.Count || box.Items[index] is not string name) return false;
        ClearAssetPreview(box);
        var container = box.ItemContainerGenerator.ContainerFromIndex(index) as ComboBoxItem;
        if (container is not null)
        {
            container.SetResourceReference(BackgroundProperty, "Selection");
            container.SetResourceReference(ForegroundProperty, "OnSelection");
            container.BringIntoView();
        }
        pendingAssetChoices[box] = (name, container);
        return true;
    }

    private void ClearAssetPreview(ComboBox box)
    {
        if (!pendingAssetChoices.Remove(box, out var pending) || pending.Container is not { } container) return;
        container.ClearValue(BackgroundProperty);
        container.ClearValue(ForegroundProperty);
    }

    private bool CommitAssetPreview(ComboBox box)
    {
        if (!box.IsDropDownOpen || !pendingAssetChoices.TryGetValue(box, out var pending) || !box.Items.Contains(pending.Name)) return false;
        ClearAssetPreview(box);
        box.SelectedItem = pending.Name;
        box.Text = pending.Name;
        box.IsDropDownOpen = false;
        return true;
    }
}

