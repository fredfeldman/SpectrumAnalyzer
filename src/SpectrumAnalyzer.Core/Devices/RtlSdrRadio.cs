using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SpectrumAnalyzer.Engine;
using SpectrumAnalyzer.Native;
using static SpectrumAnalyzer.Native.RtlSdrApi;

namespace SpectrumAnalyzer.Devices;

/// <summary>RTL-SDR dongles.</summary>
public sealed unsafe class RtlSdrRadio : IIqRadio
{
    private const int BufferBytes = 16384, Buffers = 32;
    /// <summary>In seconds after a retune, for the synthesizer.</summary>
    private const double SettleTime = 0.005;

    private readonly int[] _gains;
    private readonly float[] _floats = new float[BufferBytes];
    private nint _device;
    private GCHandle _self;
    private Thread? _reader;
    private volatile bool _run;
    private double _rate;

    /// <param name="copy">Which one of the dongles with this serial number, from 0.</param>
    public RtlSdrRadio(string serial, int copy = 0)
    {
        if (!TryLoad()) throw new DeviceException("rtlsdr.dll is missing.");
        var dongle = RtlSdrApi.List().Find(d => d.Serial == serial && d.Copy == copy)
            ?? throw new DeviceException("The RTL-SDR is not free. Close other programs that use it, and check its connection.");
        nint device = 0;
        if (Open(&device, dongle.Index) < 0 || device == 0)
            throw new DeviceException("The RTL-SDR could not be opened. Close other programs that use it, and check that it has the WinUSB driver, which Zadig installs.");
        _device = device;
        try
        {
            var tuner = GetTunerType(device);
            (MinHz, MaxHz) = RangeOf(tuner, dongle.IsBlogV4);
            Name = dongle.IsBlogV4 ? "RTL-SDR Blog V4" : $"RTL-SDR ({tuner})";
            int count = GetTunerGains(device, null);
            _gains = new int[Math.Max(count, 0)];
            if (count > 0) fixed (int* p = _gains) Check(GetTunerGains(device, p), "reading the gains");
            // The tuner has only certain gains, so the control counts them.
            if (_gains.Length > 1)
            {
                int middle = Enumerable.Range(0, _gains.Length).MinBy(i => Math.Abs(_gains[i] - 280));
                Gains = [new("Tuner gain", 0, _gains.Length - 1, 1, middle, v => $"{_gains[(int)v] / 10.0:0.0} dB")];
            }
            Check(SetAgcMode(device, 0), "switching the automatic gain off");
            Check(SetTunerGainMode(device, 1), "setting the gain mode");
            if (Gains.Count > 0) SetGain(0, Gains[0].Default);
        }
        catch
        {
            RtlSdrApi.Close(device);
            throw;
        }
        _self = GCHandle.Alloc(this);
    }

    /// <summary>Of a tuner with a hole in its range, the larger part.</summary>
    internal static (double Min, double Max) RangeOf(Tuner tuner, bool blogV4) => tuner switch
    {
        Tuner.E4000 => (52e6, 1100e6),
        Tuner.FC0012 => (22e6, 948e6),
        Tuner.FC0013 => (22e6, 1100e6),
        Tuner.FC2580 => (438e6, 924e6),
        Tuner.R820T or Tuner.R828D => (blogV4 ? 500e3 : 24e6, 1766e6),
        _ => throw new DeviceException("The tuner of this RTL-SDR is not known, so it cannot be used."),
    };

    public string Name { get; }
    public double MinHz { get; }
    public double MaxHz { get; }
    /// <summary>Faster than 2.4 MS/s these dongles lose samples.</summary>
    public IReadOnlyList<RateMode> Rates { get; } = [new(1.024e6, 0.38e6), new(2.4e6, 0.9e6)];
    public RateMode SweepRate => Rates[^1];
    public IReadOnlyList<GainControl> Gains { get; } = [];
    public IReadOnlyList<string> Inputs => [];
    public SampleRing Ring { get; } = new();

    public void SetInput(int index) { }

    public void SetGain(int index, double value) => Check(SetTunerGain(_device, _gains[(int)value]), "setting the gain");

    public void Start(RateMode mode, double lo)
    {
        _rate = mode.Rate;
        Check(SetSampleRate(_device, (uint)mode.Rate), "setting the sample rate");
        Check(SetCenterFreq(_device, (uint)lo), "tuning");
        Check(ResetBuffer(_device), "preparing to receive");
        _run = true;
        _reader = new Thread(Receive) { IsBackground = true, Name = "RTL-SDR", Priority = ThreadPriority.Highest };
        _reader.Start();
    }

    private void Receive()
    {
        int result = ReadAsync(_device, &OnSamples, GCHandle.ToIntPtr(_self), Buffers, BufferBytes);
        if (_run) Ring.Fail($"The RTL-SDR stopped ({result}). Check its connection, then choose it again.");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSamples(byte* data, uint length, nint context)
    {
        try
        {
            if (GCHandle.FromIntPtr(context).Target is not RtlSdrRadio { _run: true } radio) return;
            var from = new ReadOnlySpan<byte>(data, (int)Math.Min(length, BufferBytes));
            var to = radio._floats.AsSpan(0, from.Length);
            for (int i = 0; i < to.Length; i++) to[i] = (from[i] - 127.5f) * (1f / 127.5f);
            radio.Ring.Write(to);
        }
        catch { } // nothing may go into native code
    }

    public long Tune(double lo)
    {
        Check(SetCenterFreq(_device, (uint)lo), "tuning");
        // The buffer on its way and the one before it are old.
        return Ring.Written + BufferBytes + (long)(SettleTime * _rate);
    }

    public void Stop()
    {
        if (_reader is null) return;
        _run = false;
        // The library ignores this before it has begun to read, so ask until it ends.
        do CancelAsync(_device); while (!_reader.Join(10));
        _reader = null;
    }

    public void Dispose()
    {
        if (_device == 0) return;
        Stop();
        RtlSdrApi.Close(_device);
        _device = 0;
        _self.Free();
    }
}
