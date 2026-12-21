using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private Func<int, DependencyObject?, bool>? navigatePreviewSearch;

    private bool NavigateEditorTabFromInput(int direction) =>
        variableHost is null && ContextNavigation.IsAvailable(this) && ContextNavigation.StepTab(EditorTabs, direction);

    internal bool TryNavigateVariables(int direction, DependencyObject? origin, bool standalone = false)
    {
        if (!VariableEditorBody.IsVisible || !VariableEditorBody.IsEnabled ||
            !ContextNavigation.IsInside(VariableEditorBody, origin)) return false;
        if (ContextNavigation.IsInside(VariableList, origin))
        {
            StepVariable(direction);
            return true;
        }
        if (navigatePreviewSearch?.Invoke(direction, origin) == true) return true;
        if (VariableList.IsKeyboardFocusWithin ||
            (standalone || VariableWindow.WindowState == WindowState.Maximized) &&
            ContextNavigation.IsInside(VariableEditorBody, origin))
        {
            StepVariable(direction);
            return true;
        }
        return false;
    }

    private bool StepVariable(int direction)
    {
        // LostFocus bindings would otherwise be rebound to the next row before
        // their drafts are written. Commit to the current in-memory variable only.
        VariableName.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (Keyboard.FocusedElement is TextBox focused && ContextNavigation.IsInside(VariableEditorBody, focused))
            focused.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        return ContextNavigation.StepSelection(VariableList, direction);
    }

    private void NavigateEditorContext(int direction, DependencyObject? origin)
    {
        if (TryNavigateAssetDropdown(direction)) return;
        if (EditorTabs.SelectedItem == VariablesTab && TryNavigateVariables(direction, origin)) return;
        NavigateEditorTabFromInput(direction);
    }

    private static int FindPreviewMatch(string text, string query, int start, int length, int direction)
    {
        if (query.Length == 0 || query.Length > text.Length) return -1;
        if (direction > 0)
        {
            var from = Math.Min(text.Length, start + (length > 0 ? 1 : 0));
            var next = text.IndexOf(query, from, StringComparison.OrdinalIgnoreCase);
            return next >= 0 ? next : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        }
        // Limit the search to candidates starting strictly before the selection,
        // including overlapping matches without scanning all earlier occurrences.
        var previous = start <= 0 ? -1 : text.AsSpan(0, (int)Math.Min(text.Length, (long)start + query.Length - 1))
            .LastIndexOf(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
        return previous >= 0 ? previous : text.LastIndexOf(query, StringComparison.OrdinalIgnoreCase);
    }
}


