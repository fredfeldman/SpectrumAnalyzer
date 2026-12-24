namespace SpectrumAnalyzer.Engine;

/// <summary>Puts the spectra of several tunings together to one trace.</summary>
public sealed class TraceBuilder
{
    private readonly double _start, _step;
    private readonly TraceDetector _detector;
    private readonly double[] _sum;
    private readonly int[] _count;
    private readonly float[] _last;

    public TraceBuilder(double start, double stop, int points, TraceDetector detector)
    {
        (_start, _step, _detector) = (start, (stop - start) / points, detector);
        (_sum, _count, _last) = (new double[points], new int[points], new float[points]);
        Array.Fill(_last, float.NaN);
    }

    public double Step => _step;

    /// <param name="power">Linear, lowest frequency first. Bin <c>size / 2</c> is the tuned frequency.</param>
    public void Add(ReadOnlySpan<double> power, double lo, double rate, Segment keep)
    {
        double bin = rate / power.Length;
        double zero = lo - rate / 2;
        int first = Math.Max(0, (int)Math.Ceiling((keep.Start - _start) / _step - 0.5));
        int last = Math.Min(_sum.Length - 1, (int)Math.Ceiling((keep.Stop - _start) / _step - 0.5) - 1);
        for (int i = first; i <= last; i++)
        {
            double from = _start + i * _step;
            // The bins whose centre is inside the point, or the nearest one.
            int a = (int)Math.Ceiling((from - zero) / bin), b = (int)Math.Ceiling((from + _step - zero) / bin) - 1;
            if (b < a) a = b = (int)Math.Round((from + _step / 2 - zero) / bin);
            a = Math.Clamp(a, 0, power.Length - 1);
            b = Math.Clamp(b, a, power.Length - 1);
            switch (_detector)
            {
                case TraceDetector.Peak:
                    double top = power[a];
                    for (int k = a + 1; k <= b; k++) top = Math.Max(top, power[k]);
                    _sum[i] = _count[i] == 0 ? top : Math.Max(_sum[i], top);
                    _count[i] = 1;
                    break;
                case TraceDetector.Average:
                    double sum = 0;
                    for (int k = a; k <= b; k++) sum += power[k];
                    _sum[i] += sum / (b - a + 1);
                    _count[i]++;
                    break;
                default:
                    _sum[i] = power[(a + b) / 2];
                    _count[i] = 1;
                    break;
            }
        }
    }

    /// <summary>The trace in dB. Points not measured since <see cref="Restart"/> keep their level from before.</summary>
    public float[] ToLevels()
    {
        var levels = (float[])_last.Clone();
        for (int i = 0; i < levels.Length; i++)
            if (_count[i] > 0) levels[i] = (float)(10 * Math.Log10(_sum[i] / _count[i] + 1e-20));
        return levels;
    }

    /// <summary>Begins the next trace.</summary>
    public void Restart()
    {
        ToLevels().CopyTo(_last, 0);
        Array.Clear(_sum);
        Array.Clear(_count);
    }
}
