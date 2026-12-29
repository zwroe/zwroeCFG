using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rebind.Views;

namespace Rebind;

internal static class Preview
{
    internal static void Render()
    {
        var window = new MainWindow();
        var page = window.Mapper;
        Draw(page, "movement", 862, 600);
        Draw(page, "compact", 716, 460);
        Draw(page, "wide", 1280, 720);
        page.TechniquesTab.IsChecked = true;
        Draw(page, "techniques", 862, 600);
        page.UtilitiesTab.IsChecked = true;
        Draw(page, "utilities", 862, 600);
        page.SystemTab.IsChecked = true;
        Draw(page, "system", 862, 600);
        window.Close();
        var config = App.ConfigManager.LoadConfig();
        var setup = new SetupWindow(config, false);
        var checks = Services.SetupVerifier.Run(config, true, true, true);
        foreach (var check in checks) Console.WriteLine($"{check.Name} {check.Status} {check.Detail}");
        setup.ShowResults(checks);
        Draw((FrameworkElement)setup.Content, "setup", (int)setup.Width, (int)setup.Height);
        setup.Close();
        var test = new InputTestWindow(App.KeyMapper!.InputTrace);
        Draw((FrameworkElement)test.Content, "input-test", (int)test.Width, (int)test.Height);
        test.CaptureButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        App.KeyMapper.InputTrace.Record("Input", "W down");
        App.KeyMapper.InputTrace.RecordStick(0, 32767);
        test.CaptureButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        test.ShowRotationTiming(new Services.RotationAverages(11, 14, 69, 63));
        Draw((FrameworkElement)test.Content, "trace", (int)test.Width, (int)test.Height);
        Draw((FrameworkElement)test.Content, "trace-compact", (int)test.MinWidth, (int)test.MinHeight);
        test.Close();
    }

    private static void Draw(FrameworkElement view, string name, int width, int height)
    {
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        encoder.Save(output);
    }
}
