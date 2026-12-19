using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private readonly HashSet<ComboBox> filteringAssetNames = new();

    private void AssetNameTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not ComboBox box || e.OriginalSource is not TextBox input ||
            !input.IsKeyboardFocused || filteringAssetNames.Contains(box) || box.ItemsSource is null)
            return;
        // Let the editable ComboBox finish synchronizing its Text and selection first.
        var text = input.Text;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!input.IsKeyboardFocused || input.Text != text || box.ItemsSource is null ||
                Equals(box.SelectedItem, text))
                return;
            FilterAssetNames(box, text, input);
            box.IsDropDownOpen = true;
        });
    }

    private void AssetNameDropDownOpened(object sender, EventArgs e)
    {
        if (sender is ComboBox box && box.ItemsSource is not null && Equals(box.SelectedItem, box.Text))
            FilterAssetNames(box, "", box.Template.FindName("PART_EditableTextBox", box) as TextBox);
    }

    private void FilterAssetNames(ComboBox box, string query, TextBox? input)
    {
        if (box.ItemsSource is null || !filteringAssetNames.Add(box)) return;
        try
        {
            var text = box.Text;
            var caret = input?.CaretIndex ?? text.Length;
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
}
