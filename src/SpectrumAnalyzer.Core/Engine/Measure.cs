using System.Globalization;

namespace SpectrumAnalyzer.Engine;

/// <summary>Power in a range of frequencies.</summary>
/// <param name="Power">In dB, over the whole range.</param>
/// <param name="Density">In dB per Hz.</param>
/// <param name="Occupied">In Hz: the width that has 99 % of the power.</param>
public sealed record ChannelResult(double Power, double Density, double Occupied);

/// <summary>Reads values from a trace.</summary>
public static class Measure
{
    /// <summary>The strongest point between two frequencies, or -1.</summary>
    public static int Peak(SweepFrame f, double fromHz = double.NegativeInfinity, double toHz = double.PositiveInfinity)
    {
        int best = -1;
        for (int i = 0; i < f.Levels.Length; i++)
        {
            double hz = f.FrequencyAt(i);
            if (hz < fromHz || hz > toHz || float.IsNaN(f.Levels[i])) continue;
            if (best < 0 || f.Levels[i] > f.Levels[best]) best = i;
        }
        return best;
    }

    /// <summary>Peaks, strongest first. Between a peak and any stronger one the trace falls by <paramref name="excursion"/> dB.</summary>
    public static List<int> Peaks(SweepFrame f, double excursion = 10, int most = 20)
    {
        var levels = f.Levels;
        var peaks = new List<int>();
        int top = -1;
        float low = float.PositiveInfinity;
        for (int i = 0; i < levels.Length; i++)
        {
            float v = levels[i];
            if (float.IsNaN(v)) continue;
            low = Math.Min(low, v);
            if (top < 0)
            {
                // Rising out of a valley.
                if (v >= low + excursion) top = i;
            }
            else if (v > levels[top]) top = i;
            else if (v <= levels[top] - excursion)
            {
                peaks.Add(top);
                (top, low) = (-1, v);
            }
        }
        if (top >= 0) peaks.Add(top);
        return [.. peaks.OrderByDescending(i => levels[i]).Take(most)];
    }

    /// <summary>
    /// The power between two frequencies. Exact with <see cref="TraceDetector.Average"/>; other detectors show noise too high.
    /// </summary>
    public static ChannelResult? Channel(SweepFrame f, double fromHz, double toHz)
    {
        if (toHz <= f.StartHz || fromHz >= f.StopHz || toHz <= fromHz) return null;
        int first = f.IndexOf(fromHz), last = f.IndexOf(Math.BitDecrement(toHz));
        double sum = 0;
        for (int i = first; i <= last; i++) sum += Linear(f.Levels[i]);
        if (sum <= 0) return null;
        double power = sum * f.StepHz / f.Rbw;

        double part = 0, low = double.NaN, high = f.FrequencyAt(last);
        for (int i = first; i <= last; i++)
        {
            part += Linear(f.Levels[i]);
            if (double.IsNaN(low) && part >= 0.005 * sum) low = f.FrequencyAt(i);
            if (part >= 0.995 * sum) { high = f.FrequencyAt(i); break; }
        }
        double db = 10 * Math.Log10(power);
        return new ChannelResult(db, db - 10 * Math.Log10((last - first + 1) * f.StepHz), high - low + f.StepHz);

        static double Linear(float db) => float.IsNaN(db) ? 0 : Math.Pow(10, db / 10);
    }

    /// <summary>One line per point. Numbers have a point in every language, so that other programs can read them.</summary>
    public static void WriteCsv(TextWriter to, SweepFrame f, string unit)
    {
        to.WriteLine($"Frequency (Hz),Level ({unit})");
        for (int i = 0; i < f.Levels.Length; i++)
            to.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{f.FrequencyAt(i):0.#},{(float.IsNaN(f.Levels[i]) ? "" : f.Levels[i].ToString("0.00", CultureInfo.InvariantCulture))}"));
    }
}

/// <summary>Averages the power of traces, one after the other.</summary>
public sealed class TraceAverage
{
    private double[] _sum = [];
    private SweepFrame? _before;
    private int _have;

    /// <summary>1 does not average.</summary>
    public int Count { get; set; } = 1;

    public void Reset() => _have = 0;

    public SweepFrame Add(SweepFrame f)
    {
        if (Count <= 1 || !f.Complete) { return f; }
        if (_before is null || _before.StartHz != f.StartHz || _before.StepHz != f.StepHz || _sum.Length != f.Levels.Length || _before.Rbw != f.Rbw)
        {
            _sum = new double[f.Levels.Length];
            _have = 0;
        }
        _before = f;
        _have = Math.Min(_have + 1, Count);
        var levels = new float[f.Levels.Length];
        for (int i = 0; i < levels.Length; i++)
        {
            double p = Math.Pow(10, f.Levels[i] / 10);
            _sum[i] = _have == 1 || double.IsNaN(_sum[i]) ? p : _sum[i] + (p - _sum[i]) / _have;
            levels[i] = (float)(10 * Math.Log10(_sum[i]));
        }
        return f with { Levels = levels };
    }
}

/// <summary>
/// Takes the flicker out of a trace, for the eye only: it averages dB, which shows noise a little low.
/// It goes by time, so it looks the same however fast the traces come.
/// </summary>
public sealed class TraceSteady
{
    /// <summary>In dB: what rises by more is a signal and no flicker, and shows at once.</summary>
    public const float Jump = 10;

    private float[] _levels = [];
    private double _start, _step;

    public void Reset() => _levels = [];

    /// <param name="passed">In seconds, since the last trace.</param>
    /// <param name="time">In seconds: how slowly the trace follows. 0 does nothing.</param>
    public float[] Add(SweepFrame f, double passed, double time)
    {
        if (time <= 0 || _levels.Length != f.Levels.Length || _start != f.StartHz || _step != f.StepHz)
        {
            (_start, _step) = (f.StartHz, f.StepHz);
            return _levels = f.Levels;
        }
        float weight = (float)(1 - Math.Exp(-passed / time));
        var next = new float[_levels.Length];
        for (int i = 0; i < next.Length; i++)
        {
            float before = _levels[i], now = f.Levels[i];
            next[i] = float.IsFinite(before) && now <= before + Jump ? before + (now - before) * weight : now;
        }
        return _levels = next;
    }
}
