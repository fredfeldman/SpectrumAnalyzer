using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SpectrumAnalyzer.Engine;
using static SpectrumAnalyzer.Native.HackRfApi;

namespace SpectrumAnalyzer.Devices;

/// <summary>HackRF One and its relatives. Receives only. Wide spans use the sweep of the firmware.</summary>
public sealed unsafe class HackRfRadio : IIqRadio, IFirmwareSweep
{
    /// <summary>A transfer has 128 Ki samples. After a retune the one on its way and the next are old.</summary>
    private const int StaleSamples = 2 * 131072;

    // As hackrf_sweep does it: 20 MS/s, and two tunings 5 MHz apart for each 20 MHz.
    private const double SweepRateHz = 20e6, Quarter = 5e6;
    private const int BlockBytes = 16384;

    private nint _device;
    private GCHandle _self;
    private bool _streaming;
    private float[] _floats = [];
    private volatile BlockingCollection<(double Lo, long Came, sbyte[] Iq)>? _blocks;
    private int _blockSamples;

    public HackRfRadio(string? serial)
    {
        Check(hackrf_init(), "starting the library");
        int result = hackrf_open_by_serial(serial, out _device);
        if (result != 0)
        {
            hackrf_exit();
            throw new DeviceException("The HackRF could not be opened. Close other programs that use it, and check its cable and its WinUSB driver.");
        }
        _self = GCHandle.Alloc(this);
        for (int i = 0; i < Gains.Count; i++) SetGain(i, Gains[i].Default);
    }

    public string Name => "HackRF";
    public double MinHz => 1e6;
    public double MaxHz => 6e9;
    public IReadOnlyList<RateMode> Rates { get; } = [new(4e6, 1.5e6), new(8e6, 3e6), new(12.5e6, 4.6e6), new(20e6, 7.5e6)];
    public RateMode SweepRate => Rates[^1];
    public IReadOnlyList<GainControl> Gains { get; } =
    [
        new("RF amplifier", 0, 1, 1, 0, v => v > 0 ? "On, about 11 dB" : "Off"),
        new("LNA gain (IF)", 0, 40, 8, 16),
        new("VGA gain (baseband)", 0, 62, 2, 20),
    ];
    public IReadOnlyList<string> Inputs => [];
    public SampleRing Ring { get; } = new();

    public void SetInput(int index) { }

    public void SetGain(int index, double value)
    {
        switch (index)
        {
            case 0: Check(hackrf_set_amp_enable(_device, value > 0 ? (byte)1 : (byte)0), "setting the amplifier"); break;
            case 1: Check(hackrf_set_lna_gain(_device, (uint)value), "setting the LNA gain"); break;
            case 2: Check(hackrf_set_vga_gain(_device, (uint)value), "setting the VGA gain"); break;
        }
    }

    public void Start(RateMode mode, double lo)
    {
        SetRate(mode.Rate);
        Check(hackrf_set_freq(_device, (ulong)lo), "tuning");
        Check(hackrf_start_rx(_device, &OnSamples, GCHandle.ToIntPtr(_self)), "starting to receive");
        _streaming = true;
    }

    private void SetRate(double rate)
    {
        Check(hackrf_set_sample_rate(_device, rate), "setting the sample rate");
        Check(hackrf_set_baseband_filter_bandwidth(_device, hackrf_compute_baseband_filter_bw((uint)(rate * 0.75) + 1)), "setting the filter");
    }

    public long Tune(double lo)
    {
        Check(hackrf_set_freq(_device, (ulong)lo), "tuning");
        return Ring.Written + StaleSamples;
    }

    public void Stop()
    {
        if (!_streaming) return;
        hackrf_stop_rx(_device);
        _streaming = false;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSamples(Transfer* t)
    {
        try
        {
            if (GCHandle.FromIntPtr(t->RxContext).Target is not HackRfRadio radio) return -1;
            int n = t->ValidLength;
            if (radio._floats.Length < n) radio._floats = new float[n];
            var from = new ReadOnlySpan<sbyte>(t->Buffer, n);
            var to = radio._floats.AsSpan(0, n);
            for (int i = 0; i < n; i++) to[i] = from[i] * (1f / 128);
            radio.Ring.Write(to);
            return 0;
        }
        catch { return -1; } // nothing may go into native code
    }

    // ── Sweep of the firmware ──

    /// <summary>A tuning gives 8192 samples, less a header. That limits the resolution.</summary>
    private const int MaxSweepFft = 4096;

    public bool CanSweep(AnalyzerSettings s) =>
        s.Rbw <= 0 || s.Rbw >= SweepPlan.NoiseBandwidth(s.Window) * SweepRateHz / MaxSweepFft * 0.999;

    public void Sweep(AnalyzerSettings s, Action<SweepFrame> sink, Action betweenBlocks, CancellationToken stop)
    {
        double rbw = s.Rbw > 0 ? s.Rbw : SweepPlan.AutoRbw(s.Span);
        int fft = SweepPlan.FftSizeFor(SweepRateHz, rbw, s.Window, MaxSweepFft);
        int points = SweepPlan.PointsFor(s.Span, SweepRateHz / fft);
        var trace = new TraceBuilder(s.Start, s.Stop, points, s.Detector);
        var spectrum = new PowerSpectrum(fft, s.Window);
        var iq = new float[2 * fft];

        // The firmware counts in MHz, and in whole steps of 20 MHz.
        int from = (int)Math.Floor(s.Start / 1e6), steps = Math.Max(1, (int)Math.Ceiling((s.Stop / 1e6 - from) / 20));
        double firstLo = from * 1e6 + 1.5 * Quarter;

        SetRate(SweepRateHz);
        Check(hackrf_init_sweep(_device, [(ushort)from, (ushort)(from + steps * 20)], 1, BlockBytes, (uint)(4 * Quarter), (uint)(1.5 * Quarter), 1), "preparing the sweep");
        _blockSamples = fft;
        using var blocks = new BlockingCollection<(double, long, sbyte[])>(4096);
        _blocks = blocks;
        try
        {
            Check(StartSweep(_device, &OnSweep, GCHandle.ToIntPtr(_self)), "starting the sweep");
            _streaming = true;
            Run();
        }
        finally
        {
            _blocks = null;
            Stop();
        }

        void Run()
        {
            var shown = Stopwatch.StartNew();
            long since = 0; // when the first block of the trace came: this program may be behind the radio
            bool begun = false;
            int sweeps = 0;
            float peak = 0;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                betweenBlocks();
                if (!blocks.TryTake(out var block, 3000, stop))
                    throw new DeviceException("The HackRF sends no sweep. Its firmware may be too old for this program: update it, or unplug it and plug it in again.");
                var (lo, came, raw) = block;
                if (lo == firstLo)
                {
                    if (begun) sweeps++;
                    // Several quick sweeps go into one trace.
                    if (begun && shown.ElapsedMilliseconds >= 30)
                    {
                        Emit(true, Stopwatch.GetElapsedTime(since, came) / sweeps);
                        trace.Restart();
                        (sweeps, peak) = (0, 0);
                        since = came;
                    }
                    if (!begun) since = came;
                    begun = true;
                }
                else if (begun && sweeps == 0 && shown.Elapsed > IqAnalyzer.PartialTime) Emit(false, Stopwatch.GetElapsedTime(since, came));
                if (!begun) continue;

                for (int i = 0; i < iq.Length; i++) iq[i] = raw[i] * (1f / 128);
                peak = Math.Max(peak, spectrum.Compute(iq));
                foreach (double low in (double[])[-1.5 * Quarter, 0.5 * Quarter])
                {
                    double start = Math.Max(lo + low, s.Start), end = Math.Min(lo + low + Quarter, s.Stop);
                    if (end > start) trace.Add(spectrum.Power, lo, SweepRateHz, new Segment(start, end));
                }
            }

            void Emit(bool complete, TimeSpan time)
            {
                sink(new SweepFrame
                {
                    Levels = trace.ToLevels(), StartHz = s.Start, StepHz = trace.Step, Complete = complete, SweepTime = time,
                    Rbw = SweepPlan.NoiseBandwidth(s.Window) * SweepRateHz / fft, Overload = peak >= IqAnalyzer.OverloadLevel,
                    Method = $"Firmware sweep, {steps * 2} tunings, FFT {fft}",
                });
                shown.Restart();
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSweep(Transfer* t)
    {
        try
        {
            if (GCHandle.FromIntPtr(t->RxContext).Target is not HackRfRadio radio || radio._blocks is not { } blocks) return 0;
            int bytes = 2 * radio._blockSamples;
            long now = Stopwatch.GetTimestamp();
            for (int at = 0; at + BlockBytes <= t->ValidLength; at += BlockBytes)
            {
                byte* block = t->Buffer + at;
                if (block[0] != 0x7F || block[1] != 0x7F) continue;
                double header = *(ulong*)(block + 2);
                // The end of the block, where the radio has settled.
                blocks.TryAdd((header + 1.5 * Quarter, now, new ReadOnlySpan<sbyte>(block + BlockBytes - bytes, bytes).ToArray()));
            }
            return 0;
        }
        catch { return 0; } // stopping, or behind: these blocks are lost
    }

    public void Dispose()
    {
        if (_device == 0) return;
        Stop();
        hackrf_set_amp_enable(_device, 0);
        hackrf_close(_device);
        hackrf_exit();
        _device = 0;
        _self.Free();
    }
}
