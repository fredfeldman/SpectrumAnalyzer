using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using RadioLibrary;
using RadioLibrary.Dsp;
using SpectrumAnalyzer.Devices;
using SpectrumAnalyzer.Engine;
using UILibrary.Wpf.Controls;
using UILibrary.Wpf.Theming;

namespace SpectrumAnalyzer.App;

/// <summary>A theme by its name in UILibrary, and as the menu calls it.</summary>
public sealed record ThemeChoice(string Name, string Title);

public sealed record Preset(string Name, double Start, double Stop)
{
    public override string ToString() => Name;
}

public sealed class MainViewModel : Observable
{
    private readonly AppSettings _settings;
    private readonly bool _save;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer;
    private readonly TraceAverage _average = new();
    private readonly TraceSteady _steadier = new();
    private long _steadied;
    private volatile bool _single;
    private readonly SemaphoreSlim _switching = new(1);
    private AnalyzerSession? _session;
    private volatile SweepFrame? _latest, _whole; // whole: the last one that was not on its way
    private volatile int _averageCount = 1;
    private volatile bool _resetAverage;
    private double _offset; // read by the thread of the device: a double is written in one piece on x64
    private int _traces;
    private long _rateSince = Stopwatch.GetTimestamp();
    private double _start, _stop;

    public MainViewModel(AppSettings settings, bool save = true)
    {
        (_settings, _save) = (settings, save);
        (_start, _stop) = (settings.Start, settings.Stop);
        if (!(_stop > _start)) (_start, _stop) = (88e6, 108e6);
        _rbw = RbwChoices.FirstOrDefault(c => c.Value == settings.Rbw) ?? RbwChoices[0];
        _window = WindowChoices.FirstOrDefault(c => c.Value.ToString() == settings.Window) ?? WindowChoices[0];
        _detector = DetectorChoices.FirstOrDefault(c => c.Value.ToString() == settings.Detector) ?? DetectorChoices[0];
        _palette = Palettes.FirstOrDefault(c => c.Name == settings.Palette) ?? Palettes[0];
        _averageCount = Math.Max(1, settings.AverageCount);
        _steady = SteadyChoices.FirstOrDefault(c => c.Value == settings.Steady) ?? SteadyChoices[1];
        _logBursts = settings.LogBursts;
        _burstRise = BurstRiseChoices.FirstOrDefault(c => c.Value == settings.BurstRise) ?? BurstRiseChoices[1];
        (_reference, _range, _theme) = (settings.ReferenceLevel, settings.LevelRange, Themes.Any(t => t.Name == settings.Theme) ? settings.Theme : Themes[0].Name);

        RunCommand = new(() => IsRunning = !IsRunning, () => IsConnected);
        SingleCommand = new(Single, () => IsConnected);
        RefreshCommand = new(async () => await FindDevicesAsync(), () => !IsBusy);
        FullRangeCommand = new(FullRange, () => IsConnected);
        ZoomBackCommand = new(ZoomBack, () => IsConnected && _zoomedFrom.Count > 0);
        ZoomInCommand = new(() => SetSpan(Center, Span / 2));
        ZoomOutCommand = new(() => SetSpan(Center, Span * 2));
        AutoScaleCommand = new(AutoScale, () => _latest is not null);
        PeakCommand = new(PeakSearch, () => _latest is not null);
        NextPeakCommand = new(NextPeak, () => _latest is not null);
        AddMarkerCommand = new(AddMarker);
        DeleteMarkerCommand = new(DeleteMarker, () => SelectedMarker is not null);
        ClearMarkersCommand = new(ClearMarkers, () => Markers.Count > 0);
        CenterMarkerCommand = new(() => SetSpan(SelectedMarker!.Hz, Span), () => SelectedMarker is not null);
        ClearBurstsCommand = new(ClearBursts, () => Bursts.Count > 0);
        ZoomToBurstCommand = new(ZoomToBurst, () => IsConnected && ChosenBurst is not null);
        _timer = new(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => { ShowNewBursts(); UpdateReadouts(); }, _dispatcher);
    }

    // ── Feeds ──

    /// <summary>Everything, also sweeps that are still on their way.</summary>
    public RfFeed SpectrumFeed { get; } = new();
    /// <summary>One line for each whole sweep.</summary>
    public RfFeed WaterfallFeed { get; } = new();
    /// <summary>The holds and the waterfall are of another span or device now.</summary>
    public event Action? HistoryCleared;
    public NotificationList Notifications { get; } = [];
    public SweepFrame? Latest => _latest;

    // ── Commands ──

    public Command RunCommand { get; }
    public Command SingleCommand { get; }
    public Command RefreshCommand { get; }
    public Command FullRangeCommand { get; }
    public Command ZoomBackCommand { get; }
    public Command ZoomInCommand { get; }
    public Command ZoomOutCommand { get; }
    public Command AutoScaleCommand { get; }
    public Command PeakCommand { get; }
    public Command NextPeakCommand { get; }
    public Command AddMarkerCommand { get; }
    public Command DeleteMarkerCommand { get; }
    public Command ClearMarkersCommand { get; }
    public Command CenterMarkerCommand { get; }
    public Command ClearBurstsCommand { get; }
    public Command ZoomToBurstCommand { get; }

    // ── Device ──

    public ObservableCollection<DeviceEntry> Devices { get; } = [];

    private DeviceEntry? _device;
    public DeviceEntry? Device
    {
        get => _device;
        set { if (Set(ref _device, value) && value is not null && !_finding) _ = OpenAsync(value); }
    }

    private bool _isBusy, _finding, _isConnected, _isRunning;
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    private string _busyText = "";
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }
    public bool IsConnected { get => _isConnected; private set => Set(ref _isConnected, value); }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (!Set(ref _isRunning, value && IsConnected)) return;
            Raise(nameof(RunText));
            Raise(nameof(RunGlyph));
            if (_isRunning) Restart(); else _session?.Stop();
        }
    }
    public string RunText => IsRunning ? "Stop" : "Run";
    public string RunGlyph => IsRunning ? Glyphs.Stop : Glyphs.Play;

    /// <param name="prefer">Part of a name. Null takes the device of the last time, or the first one.</param>
    public async Task FindDevicesAsync(string? prefer = null)
    {
        await _switching.WaitAsync();
        DeviceEntry? pick;
        try
        {
            (IsBusy, BusyText, _finding) = (true, "Looking for devices", true);
            await CloseAsync();
            var problems = new List<string>();
            var found = await Task.Run(() => DeviceCatalog.Find(problems.Add));
            Devices.Clear();
            foreach (var entry in found) Devices.Add(entry);
            foreach (string problem in problems) Notifications.Show(problem, Tone.Warning);
            pick = (prefer is null ? found.FirstOrDefault(d => d.Id == _settings.Device) : found.FirstOrDefault(d => d.Name.Contains(prefer, StringComparison.OrdinalIgnoreCase))) ?? found[0];
            Device = pick;
        }
        finally
        {
            _finding = IsBusy = false;
            _switching.Release();
        }
        await OpenAsync(pick);
    }

    private async Task OpenAsync(DeviceEntry entry)
    {
        await _switching.WaitAsync();
        try
        {
            if (Device != entry) return; // another one was chosen meanwhile
            bool run = IsRunning;
            (IsBusy, BusyText) = (true, "Opening " + entry.Name);
            await CloseAsync();
            var device = await Task.Run(entry.Open);
            var memory = MemoryOf(entry);
            _offset = memory.LevelOffset;
            Gains.Clear();
            for (int i = 0; i < device.Gains.Count; i++)
            {
                int index = i;
                var gain = device.Gains[i];
                double value = Math.Clamp(memory.Gains.GetValueOrDefault(gain.Name, gain.Default), gain.Minimum, gain.Maximum);
                device.SetGain(i, value);
                Gains.Add(new(gain, value, v => { device.SetGain(index, v); memory.Gains[gain.Name] = v; _resetBursts = true; }));
            }
            Inputs = device.Inputs;
            _input = Math.Clamp(memory.Input, 0, Math.Max(0, device.Inputs.Count - 1));
            if (device.Inputs.Count > 0) device.SetInput(_input);
            _session = new AnalyzerSession(device);
            _session.FrameReady += OnFrame;
            var session = _session;
            session.Failed += e => _dispatcher.BeginInvoke(() => OnFailed(session, e));
            session.Finished += () => _dispatcher.BeginInvoke(() => { if (_session == session) ShowStopped(); });
            _settings.Device = entry.Id;
            IsConnected = true;
            foreach (string name in new[] { nameof(Inputs), nameof(HasInputs), nameof(Input), nameof(LevelUnit), nameof(LevelOffset), nameof(MinimumMHz), nameof(MaximumMHz) }) Raise(name);
            if (device.Notice is { } notice) Notifications.Show(notice, Tone.Warning, device.Name);
            SetRange(_start, _stop);
            if (run) IsRunning = true;
        }
        catch (Exception e) when (e is DeviceException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Notifications.Show(e.Message, Tone.Danger, entry.Name);
        }
        finally
        {
            IsBusy = false;
            _switching.Release();
        }
    }

    private AppSettings.DeviceMemory MemoryOf(DeviceEntry entry)
    {
        if (!_settings.Devices.TryGetValue(entry.Id, out var memory)) _settings.Devices[entry.Id] = memory = new();
        return memory;
    }

    private async Task CloseAsync()
    {
        if (_session is not { } session) return;
        ShowStopped();
        _session = null;
        IsConnected = false;
        session.FrameReady -= OnFrame;
        await Task.Run(session.Dispose);
        _latest = _whole = null;
    }

    private void ShowStopped()
    {
        _isRunning = false;
        foreach (string name in new[] { nameof(IsRunning), nameof(RunText), nameof(RunGlyph) }) Raise(name);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private void OnFailed(AnalyzerSession session, Exception e)
    {
        if (_session != session) return;
        ShowStopped();
        Notifications.Show(e.Message, Tone.Danger, session.Device.Name);
    }

    /// <summary>When the window closes.</summary>
    public void Close(string layout)
    {
        _timer.Stop();
        _session?.Dispose();
        _session = null;
        if (!_save) return;
        (_settings.Start, _settings.Stop, _settings.Rbw, _settings.Window, _settings.Detector) = (_start, _stop, Rbw.Value, Window.Value.ToString(), Detector.Value.ToString());
        (_settings.AverageCount, _settings.ReferenceLevel, _settings.LevelRange, _settings.Palette, _settings.Theme) = (_averageCount, ReferenceLevel, LevelRange, Palette.Name, Theme);
        (_settings.Steady, _settings.LogBursts, _settings.BurstRise) = (Steady.Value, LogBursts, BurstRise.Value);
        _settings.Layout = layout;
        _settings.Save();
    }

    public string? Layout => _settings.Layout;

    // ── Frequency ──

    public double Center => (_start + _stop) / 2;
    public double Span => _stop - _start;
    public decimal MinimumMHz => (decimal)((_session?.Device.MinHz ?? 0) / 1e6);
    public decimal MaximumMHz => (decimal)((_session?.Device.MaxHz ?? 10e9) / 1e6);
    public decimal? CenterMHz { get => MHz(Center); set { if (value is { } v) SetSpan((double)v * 1e6, Span); else RaiseRange(); } }
    public decimal? SpanMHz { get => MHz(Span); set { if (value is { } v) SetSpan(Center, (double)v * 1e6); else RaiseRange(); } }
    public decimal? StartMHz { get => MHz(_start); set { if (value is { } v) SetRange((double)v * 1e6, Math.Max(_stop, (double)v * 1e6 + 1e4)); else RaiseRange(); } }
    public decimal? StopMHz { get => MHz(_stop); set { if (value is { } v) SetRange(Math.Min(_start, (double)v * 1e6 - 1e4), (double)v * 1e6); else RaiseRange(); } }
    private static decimal MHz(double hz) => Math.Round((decimal)hz / 1_000_000, 6);

    /// <summary>Keeps the centre. The span shrinks where the range of the device ends.</summary>
    public void SetSpan(double center, double span)
    {
        double min = _session?.Device.MinHz ?? 0, max = _session?.Device.MaxHz ?? 10e9;
        center = Math.Clamp(center, min, max);
        double half = Math.Min(span / 2, Math.Max(5e3, Math.Min(center - min, max - center)));
        SetRange(center - half, center + half);
    }

    public void SetRange(double start, double stop)
    {
        double min = _session?.Device.MinHz ?? 0, max = _session?.Device.MaxHz ?? 10e9;
        start = Math.Round(Math.Clamp(start, min, max - 1e4));
        stop = Math.Round(Math.Clamp(stop, start + 1e4, max));
        bool changed = (start, stop) != (_start, _stop);
        (_start, _stop) = (start, stop);
        RaiseRange();
        if (!changed) return;
        if (_preset is not null && (_preset.Start, _preset.Stop) != (start, stop)) { _preset = null; Raise(nameof(Preset)); }
        HistoryCleared?.Invoke();
        Restart();
    }

    private readonly Stack<(double Start, double Stop)> _zoomedFrom = new();

    /// <summary>To a range that was chosen with the mouse. <see cref="ZoomBack"/> undoes it.</summary>
    public void ZoomTo(double start, double stop)
    {
        var before = (_start, _stop);
        SetSpan((start + stop) / 2, stop - start);
        if (before == (_start, _stop)) return;
        _zoomedFrom.Push(before);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private void ZoomBack()
    {
        if (_zoomedFrom.TryPop(out var before)) SetRange(before.Start, before.Stop);
    }

    private void RaiseRange()
    {
        foreach (string name in new[] { nameof(Center), nameof(Span), nameof(CenterMHz), nameof(SpanMHz), nameof(StartMHz), nameof(StopMHz) }) Raise(name);
    }

    public void FullRange()
    {
        if (_session is { } s) SetRange(s.Device.MinHz, s.Device.MaxHz);
    }

    public IReadOnlyList<Preset> Presets { get; } =
    [
        new("Shortwave", 3e6, 30e6), new("FM broadcast", 88e6, 108e6), new("Airband", 118e6, 137e6), new("2 m amateur", 144e6, 148e6), new("Weather radio", 162.35e6, 162.6e6),
        new("70 cm amateur", 420e6, 450e6), new("ISM 433 MHz", 433e6, 435e6), new("UHF TV", 470e6, 608e6), new("ISM 902–928 MHz", 902e6, 928e6), new("ADS-B", 1087e6, 1093e6), new("GPS L1", 1565e6, 1586e6),
        new("Wi-Fi 2.4 GHz", 2.4e9, 2.5e9), new("Wi-Fi 5 GHz", 5.15e9, 5.85e9),
    ];
    private Preset? _preset;
    public Preset? Preset
    {
        get => _preset;
        set
        {
            if (value is null || value == _preset) return;
            if (_session is { } s && (value.Start < s.Device.MinHz || value.Stop > s.Device.MaxHz))
            {
                Notifications.Show($"{value.Name} is outside the range of the {s.Device.Name}.", Tone.Warning);
                _dispatcher.BeginInvoke(() => Raise());
                return;
            }
            _preset = value;
            Raise();
            SetRange(value.Start, value.Stop);
        }
    }

    // ── Resolution and trace ──

    public IReadOnlyList<Choice<double>> RbwChoices { get; } =
        [new("Automatic", 0), .. new[] { 100, 300, 1e3, 3e3, 10e3, 30e3, 100e3, 300e3, 1e6 }.Select(hz => new Choice<double>(Text.Bandwidth(hz), hz))];
    public IReadOnlyList<Choice<FftWindow>> WindowChoices { get; } =
        [new("Blackman-Harris: weak beside strong", FftWindow.BlackmanHarris), new("Hann: sharper", FftWindow.Hann), new("Flat top: exact level", FftWindow.FlatTop)];
    public IReadOnlyList<Choice<TraceDetector>> DetectorChoices { get; } =
        [new("Peak: hides no signal", TraceDetector.Peak), new("Average: noise and power", TraceDetector.Average), new("Sample", TraceDetector.Sample)];
    public IReadOnlyList<RfPalette> Palettes => RfPalette.All;

    private Choice<double> _rbw;
    public Choice<double> Rbw { get => _rbw; set { if (value is not null && Set(ref _rbw, value)) Restart(); } }
    private Choice<FftWindow> _window;
    public Choice<FftWindow> Window { get => _window; set { if (value is not null && Set(ref _window, value)) Restart(); } }
    private Choice<TraceDetector> _detector;
    public Choice<TraceDetector> Detector { get => _detector; set { if (value is not null && Set(ref _detector, value)) Restart(); } }
    private bool _fullBandwidth;
    public bool FullBandwidth { get => _fullBandwidth; set { if (Set(ref _fullBandwidth, value)) Restart(); } }
    public decimal? AverageCount { get => _averageCount; set { _averageCount = (int)(value ?? 1); _resetAverage = true; Raise(); } }

    public IReadOnlyList<Choice<double>> SteadyChoices { get; } = [new("Off", 0), new("A little", 0.25), new("More", 0.6), new("Most", 1.5)];
    private Choice<double> _steady; // read by the thread of the device
    /// <summary>Only for the trace that is drawn. Markers, measurements, the waterfall and files have the true levels.</summary>
    public Choice<double> Steady { get => _steady; set { if (value is not null) Set(ref _steady, value); } }

    private bool _showMaxHold, _showMinHold, _showPeaks = true, _showWaterfall = true;
    public bool ShowMaxHold { get => _showMaxHold; set => Set(ref _showMaxHold, value); }
    public bool ShowMinHold { get => _showMinHold; set => Set(ref _showMinHold, value); }
    public bool ShowPeaks { get => _showPeaks; set { if (Set(ref _showPeaks, value)) Raise(nameof(PeakLabelCount)); } }
    public int PeakLabelCount => ShowPeaks ? 6 : 0;
    public bool ShowWaterfall { get => _showWaterfall; set => Set(ref _showWaterfall, value); }

    // ── Level ──

    public ObservableCollection<GainRow> Gains { get; } = [];
    public IReadOnlyList<string> Inputs { get; private set; } = [];
    public bool HasInputs => Inputs.Count > 0;
    private int _input;
    public int Input
    {
        get => _input;
        set
        {
            if (value < 0 || !Set(ref _input, value) || _session is not { } s || Device is null) return;
            s.Device.SetInput(value);
            _resetBursts = true;
            MemoryOf(Device).Input = value;
        }
    }

    private double _reference, _range;
    public double ReferenceLevel { get => _reference; set { if (Set(ref _reference, value)) Raise(nameof(ReferenceDb)); } }
    public double LevelRange { get => _range; set { if (Set(ref _range, value)) Raise(nameof(RangeDb)); } }
    public decimal? ReferenceDb { get => Math.Round((decimal)_reference); set => ReferenceLevel = (double)(value ?? 0); }
    public decimal? RangeDb { get => Math.Round((decimal)_range); set => LevelRange = Math.Clamp((double)(value ?? 100), 10, 200); }
    /// <summary>With an offset, the user has related the levels to dBm.</summary>
    public string LevelUnit => _session?.Device.LevelUnit == "dBm" || _offset != 0 ? "dBm" : "dBFS";
    public decimal? LevelOffset
    {
        get => (decimal)_offset;
        set
        {
            double before = _offset;
            _offset = (double)(value ?? 0);
            if (Device is not null) MemoryOf(Device).LevelOffset = _offset;
            ReferenceLevel += _offset - before;
            _resetAverage = true;
            HistoryCleared?.Invoke();
            Raise();
            Raise(nameof(LevelUnit));
        }
    }

    private RfPalette _palette;
    public RfPalette Palette { get => _palette; set { if (value is not null) Set(ref _palette, value); } }
    /// <summary>Those of UILibrary, without the one for paper reports.</summary>
    public static IReadOnlyList<ThemeChoice> Themes { get; } =
    [
        new(ThemeManager.ModernDark, "_Dark"), new(ThemeManager.ModernLight, "_Light"), new(ThemeManager.Spectrum, "_Spectrum"), new(ThemeManager.RadioConsole, "_Radio console"),
        new(ThemeManager.ControlRoom, "_Control room"), new(ThemeManager.Workbench, "_Workbench"), new(ThemeManager.Paper, "_Paper"), new(ThemeManager.Bridge, "_Bridge"),
        new(ThemeManager.Hologram, "_Hologram"), new(ThemeManager.Starship, "S_tarship"), new(ThemeManager.HighContrastDark, "High co_ntrast"),
    ];

    private string _theme;
    public string Theme { get => _theme; set => Set(ref _theme, value); }

    /// <summary>Fits the scale to the trace, with room above it for the labels.</summary>
    public void AutoScale()
    {
        if (_latest is not { } f) return;
        var levels = f.Levels.Where(v => !float.IsNaN(v)).Order().ToArray();
        if (levels.Length == 0) return;
        double top = Math.Ceiling((levels[^1] + 20) / 5) * 5, bottom = Math.Floor((levels[levels.Length / 4] - 10) / 5) * 5;
        ReferenceLevel = top;
        LevelRange = Math.Max(30, top - bottom);
    }

    // ── Sweeping ──

    private AnalyzerSettings Request => new(_start, _stop, Rbw.Value, Window.Value, Detector.Value, FullBandwidth);

    private void Restart()
    {
        _resetAverage = _resetBursts = true;
        _whole = null;
        if (!IsRunning) return;
        _single = false;
        _session?.Start(Request);
    }

    private void Single()
    {
        if (_session is not { } session) return;
        _isRunning = _single = true;
        foreach (string name in new[] { nameof(IsRunning), nameof(RunText), nameof(RunGlyph) }) Raise(name);
        session.Start(Request, single: true);
    }

    /// <summary>On the thread of the device.</summary>
    private void OnFrame(SweepFrame frame)
    {
        if (_resetAverage) { _resetAverage = false; _average.Reset(); _steadier.Reset(); }
        FindBursts(frame);
        _average.Count = _averageCount;
        // A half-made sweep would jump against the average.
        if (!frame.Complete && _average.Count > 1 && _latest is { Complete: true } now && now.StartHz == frame.StartHz && now.StepHz == frame.StepHz) return;
        var shown = _average.Add(frame);
        float offset = (float)_offset;
        if (offset != 0) shown = shown with { Levels = Array.ConvertAll(shown.Levels, v => v + offset) };
        _latest = shown;
        double span = shown.StopHz - shown.StartHz, center = shown.StartHz + span / 2;
        long came = Stopwatch.GetTimestamp();
        // After a single sweep nothing comes that the trace could follow, so it shows as it is.
        SpectrumFeed.Push(_steadier.Add(shown, Stopwatch.GetElapsedTime(_steadied, came).TotalSeconds, _single ? 0 : _steady.Value), center, span);
        _steadied = came;
        if (!frame.Complete) return;
        _whole = shown;
        WaterfallFeed.Push(shown.Levels, center, span);
        Interlocked.Increment(ref _traces);
    }

    // ── Markers ──

    public ObservableCollection<MarkerRow> Markers { get; } = [];
    private MarkerRow? _selectedMarker;
    public MarkerRow? SelectedMarker { get => _selectedMarker; set { if (Set(ref _selectedMarker, value)) ShowMarks(); } }
    private IReadOnlyList<RfMarker> _marks = [];
    public IReadOnlyList<RfMarker> Marks { get => _marks; private set => Set(ref _marks, value); }
    private IReadOnlyList<RfBand> _bands = [];
    public IReadOnlyList<RfBand> Bands { get => _bands; private set => Set(ref _bands, value); }

    private void ShowMarks()
    {
        Marks = [.. Markers.Select(m => new RfMarker(m.Hz, m.Name))];
        ShowBands();
        UpdateReadouts();
    }

    private static readonly System.Windows.Media.Brush ChoiceBrush = MakeChoiceBrush();
    private static System.Windows.Media.Brush MakeChoiceBrush()
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 80, 160, 255));
        brush.Freeze();
        return brush;
    }

    private void ShowBands((double Start, double Stop)? choice = null)
    {
        var bands = new List<RfBand>();
        if (ShowChannel) bands.Add(new(ChannelCenter - _channelWidth / 2, ChannelCenter + _channelWidth / 2, "Channel"));
        if (ChosenBurst is { } b) bands.Add(new(b.Center - b.Width / 2, b.Center + b.Width / 2, "Burst"));
        if (choice is { } c) bands.Add(new(c.Start, c.Stop, Text.Bandwidth(c.Stop - c.Start), ChoiceBrush));
        Bands = bands;
    }

    /// <summary>The range that the mouse is choosing.</summary>
    public void ShowChoice(double start, double stop) => ShowBands((start, stop));
    public void HideChoice() => ShowBands();

    /// <summary>Moves the chosen marker, or makes the first one.</summary>
    public void PlaceMarker(double hz)
    {
        if (SelectedMarker is null) { AddMarkerAt(hz); return; }
        SelectedMarker.Hz = hz;
        ShowMarks();
    }

    public void AddMarkerAt(double hz)
    {
        int number = Enumerable.Range(1, 99).First(n => Markers.All(m => m.Number != n));
        var marker = new MarkerRow(number, hz);
        int at = Markers.Count(m => m.Number < number);
        Markers.Insert(at, marker);
        SelectedMarker = marker;
        ShowMarks();
    }

    public void AddMarker() => AddMarkerAt(_latest is { } f && Measure.Peak(f) is >= 0 and var i ? f.FrequencyAt(i) : Center);

    private void DeleteMarker()
    {
        int at = Markers.IndexOf(SelectedMarker!);
        if (at < 0) return;
        Markers.RemoveAt(at);
        SelectedMarker = Markers.Count > 0 ? Markers[Math.Min(at, Markers.Count - 1)] : null;
        ShowMarks();
    }

    public void ClearMarkers()
    {
        Markers.Clear();
        SelectedMarker = null;
        ShowMarks();
    }

    public void PeakSearch()
    {
        if (_latest is { } f && Measure.Peak(f) is >= 0 and var i) PlaceMarker(f.FrequencyAt(i));
    }

    /// <summary>The strongest peak below the one the marker is at.</summary>
    public void NextPeak()
    {
        if (_latest is not { } f) return;
        if (SelectedMarker is null) { PeakSearch(); return; }
        var peaks = Measure.Peaks(f, most: 100);
        if (peaks.Count == 0) return;
        int here = f.IndexOf(SelectedMarker.Hz);
        // The trace has moved since, so take the nearest peak as the present one.
        int now = peaks.IndexOf(peaks.MinBy(p => Math.Abs(p - here)));
        PlaceMarker(f.FrequencyAt(peaks[(now + 1) % peaks.Count]));
    }

    private bool _showChannel;
    private double _channelWidth = 200e3;
    public bool ShowChannel { get => _showChannel; set { if (Set(ref _showChannel, value)) ShowMarks(); } }
    public decimal? ChannelKHz { get => (decimal)(_channelWidth / 1e3); set { _channelWidth = Math.Max(100, (double)(value ?? 200) * 1e3); Raise(); ShowMarks(); } }
    private double ChannelCenter => SelectedMarker?.Hz ?? Center;
    private string _channelPower = "–", _channelDensity = "–", _channelOccupied = "–";
    public string ChannelPower { get => _channelPower; private set => Set(ref _channelPower, value); }
    public string ChannelDensity { get => _channelDensity; private set => Set(ref _channelDensity, value); }
    public string ChannelOccupied { get => _channelOccupied; private set => Set(ref _channelOccupied, value); }

    // ── Bursts ──

    private const int MostBursts = 5000;
    private readonly BurstDetector _burstDetector = new(); // only on the thread of the device
    private readonly ConcurrentQueue<BurstRow> _newBursts = new();
    private readonly BurstGroups _burstGroups = new();
    private readonly Dictionary<BurstGroup, BurstGroupRow> _burstGroupRows = [];
    private volatile bool _logBursts, _resetBursts, _burstsReady, _burstsGapless;
    private long _burstsLost = -LostNoteTime;
    private const int LostNoteTime = 5000;

    /// <summary>Newest first.</summary>
    public ObservableCollection<BurstRow> Bursts { get; } = [];
    public ObservableCollection<BurstGroupRow> BurstGroups { get; } = [];
    public IReadOnlyList<Choice<double>> BurstRiseChoices { get; } = [new("8 dB: finds more", 8), new("10 dB", 10), new("15 dB", 15), new("20 dB: only strong ones", 20)];
    private Choice<double> _burstRise;
    public Choice<double> BurstRise { get => _burstRise; set { if (value is not null) Set(ref _burstRise, value); } }
    public bool LogBursts
    {
        get => _logBursts;
        set
        {
            if (value == _logBursts) return;
            _resetBursts = true;
            _logBursts = value;
            Raise();
            UpdateBurstNote();
        }
    }
    private string _burstNote = "";
    public string BurstNote { get => _burstNote; private set => Set(ref _burstNote, value); }

    private BurstRow? _selectedBurst;
    private BurstGroupRow? _selectedBurstGroup;
    /// <summary>One of the two lists has the choice.</summary>
    public BurstRow? SelectedBurst
    {
        get => _selectedBurst;
        set
        {
            if (!Set(ref _selectedBurst, value)) return;
            if (value is not null) SelectedBurstGroup = null;
            ShowBands();
        }
    }
    public BurstGroupRow? SelectedBurstGroup
    {
        get => _selectedBurstGroup;
        set
        {
            if (!Set(ref _selectedBurstGroup, value)) return;
            if (value is not null) SelectedBurst = null;
            ShowBands();
        }
    }
    private (double Center, double Width)? ChosenBurst =>
        _selectedBurst is { } b ? (b.Burst.Center, b.Burst.Width) : _selectedBurstGroup is { } g ? (g.Group.Center, g.Group.Width) : null;

    /// <summary>On the thread of the device.</summary>
    private void FindBursts(SweepFrame frame)
    {
        if (_resetBursts) { _resetBursts = false; _burstDetector.Reset(); }
        if (!_logBursts || !frame.Complete || _single) return;
        _burstDetector.Rise = _burstRise.Value;
        var found = _burstDetector.Add(frame);
        (_burstsReady, _burstsGapless) = (_burstDetector.Ready, frame.Gapless || frame.Lost);
        if (frame.Lost) _burstsLost = Environment.TickCount64;
        if (found.Count == 0) return;
        double offset = _offset;
        string unit = LevelUnit;
        foreach (var burst in found) _newBursts.Enqueue(new(burst with { Level = burst.Level + offset }, unit));
    }

    private void ShowNewBursts()
    {
        UpdateBurstNote();
        while (_newBursts.TryDequeue(out var row))
        {
            Bursts.Insert(0, row);
            if (Bursts.Count > MostBursts) Bursts.RemoveAt(Bursts.Count - 1);
            var group = _burstGroups.Add(row.Burst, out var dropped);
            if (dropped is not null && _burstGroupRows.Remove(dropped, out var old)) BurstGroups.Remove(old);
            if (_burstGroupRows.TryGetValue(group, out var known)) { known.Update(); continue; }
            _burstGroupRows[group] = known = new(group);
            BurstGroups.Insert(BurstGroups.Count(g => g.Group.Center < group.Center), known);
        }
    }

    private void UpdateBurstNote() => BurstNote =
        !LogBursts ? "" :
        !IsRunning ? "Stopped." :
        !_burstsReady || _resetBursts ? "Learning what is usual here…" :
        Environment.TickCount64 - Volatile.Read(ref _burstsLost) < LostNoteTime ? "The computer is too slow for this span, so some bursts are missed. Choose a smaller span." :
        _burstsGapless ? "Watching all of the span, all the time." :
        "The radio hops over this span, so it misses many short bursts. Choose a smaller span, or Full bandwidth without gaps.";

    public void ClearBursts()
    {
        _newBursts.Clear();
        (SelectedBurst, SelectedBurstGroup) = (null, null);
        Bursts.Clear();
        BurstGroups.Clear();
        _burstGroups.Clear();
        _burstGroupRows.Clear();
    }

    private void ZoomToBurst()
    {
        if (ChosenBurst is not { } b) return;
        double half = Math.Max(50e3, 2.5 * b.Width);
        ZoomTo(b.Center - half, b.Center + half);
    }

    public void ExportBursts(string path) => SaveFile(path, "The bursts are saved.", "The bursts are not saved",
        file => Engine.BurstGroups.WriteCsv(file, Bursts.Reverse().Select(r => r.Burst), Bursts.Count > 0 ? Bursts[0].Unit : LevelUnit));

    // ── Readouts ──

    private string _status = "", _rbwText = "–", _sweepText = "–", _rateText = "–";
    private bool _overload;
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string RbwText { get => _rbwText; private set => Set(ref _rbwText, value); }
    public string SweepText { get => _sweepText; private set => Set(ref _sweepText, value); }
    public string RateText { get => _rateText; private set => Set(ref _rateText, value); }
    public bool Overload { get => _overload; private set => Set(ref _overload, value); }

    private void UpdateReadouts()
    {
        double passed = Stopwatch.GetElapsedTime(_rateSince).TotalSeconds;
        if (passed >= 1)
        {
            RateText = IsRunning ? $"{Interlocked.Exchange(ref _traces, 0) / passed:0.#}/s" : "–";
            _rateSince = Stopwatch.GetTimestamp();
        }
        var f = _latest;
        Status = f is null ? IsConnected ? "Ready" : "No device" : f.Method;
        RbwText = f is null ? "–" : Text.Bandwidth(f.Rbw);
        SweepText = _whole is { } whole ? Text.Time(whole.SweepTime) : f is { Complete: false } ? Text.Time(f.SweepTime) + "…" : "–";
        Overload = IsRunning && f is { Overload: true };
        foreach (var m in Markers)
        {
            m.Level = f is null || m.Hz < f.StartHz || m.Hz >= f.StopHz ? double.NaN : f.Levels[f.IndexOf(m.Hz)];
            var first = Markers[0];
            m.Delta = m == first ? "" : (m.Hz >= first.Hz ? "+" : "−") + Text.Frequency(Math.Abs(m.Hz - first.Hz));
            m.DeltaLevel = m == first || double.IsNaN(m.Level - first.Level) ? "" : $"{m.Level - first.Level:+0.0;−0.0;0.0}";
        }
        var channel = ShowChannel && f is not null ? Measure.Channel(f, ChannelCenter - _channelWidth / 2, ChannelCenter + _channelWidth / 2) : null;
        ChannelPower = channel is null ? "–" : $"{channel.Power:0.0} {LevelUnit}";
        ChannelDensity = channel is null ? "–" : $"{channel.Density:0.0} {LevelUnit}/Hz";
        ChannelOccupied = channel is null ? "–" : Text.Bandwidth(channel.Occupied);
    }

    public void ExportCsv(string path)
    {
        if (_latest is { } f) SaveFile(path, "The trace is saved.", "The trace is not saved", file => Measure.WriteCsv(file, f, LevelUnit));
    }

    private void SaveFile(string path, string done, string failed, Action<StreamWriter> write)
    {
        try
        {
            using (var file = new StreamWriter(path)) write(file);
            Notifications.Show(done, Tone.Success);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notifications.Show(e.Message, Tone.Danger, failed); }
    }
}
