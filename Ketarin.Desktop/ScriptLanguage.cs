using System.Windows.Controls;

namespace Ketarin.Desktop;

internal static class ScriptLanguage
{
    private sealed record Choice(string Code, string Label);
    private static readonly Choice[] Choices = [new("Batch", "Batch Script"), new("PowerShell", "PowerShell Script"), new("CS", "C# Script"), new("Python", "Python Script")];
    internal static string Display(string? code) => Choices.FirstOrDefault(choice => choice.Code == code)?.Label ?? code ?? "";
    internal static void Configure(ComboBox box, string? selected = null)
    {
        box.IsEditable = false;
        box.DisplayMemberPath = nameof(Choice.Label);
        box.SelectedValuePath = nameof(Choice.Code);
        box.ItemsSource = Choices;
        if (selected is not null) Select(box, selected);
    }
    internal static void Select(ComboBox box, string code)
    {
        box.ItemsSource = Choices.Any(choice => choice.Code == code) ? Choices : Choices.Append(new Choice(code, code)).ToArray();
        box.SelectedValue = code;
    }
    internal static string Code(ComboBox box) => box.SelectedValue as string ?? "";
}
