using RadioLibrary.Dsp;

namespace SpectrumAnalyzer.Engine;

/// <summary>A sample rate of a radio.</summary>
/// <param name="Rate">In samples per second.</param>
/// <param name="UsableHalf">In Hz: the spectrum is flat enough this far on either side of the tuned frequency.</param>
public sealed record RateMode(double Rate, double UsableHalf)
{
    /// <summary>In Hz, around the tuned frequency: spoiled by the DC offset of the receiver.</summary>
    public double DcHalf => Rate * 0.01;
}

/// <summary>A range that one tuning measures.</summary>
public readonly record struct Segment(double Start, double Stop);

/// <summary>One tuning of the radio.</summary>
public sealed record Hop(double Lo, Segment[] Keep);

/// <summary>
/// Divides a span into tunings of the radio.
/// <para>
/// A radio with zero IF has a spike in the middle of its spectrum. A narrow span is received beside the middle.
/// A wide one is put together from pairs of tunings: with Q a third of the usable width, a tuning gives the quarters
/// at -1.5 Q to -0.5 Q and 0.5 Q to 1.5 Q, and the next, Q higher, fills what is between. So the middle is never used.
/// This is how hackrf_sweep does it too.
/// </para>
/// </summary>
public sealed class SweepPlan
{
    public const int MinFft = 256, MaxFft = 1 << 18, MaxPoints = 16384;

    public required RateMode Mode { get; init; }
    public required int FftSize { get; init; }
    public required IReadOnlyList<Hop> Hops { get; init; }
    public required double Rbw { get; init; }
    public required double Start { get; init; }
    public required double Stop { get; init; }
    public required int Points { get; init; }
    public double Step => (Stop - Start) / Points;
    public bool IsRealTime => Hops.Count == 1;

    /// <param name="rates">Slowest first.</param>
    /// <param name="sweepRate">For spans that need more than one tuning.</param>
    public static SweepPlan Create(AnalyzerSettings s, IReadOnlyList<RateMode> rates, RateMode sweepRate, double minLo, double maxLo)
    {
        if (!(s.Stop > s.Start)) throw new ArgumentException("The stop frequency must be above the start frequency.");
        double rbw = s.Rbw > 0 ? s.Rbw : AutoRbw(s.Span);

        var single = rates.Select(r => SingleHop(s, r, minLo, maxLo) is { } hop ? (Mode: r, Hop: hop) : default).FirstOrDefault(x => x.Hop is not null);
        var mode = single.Mode ?? sweepRate;
        int fft = FftSizeFor(mode.Rate, rbw, s.Window);
        return new SweepPlan
        {
            Mode = mode,
            FftSize = fft,
            Rbw = NoiseBandwidth(s.Window) * mode.Rate / fft,
            Hops = single.Hop is { } one ? [one] : Tile(s.Start, s.Stop, mode.UsableHalf * 2 / 3, Math.Max(mode.DcHalf, 5 * mode.Rate / fft), minLo, maxLo),
            Start = s.Start,
            Stop = s.Stop,
            Points = PointsFor(s.Span, mode.Rate / fft),
        };
    }

    public static double AutoRbw(double span) => span / 800;

    public static int PointsFor(double span, double binHz) => (int)Math.Clamp(span / binHz, 16, MaxPoints);

    /// <summary>The smallest FFT whose resolution is at least as fine as asked.</summary>
    public static int FftSizeFor(double rate, double rbw, FftWindow window, int max = MaxFft)
    {
        double want = NoiseBandwidth(window) * rate / rbw;
        int size = MinFft;
        while (size < want && size < max) size *= 2;
        return size;
    }

    /// <summary>In bins: how much more noise passes than through an ideal filter one bin wide.</summary>
    public static double NoiseBandwidth(FftWindow window)
    {
        var w = Fft.Window(window, 1024);
        double sum = w.Sum();
        return w.Length * w.Sum(x => x * x) / (sum * sum);
    }

    private static Hop? SingleHop(AnalyzerSettings s, RateMode r, double minLo, double maxLo)
    {
        Segment[] all = [new(s.Start, s.Stop)];
        if (s.Span + r.DcHalf <= r.UsableHalf)
        {
            double below = s.Start - r.DcHalf, above = s.Stop + r.DcHalf;
            if (below >= minLo && below <= maxLo) return new Hop(below, all);
            if (above >= minLo && above <= maxLo) return new Hop(above, all);
        }
        return s.FullBandwidth && s.Span <= 2 * r.UsableHalf && s.Center >= minLo && s.Center <= maxLo ? new Hop(s.Center, all) : null;
    }

    private static List<Hop> Tile(double start, double stop, double q, double dcHalf, double minLo, double maxLo)
    {
        var hops = new List<Hop>();
        for (double at = start; at < stop; at += 4 * q)
        {
            foreach (double shift in (double[])[0, q])
            {
                var keep = new[] { at + shift, at + shift + 2 * q }
                    .Where(f => f < stop)
                    .Select(f => new Segment(f, Math.Min(f + q, stop)))
                    .ToArray();
                if (keep.Length == 0) continue;
                double lo = Math.Clamp(at + shift + 1.5 * q, minLo, maxLo);
                // At the top of its range the radio cannot tune above what is left, so it tunes below it.
                if (lo - dcHalf < keep[0].Stop) lo = Math.Max(minLo, keep[0].Start - dcHalf);
                hops.Add(new Hop(lo, keep));
            }
        }
        return hops;
    }
}
