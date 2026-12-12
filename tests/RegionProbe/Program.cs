using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr h, IntPtr r, bool redraw);

    [STAThread]
    private static void Main()
    {
        var app = new Application();
        var window = new Window
        {
            Title = "BlurCast Stream Window",
            WindowStyle = WindowStyle.None,
            Width = 640,
            Height = 360,
            Left = 100,
            Top = 100,
            ShowInTaskbar = true,
            Background = Brushes.White,
            Content = new Border { Background = Brushes.White }
        };

        var timer = new DispatcherTimer { Interval = System.TimeSpan.FromMilliseconds(100) };
        var hue = 0;
        timer.Tick += (_, _) =>
        {
            hue = (hue + 37) % 360;
            window.Background = new SolidColorBrush(ColorFromHue(hue));
        };
        timer.Start();
        window.Show();
        var cover = new Window
        {
            Title = "Cover",
            WindowStyle = WindowStyle.None,
            Background = Brushes.Black,
            Topmost = true,
            Left = 0, Top = 0, Width = 1000, Height = 900
        };
        cover.Show();
        app.Run();
    }

    private static Color ColorFromHue(int hue)
    {
        var h = hue / 60.0;
        var x = 1 - Math.Abs(h % 2 - 1);
        double r = 0, g = 0, b = 0;
        if (h < 1) { r = 1; g = x; }
        else if (h < 2) { r = x; g = 1; }
        else if (h < 3) { g = 1; b = x; }
        else if (h < 4) { g = x; b = 1; }
        else if (h < 5) { r = x; b = 1; }
        else { r = 1; b = x; }
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }
}

