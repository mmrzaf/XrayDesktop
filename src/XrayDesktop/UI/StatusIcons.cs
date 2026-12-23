using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace XrayDesktop.UI;

// The app icon, and the same mark in a status color for the notification area.
internal static class StatusIcons
{
    internal static readonly Icon App = LoadApp();
    internal static readonly Icon Off = Create(Color.FromArgb(120, 120, 120));
    internal static readonly Icon Busy = Create(Color.FromArgb(214, 140, 0));
    internal static readonly Icon On = Create(Color.FromArgb(24, 140, 68));

    private static Icon LoadApp()
    {
        using var stream = typeof(StatusIcons).Assembly.GetManifestResourceStream("app.ico")
            ?? throw new InvalidOperationException("The application icon is missing.");
        return new Icon(stream);
    }

    private static Icon Create(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(color);
            using var stroke = new Pen(Color.White, 4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            graphics.FillEllipse(fill, 1, 1, 30, 30);
            graphics.DrawLine(stroke, 9f, 16f, 22f, 16f);
            graphics.DrawLines(stroke, [new PointF(16.5f, 10f), new PointF(22.5f, 16f), new PointF(16.5f, 22f)]);
        }
        var handle = bitmap.GetHicon();
        try
        {
            // The clone owns its own handle and keeps the full color depth.
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { _ = DestroyIcon(handle); }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
