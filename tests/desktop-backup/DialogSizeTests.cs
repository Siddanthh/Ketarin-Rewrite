using System.Collections;
using System.Reflection;
using System.Windows;
using Ketarin.Desktop;

internal static class DialogSizeTests
{
    internal static void Run()
    {
        var assembly = typeof(MainWindow).Assembly;
        var preferencesType = assembly.GetType("Ketarin.Desktop.DesktopPreferences")!;
        var flags = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var prefs = preferencesType.GetMethod("Load", flags)!.Invoke(null, null)!;
        var remember = preferencesType.GetProperty("RememberWindow")!;
        var sizesProperty = preferencesType.GetProperty("DialogSizes")!;
        var track = assembly.GetType("Ketarin.Desktop.DialogLayout")!.GetMethod("TrackSize", flags)!;
        var saveMethod = preferencesType.GetMethod("Save", flags)!;
        var saves = 0;
        Action save = () => { saves++; saveMethod.Invoke(prefs, null); };

        var owner = new Window { Width = 600, Height = 450, ShowInTaskbar = false };
        owner.Show();
        Window Open(string key, bool show = true)
        {
            var dialog = new Window { Owner = owner, Width = 350, Height = 250,
                MinWidth = 240, MinHeight = 180, ShowInTaskbar = false };
            track.Invoke(null, [dialog, key, prefs, save]);
            if (show)
            {
                dialog.Show();
                dialog.UpdateLayout();
                // Ensure the Loaded baseline is captured even in a test without the usual modal message loop.
                dialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, dialog));
            }
            return dialog;
        }
        static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 2;
        static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        try
        {
            var first = Open("Script");
            first.Width = 430;
            first.Height = 320;
            first.UpdateLayout();
            first.Close();
            Assert(saves == 1, "Resizing a dialog did not persist its size.");

            var reloaded = preferencesType.GetMethod("Load", flags)!.Invoke(null, null)!;
            var restoredSizes = (IDictionary)sizesProperty.GetValue(reloaded)!;
            Assert(restoredSizes.Contains("Script"), "Dialog sizes were not stored in desktop preferences.");
            prefs = reloaded;
            var same = Open("Script");
            Assert(Near(same.ActualWidth, 430) && Near(same.ActualHeight, 320),
                "The same editor type did not restore its dimensions.");
            same.Close();
            Assert(saves == 1, "Opening and closing an unchanged dialog rewrote its size.");

            var other = Open("Dependencies");
            Assert(Near(other.Width, 350) && Near(other.Height, 250), "One dialog's size affected another type.");
            other.Width = 390;
            other.Height = 280;
            other.UpdateLayout();
            other.Close();
            Assert(saves == 2 && ((IDictionary)sizesProperty.GetValue(prefs)!).Count == 2,
                "The second editor type was not saved independently.");

            remember.SetValue(prefs, false);
            var disabled = Open("Script");
            Assert(Near(disabled.Width, 350) && Near(disabled.Height, 250), "Disabled remembering still restored a size.");
            disabled.Width = 460;
            disabled.UpdateLayout();
            disabled.Close();
            Assert(saves == 2, "Disabled remembering still saved sizes.");
        }
        finally { owner.Close(); }
    }
}
