using System.Windows;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GUpscaler;

public partial class App : Application
{
    private Mutex? runningMutex;
    protected override void OnStartup(StartupEventArgs e)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        base.OnStartup(e);
        if (e.Args is not ["--render-ui", _]) runningMutex = new Mutex(false, @"Local\GUpscaler.Running");
        try
        {
            var window = new MainWindow(e.Args.Length == 2 && e.Args[0] == "--render-ui");
            MainWindow = window;
            if (e.Args.Length == 2 && e.Args[0] == "--render-ui")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await window.InitializeTools();
                        await window.VerifyAndPrepareRender(Path.GetFullPath(e.Args[1]));
                        window.FreezeForRender();
                        var content = (FrameworkElement)window.Content;
                        window.Content = null;
                        content.Resources.MergedDictionaries.Add(window.Resources);
                        if (content is System.Windows.Controls.Control control)
                        {
                            control.FontFamily = window.FontFamily;
                            control.FontSize = window.FontSize;
                            control.Foreground = window.Foreground;
                            control.Background = window.Background;
                        }
                        using var hiddenSource = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("GUpscaler offscreen check") { Width = 1000, Height = 1200, WindowStyle = 0, ExtendedWindowStyle = 0x08000080, PositionX = -32000, PositionY = -32000 });
                        hiddenSource.RootVisual = content;
                        await Task.Delay(180);
                        content.Measure(new Size(1000, 1200));
                        content.Arrange(new Rect(0, 0, 1000, 1200));
                        content.UpdateLayout();
                        var bitmap = new RenderTargetBitmap(1000, 1200, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(content);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(e.Args[1]);
                        encoder.Save(file);
                        Shutdown(0);
                    }
                    catch (Exception error) { File.WriteAllText(e.Args[1] + ".error.txt", error.ToString()); Shutdown(1); }
                });
            }
            else
                window.Show();
        }
        catch (Exception error) { if (e.Args.Length == 2 && e.Args[0] == "--render-ui") File.WriteAllText(e.Args[1] + ".error.txt", error.ToString()); else MessageBox.Show(error.Message, Preferences.AppName, MessageBoxButton.OK, MessageBoxImage.Error); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        runningMutex?.Dispose();
        base.OnExit(e);
    }
}
