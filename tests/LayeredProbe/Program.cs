using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var opacity = args.Length > 0 ? double.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 0.0;
        var app = new Application();
        var window = new Window
        {
            Title = "BlurCast Stream Window",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Opacity = opacity,
            Width = 640,
            Height = 360,
            Left = 100,
            Top = 100,
            ShowInTaskbar = true,
            Content = new Border { Background = Brushes.White }
        };
        window.Show();
        app.Run();
    }
}

