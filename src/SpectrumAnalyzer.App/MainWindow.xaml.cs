using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using RadioLibrary;
using UILibrary.Wpf.Controls;
using UILibrary.Wpf.Theming;

namespace SpectrumAnalyzer.App;

public partial class MainWindow : UiWindow
{
    private GridLength _waterfallHeight = new(2, GridUnitType.Star);

    public MainWindow(MainViewModel model)
    {
        Model = model;
        InitializeComponent();
        DataContext = model;
        foreach (var theme in MainViewModel.Themes)
        {
            var item = new MenuItem { Header = theme.Title, Tag = theme.Name };
            item.Click += (_, _) => model.Theme = theme.Name;
            ThemeMenu.Items.Add(item);
        }
        ApplyTheme();
        model.PropertyChanged += OnModelChanged;
        SpectrumDrag = new(Spectrum, model.ShowChoice, model.HideChoice, model.ZoomTo);
        _ = new DragZoom(Waterfall, model.ShowChoice, model.HideChoice, model.ZoomTo);
        model.HistoryCleared += () =>
        {
            Spectrum.ResetView();
            Spectrum.ClearHold();
        };
        try { if (model.Layout is { } layout) Host.LoadLayout(layout); }
        catch (InvalidDataException) { } // it starts as new
    }

    public MainViewModel Model { get; }
    internal DragZoom SpectrumDrag { get; }

    internal void ShowLevelPane() => Host.Activate(LevelPane);
    internal void ShowBurstsPane() => Host.Activate(BurstsPane);

    private void ApplyTheme()
    {
        ThemeManager.Apply(Application.Current, Model.Theme);
        foreach (MenuItem item in ThemeMenu.Items) item.IsChecked = (string)item.Tag == Model.Theme;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Theme)) ApplyTheme();
        if (e.PropertyName != nameof(MainViewModel.ShowWaterfall)) return;
        if (!Model.ShowWaterfall) _waterfallHeight = WaterfallRow.Height;
        WaterfallRow.Height = Model.ShowWaterfall ? _waterfallHeight : new GridLength(0);
        Waterfall.Visibility = Splitter.Visibility = Model.ShowWaterfall ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFrequencyClick(object? sender, FrequencyClickEventArgs e)
    {
        if (e.Button == MouseButton.Left) Model.PlaceMarker(e.Frequency);
        else if (e.Button == MouseButton.Right) Model.AddMarkerAt(e.Frequency);
        else return;
        e.Handled = true;
    }

    private void OnSweepView(object sender, RoutedEventArgs e) => Model.SetRange(Spectrum.ViewStart, Spectrum.ViewStart + Spectrum.ViewSpan);
    private void OnClearHolds(object sender, RoutedEventArgs e) => Spectrum.ClearHold();
    private void OnResetLayout(object sender, RoutedEventArgs e) => Host.ResetLayout();

    private void OnExportCsv(object sender, RoutedEventArgs e)
    {
        if (Model.Latest is null) { Model.Notifications.Show("There is no trace yet. Run a sweep first."); return; }
        var dialog = new SaveFileDialog { Filter = "CSV files (*.csv)|*.csv", FileName = $"Trace {DateTime.Now:yyyy-MM-dd HHmmss}.csv" };
        if (dialog.ShowDialog(this) == true) Model.ExportCsv(dialog.FileName);
    }

    private void OnExportBursts(object sender, RoutedEventArgs e)
    {
        if (Model.Bursts.Count == 0) { Model.Notifications.Show("There are no bursts in the list yet. Turn on Log bursts in the Bursts pane."); return; }
        var dialog = new SaveFileDialog { Filter = "CSV files (*.csv)|*.csv", FileName = $"Bursts {DateTime.Now:yyyy-MM-dd HHmmss}.csv" };
        if (dialog.ShowDialog(this) == true) Model.ExportBursts(dialog.FileName);
    }

    private void OnSavePicture(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "PNG pictures (*.png)|*.png", FileName = $"Spectrum {DateTime.Now:yyyy-MM-dd HHmmss}.png" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Pictures.Save(Displays, dialog.FileName);
            Model.Notifications.Show("The picture is saved.", Tone.Success);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Model.Notifications.Show(error.Message, Tone.Danger, "The picture is not saved"); }
    }

    protected override void OnClosed(EventArgs e)
    {
        Model.Close(Host.SaveLayout());
        base.OnClosed(e);
    }
}
