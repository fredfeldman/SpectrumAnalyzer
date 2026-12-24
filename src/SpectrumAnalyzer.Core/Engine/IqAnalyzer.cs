using System.Collections.Concurrent;
using System.Diagnostics;

namespace SpectrumAnalyzer.Engine;

/// <summary>Makes an analyzer of a radio.</summary>
public sealed class IqAnalyzer(IIqRadio radio) : IAnalyzerDevice
{
    /// <summary>The least time between two traces. More would not be seen.</summary>
    private static readonly TimeSpan FrameTime = TimeSpan.FromMilliseconds(30);
    /// <summary>The most samples that are worked out at once.</summary>
    private static readonly TimeSpan TogetherTime = TimeSpan.FromMilliseconds(10);
    /// <summary>How often a sweep that takes longer shows what it has.</summary>
    internal static readonly TimeSpan PartialTime = TimeSpan.FromMilliseconds(120);
    internal const float OverloadLevel = 0.98f;

    private readonly ConcurrentQueue<Action> _pending = new();

    public IIqRadio Radio => radio;
    public string Name => radio.Name;
    public double MinHz => radio.MinHz;
    public double MaxHz => radio.MaxHz;
    public string LevelUnit => "dBFS";
    public IReadOnlyList<GainControl> Gains => radio.Gains;
    public IReadOnlyList<string> Inputs => radio.Inputs;
    public string? Notice => radio.Notice;

    // The drivers do not all like calls from several threads, so the thread that sweeps makes them.
    public void SetGain(int index, double value) => _pending.Enqueue(() => radio.SetGain(index, value));
    public void SetInput(int index) => _pending.Enqueue(() => radio.SetInput(index));

    private void ApplyPending()
    {
        while (_pending.TryDequeue(out var change)) change();
    }

    public void Run(AnalyzerSettings settings, Action<SweepFrame> sink, CancellationToken stop)
    {
        try
        {
            ApplyPending();
            var plan = SweepPlan.Create(settings, radio.Rates, radio.SweepRate, radio.MinHz, radio.MaxHz);
            if (!plan.IsRealTime && radio is IFirmwareSweep firmware && firmware.CanSweep(settings))
            {
                firmware.Sweep(settings, sink, ApplyPending, stop);
                return;
            }
            radio.Start(plan.Mode, plan.Hops[0].Lo);
            try
            {
                if (plan.IsRealTime) RunRealTime(plan, settings, sink, stop);
                else RunHops(plan, settings, sink, stop);
            }
            finally { radio.Stop(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private void RunRealTime(SweepPlan plan, AnalyzerSettings settings, Action<SweepFrame> sink, CancellationToken stop)
    {
        // One core is too slow for the fast rates, so several pieces are worked out at once.
        int together = (int)Math.Clamp(TogetherTime.TotalSeconds * plan.Mode.Rate / plan.FftSize, 1, Math.Clamp(Environment.ProcessorCount / 2, 1, 8));
        var spectra = Enumerable.Range(0, together).Select(_ => new PowerSpectrum(plan.FftSize, settings.Window)).ToArray();
        var peaks = new float[together];
        var trace = new TraceBuilder(plan.Start, plan.Stop, plan.Points, settings.Detector);
        var iq = new float[2 * plan.FftSize * together];
        bool lost = false;
        var hop = plan.Hops[0];
        long at = radio.Tune(hop.Lo);
        string method = $"Real time, {plan.Mode.Rate / 1e6:0.##} MS/s, FFT {plan.FftSize}";
        var clock = Stopwatch.StartNew();
        float peak = 0;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            ApplyPending();
            long next = radio.Ring.Read(iq, at, stop);
            lost |= next != at + iq.Length / 2;
            at = next;
            if (together == 1) peaks[0] = spectra[0].Compute(iq);
            else Parallel.For(0, together, i => peaks[i] = spectra[i].Compute(iq.AsSpan(2 * plan.FftSize * i, 2 * plan.FftSize)));
            peak = Math.Max(peak, peaks.Max());
            foreach (var spectrum in spectra) trace.Add(spectrum.Power, hop.Lo, plan.Mode.Rate, hop.Keep[0]);
            if (clock.Elapsed < FrameTime) continue;
            sink(Frame(plan, trace, true, clock.Elapsed, peak, method) with { Gapless = !lost, Lost = lost });
            trace.Restart();
            clock.Restart();
            (peak, lost) = (0, false);
        }
    }

    private void RunHops(SweepPlan plan, AnalyzerSettings settings, Action<SweepFrame> sink, CancellationToken stop)
    {
        var spectrum = new PowerSpectrum(plan.FftSize, settings.Window);
        var trace = new TraceBuilder(plan.Start, plan.Stop, plan.Points, settings.Detector);
        var iq = new float[2 * plan.FftSize];
        string method = $"{plan.Hops.Count} tunings, {plan.Mode.Rate / 1e6:0.##} MS/s, FFT {plan.FftSize}";
        Stopwatch sweep = Stopwatch.StartNew(), shown = Stopwatch.StartNew();
        float peak = 0;
        long at = radio.Tune(plan.Hops[0].Lo);
        while (true)
        {
            for (int h = 0; h < plan.Hops.Count; h++)
            {
                stop.ThrowIfCancellationRequested();
                radio.Ring.Read(iq, at, stop);
                ApplyPending();
                // The radio settles at the next frequency while this one is worked out.
                at = radio.Tune(plan.Hops[(h + 1) % plan.Hops.Count].Lo);
                peak = Math.Max(peak, spectrum.Compute(iq));
                foreach (var keep in plan.Hops[h].Keep) trace.Add(spectrum.Power, plan.Hops[h].Lo, plan.Mode.Rate, keep);
                if (h < plan.Hops.Count - 1 && shown.Elapsed > PartialTime)
                {
                    sink(Frame(plan, trace, false, sweep.Elapsed, peak, method));
                    shown.Restart();
                }
            }
            // Several quick sweeps go into one trace.
            if (sweep.Elapsed < FrameTime) continue;
            sink(Frame(plan, trace, true, sweep.Elapsed, peak, method));
            trace.Restart();
            sweep.Restart();
            shown.Restart();
            peak = 0;
        }
    }

    private static SweepFrame Frame(SweepPlan plan, TraceBuilder trace, bool complete, TimeSpan time, float peak, string method) => new()
    {
        Levels = trace.ToLevels(), StartHz = plan.Start, StepHz = plan.Step, Rbw = plan.Rbw,
        Complete = complete, SweepTime = time, Overload = peak >= OverloadLevel, Method = method,
    };

    public void Dispose() => radio.Dispose();
}
