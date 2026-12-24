using System.Globalization;
using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer.App;

/// <summary>A gain with its slider.</summary>
public sealed class GainRow(GainControl control, double value, Action<double> changed) : Observable
{
    private double _value = Math.Clamp(value, control.Minimum, control.Maximum);

    public string Name => control.Name;
    public double Minimum => control.Minimum;
    public double Maximum => control.Maximum;
    public double Step => control.Step;
    public string Text => control.TextOf(_value);
    public double Value
    {
        get => _value;
        set
        {
            if (!Set(ref _value, value)) return;
            Raise(nameof(Text));
            changed(value);
        }
    }
}

public sealed class MarkerRow(int number, double hz) : Observable
{
    private double _hz = hz;
    private double _level = double.NaN;
    private string _delta = "", _deltaLevel = "";

    public string Name => "M" + number;
    public int Number => number;
    public double Hz { get => _hz; set { if (Set(ref _hz, value)) Raise(nameof(Frequency)); } }
    public double Level { get => _level; set { if (Set(ref _level, value)) Raise(nameof(LevelText)); } }
    public string Frequency => Text.Frequency(_hz);
    public string LevelText => double.IsNaN(_level) ? "–" : $"{_level:0.0}";
    /// <summary>From the first marker.</summary>
    public string Delta { get => _delta; set => Set(ref _delta, value); }
    public string DeltaLevel { get => _deltaLevel; set => Set(ref _deltaLevel, value); }
}

public sealed class BurstRow(Burst burst, string unit)
{
    public Burst Burst => burst;
    public string Unit => unit;
    public string Time => burst.Start.ToLocalTime().ToString("HH:mm:ss.f", CultureInfo.CurrentCulture);
    public string Frequency => Text.Frequency(burst.Center);
    public string Width => Text.Bandwidth(Math.Round(burst.Width / 100) * 100);
    /// <summary>One trace tells only the most it can be.</summary>
    public string Length => (burst.Traces == 1 ? "≤ " : "") + Text.Time(burst.Length);
    public string Level => $"{burst.Level:0.0}";
}

public sealed class BurstGroupRow(BurstGroup group) : Observable
{
    public BurstGroup Group => group;
    public string Frequency => Text.Frequency(group.Center);
    public string Width => Text.Bandwidth(Math.Round(group.Width / 100) * 100);
    public int Count => group.Count;
    public string Level => $"{group.Level:0.0}";
    public string Last => group.Last.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
    public string Period => group.Period is { } p ? $"{p.TotalSeconds:0.0#} s" : "";
    public double PeriodSeconds => group.Period?.TotalSeconds ?? double.PositiveInfinity;

    public void Update() => Raise(""); // all of them
}

internal static class Text
{
    public static string Frequency(double hz) => Math.Abs(hz) switch
    {
        >= 1e9 => (hz / 1e9).ToString("0.000 000 0", CultureInfo.CurrentCulture) + " GHz",
        >= 1e6 => (hz / 1e6).ToString("0.000 0", CultureInfo.CurrentCulture) + " MHz",
        >= 1e3 => (hz / 1e3).ToString("0.00", CultureInfo.CurrentCulture) + " kHz",
        _ => hz.ToString("0", CultureInfo.CurrentCulture) + " Hz",
    };

    public static string Bandwidth(double hz) => hz switch { >= 1e6 => $"{hz / 1e6:0.##} MHz", >= 1e3 => $"{hz / 1e3:0.##} kHz", _ => $"{hz:0.#} Hz" };
    public static string Time(TimeSpan t) => t.TotalSeconds >= 1 ? $"{t.TotalSeconds:0.0} s" : $"{t.TotalMilliseconds:0} ms";
}
