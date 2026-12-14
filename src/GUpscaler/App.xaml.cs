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
                        using var hiddenSource = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("GUpscaler offscreen check") { Width = 1000, Height = 900, WindowStyle = 0, ExtendedWindowStyle = 0x08000080, PositionX = -32000, PositionY = -32000 });
                        hiddenSource.RootVisual = content;
                        foreach (var view in new (int Step, string Suffix, int Width, int Height, bool Advanced)[] { (0, ".videos.png", 1000, 900, false), (1, ".png", 1000, 900, false), (2, ".output.png", 1000, 900, false), (1, ".advanced.png", 760, 650, true), (2, ".small.png", 760, 650, false) })
                        {
                            window.PrepareRenderStep(view.Step, view.Advanced);
                            content.Measure(new Size(view.Width, view.Height));
                            content.Arrange(new Rect(0, 0, view.Width, view.Height));
                            content.UpdateLayout();
                            await Task.Delay(180);
                            window.VerifyRenderLayout(content, view.Height);
                            var bitmap = new RenderTargetBitmap(view.Width, view.Height, 96, 96, PixelFormats.Pbgra32);
                            bitmap.Render(content);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using var file = File.Create(Path.ChangeExtension(e.Args[1], null) + view.Suffix);
                            encoder.Save(file);
                        }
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
