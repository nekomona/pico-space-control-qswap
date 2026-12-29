using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;

namespace InputLab;

public partial class Rig : Viewbox
{
    public Rig() => InitializeComponent();
}

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var single = new Mutex(true, @"Local\PicoSpaceInputLab", out bool first);
        if (!first) {
#if LIVE_TEST
            if (args.Contains("--live-test")) { Environment.ExitCode = 2; return; }
#endif
            MessageBox.Show("Input Lab is already open.", "Input Lab");
            return;
        }
        var app = new Application();
        var window = new MainWindow();
#if LIVE_TEST
        if (args.Contains("--live-test")) window.PrepareLiveTest();
#endif
        if (args.Contains("--preview")) {
            if (args.Contains("--tests")) window.Loaded += (_, _) => window.TestsTab.IsChecked = true;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -10000;
            window.Loaded += async (_, _) => {
                await Task.Delay(2200);
                var view = (FrameworkElement)window.Content;
                var frame = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                frame.Render(view);
                var image = new PngBitmapEncoder();
                image.Frames.Add(BitmapFrame.Create(frame));
                using var output = File.Create(args.Contains("--tests") ? "tests.png" :
                    args.Contains("--position") ? "position.png" : "preview.png");
                image.Save(output);
                window.Close();
            };
        }
        app.Run(window);
    }
}
