using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ketarin.Desktop;

internal enum JobIndicator { File, Success, Failure, Update, Running, Downloaded }

internal static class JobIcons
{
    private const int FileIconCacheCapacity = 1024;
    private static readonly Dictionary<string, (ImageSource Icon, LinkedListNode<string> Node)> Files = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> FileIconOrder = new();

    private static ImageSource RememberFileIcon(string key, ImageSource icon)
    {
        if (Files.TryGetValue(key, out var existing))
        {
            FileIconOrder.Remove(existing.Node);
            Files.Remove(key);
        }
        else if (Files.Count >= FileIconCacheCapacity)
        {
            Files.Remove(FileIconOrder.First!.Value);
            FileIconOrder.RemoveFirst();
        }
        Files[key] = (icon, FileIconOrder.AddLast(key));
        return icon;
    }
    private static readonly ImageSource Unassigned = CreateUnassignedIcon();
    private static readonly Dictionary<JobIndicator, ImageSource> Indicators = new()
    {
        [JobIndicator.Success] = Badge("#248F58", "M4,8 L7,11 12,5"),
        [JobIndicator.Failure] = Badge("#C42F3D", "M5,5 L11,11 M11,5 L5,11"),
        [JobIndicator.Update] = Badge("#EAB54A", "M8,12 L8,4.5 M4.8,7.7 L8,4.5 11.2,7.7", 1.6, Brushes.Black),
        [JobIndicator.Downloaded] = Badge("#307DCE", "M8,3 L8,10 M4.5,6.5 L8,10 11.5,6.5 M4,12 L12,12"),
        [JobIndicator.Running] = Badge("#7661AF", "M8,4 L8,8 11,9.5"),
    };

    internal static ImageSource Get(JobIndicator indicator, string? filename) =>
        Indicators.TryGetValue(indicator, out var image) ? image : FileIcon(filename);

    internal static ImageSource Group(IEnumerable<ImageSource> sources)
    {
        var icons = sources.Take(4).ToArray();
        if (icons.Length < 2)
            return icons.FirstOrDefault() ?? FileIcon(null);
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 32, 32))));
        for (var i = 0; i < icons.Length; i++)
            group.Children.Add(new ImageDrawing(icons[i], new Rect(i % 2 * 16, i / 2 * 16, 16, 16)));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static ImageSource FileIcon(string? filename)
    {
        var extension = Path.GetExtension(filename) ?? "";
        if (extension.Length > 20 || extension.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.'))
            extension = "";
        var actualFile = filename is not null && Path.IsPathFullyQualified(filename) && File.Exists(filename);
        if (!actualFile && extension.Length == 0)
            return Unassigned;
        var key = actualFile ? filename! : extension;
        if (Files.TryGetValue(key, out var cached))
        {
            FileIconOrder.Remove(cached.Node);
            FileIconOrder.AddLast(cached.Node);
            return cached.Icon;
        }

        if (SHGetFileInfo(actualFile ? filename! : "file" + extension, 0x80, out var info,
                (uint)Marshal.SizeOf<FileInfo>(), actualFile ? 0x101u : 0x111u) != 0
            && info.Icon != IntPtr.Zero)
        {
            try
            {
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                return RememberFileIcon(key, bitmap);
            }
            finally { DestroyIcon(info.Icon); }
        }
        return RememberFileIcon(key, Unassigned);
    }

    private static ImageSource Badge(string color, string path, double strokeWidth = 1.6, Brush? symbolBrush = null)
    {
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
            null, new EllipseGeometry(new Point(8, 8), 7.3, 7.3)));
        drawing.Children.Add(new GeometryDrawing(null,
            new Pen(symbolBrush ?? Brushes.White, strokeWidth)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
            },
            Geometry.Parse(path)));
        var icon = new DrawingImage(drawing);
        icon.Freeze();
        return icon;
    }

    private static DrawingImage Outline(string color, string path)
    {
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        drawing.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), 2)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, Geometry.Parse(path)));
        var icon = new DrawingImage(drawing);
        icon.Freeze();
        return icon;
    }

    private static DrawingImage CreateUnassignedIcon()
    {
        var drawing = new DrawingGroup();
        var outline = new Pen(Brushes.SlateGray, 1);
        drawing.Children.Add(new GeometryDrawing(Brushes.WhiteSmoke, outline,
            Geometry.Parse("M3,1.5 L9,1.5 12.5,5 12.5,14.5 3,14.5 Z")));
        drawing.Children.Add(new GeometryDrawing(null, outline, Geometry.Parse("M9,1.5 L9,5 12.5,5")));
        drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(196, 47, 61)), null,
            new EllipseGeometry(new Point(11.8, 11.8), 3.8, 3.8)));
        drawing.Children.Add(new GeometryDrawing(null, new Pen(Brushes.White, 1.3),
            Geometry.Parse("M9.7,11.8 L13.9,11.8")));
        var icon = new DrawingImage(drawing);
        icon.Freeze();
        return icon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nuint SHGetFileInfo(string path, uint attributes, out FileInfo info, uint size, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}

