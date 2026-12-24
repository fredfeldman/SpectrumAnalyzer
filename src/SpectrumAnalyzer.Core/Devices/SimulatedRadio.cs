using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer.Devices;

/// <summary>A radio without hardware: noise, some carriers, and stations with modulation. To try the program, and for tests.</summary>
public sealed class SimulatedRadio : IIqRadio
{
    /// <param name="Level">In dBFS at a gain of 0 dB.</param>
    /// <param name="Width">In Hz. 0 is a carrier, more is noise-like modulation.</param>
    public sealed record Signal(double Hz, double Level, double Width = 0)
    {
        /// <summary>In seconds, from one burst to the next. 0 is always there.</summary>
        public double Every { get; init; }
        /// <summary>In seconds: how long a burst is.</summary>
        public double For { get; init; }
    }

    private const int Block = 8192;
    private readonly IReadOnlyList<Signal> _signals;
    private readonly bool _paced;
    private readonly Random _random = new(1);
    private Thread? _thread;
    private volatile bool _run;
    private double _lo, _gain;
    private double _rate = 2e6;

    /// <param name="paced">False gives samples as fast as they are made.</param>
    public SimulatedRadio(IReadOnlyList<Signal>? signals = null, bool paced = true) => (_signals, _paced) = (signals ?? Band, paced);

    private static readonly Signal[] Band =
    [
        new(88.5e6, -52, 150e3), new(91.1e6, -61, 150e3), new(94.7e6, -45, 150e3), new(97.9e6, -57, 150e3), new(101.3e6, -40, 150e3), new(105.9e6, -50, 150e3),
        new(121.5e6, -70), new(144.39e6, -62, 12e3), new(162.55e6, -58, 12e3), new(433.92e6, -55), new(446e6, -66, 12e3),
        new(740e6, -60, 9e6), new(751e6, -58, 9e6), new(881e6, -62, 4.5e6),
        new(915.6e6, -58, 100e3) { Every = 1.13, For = 0.07 }, new(915.9e6, -70) { Every = 1.5, For = 0.02 }, new(916.3e6, -65, 50e3) { Every = 0.87, For = 0.04 },
        new(1090e6, -64), new(1575.42e6, -78, 2e6), new(1960e6, -60, 9e6), new(2437e6, -63, 18e6),
    ];

    public string Name => "Simulated radio";
    public double MinHz => 1e6;
    public double MaxHz => 6e9;
    public IReadOnlyList<RateMode> Rates { get; } = [new(2e6, 0.8e6), new(5e6, 2e6), new(10e6, 4e6), new(20e6, 8e6)];
    public RateMode SweepRate => Rates[^1];
    public IReadOnlyList<GainControl> Gains { get; } = [new("Gain", 0, 50, 1, 20)];
    public IReadOnlyList<string> Inputs => [];
    public SampleRing Ring { get; } = new();
    public void SetGain(int index, double value) => Volatile.Write(ref _gain, value);
    public void SetInput(int index) { }

    public void Start(RateMode mode, double lo)
    {
        (_rate, _run) = (mode.Rate, true);
        Volatile.Write(ref _lo, lo);
        _thread = new Thread(Generate) { IsBackground = true, Name = "Simulated radio" };
        _thread.Start();
    }

    public long Tune(double lo)
    {
        if (Volatile.Read(ref _lo) == lo) return Ring.Written;
        Volatile.Write(ref _lo, lo);
        return Ring.Written + 2 * Block;
    }

    public void Stop()
    {
        _run = false;
        _thread?.Join();
        _thread = null;
    }

    private void Generate()
    {
        var iq = new float[2 * Block];
        // One long piece of noise, taken from anywhere. New noise each time would take too much time.
        var noise = new float[1 << 18];
        for (int i = 0; i < noise.Length; i++) noise[i] = (float)Gaussian();
        long due = Environment.TickCount64 * 10000;
        var phases = new double[_signals.Count, 24];
        double passed = 0;
        while (_run)
        {
            double lo = Volatile.Read(ref _lo), gain = Volatile.Read(ref _gain);
            // The noise of the receiver, -120 dBFS in 1 kHz at a gain of 0 dB, and that of the converter.
            float sigma = (float)Math.Sqrt((Db(-150 + gain) + Db(-155)) * _rate / 2);
            int from = _random.Next(noise.Length - iq.Length);
            for (int i = 0; i < iq.Length; i++) iq[i] = noise[from + i] * sigma;
            for (int s = 0; s < _signals.Count; s++)
            {
                var signal = _signals[s];
                if (Math.Abs(signal.Hz - lo) - signal.Width / 2 > _rate / 2) continue;
                if (signal.Every > 0 && passed % signal.Every >= signal.For) continue;
                if (signal.Width == 0) Carrier(signal.Hz - lo, Db(signal.Level + gain), ref phases[s, 0], false);
                else
                    for (int k = 0; k < 24; k++) Carrier(signal.Hz - lo + (k - 11.5) / 24 * signal.Width, Db(signal.Level + gain) / 24, ref phases[s, k], true);
            }
            // The spike of a receiver with zero IF.
            for (int i = 0; i < iq.Length; i++) iq[i] = Math.Clamp(iq[i] + 0.003f, -1, 1);
            Ring.Write(iq);
            passed += Block / _rate;
            if (!_paced) { Thread.Yield(); continue; }
            due += (long)(Block / _rate * 1e7);
            long ahead = due / 10000 - Environment.TickCount64;
            if (ahead > 1) Thread.Sleep((int)ahead);
            else if (ahead < -200) due = Environment.TickCount64 * 10000; // too slow: do not catch up
        }

        void Carrier(double offset, double power, ref double phase, bool wander)
        {
            if (Math.Abs(offset) > _rate / 2) return;
            if (wander) phase += _random.NextDouble() * 2.5;
            // A rotating pointer: much quicker than sines.
            double turn = 2 * Math.PI * offset / _rate, re = Math.Cos(phase), im = Math.Sin(phase), cos = Math.Cos(turn), sin = Math.Sin(turn), a = Math.Sqrt(power);
            for (int i = 0; i < Block; i++)
            {
                iq[2 * i] += (float)(a * re);
                iq[2 * i + 1] += (float)(a * im);
                (re, im) = (re * cos - im * sin, re * sin + im * cos);
            }
            phase = (phase + turn * Block) % (2 * Math.PI);
        }

        static double Db(double db) => Math.Pow(10, db / 10);
    }

    private double Gaussian() => Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());

    public void Dispose() => Stop();
}
