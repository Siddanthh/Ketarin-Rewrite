using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Ketarin.Desktop;

internal enum Appearance { Light, Dark, Black }

internal static class Themes
{
    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ketarin", "appearance.txt");

    internal static Appearance Load()
    {
        try
        {
            var path = SettingsPath;
            if (File.Exists(path) && Enum.TryParse<Appearance>(File.ReadAllText(path).Trim(), out var value)
                && Enum.IsDefined(value))
                return value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        return Appearance.Black;
    }

    internal static bool Save(Appearance value)
    {
        try
        {
            var path = SettingsPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, value.ToString());
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void Apply(ResourceDictionary resources, Appearance appearance)
    {
        var palette = SystemParameters.HighContrast ? SystemContrastPalette() : appearance switch
        {
            Appearance.Light => new Palette("#F2F4F8", "#FFFFFF", "#F7F8FB", "#E9EDF5", "#D5DAE4",
                "#171D28", "#4D5769", "#164D9A", "#FFFFFF", "#D9E7FF", "#193D72"),
            Appearance.Dark => new Palette("#181B22", "#20242D", "#252A35", "#2D3442", "#363E4D",
                "#F1F3F8", "#A8B3C6", "#A4C6FF", "#101B2D", "#293F61", "#E3EEFF"),
            _ => new Palette("#000000", "#08090B", "#101116", "#1A1D25", "#2A2D37",
                "#F2F4F8", "#AAB1C0", "#A4C6FF", "#0E1A2D", "#1C3455", "#E3EEFF"),
        };
        Set("Canvas", palette.Canvas);
        Set("Surface", palette.Surface);
        Set("Alternate", palette.Alternate);
        Set("Hover", palette.Hover);
        Set("Line", palette.Line);
        Set("Text", palette.Text);
        Set("Muted", palette.Muted);
        Set("Accent", palette.Accent);
        Set("OnAccent", palette.OnAccent);
        Set("Selection", palette.Selection);
        Set("OnSelection", palette.OnSelection);
        Set(SystemColors.WindowBrushKey, palette.Surface);
        Set(SystemColors.WindowTextBrushKey, palette.Text);
        Set(SystemColors.ControlBrushKey, palette.Surface);
        Set(SystemColors.ControlTextBrushKey, palette.Text);
        Set(SystemColors.HighlightBrushKey, palette.Selection);
        Set(SystemColors.HighlightTextBrushKey, palette.OnSelection);
        Set(SystemColors.InactiveSelectionHighlightBrushKey, palette.Hover);
        Set(SystemColors.InactiveSelectionHighlightTextBrushKey, palette.Text);

        void Set(object key, string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            resources[key] = brush;
        }
    }

    private static Palette SystemContrastPalette()
    {
        static string ColorValue(Color color) => color.ToString();
        var surface = ColorValue(SystemColors.WindowColor);
        var text = ColorValue(SystemColors.WindowTextColor);
        var control = ColorValue(SystemColors.ControlColor);
        var highlight = ColorValue(SystemColors.HighlightColor);
        var highlightText = ColorValue(SystemColors.HighlightTextColor);
        return new Palette(surface, surface, surface, control, text, text,
            ColorValue(SystemColors.GrayTextColor), highlight, highlightText, highlight, highlightText);
    }

    private sealed record Palette(string Canvas, string Surface, string Alternate, string Hover, string Line,
        string Text, string Muted, string Accent, string OnAccent, string Selection, string OnSelection);
}
