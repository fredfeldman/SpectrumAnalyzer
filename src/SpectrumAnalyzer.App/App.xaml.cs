using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SpectrumAnalyzer.App;

public partial class App : Application
{
    /// <summary><c>--snapshot folder [part of a device name]</c> makes pictures of the program at work, and ends. Without a name it uses the simulated radio.</summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool snapshot = e.Args is ["--snapshot", ..] && e.Args.Length > 1;
        var window = new MainWindow(new MainViewModel(snapshot ? new AppSettings() : AppSettings.Load(), save: !snapshot));
        if (!snapshot)
        {
            window.Show();
            await window.Model.FindDevicesAsync();
            return;
        }

        Directory.CreateDirectory(e.Args[1]);
        var bindings = new BindingErrors();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        try
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -10000;
            window.ShowActivated = window.ShowInTaskbar = false;
            window.Show();
            await Snapshots(window, e.Args[1], e.Args.Length > 2 ? e.Args[2] : "Simulated");
            File.WriteAllLines(Path.Combine(e.Args[1], "bindings.txt"), bindings.Lines);
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(e.Args[1], "error.txt"), error.ToString()); }
        window.Close();
        Shutdown();
    }

    private static async Task Snapshots(MainWindow window, string folder, string device)
    {
        var model = window.Model;
        await model.FindDevicesAsync(device);
        model.Preset = model.Presets.First(p => p.Name.StartsWith("FM"));
        model.IsRunning = true;
        await Task.Delay(3500);
        model.AutoScale();
        model.PeakSearch();
        model.AddMarker();
        model.NextPeak();
        model.ShowMaxHold = true;
        model.ShowChannel = true;
        await Task.Delay(1500);
        await Save("fm-band");
        window.ShowLevelPane();
        await Task.Delay(500);
        await Save("level");
        foreach (var theme in MainViewModel.Themes.Skip(1))
        {
            model.Theme = theme.Name;
            await Task.Delay(500);
            await Save("theme-" + theme.Name);
        }
        model.Theme = MainViewModel.Themes[0].Name;
        model.ShowMaxHold = model.ShowChannel = false;
        model.ClearMarkers();
        System.Windows.Point At(double hz) => new(window.Spectrum.PositionOf(hz), window.Spectrum.PlotArea.Top + 40);
        window.SpectrumDrag.Press(At(96.8e6), shift: false);
        window.SpectrumDrag.Move(At(93e6));
        await Task.Delay(300);
        await Save("drag");
        window.SpectrumDrag.Release(At(93e6));
        await Task.Delay(1500);
        await Save("zoomed");
        model.ZoomBackCommand.Execute(null);
        await Task.Delay(1000);
        await Save("back");
        model.SetRange(915e6, 917e6);
        window.ShowBurstsPane();
        model.LogBursts = true;
        await Task.Delay(14000);
        model.AutoScale();
        model.SelectedBurstGroup = model.BurstGroups.FirstOrDefault();
        await Task.Delay(300);
        await Save("bursts");
        model.LogBursts = false;
        model.ClearBursts();
        model.FullRange();
        await Task.Delay(6000);
        model.AutoScale();
        model.PeakSearch();
        await Task.Delay(2500);
        await Save("full-range");

        async Task Save(string name)
        {
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.SystemIdle);
            Pictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), Path.Combine(folder, name + ".png"));
        }
    }

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Lines { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}

internal static class Pictures
{
    public static void Save(FrameworkElement element, string path)
    {
        double scale = VisualTreeHelper.GetDpi(element).DpiScaleX;
        var size = new Size(element.ActualWidth, element.ActualHeight);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle((Brush)element.FindResource("Ui.Brush.Window"), null, new Rect(size));
            context.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) }, null, new Rect(size));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        using var stream = File.Create(path);
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } }.Save(stream);
    }
}
